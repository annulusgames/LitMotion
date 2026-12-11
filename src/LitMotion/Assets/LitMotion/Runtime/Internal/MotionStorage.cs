// Unity 7 also diagnoses directives in inactive branches. Suppress only this
// legacy guard so older Unity keeps its original development-build behavior.
#pragma warning disable UAC0009
#if UNITY_7000_0_OR_NEWER
#if UNITY_ENABLE_CHECKS || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#elif DEVELOPMENT_BUILD || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#pragma warning restore UAC0009

using System;
using System.Runtime.CompilerServices;
using LitMotion.Adapters;
using LitMotion.Collections;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Collections.LowLevel.Unsafe;
#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
using NativeCurve = LitMotion.Collections.NativeAnimationCurve;
#else
using NativeCurve = LitMotion.Collections.UnsafeAnimationCurve;
#endif

namespace LitMotion
{
    internal record MotionDebugInfo
    {
        public object StartValue;
        public object EndValue;
        public object Options;
    }

    internal interface IMotionStorage
    {
        bool IsValid(MotionHandle handle);
        bool IsActive(MotionHandle handle);
        bool IsPlaying(MotionHandle handle);
        bool TryCancel(MotionHandle handle, bool checkIsInSequence = true);
        bool TryComplete(MotionHandle handle, bool checkIsInSequence = true);
        void Cancel(MotionHandle handle, bool checkIsInSequence = true);
        void Complete(MotionHandle handle, bool checkIsInSequence = true);
        void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true);
        ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true);
        ref MotionBinding GetBindingRef(MotionHandle handle, bool checkIsInSequence = true);
        ref MotionCallbackData GetCallbackDataRef(MotionHandle handle, bool checkIsInSequence = true);
        void AddToSequence(MotionHandle handle, out double motionDuration, out float initialDelay);
        MotionDebugInfo GetDebugInfo(MotionHandle handle);
        void Reset();
        void ReleaseUpdateBuffers();
    }

    internal sealed class MotionStorage<TValue, TOptions, TAdapter> : IMotionStorage
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int InitialCapacity = 32;
        static readonly bool CanSkipEvaluationDuringSequenceDelay =
            typeof(TAdapter) == typeof(FloatMotionAdapter) || typeof(TAdapter) == typeof(DoubleMotionAdapter);

        public int Id { get; }
        public int Count => tail;
        public bool HasCustomEase => customEaseCount > 0;
        internal bool HasCurveAllocator { get; private set; }

        internal MotionData[] CoreArray => coreArray;
        internal MotionValues<TValue>[] ValuesArray => valuesArray;
        internal TOptions[] OptionsArray => optionsArray;
        internal MotionBinding[] BindingArray => bindingArray;
        internal byte[] DispatchFlagsArray => dispatchFlagsArray;
        internal int DispatchVersion => dispatchVersion;

        SparseSetCore sparseSetCore = new(InitialCapacity);
        SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        // All columns share the same dense index.
        MotionData[] coreArray = new MotionData[InitialCapacity];
        MotionValues<TValue>[] valuesArray = new MotionValues<TValue>[InitialCapacity];
        TOptions[] optionsArray = new TOptions[InitialCapacity];
        MotionBinding[] bindingArray = new MotionBinding[InitialCapacity];
        MotionCallbackData[] callbackArray = new MotionCallbackData[InitialCapacity];
        byte[] dispatchFlagsArray = new byte[InitialCapacity];
        AllocatorHelper<RewindableAllocator> allocator;
        NativeArray<TValue> updateOutput;
        NativeList<int> updateCompletedIndices;
        int tail;
        int customEaseCount;
        int resetVersion;
        int layoutVersion;
        int dispatchVersion;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void IncrementDispatchVersion() => dispatchVersion++;

        public MotionStorage(int id)
        {
            Id = id;
            RewindableAllocatorFactory.Initialize();
        }

        AllocatorManager.AllocatorHandle GetCurveAllocator()
        {
            if (!HasCurveAllocator)
            {
                allocator = RewindableAllocatorFactory.CreateAllocator();
                HasCurveAllocator = true;
            }

            return allocator.Allocator.Handle;
        }

        internal NativeArray<TValue> GetUpdateOutput(int count)
        {
            var capacity = updateOutput.Length;
            if (count > capacity || count <= capacity / 4)
            {
                ReleaseUpdateBuffers();
                // A separate allocation lets a shrink return memory without invalidating live curves.
                var newCapacity = math.max(count, math.ceilpow2(count));
                updateOutput = new NativeArray<TValue>(newCapacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }

            return updateOutput;
        }

        internal NativeList<int> GetUpdateCompletedIndices()
        {
            if (!updateCompletedIndices.IsCreated)
                updateCompletedIndices = new NativeList<int>(updateOutput.Length, Allocator.Persistent);
            else
                updateCompletedIndices.Clear();

            return updateCompletedIndices;
        }

        public void ReleaseUpdateBuffers()
        {
            if (updateOutput.IsCreated) updateOutput.Dispose();
            if (updateCompletedIndices.IsCreated) updateCompletedIndices.Dispose();
            updateOutput = default;
            updateCompletedIndices = default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<MotionData> GetCoreSpan() => coreArray.AsSpan();
        public Span<MotionValues<TValue>> GetValuesSpan() => valuesArray.AsSpan();
        public Span<TOptions> GetOptionsSpan() => optionsArray.AsSpan();
        public Span<byte> GetDispatchFlagsSpan() => dispatchFlagsArray.AsSpan();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref MotionData.MotionState GetStateAt(int index) => ref coreArray[index].State;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref MotionCallbackData GetCallbackDataAt(int index) => ref callbackArray[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ClearDispatchFlag(int index) => dispatchFlagsArray[index] = 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            if (bindingArray.Length < minimumCapacity)
                GrowStorage(minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void GrowStorage(int minimumCapacity)
        {
            layoutVersion++;
            dispatchVersion++;
            sparseSetCore.EnsureCapacity(minimumCapacity);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref coreArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref valuesArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref optionsArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref bindingArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref callbackArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref dispatchFlagsArray, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Create(in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData, MotionTimeKind timeKind = MotionTimeKind.Time)
        {
            if (!builder.HasConfiguration && timeKind == MotionTimeKind.Time)
                return CreateDefault(in builder, in bindData);

            return CreateConfigured(in builder, in bindData, timeKind);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle CreateDefault(in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData)
        {
            if (bindData.UpdateAction == null)
            {
                var unboundIndex = tail;
                EnsureCapacity(unboundIndex + 1);
                builder.ReadValues(out valuesArray[unboundIndex]);
                return RegisterDefault(unboundIndex, builder.Duration);
            }

            builder.ReadValues(out var values);
            var duration = builder.Duration;
            var options = default(TOptions);
            if (builder.ImmediateBind)
            {
                var value = default(TAdapter).Evaluate(ref values.Start, ref values.End, ref options, new MotionEvaluationContext());
                InvokeBinding(in bindData, in value);
            }

            var index = tail;
            EnsureCapacity(index + 1);
            valuesArray[index] = values;
            optionsArray[index] = options;
            ref var binding = ref bindingArray[index];
            binding.UpdateAction = bindData.UpdateAction;
            if (bindData.State0 != null) binding.State0 = bindData.State0;
            if (bindData.State1 != null) binding.State1 = bindData.State1;
            if (bindData.State2 != null) binding.State2 = bindData.State2;
            coreArray[index].Parameters.BindingMeta = (byte)(MotionBindingMeta.HasUpdateAction | bindData.StateCount);

            return RegisterDefault(index, duration);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle RegisterDefault(int index, float duration)
        {
            // Unoccupied slots are cleared by removal and reset.
            ref var data = ref coreArray[index];
            data.State.Status = MotionStatus.Scheduled;
            data.Parameters.PlaybackSpeed = 1f;
            data.Parameters.Duration = duration;
            data.Parameters.Loops = 1;
            return Register(index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void InvokeBinding(in MotionBindData bindData, in TValue value)
        {
            var action = bindData.UpdateAction;
            switch (bindData.StateCount)
            {
                case 0: UnsafeUtility.As<object, Action<TValue>>(ref action).Invoke(value); break;
                case 1: UnsafeUtility.As<object, Action<TValue, object>>(ref action).Invoke(value, bindData.State0); break;
                case 2: UnsafeUtility.As<object, Action<TValue, object, object>>(ref action).Invoke(value, bindData.State0, bindData.State1); break;
                case 3: UnsafeUtility.As<object, Action<TValue, object, object, object>>(ref action).Invoke(value, bindData.State0, bindData.State1, bindData.State2); break;
            }
        }

        MotionHandle CreateConfigured(in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData, MotionTimeKind timeKind)
        {
            var parameters = new MotionData.MotionParameters
            {
                TimeKind = timeKind,
                Duration = builder.Duration,
                Delay = builder.Delay,
                DelayType = builder.DelayType,
                Ease = builder.Ease,
                Loops = builder.Loops,
                LoopType = builder.LoopType,
                PlaybackSpeed = 1f,
            };
            builder.ReadValues(out var values);
            var options = builder.Options;
            var binding = new MotionBinding
            {
                UpdateAction = bindData.UpdateAction,
                State0 = bindData.State0,
                State1 = bindData.State1,
                State2 = bindData.State2,
            };
            var callbacks = new MotionCallbackData
            {
                CancelOnError = builder.CancelOnError,
                SkipValuesDuringDelay = builder.SkipValuesDuringDelay,
                OnLoopCompleteAction = builder.OnLoopCompleteAction,
                OnCancelAction = builder.OnCancelAction,
                OnCompleteAction = builder.OnCompleteAction,
#if LITMOTION_DEBUG
                DebugName = builder.DebugName,
#endif
            };
            parameters.BindingMeta = bindData.UpdateAction != null
                ? (byte)(MotionBindingMeta.HasUpdateAction | bindData.StateCount)
                : (byte)0;
            if (builder.SkipValuesDuringDelay) parameters.BindingMeta |= MotionBindingMeta.SkipValuesDuringDelay;
            var immediateBind = builder.ImmediateBind && bindData.UpdateAction != null;
            var hasCustomEase = parameters.Ease == Ease.CustomAnimationCurve;
            if (hasCustomEase)
            {
                var curve = builder.AnimationCurve;
                if (immediateBind)
                {
                    // Keep the curve snapshot valid even if user code rewinds the storage allocator.
                    using var snapshot = new NativeCurve(curve, Allocator.Temp);
                    InvokeImmediate(in bindData, ref values, ref options, curve.Evaluate(0f));
                    parameters.AnimationCurve = new NativeCurve(GetCurveAllocator());
                    parameters.AnimationCurve.CopyFrom(in snapshot);
                }
                else
                {
                    parameters.AnimationCurve = new NativeCurve(curve, GetCurveAllocator());
                }
            }
            else if (immediateBind)
            {
                InvokeImmediate(in bindData, ref values, ref options, EaseUtility.Evaluate(0f, parameters.Ease));
            }

            var index = tail;
            EnsureCapacity(index + 1);
            coreArray[index].State.Status = MotionStatus.Scheduled;
            coreArray[index].Parameters = parameters;
            valuesArray[index] = values;
            optionsArray[index] = options;
            bindingArray[index] = binding;
            callbackArray[index] = callbacks;
            if (hasCustomEase) customEaseCount++;
            return Register(index);
        }

        static void InvokeImmediate(in MotionBindData bindData, ref MotionValues<TValue> values, ref TOptions options, float progress)
        {
            var value = default(TAdapter).Evaluate(ref values.Start, ref values.End, ref options,
                new MotionEvaluationContext { Progress = progress });
            InvokeBinding(in bindData, in value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle Register(int index)
        {
            var sparseIndex = sparseSetCore.Alloc(index);
            sparseIndexLookup[index] = sparseIndex;
            tail = index + 1;
            return new MotionHandle
            {
                Index = sparseIndex.Index,
                Version = sparseIndex.Version,
                StorageId = Id,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe void RemoveAt(int denseIndex, TValue* outputPtr)
        {
            if (customEaseCount > 0 && coreArray[denseIndex].Parameters.Ease == Ease.CustomAnimationCurve)
            {
                customEaseCount--;
            }
            tail--;

            // swap elements
            coreArray[denseIndex] = coreArray[tail];
            coreArray[tail] = default;
            valuesArray[denseIndex] = valuesArray[tail];
            valuesArray[tail] = default;
            optionsArray[denseIndex] = optionsArray[tail];
            optionsArray[tail] = default;
            bindingArray[denseIndex] = bindingArray[tail];
            bindingArray[tail] = default;
            callbackArray[denseIndex] = callbackArray[tail];
            callbackArray[tail] = default;
            var movedFlags = dispatchFlagsArray[tail];
            dispatchFlagsArray[denseIndex] = movedFlags;
            dispatchFlagsArray[tail] = 0;
            if (outputPtr != null && denseIndex != tail && (movedFlags & MotionDispatchFlags.InvokeSetter) != 0)
            {
                outputPtr[denseIndex] = outputPtr[tail];
            }

            // swap sparse index
            var prevSparseIndex = sparseIndexLookup[denseIndex];
            var currentSparseIndex = sparseIndexLookup[denseIndex] = sparseIndexLookup[tail];
            sparseIndexLookup[tail] = default;

            // update slot
            if (currentSparseIndex.Version != 0)
            {
                ref var slot = ref sparseSetCore.GetSlotRefUnchecked(currentSparseIndex.Index);
                slot.DenseIndex = denseIndex;
            }

            // free slot
            if (prevSparseIndex.Version != 0)
            {
                sparseSetCore.Free(prevSparseIndex);
            }
        }

        public unsafe void RemoveAll(NativeList<int> completedIndices)
        {
            layoutVersion++;
            dispatchVersion++;
            var indices = completedIndices.AsArray();
            // Translate every entry before swap removal changes the dense indices.
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = sparseIndexLookup[indices[i]].Index;
            }

            var outputPtr = updateOutput.IsCreated ? (TValue*)updateOutput.GetUnsafePtr() : null;
            for (int i = 0; i < indices.Length; i++)
            {
                RemoveAt(sparseSetCore.GetSlotRefUnchecked(indices[i]).DenseIndex, outputPtr);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsValid(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) return false;
            if (IsInvalidVersion(slot.Version, handle)) return false;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsActive(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) return false;
            if (IsInvalidVersion(slot.Version, handle)) return false;

            ref var state = ref coreArray[slot.DenseIndex].State;
            return state.Status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing ||
                (state.Status is MotionStatus.Completed && state.IsPreserved);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsPlaying(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) return false;
            if (IsInvalidVersion(slot.Version, handle)) return false;

            ref var state = ref coreArray[slot.DenseIndex].State;
            return state.Status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing;
        }

        public bool TryCancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCancelCore(handle, checkIsInSequence) == 0;
        }

        public void Cancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            switch (TryCancelCore(handle, checkIsInSequence))
            {
                case 1:
                    Error.MotionNotExists();
                    return;
                case 2:
                    Error.MotionHasBeenCanceledOrCompleted();
                    return;
                case 3:
                    Error.MotionIsInSequence();
                    return;
            }
        }

        int TryCancelCore(MotionHandle handle, bool checkIsInSequence)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var state = ref coreArray[denseIndex].State;

            if (state.Status is MotionStatus.None or MotionStatus.Canceled ||
                (state.Status is MotionStatus.Completed && !state.IsPreserved))
            {
                return 2;
            }

            if (checkIsInSequence && state.IsInSequence)
            {
                return 3;
            }

            state.Status = MotionStatus.Canceled;
            dispatchFlagsArray[denseIndex] = 0;

            ref var callbacks = ref callbackArray[denseIndex];
            callbacks.InvokeOnCancel();

            return 0;
        }

        public bool TryComplete(MotionHandle handle, bool checkIsInSequence = true)
        {
            return TryCompleteCore(handle, checkIsInSequence) == 0;
        }

        public void Complete(MotionHandle handle, bool checkIsInSequence = true)
        {
            switch (TryCompleteCore(handle, checkIsInSequence))
            {
                case 1:
                    Error.MotionNotExists();
                    return;
                case 2:
                    Error.MotionHasBeenCanceledOrCompleted();
                    return;
                case 3:
                    Error.MotionIsInSequence();
                    return;
                case 4:
                    throw new InvalidOperationException("Complete was ignored because it is not possible to complete a motion that loops infinitely. If you want to end the motion, call Cancel() instead.");
            }
        }

        int TryCompleteCore(MotionHandle handle, bool checkIsInSequence)
        {
            var slot = sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var denseIndex = slot.DenseIndex;

            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var dataRef = ref coreArray[denseIndex];
            ref var state = ref dataRef.State;
            ref var parameters = ref dataRef.Parameters;

            if (state.Status is MotionStatus.None or MotionStatus.Canceled or MotionStatus.Completed)
            {
                return 2;
            }

            if (checkIsInSequence && state.IsInSequence)
            {
                return 3;
            }

            if (parameters.Loops < 0)
            {
                return 4;
            }

            dispatchFlagsArray[denseIndex] = 0;
            dataRef.Complete(out var progress);
            var result = Evaluate(denseIndex, state.Time, progress);
            var completedLoopsBeforeSetter = state.CompletedLoops;
            var prevCompletedLoopsBeforeSetter = state.PrevCompletedLoops;
            var versionBeforeCallbacks = resetVersion;
            // Keep the original callbacks available if user code removes this row.
            MotionCallbackData snapshot = default;
            ref readonly var callbacks = ref snapshot;
            callbacks = ref callbackArray[denseIndex];

            if ((parameters.BindingMeta & MotionBindingMeta.HasUpdateAction) != 0)
            {
                snapshot = callbacks;
                var layoutBeforeSetter = layoutVersion;
                try
                {
                    bindingArray[denseIndex].UpdateUnsafe((byte)(parameters.BindingMeta & MotionBindingMeta.StateCountMask), in result);
                }
                catch (Exception ex)
                {
                    MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
                }

                if (layoutVersion != layoutBeforeSetter)
                {
                    denseIndex = GetCurrentDenseIndex(handle, versionBeforeCallbacks);
                    callbacks = ref (denseIndex < 0 ? ref snapshot : ref callbackArray[denseIndex]);
                    if (denseIndex >= 0) state = ref coreArray[denseIndex].State;
                }
            }

            if (callbacks.OnLoopCompleteAction != null &&
                (denseIndex < 0 ? completedLoopsBeforeSetter > prevCompletedLoopsBeforeSetter : state.WasLoopCompleted))
            {
                snapshot = callbacks;
                var layoutBeforeLoop = layoutVersion;
                callbacks.InvokeOnLoopComplete(denseIndex < 0 ? completedLoopsBeforeSetter : state.CompletedLoops);
                if (layoutVersion != layoutBeforeLoop)
                {
                    denseIndex = GetCurrentDenseIndex(handle, versionBeforeCallbacks);
                    callbacks = ref (denseIndex < 0 ? ref snapshot : ref callbackArray[denseIndex]);
                }
            }

            callbacks.InvokeOnComplete();

            return 0;
        }

        int GetCurrentDenseIndex(MotionHandle handle, int versionBeforeCallbacks)
        {
            if (versionBeforeCallbacks != resetVersion) return -1;

            var slot = sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex) || IsInvalidVersion(slot.Version, handle)) return -1;

            return slot.DenseIndex;
        }

        public void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);

            var denseIndex = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(denseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                if (checkIsInSequence) Error.MotionNotExists();
                return;
            }

            ref var data = ref coreArray[denseIndex];
            ref var state = ref data.State;

            if (checkIsInSequence && state.IsInSequence) Error.MotionIsInSequence();
            if (!checkIsInSequence && state.Status is MotionStatus.Canceled or MotionStatus.Disposed) return;

            dispatchFlagsArray[denseIndex] = 0;
            var previousTime = state.Time;
            float progress;
            if (state.IsInSequence) data.UpdateSequence(time, out progress);
            else data.Update(time, out progress);

            var status = state.Status;
            ref var binding = ref bindingArray[denseIndex];
            ref var callbacks = ref callbackArray[denseIndex];

            var evaluationTime = time;
            var applyValue = status is MotionStatus.Playing or MotionStatus.Completed;
            if (status == MotionStatus.Delayed)
            {
                applyValue = !callbacks.SkipValuesDuringDelay;
                if (!applyValue && (state.IsInSequence || binding.State0 is MotionSequenceSource))
                {
                    applyValue = time < data.Parameters.Delay && previousTime >= data.Parameters.Delay &&
                        state.PrevStatus is MotionStatus.Playing or MotionStatus.Completed or MotionStatus.Delayed;
                    if (data.TryGetPreviousLoopEnd(time, out var endTime, out var endProgress))
                    {
                        evaluationTime = endTime;
                        progress = endProgress;
                        applyValue = true;
                    }
                }
            }

            var result = applyValue || !state.IsInSequence || !CanSkipEvaluationDuringSequenceDelay
                ? Evaluate(denseIndex, evaluationTime, progress)
                : default;
            if (applyValue)
            {
                var versionBeforeCallback = resetVersion;
                var bindingMeta = data.Parameters.BindingMeta;
                if ((bindingMeta & MotionBindingMeta.HasUpdateAction) != 0)
                {
                    try
                    {
                        binding.UpdateUnsafe((byte)(bindingMeta & MotionBindingMeta.StateCountMask), in result);
                    }
                    catch (Exception ex)
                    {
                        MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
                        // Reset can reuse the same handle, and callbacks can move or resize the current row.
                        if (versionBeforeCallback != resetVersion) return;
                        var currentSlot = sparseSetCore.GetSlotRefUnchecked(handle.Index);
                        var currentIndex = currentSlot.DenseIndex;
                        if (IsDenseIndexOutOfRange(currentIndex) || IsInvalidVersion(currentSlot.Version, handle)) return;

                        ref var currentState = ref coreArray[currentIndex].State;
                        if (currentState.Status is MotionStatus.Canceled or MotionStatus.Disposed) return;

                        ref var currentCallbacks = ref callbackArray[currentIndex];
                        if (currentCallbacks.CancelOnError)
                        {
                            currentState.Status = MotionStatus.Canceled;
                            dispatchFlagsArray[currentIndex] = 0;
                            currentCallbacks.InvokeOnCancel();
                            return;
                        }
                    }
                }

                if (state.Status != status || !state.Time.Equals(time)) return;

                if (state.WasLoopCompleted)
                {
                    callbacks.InvokeOnLoopComplete(state.CompletedLoops);
                }

                if (status is MotionStatus.Completed && state.Status == status &&
                    state.Time.Equals(time) && state.WasStatusChanged)
                {
                    callbacks.InvokeOnComplete();
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TValue Evaluate(int index, double time, float progress)
        {
            ref var values = ref valuesArray[index];
            return default(TAdapter).Evaluate(ref values.Start, ref values.End, ref optionsArray[index],
                new MotionEvaluationContext { Time = time, Progress = progress });
        }

        public void AddToSequence(MotionHandle handle, out double motionDuration, out float initialDelay)
        {
            ref var slot = ref GetSlotWithVarify(handle, true);
            ref var dataRef = ref coreArray[slot.DenseIndex];

            if (dataRef.State.Status is not MotionStatus.Scheduled)
            {
                throw new ArgumentException("Cannot add a running motion to a sequence.");
            }

            ref var parameters = ref dataRef.Parameters;
            motionDuration = parameters.TotalDuration;
            initialDelay = callbackArray[slot.DenseIndex].SkipValuesDuringDelay ? Math.Max(0f, parameters.Delay) : 0f;
            if (double.IsInfinity(motionDuration))
            {
                throw new ArgumentException("Cannot add an infinitely looping motion to a sequence.");
            }

            dataRef.State.IsPreserved = true;
            dataRef.State.IsInSequence = true;
            dispatchFlagsArray[slot.DenseIndex] = 0;
        }

        public ref MotionBinding GetBindingRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref bindingArray[slot.DenseIndex];
        }

        public ref MotionCallbackData GetCallbackDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref callbackArray[slot.DenseIndex];
        }

        public ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref coreArray[slot.DenseIndex];
        }

        public MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            ref var slot = ref GetSlotWithVarify(handle, false);
            var index = slot.DenseIndex;
            return new()
            {
                StartValue = valuesArray[index].Start,
                EndValue = valuesArray[index].End,
                Options = optionsArray[index],
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ref SparseSetCore.Slot GetSlotWithVarify(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) Error.MotionNotExists();

            ref var dataRef = ref coreArray[slot.DenseIndex];

            if (IsInvalidVersion(slot.Version, handle) || dataRef.State.Status == MotionStatus.None)
            {
                Error.MotionNotExists();
            }

            if (checkIsInSequence && dataRef.State.IsInSequence)
            {
                Error.MotionIsInSequence();
            }

            return ref slot;
        }

        public void Reset()
        {
            resetVersion++;
            layoutVersion++;
            dispatchVersion++;
            ReleaseUpdateBuffers();
            sparseSetCore.Reset();
            sparseIndexLookup.AsSpan().Clear();
            coreArray.AsSpan().Clear();
            valuesArray.AsSpan().Clear();
            optionsArray.AsSpan().Clear();
            bindingArray.AsSpan().Clear();
            callbackArray.AsSpan().Clear();
            dispatchFlagsArray.AsSpan().Clear();
            tail = 0;
            customEaseCount = 0;
            if (HasCurveAllocator) allocator.Allocator.Rewind();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool IsDenseIndexOutOfRange(int denseIndex)
        {
            return denseIndex < 0 || denseIndex >= tail;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsInvalidVersion(int version, MotionHandle handle)
        {
            return version <= 0 || version != handle.Version;
        }
    }
}

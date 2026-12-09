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
        public ExtraMotionBindingStates ExtraBindingStates;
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
        ref HotManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true);
        ref ColdManagedMotionData GetOrCreateColdDataRef(MotionHandle handle, bool checkIsInSequence = true);
        bool TryGetColdData(MotionHandle handle, out ColdManagedMotionData coldData, bool checkIsInSequence = true);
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
        internal ColdManagedMotionData[] ColdDataArray => coldDataArray;
        internal ExtraMotionBindingStates[] ExtraBindingStates => extraBindingStates;

        SparseSetCore sparseSetCore = new(InitialCapacity);
        SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        // All columns share the same dense index.
        MotionData[] coreArray = new MotionData[InitialCapacity];
        MotionValues<TValue>[] valuesArray = new MotionValues<TValue>[InitialCapacity];
        TOptions[] optionsArray = new TOptions[InitialCapacity];
        HotManagedMotionData[] managedDataArray = new HotManagedMotionData[InitialCapacity];
        ExtraMotionBindingStates[] extraBindingStates;
        ColdManagedMotionData[] coldDataArray;
        int coldTail;
        int coldFreeHead = -1;

        AllocatorHelper<RewindableAllocator> allocator;
        NativeArray<TValue> updateOutput;
        NativeList<int> updateCompletedIndices;
        int tail;
        int customEaseCount;
        int resetVersion;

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

        [MethodImpl(MethodImplOptions.NoInlining)]
        int AllocColdData()
        {
            if (coldFreeHead >= 0)
            {
                int idx = coldFreeHead;
                coldFreeHead = coldDataArray[idx].NextFree;
                return idx;
            }

            if (coldDataArray == null)
            {
                coldDataArray = new ColdManagedMotionData[8];
            }
            else if (coldTail >= coldDataArray.Length)
            {
                Array.Resize(ref coldDataArray, coldDataArray.Length * 2);
            }

            return coldTail++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void FreeColdData(int index)
        {
            if (index < 0) return;
            coldDataArray[index] = default;
            coldDataArray[index].NextFree = coldFreeHead;
            coldFreeHead = index;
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref MotionData.MotionState GetStateAt(int index) => ref coreArray[index].State;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref HotManagedMotionData GetManagedDataAt(int index) => ref managedDataArray[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            if (managedDataArray.Length < minimumCapacity)
                GrowStorage(minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void GrowStorage(int minimumCapacity)
        {
            sparseSetCore.EnsureCapacity(minimumCapacity);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref coreArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref valuesArray, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref optionsArray, minimumCapacity);
            if (extraBindingStates != null)
                ArrayHelper.EnsureCapacity(ref extraBindingStates, minimumCapacity);
            ArrayHelper.EnsureCapacity(ref managedDataArray, minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Create(ref MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData)
        {
            var buffer = builder.buffer;
            const byte configuredFields = MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields |
                MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
            if ((buffer.DirtyFlags & configuredFields) == 0)
                return CreateDefault(buffer, in bindData);

            return CreateConfigured(buffer, in bindData);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        MotionHandle CreateDefault(MotionBuilderBuffer<TValue, TOptions> buffer, in MotionBindData bindData)
        {
            MotionValues<TValue> values;
            values.Start = buffer.StartValue;
            values.End = buffer.EndValue;
            var duration = buffer.Duration;
            var options = default(TOptions);
            if (buffer.ImmediateBind && bindData.UpdateAction != null)
            {
                var value = default(TAdapter).Evaluate(ref values.Start, ref values.End, ref options, new MotionEvaluationContext());
                InvokeBinding(in bindData, in value);
            }

            var index = tail;
            EnsureCapacity(index + 1);
            // Unoccupied slots are cleared by removal and reset.
            ref var data = ref coreArray[index];
            data.State.Status = MotionStatus.Scheduled;
            data.State.PlaybackSpeed = 1f;
            data.Parameters.Duration = duration;
            data.Parameters.Loops = 1;
            valuesArray[index] = values;

            ref var managed = ref managedDataArray[index];
            managed.ColdDataIndex = -1;
            if (bindData.UpdateAction != null)
            {
                optionsArray[index] = options;
                managed.UpdateAction = bindData.UpdateAction;
                managed.StateCount = bindData.StateCount;
                managed.State0 = bindData.State0;
                if (bindData.StateCount >= 2) SetExtraBindingStates(index, in bindData);
            }

            return Register(index);
        }

        void SetExtraBindingStates(int index, in MotionBindData bindData)
        {
            // Match the dense indices so updates can read the extra states in motion order.
            extraBindingStates ??= new ExtraMotionBindingStates[managedDataArray.Length];
            extraBindingStates[index] = new ExtraMotionBindingStates { State1 = bindData.State1, State2 = bindData.State2 };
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

        MotionHandle CreateConfigured(MotionBuilderBuffer<TValue, TOptions> buffer, in MotionBindData bindData)
        {
            var parameters = new MotionData.MotionParameters
            {
                TimeKind = buffer.TimeKind,
                Duration = buffer.Duration,
                Delay = buffer.Delay,
                DelayType = buffer.DelayType,
                Ease = buffer.Ease,
                Loops = buffer.Loops,
                LoopType = buffer.LoopType,
            };
            MotionValues<TValue> values;
            values.Start = buffer.StartValue;
            values.End = buffer.EndValue;
            var options = buffer.Options;
            var managed = new HotManagedMotionData
            {
                CancelOnError = buffer.CancelOnError,
                SkipValuesDuringDelay = buffer.SkipValuesDuringDelay,
                UpdateAction = bindData.UpdateAction,
                StateCount = bindData.StateCount,
                State0 = bindData.State0,
                ColdDataIndex = -1,
            };
            var cold = new ColdManagedMotionData
            {
                OnLoopCompleteAction = buffer.OnLoopCompleteAction,
                OnCancelAction = buffer.OnCancelAction,
                OnCompleteAction = buffer.OnCompleteAction,
#if LITMOTION_DEBUG
                DebugName = buffer.DebugName,
#endif
            };
            var immediateBind = buffer.ImmediateBind && bindData.UpdateAction != null;
            var hasCustomEase = parameters.Ease == Ease.CustomAnimationCurve;
            if (hasCustomEase)
            {
                var curve = buffer.AnimationCurve;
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
            if (managed.StateCount >= 2) SetExtraBindingStates(index, in bindData);
            if (cold.OnLoopCompleteAction != null ||
                cold.OnCancelAction != null || cold.OnCompleteAction != null
#if LITMOTION_DEBUG
                || cold.DebugName != null
#endif
                )
            {
                managed.ColdDataIndex = AllocColdData();
                coldDataArray[managed.ColdDataIndex] = cold;
            }

            coreArray[index].State.Status = MotionStatus.Scheduled;
            coreArray[index].State.PlaybackSpeed = 1f;
            coreArray[index].Parameters = parameters;
            valuesArray[index] = values;
            optionsArray[index] = options;
            managedDataArray[index] = managed;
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
        void RemoveAt(int denseIndex)
        {
            if (customEaseCount > 0 && coreArray[denseIndex].Parameters.Ease == Ease.CustomAnimationCurve)
            {
                customEaseCount--;
            }
            FreeColdData(managedDataArray[denseIndex].ColdDataIndex);
            tail--;

            // swap elements
            coreArray[denseIndex] = coreArray[tail];
            coreArray[tail] = default;
            valuesArray[denseIndex] = valuesArray[tail];
            valuesArray[tail] = default;
            optionsArray[denseIndex] = optionsArray[tail];
            optionsArray[tail] = default;
            managedDataArray[denseIndex] = managedDataArray[tail];
            managedDataArray[tail] = default;
            if (extraBindingStates != null)
            {
                extraBindingStates[denseIndex] = extraBindingStates[tail];
                extraBindingStates[tail] = default;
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

        public void RemoveAll(NativeList<int> completedIndices)
        {
            var indices = completedIndices.AsArray();
            // Translate every entry before swap removal changes the dense indices.
            for (int i = 0; i < indices.Length; i++)
            {
                indices[i] = sparseIndexLookup[indices[i]].Index;
            }

            for (int i = 0; i < indices.Length; i++)
            {
                RemoveAt(sparseSetCore.GetSlotRefUnchecked(indices[i]).DenseIndex);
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

            // Cancellation tokens can publish cancellation while an update is removing finished motions.
            var coldIndex = managedDataArray[denseIndex].ColdDataIndex;
            var coldData = coldIndex >= 0 ? coldDataArray[coldIndex] : default;
            state.PendingOutputIndex = 0;
            state.Status = MotionStatus.Canceled;

            coldData.InvokeOnCancel();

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
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);

            if (IsDenseIndexOutOfRange(slot.DenseIndex) || IsInvalidVersion(slot.Version, handle))
            {
                return 1;
            }

            ref var dataRef = ref coreArray[slot.DenseIndex];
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

            state.PendingOutputIndex = 0;
            dataRef.Complete(out var progress);
            var result = Evaluate(slot.DenseIndex, state.Time, progress);

            var versionBeforeCallback = resetVersion;
            var completedTime = state.Time;
            try
            {
                managedDataArray[slot.DenseIndex].UpdateUnsafe(result, slot.DenseIndex, extraBindingStates);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }

            NotifyCompletion(handle, versionBeforeCallback, MotionStatus.Completed, completedTime, forceCompletion: true);

            return 0;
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

            state.PendingOutputIndex = 0;
            var previousTime = state.Time;
            float progress;
            if (state.IsInSequence) data.UpdateSequence(time, out progress);
            else data.Update(time, out progress);

            var status = state.Status;
            ref var managedData = ref managedDataArray[denseIndex];

            var evaluationTime = time;
            var applyValue = status is MotionStatus.Playing or MotionStatus.Completed;
            if (status == MotionStatus.Delayed)
            {
                applyValue = !managedData.SkipValuesDuringDelay;
                if (!applyValue && (state.IsInSequence || managedData.State0 is MotionSequenceSource))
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
                var notifyCompletion = state.WasLoopCompleted ||
                    (status == MotionStatus.Completed && state.WasStatusChanged);
                var versionBeforeCallback = resetVersion;
                try
                {
                    managedData.UpdateUnsafe(result, denseIndex, extraBindingStates);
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

                    ref var currentManagedData = ref managedDataArray[currentIndex];
                    if (currentManagedData.CancelOnError)
                    {
                        currentState.Status = MotionStatus.Canceled;
                        currentState.PendingOutputIndex = 0;
                        var coldIndex = currentManagedData.ColdDataIndex;
                        if (coldIndex >= 0) coldDataArray[coldIndex].InvokeOnCancel();
                        return;
                    }
                }

                if (notifyCompletion) NotifyCompletion(handle, versionBeforeCallback, status, time);
            }
        }

        void NotifyCompletion(MotionHandle handle, int versionBeforeCallback, MotionStatus status, double time,
            bool forceCompletion = false)
        {
            var coldIndex = GetCompletionColdIndex(handle, versionBeforeCallback, status, time, out var denseIndex);
            if (coldIndex < 0) return;

            ref var state = ref coreArray[denseIndex].State;
            var notifyComplete = status == MotionStatus.Completed && (forceCompletion || state.WasStatusChanged);
            if (state.WasLoopCompleted)
            {
                coldDataArray[coldIndex].InvokeOnLoopComplete(state.CompletedLoops);
                if (!notifyComplete) return;
                coldIndex = GetCompletionColdIndex(handle, versionBeforeCallback, status, time, out _);
            }

            if (notifyComplete && coldIndex >= 0) coldDataArray[coldIndex].InvokeOnComplete();
        }

        int GetCompletionColdIndex(MotionHandle handle, int versionBeforeCallback, MotionStatus status, double time,
            out int denseIndex)
        {
            denseIndex = -1;
            if (versionBeforeCallback != resetVersion) return -1;

            var slot = sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex) || IsInvalidVersion(slot.Version, handle)) return -1;

            denseIndex = slot.DenseIndex;
            ref var state = ref coreArray[denseIndex].State;
            return state.Status == status && state.Time.Equals(time) ? managedDataArray[denseIndex].ColdDataIndex : -1;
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
            initialDelay = managedDataArray[slot.DenseIndex].SkipValuesDuringDelay ? Math.Max(0f, parameters.Delay) : 0f;
            if (double.IsInfinity(motionDuration))
            {
                throw new ArgumentException("Cannot add an infinitely looping motion to a sequence.");
            }

            dataRef.State.IsPreserved = true;
            dataRef.State.IsInSequence = true;
            dataRef.State.PendingOutputIndex = 0;
        }

        public ref HotManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref managedDataArray[slot.DenseIndex];
        }

        public ref ColdManagedMotionData GetOrCreateColdDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            ref var managed = ref managedDataArray[slot.DenseIndex];
            if (managed.ColdDataIndex < 0)
            {
                managed.ColdDataIndex = AllocColdData();
            }
            return ref coldDataArray[managed.ColdDataIndex];
        }

        public bool TryGetColdData(MotionHandle handle, out ColdManagedMotionData coldData, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            int coldIdx = managedDataArray[slot.DenseIndex].ColdDataIndex;
            if (coldIdx < 0)
            {
                coldData = default;
                return false;
            }
            coldData = coldDataArray[coldIdx];
            return true;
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
                ExtraBindingStates = extraBindingStates == null ? default : extraBindingStates[index],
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
            ReleaseUpdateBuffers();
            sparseSetCore.Reset();
            sparseIndexLookup.AsSpan().Clear();
            coreArray.AsSpan().Clear();
            valuesArray.AsSpan().Clear();
            optionsArray.AsSpan().Clear();
            managedDataArray.AsSpan().Clear();
            if (extraBindingStates != null) Array.Clear(extraBindingStates, 0, tail);
            tail = 0;
            customEaseCount = 0;
            if (coldDataArray != null) Array.Clear(coldDataArray, 0, coldTail);
            coldTail = 0;
            coldFreeHead = -1;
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

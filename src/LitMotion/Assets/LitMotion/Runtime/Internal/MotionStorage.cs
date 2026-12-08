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
        ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true);
        void AddToSequence(MotionHandle handle, out double motionDuration, out float initialDelay);
        MotionDebugInfo GetDebugInfo(MotionHandle handle);
        void Reset();
        void ReleaseNativeMemory();
    }

    internal sealed unsafe class MotionStorage<TValue, TOptions, TAdapter> : IMotionStorage
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int InitialCapacity = 32;
        static readonly bool IsFloatOrDoubleAdapter =
            typeof(TAdapter) == typeof(FloatMotionAdapter) || typeof(TAdapter) == typeof(DoubleMotionAdapter);

        public int Id { get; }
        public int Count => tail;
        public bool HasCustomEase => customEaseCount > 0;

        internal MotionData* CorePtr => core.Ptr;
        internal MotionValues<TValue>* ValuesPtr => values.Ptr;
        internal TOptions* OptionsPtr => options.Ptr;

        SparseSetCore sparseSetCore = new(InitialCapacity);
        SparseIndex[] sparseIndexLookup = new SparseIndex[InitialCapacity];
        // All columns share the same dense index.
        UnsafeList<MotionData> core;
        UnsafeList<MotionValues<TValue>> values;
        UnsafeList<TOptions> options;
        ManagedMotionData[] managedDataArray = new ManagedMotionData[InitialCapacity];
        AllocatorHelper<RewindableAllocator> allocator;
        NativeArray<TValue> updateOutput;
        int tail;
        int customEaseCount;
        int resetVersion;

        public MotionStorage(int id)
        {
            Id = id;
            allocator = RewindableAllocatorFactory.CreateAllocator();
        }

        internal NativeArray<TValue> GetUpdateOutput(int count)
        {
            var capacity = updateOutput.Length;
            if (count > capacity || count <= capacity / 4)
            {
                ReleaseUpdateOutput();
                // A separate allocation lets a shrink return memory without invalidating live curves.
                var newCapacity = math.max(count, math.ceilpow2(count));
                updateOutput = new NativeArray<TValue>(newCapacity, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }

            return updateOutput;
        }

        public void ReleaseUpdateOutput()
        {
            if (updateOutput.IsCreated) updateOutput.Dispose();
            updateOutput = default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref MotionData.MotionState GetStateAt(int index) => ref core.Ptr[index].State;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ref ManagedMotionData GetManagedDataAt(int index) => ref managedDataArray[index];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int minimumCapacity)
        {
            if (core.Length < minimumCapacity)
                GrowStorage(minimumCapacity);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void GrowStorage(int minimumCapacity)
        {
            var capacity = math.max(InitialCapacity, math.max(minimumCapacity, math.ceilpow2(minimumCapacity)));
            sparseSetCore.EnsureCapacity(capacity);
            ArrayHelper.EnsureCapacity(ref sparseIndexLookup, capacity);
            ArrayHelper.EnsureCapacity(ref managedDataArray, capacity);
            ResizeColumn(ref values, capacity);
            ResizeColumn(ref options, capacity);
            ResizeColumn(ref core, capacity);
        }

        static void ResizeColumn<T>(ref UnsafeList<T> column, int capacity) where T : unmanaged
        {
            if (!column.IsCreated)
                column = new UnsafeList<T>(capacity, Allocator.Persistent);
            column.Resize(capacity, NativeArrayOptions.ClearMemory);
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
            ref var data = ref core.Ptr[index];
            data.State.Status = MotionStatus.Scheduled;
            data.State.PlaybackSpeed = 1f;
            data.Parameters.Duration = duration;
            data.Parameters.Loops = 1;
            this.values.Ptr[index] = values;

            if (bindData.UpdateAction != null)
            {
                this.options.Ptr[index] = options;
                ref var managed = ref managedDataArray[index];
                managed.UpdateAction = bindData.UpdateAction;
                managed.StateCount = bindData.StateCount;
                if (bindData.State0 != null) managed.State0 = bindData.State0;
                if (bindData.State1 != null) managed.State1 = bindData.State1;
                if (bindData.State2 != null) managed.State2 = bindData.State2;
            }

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
            var managed = new ManagedMotionData
            {
                CancelOnError = buffer.CancelOnError,
                SkipValuesDuringDelay = buffer.SkipValuesDuringDelay,
                UpdateAction = bindData.UpdateAction,
                StateCount = bindData.StateCount,
                State0 = bindData.State0,
                State1 = bindData.State1,
                State2 = bindData.State2,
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
                    parameters.AnimationCurve = new NativeCurve(allocator.Allocator.Handle);
                    parameters.AnimationCurve.CopyFrom(in snapshot);
                }
                else
                {
                    parameters.AnimationCurve = new NativeCurve(curve, allocator.Allocator.Handle);
                }
            }
            else if (immediateBind)
            {
                InvokeImmediate(in bindData, ref values, ref options, EaseUtility.Evaluate(0f, parameters.Ease));
            }

            var index = tail;
            EnsureCapacity(index + 1);
            core.Ptr[index].State.Status = MotionStatus.Scheduled;
            core.Ptr[index].State.PlaybackSpeed = 1f;
            core.Ptr[index].Parameters = parameters;
            this.values.Ptr[index] = values;
            this.options.Ptr[index] = options;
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
            if (customEaseCount > 0 && core.Ptr[denseIndex].Parameters.Ease == Ease.CustomAnimationCurve)
            {
                customEaseCount--;
            }
            tail--;

            // swap elements
            core.Ptr[denseIndex] = core.Ptr[tail];
            core.Ptr[tail] = default;
            this.values.Ptr[denseIndex] = this.values.Ptr[tail];
            this.values.Ptr[tail] = default;
            this.options.Ptr[denseIndex] = this.options.Ptr[tail];
            this.options.Ptr[tail] = default;
            managedDataArray[denseIndex] = managedDataArray[tail];
            managedDataArray[tail] = default;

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

            ref var state = ref core.Ptr[slot.DenseIndex].State;
            return state.Status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing ||
                (state.Status is MotionStatus.Completed && state.IsPreserved);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsPlaying(MotionHandle handle)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) return false;
            if (IsInvalidVersion(slot.Version, handle)) return false;

            ref var state = ref core.Ptr[slot.DenseIndex].State;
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

            ref var state = ref core.Ptr[denseIndex].State;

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
            state.PendingOutputIndex = 0;

            ref var managedData = ref managedDataArray[denseIndex];
            managedData.InvokeOnCancel();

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

            ref var dataRef = ref core.Ptr[slot.DenseIndex];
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
            var version = resetVersion;
            var time = state.Time;
            var result = Evaluate(handle, slot.DenseIndex, version, MotionStatus.Completed, time, time, progress);
            var index = GetCurrentIndex(handle, version, MotionStatus.Completed, time);
            if (index < 0) return 0;

            var managedData = managedDataArray[index];
            try
            {
                managedData.UpdateUnsafe(result);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }

            index = GetCurrentIndex(handle, version, MotionStatus.Completed, time);
            if (index < 0) return 0;
            var current = core.Ptr[index].State;
            if (current.WasLoopCompleted)
            {
                managedData.InvokeOnLoopComplete(current.CompletedLoops);
                if (GetCurrentIndex(handle, version, MotionStatus.Completed, time) < 0) return 0;
            }

            managedData.InvokeOnComplete();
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

            ref var data = ref core.Ptr[denseIndex];
            ref var state = ref data.State;

            if (checkIsInSequence && state.IsInSequence) Error.MotionIsInSequence();
            if (!checkIsInSequence && state.Status is MotionStatus.Canceled or MotionStatus.Disposed) return;

            state.PendingOutputIndex = 0;
            var previousTime = state.Time;
            float progress;
            if (state.IsInSequence) data.UpdateSequence(time, out progress);
            else data.Update(time, out progress);

            var version = resetVersion;
            var status = state.Status;
            var managedData = managedDataArray[denseIndex];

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

            var result = applyValue || !state.IsInSequence || !IsFloatOrDoubleAdapter
                ? Evaluate(handle, denseIndex, version, status, time, evaluationTime, progress)
                : default;
            if (applyValue)
            {
                if (GetCurrentIndex(handle, version, status, time) < 0) return;
                try
                {
                    managedData.UpdateUnsafe(result);
                }
                catch (Exception ex)
                {
                    MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
                    if (managedData.CancelOnError)
                    {
                        var index = GetCurrentIndex(handle, version, status, time);
                        if (index >= 0)
                        {
                            core.Ptr[index].State.Status = MotionStatus.Canceled;
                            managedData.InvokeOnCancel();
                        }
                        return;
                    }
                }

                var currentIndex = GetCurrentIndex(handle, version, status, time);
                if (currentIndex < 0) return;
                var current = core.Ptr[currentIndex].State;
                if (current.WasLoopCompleted)
                {
                    managedData.InvokeOnLoopComplete(current.CompletedLoops);
                    currentIndex = GetCurrentIndex(handle, version, status, time);
                    if (currentIndex < 0) return;
                    current = core.Ptr[currentIndex].State;
                }

                if (status is MotionStatus.Completed && current.WasStatusChanged)
                    managedData.InvokeOnComplete();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        int GetCurrentIndex(MotionHandle handle, int version, MotionStatus status, double time)
        {
            if (version != resetVersion) return -1;
            var slot = sparseSetCore.GetSlotRefUnchecked(handle.Index);
            var index = slot.DenseIndex;
            if (IsDenseIndexOutOfRange(index) || IsInvalidVersion(slot.Version, handle)) return -1;
            ref var state = ref core.Ptr[index].State;
            return state.Status == status && state.Time.Equals(time) ? index : -1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TValue Evaluate(MotionHandle handle, int index, int version, MotionStatus status, double time,
            double evaluationTime, float progress)
        {
            var context = new MotionEvaluationContext { Time = evaluationTime, Progress = progress };
            if (IsFloatOrDoubleAdapter)
            {
                ref var endpoints = ref values.Ptr[index];
                return default(TAdapter).Evaluate(ref endpoints.Start, ref endpoints.End, ref options.Ptr[index], in context);
            }

            // A synchronous custom adapter can grow or reset this storage during evaluation.
            var localValues = values.Ptr[index];
            var localOptions = options.Ptr[index];
            try
            {
                return default(TAdapter).Evaluate(ref localValues.Start, ref localValues.End, ref localOptions, in context);
            }
            finally
            {
                var currentIndex = GetCurrentIndex(handle, version, status, time);
                if (currentIndex >= 0)
                {
                    values.Ptr[currentIndex] = localValues;
                    options.Ptr[currentIndex] = localOptions;
                }
            }
        }

        public void AddToSequence(MotionHandle handle, out double motionDuration, out float initialDelay)
        {
            ref var slot = ref GetSlotWithVarify(handle, true);
            ref var dataRef = ref core.Ptr[slot.DenseIndex];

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

        public ref ManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref managedDataArray[slot.DenseIndex];
        }

        public ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref GetSlotWithVarify(handle, checkIsInSequence);
            return ref core.Ptr[slot.DenseIndex];
        }

        public MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            ref var slot = ref GetSlotWithVarify(handle, false);
            var index = slot.DenseIndex;
            return new()
            {
                StartValue = this.values.Ptr[index].Start,
                EndValue = this.values.Ptr[index].End,
                Options = this.options.Ptr[index],
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ref SparseSetCore.Slot GetSlotWithVarify(MotionHandle handle, bool checkIsInSequence = true)
        {
            ref var slot = ref sparseSetCore.GetSlotRefUnchecked(handle.Index);
            if (IsDenseIndexOutOfRange(slot.DenseIndex)) Error.MotionNotExists();

            ref var dataRef = ref core.Ptr[slot.DenseIndex];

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
            ReleaseUpdateOutput();
            ClearRows();
            allocator.Allocator.Rewind();
        }

        public void ReleaseNativeMemory()
        {
            ReleaseUpdateOutput();
            ClearRows();
            if (core.IsCreated) core.Dispose();
            if (values.IsCreated) values.Dispose();
            if (options.IsCreated) options.Dispose();
            core = default;
            values = default;
            options = default;
        }

        void ClearRows()
        {
            sparseSetCore.Reset();
            sparseIndexLookup.AsSpan(0, tail).Clear();
            new Span<MotionData>(core.Ptr, tail).Clear();
            new Span<MotionValues<TValue>>(values.Ptr, tail).Clear();
            new Span<TOptions>(options.Ptr, tail).Clear();
            managedDataArray.AsSpan(0, tail).Clear();
            tail = 0;
            customEaseCount = 0;
            resetVersion++;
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

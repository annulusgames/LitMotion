using System;
using LitMotion.Adapters;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace LitMotion
{
    internal interface IUpdateRunner
    {
        JobHandle ScheduleUpdate(in MotionUpdateFrame frame, ref NativeList<int> completedIndices);
        void FinalizeEvaluation();
        void ApplyUpdate(ulong order);
        void DiscardUpdate(ulong order);
        void Reset(double time, double unscaledTime, double realtime);
    }

    internal readonly struct MotionUpdateFrame
    {
        public readonly ulong Order;
        public readonly double Time;
        public readonly double UnscaledTime;
        public readonly double Realtime;
        public readonly bool CanOverlap;

        public MotionUpdateFrame(ulong order, double time, double unscaledTime, double realtime, bool canOverlap)
        {
            Order = order;
            Time = time;
            UnscaledTime = unscaledTime;
            Realtime = realtime;
            CanOverlap = canOverlap;
        }
    }

    internal static class MotionUpdateBatch
    {
        [ThreadStatic]
        static ulong updateOrder;

        public static void Update(ReadOnlySpan<IUpdateRunner> runners, double time, double unscaledTime, double realtime)
        {
            if (runners.IsEmpty) return;
            var frame = new MotionUpdateFrame(++updateOrder, time, unscaledTime, realtime, runners.Length > 1);
            NativeList<int> completedIndices = default;
            NativeList<JobHandle> jobs = default;
            try
            {
                foreach (var runner in runners)
                {
                    var job = runner.ScheduleUpdate(in frame, ref completedIndices);
                    if (job.Equals(default(JobHandle))) continue;
                    if (!jobs.IsCreated) jobs = new NativeList<JobHandle>(runners.Length, Allocator.Temp);
                    jobs.AddNoResize(job);
                }

                if (jobs.IsCreated)
                {
                    JobHandle.CompleteAll(jobs.AsArray());
                    // Compact all storages before a callback can reset or update another runner.
                    foreach (var runner in runners) runner.FinalizeEvaluation();
                }
                foreach (var runner in runners) runner.ApplyUpdate(frame.Order);
            }
            catch
            {
                foreach (var runner in runners) runner.DiscardUpdate(frame.Order);
                throw;
            }
            finally
            {
                if (jobs.IsCreated) jobs.Dispose();
                if (completedIndices.IsCreated) completedIndices.Dispose();
            }
        }
    }

    internal sealed class UpdateRunner<TValue, TOptions, TAdapter> : IUpdateRunner
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int JobBatchSize = 64;
        const int JobScheduleThreshold = 16;
        const int FloatAndVector4RunThreshold = 1024;
        static readonly bool IsFloatOrVector4Adapter =
            typeof(TAdapter) == typeof(FloatMotionAdapter) || typeof(TAdapter) == typeof(Vector4MotionAdapter);

        readonly MotionStorage<TValue, TOptions, TAdapter> storage;

        double prevTime;
        double prevUnscaledTime;
        double prevRealtime;
        ulong currentUpdate;

        NativeArray<TValue> batchOutput;
        NativeList<int> batchCompletedIndices;
        JobHandle batchJob;
        ulong corePin;
        ulong valuesPin;
        ulong optionsPin;

        public UpdateRunner(MotionStorage<TValue, TOptions, TAdapter> storage, double time, double unscaledTime, double realtime)
        {
            this.storage = storage;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
        }

        public MotionStorage<TValue, TOptions, TAdapter> Storage => storage;
        bool RequiresScheduling(int count) => count > JobScheduleThreshold &&
            (!IsFloatOrVector4Adapter || count > FloatAndVector4RunThreshold || storage.HasCustomEase);

        public unsafe JobHandle ScheduleUpdate(in MotionUpdateFrame frame, ref NativeList<int> completedIndices)
        {
            // A nested update replaces output from the outer update's finished jobs.
            DiscardPendingUpdate();
            var job = BeginUpdate(in frame);
            var count = storage.Count;
            if (count == 0) return default;

            batchOutput = new NativeArray<TValue>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            job.Output = batchOutput;
            bool schedule = RequiresScheduling(count);
            if (!schedule || !frame.CanOverlap)
            {
                EvaluateImmediately(job, count, schedule, ref completedIndices);
                return default;
            }

            batchCompletedIndices = new NativeList<int>(count, Allocator.TempJob);
            job.CorePtr = (MotionData*)UnsafeUtility.PinGCArrayAndGetDataAddress(storage.CoreArray, out corePin);
            job.ValuesPtr = (MotionValues<TValue>*)UnsafeUtility.PinGCArrayAndGetDataAddress(storage.ValuesArray, out valuesPin);
            job.OptionsPtr = (TOptions*)UnsafeUtility.PinGCArrayAndGetDataAddress(storage.OptionsArray, out optionsPin);
            job.CompletedIndexList = batchCompletedIndices.AsParallelWriter();
            batchJob = job.ScheduleBatch(count, JobBatchSize);
            return batchJob;
        }

        public void FinalizeEvaluation()
        {
            batchJob = default;
            ReleasePin(ref corePin);
            ReleasePin(ref valuesPin);
            ReleasePin(ref optionsPin);
            if (!batchCompletedIndices.IsCreated) return;
            if (batchCompletedIndices.Length > 0) storage.RemoveAll(batchCompletedIndices);
            batchCompletedIndices.Dispose();
        }

        public void ApplyUpdate(ulong order)
        {
            if (order != currentUpdate || !batchOutput.IsCreated) return;
            using var output = batchOutput;
            batchOutput = default;
            InvokeDelegates(output, order);
        }

        public void DiscardUpdate(ulong order)
        {
            if (order == currentUpdate) DiscardPendingUpdate();
        }

        void DiscardPendingUpdate()
        {
            if (!batchOutput.IsCreated) return;
            batchJob.Complete();
            FinalizeEvaluation();
            batchOutput.Dispose();
        }

        static void ReleasePin(ref ulong pin)
        {
            if (pin == 0) return;
            UnsafeUtility.ReleaseGCObject(pin);
            pin = 0;
        }

        MotionUpdateJob<TValue, TOptions, TAdapter> BeginUpdate(in MotionUpdateFrame frame)
        {
            var job = new MotionUpdateJob<TValue, TOptions, TAdapter>
            {
                DeltaTime = frame.Time - prevTime,
                UnscaledDeltaTime = frame.UnscaledTime - prevUnscaledTime,
                RealDeltaTime = frame.Realtime - prevRealtime,
            };
            prevTime = frame.Time;
            prevUnscaledTime = frame.UnscaledTime;
            prevRealtime = frame.Realtime;
            currentUpdate = frame.Order;
            return job;
        }

        unsafe void EvaluateImmediately(MotionUpdateJob<TValue, TOptions, TAdapter> job, int count,
            bool schedule, ref NativeList<int> completedIndices)
        {
            if (!completedIndices.IsCreated)
                completedIndices = new NativeList<int>(count, Allocator.TempJob);
            else
            {
                completedIndices.Clear();
                if (completedIndices.Capacity < count) completedIndices.Capacity = count;
            }

            fixed (MotionData* corePtr = storage.GetCoreSpan())
            fixed (MotionValues<TValue>* valuesPtr = storage.GetValuesSpan())
            fixed (TOptions* optionsPtr = storage.GetOptionsSpan())
            {
                job.CorePtr = corePtr;
                job.ValuesPtr = valuesPtr;
                job.OptionsPtr = optionsPtr;
                job.CompletedIndexList = completedIndices.AsParallelWriter();
                if (schedule) job.ScheduleBatch(count, JobBatchSize).Complete();
                else job.RunBatch(count);
            }

            if (completedIndices.Length > 0) storage.RemoveAll(completedIndices);
        }

        unsafe void InvokeDelegates(NativeArray<TValue> output, ulong order)
        {
            // A nested update or reset supersedes the remaining outputs for this runner.
            var outputPtr = (TValue*)output.GetUnsafePtr();
            int count = storage.Count;
            for (int i = 0; i < count && currentUpdate == order; i++)
            {
                ref var state = ref storage.GetStateAt(i);
                int outputIndex = state.PendingOutputIndex - 1;
                if (outputIndex < 0) continue;

                var status = state.Status;
                ref var managedData = ref storage.GetManagedDataAt(i);
                bool notifyLoop = state.WasLoopCompleted;
                bool notifyComplete = status == MotionStatus.Completed && state.WasStatusChanged;
                if (status != MotionStatus.Delayed || !managedData.SkipValuesDuringDelay)
                {
                    try
                    {
                        managedData.UpdateUnsafe(outputPtr[outputIndex]);
                    }
                    catch (Exception ex)
                    {
                        MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
                        if (IsPending(i, order) && storage.GetManagedDataAt(i).CancelOnError)
                        {
                            ref var current = ref storage.GetStateAt(i);
                            current.PendingOutputIndex = 0;
                            current.Status = MotionStatus.Canceled;
                            storage.GetManagedDataAt(i).InvokeOnCancel();
                        }
                    }
                }

                if (!notifyLoop && !notifyComplete) continue;
                if (!IsPending(i, order)) continue;
                if (notifyLoop)
                    storage.GetManagedDataAt(i).InvokeOnLoopComplete(storage.GetStateAt(i).CompletedLoops);
                if (notifyComplete && (!notifyLoop || IsPending(i, order)))
                    storage.GetManagedDataAt(i).InvokeOnComplete();
            }
        }

        bool IsPending(int index, ulong order) =>
            currentUpdate == order && storage.GetStateAt(index).PendingOutputIndex != 0;

        public void Reset(double time, double unscaledTime, double realtime)
        {
            DiscardPendingUpdate();
            currentUpdate = 0;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            storage.Reset();
        }
    }
}

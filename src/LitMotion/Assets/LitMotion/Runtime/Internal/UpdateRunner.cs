using System;
using LitMotion.Adapters;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace LitMotion
{
    internal interface IUpdateRunner
    {
        IMotionStorage Storage { get; }
        public void Update(double time, double unscaledTime, double realtime, ref NativeList<int> completedIndexList);
        public void Reset(double time, double unscaledTime, double realtime);
    }

    internal sealed class UpdateRunner<TValue, TOptions, TAdapter> : IUpdateRunner
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        const int JobBatchSize = 16;
        const int FloatAndVector4RunThreshold = 1024;
        static readonly bool IsFloatOrVector4Adapter =
            typeof(TAdapter) == typeof(FloatMotionAdapter) || typeof(TAdapter) == typeof(Vector4MotionAdapter);

        public UpdateRunner(MotionStorage<TValue, TOptions, TAdapter> storage, double time, double unscaledTime, double realtime)
        {
            this.storage = storage;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
        }

        readonly MotionStorage<TValue, TOptions, TAdapter> storage;

        double prevTime;
        double prevUnscaledTime;
        double prevRealtime;

        public MotionStorage<TValue, TOptions, TAdapter> Storage => storage;
        IMotionStorage IUpdateRunner.Storage => storage;

        public unsafe void Update(double time, double unscaledTime, double realtime, ref NativeList<int> completedIndexList)
        {
            var deltaTime = time - prevTime;
            var unscaledDeltaTime = unscaledTime - prevUnscaledTime;
            var realDeltaTime = realtime - prevRealtime;
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;

            var count = storage.Count;
            if (count == 0) return;

            if (!completedIndexList.IsCreated)
            {
                completedIndexList = new NativeList<int>(count, Allocator.TempJob);
            }
            else
            {
                completedIndexList.Clear();
                if (completedIndexList.Capacity < count) completedIndexList.Capacity = count;
            }

            using var output = new NativeArray<TValue>(count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);

            fixed (MotionData* corePtr = storage.GetCoreSpan())
            fixed (MotionValues<TValue>* valuesPtr = storage.GetValuesSpan())
            fixed (TOptions* optionsPtr = storage.GetOptionsSpan())
            {
                // update data
                var job = new MotionUpdateJob<TValue, TOptions, TAdapter>()
                {
                    CorePtr = corePtr,
                    ValuesPtr = valuesPtr,
                    OptionsPtr = optionsPtr,
                    DeltaTime = deltaTime,
                    UnscaledDeltaTime = unscaledDeltaTime,
                    RealDeltaTime = realDeltaTime,
                    Output = output,
                    CompletedIndexList = completedIndexList.AsParallelWriter()
                };
                if (count <= JobBatchSize ||
                    (IsFloatOrVector4Adapter && count <= FloatAndVector4RunThreshold && !storage.HasCustomEase))
                {
                    job.Run(count);
                }
                else
                {
                    job.Schedule(count, JobBatchSize).Complete();
                }

                // invoke delegates
                var managedDataSpan = storage.GetManagedDataSpan();
                var outputPtr = (TValue*)output.GetUnsafePtr();
                for (int i = 0; i < count; i++)
                {
                    ref var state = ref corePtr[i].State;

                    if (state.IsInSequence) continue;

                    var status = state.Status;
                    ref var managedData = ref managedDataSpan[i];
                    
                    bool isPlaying   = status == MotionStatus.Playing;
                    bool isCompleted = status == MotionStatus.Completed;
                    bool isDelayed   = status == MotionStatus.Delayed;
                    bool canUpdate = isPlaying || isCompleted || (isDelayed && !managedData.SkipValuesDuringDelay);
                    bool loopComplete = (isPlaying || isCompleted || isDelayed) && state.WasLoopCompleted;
                    if (canUpdate)
                    {
                        try
                        {
                            managedData.UpdateUnsafe(outputPtr[i]);
                        }
                        catch (Exception ex)
                        {
                            MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
                            if (managedData.CancelOnError)
                            {
                                state.Status = MotionStatus.Canceled;
                                managedData.OnCancelAction?.Invoke();
                            }
                        }
                    }
                    if (loopComplete) managedData.InvokeOnLoopComplete(state.CompletedLoops);
                    if (isCompleted && state.WasStatusChanged) managedData.InvokeOnComplete();
                }
            }

            if (completedIndexList.Length > 0) storage.RemoveAll(completedIndexList);
        }

        public void Reset(double time, double unscaledTime, double realtime)
        {
            prevTime = time;
            prevUnscaledTime = unscaledTime;
            prevRealtime = realtime;
            storage.Reset();
        }
    }
}

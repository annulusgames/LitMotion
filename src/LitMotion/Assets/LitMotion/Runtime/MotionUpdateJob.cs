using Unity.Burst;
using Unity.Burst.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace LitMotion
{
    /// <summary>
    /// A job that updates the status of the motion data and outputs the current value.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    /// <typeparam name="TAdapter">The type of adapter that support value animation</typeparam>
    [BurstCompile]
    public unsafe struct MotionUpdateJob<TValue, TOptions, TAdapter> : IJobParallelForBatch
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [NativeDisableUnsafePtrRestriction] internal MotionData* CorePtr;
        [NativeDisableUnsafePtrRestriction] internal MotionValues<TValue>* ValuesPtr;
        [NativeDisableUnsafePtrRestriction] internal TOptions* OptionsPtr;
        [ReadOnly] public double DeltaTime;
        [ReadOnly] public double UnscaledDeltaTime;
        [ReadOnly] public double RealDeltaTime;

        [WriteOnly] public NativeList<int>.ParallelWriter CompletedIndexList;
        [WriteOnly] public NativeArray<TValue> Output;

        public void Execute([AssumeRange(0, int.MaxValue)] int startIndex, [AssumeRange(0, int.MaxValue)] int count)
        {
            var corePtr = CorePtr;
            var valuesPtr = ValuesPtr;
            var optionsPtr = OptionsPtr;
            var output = Output;
            var delta = DeltaTime;
            var unscaledDelta = UnscaledDeltaTime;
            var realDelta = RealDeltaTime;
            int end = startIndex + count;

            for (int index = startIndex; index < end; index++)
            {
                ref var data = ref corePtr[index];
                ref var state = ref data.State;
                ref var parameters = ref data.Parameters;
                state.PendingOutputIndex = 0;

                if (Hint.Likely(state.Status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                    Hint.Unlikely(state.IsPreserved && state.Status is MotionStatus.Completed))
                {
                    if (Hint.Unlikely(state.IsInSequence)) continue;

                    var deltaTime = parameters.TimeKind switch
                    {
                        MotionTimeKind.Time => delta,
                        MotionTimeKind.UnscaledTime => unscaledDelta,
                        MotionTimeKind.Realtime => realDelta,
                        _ => default
                    };

                    var time = state.Time + deltaTime * state.PlaybackSpeed;
                    data.Update(time, out var progress);
                    ref var values = ref valuesPtr[index];
                    output[index] = default(TAdapter).Evaluate(ref values.Start, ref values.End, ref optionsPtr[index],
                        new MotionEvaluationContext { Progress = progress, Time = time });
                    state.PendingOutputIndex = index + 1;
                }
                else if ((!state.IsPreserved && state.Status is MotionStatus.Completed) || state.Status is MotionStatus.Canceled)
                {
                    CompletedIndexList.AddNoResize(index);
                    state.Status = MotionStatus.Disposed;
                }
            }
        }
    }
}

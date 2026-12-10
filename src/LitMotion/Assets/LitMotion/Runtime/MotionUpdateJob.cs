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
    public unsafe struct MotionUpdateJob<TValue, TOptions, TAdapter> : IJobParallelFor
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [NativeDisableUnsafePtrRestriction] internal MotionData* CorePtr;
        [NativeDisableUnsafePtrRestriction] internal MotionValues<TValue>* ValuesPtr;
        [NativeDisableUnsafePtrRestriction] internal TOptions* OptionsPtr;
        [NativeDisableUnsafePtrRestriction] internal byte* DispatchFlagsPtr;
        [ReadOnly] public double DeltaTime;
        [ReadOnly] public double UnscaledDeltaTime;
        [ReadOnly] public double RealDeltaTime;

        [WriteOnly] public NativeList<int>.ParallelWriter CompletedIndexList;
        [WriteOnly] public NativeArray<TValue> Output;

        public void Execute([AssumeRange(0, int.MaxValue)] int index)
        {
            ref var data = ref CorePtr[index];
            ref var state = ref data.State;
            ref var parameters = ref data.Parameters;

            if (Hint.Likely(state.Status is MotionStatus.Scheduled or MotionStatus.Delayed or MotionStatus.Playing) ||
                Hint.Unlikely(state.IsPreserved && state.Status is MotionStatus.Completed))
            {
                if (Hint.Unlikely(state.IsInSequence))
                {
                    DispatchFlagsPtr[index] = 0;
                    return;
                }

                var deltaTime = parameters.TimeKind switch
                {
                    MotionTimeKind.Time => DeltaTime,
                    MotionTimeKind.UnscaledTime => UnscaledDeltaTime,
                    MotionTimeKind.Realtime => RealDeltaTime,
                    _ => default
                };

                var time = state.Time + deltaTime * parameters.PlaybackSpeed;
                data.Update(time, out var progress);

                var status = state.Status;
                var meta = parameters.BindingMeta;
                bool invokeSetter = (meta & MotionBindingMeta.HasUpdateAction) != 0 &&
                    (status != MotionStatus.Delayed || (meta & MotionBindingMeta.SkipValuesDuringDelay) == 0);

                if (Hint.Likely(invokeSetter))
                {
                    ref var values = ref ValuesPtr[index];
                    Output[index] = default(TAdapter).Evaluate(ref values.Start, ref values.End, ref OptionsPtr[index],
                        new MotionEvaluationContext { Progress = progress, Time = time });
                }

                byte flags = invokeSetter
                    ? (byte)(MotionDispatchFlags.InvokeSetter | (meta & MotionBindingMeta.StateCountMask))
                    : (byte)0;
                if (Hint.Unlikely(state.WasLoopCompleted))
                    flags |= MotionDispatchFlags.NotifyLoop;
                if (Hint.Unlikely(status == MotionStatus.Completed && state.WasStatusChanged))
                    flags |= MotionDispatchFlags.NotifyComplete;

                DispatchFlagsPtr[index] = flags;
            }
            else if ((!state.IsPreserved && state.Status is MotionStatus.Completed) || state.Status is MotionStatus.Canceled)
            {
                DispatchFlagsPtr[index] = 0;
                CompletedIndexList.AddNoResize(index);
                state.Status = MotionStatus.Disposed;
            }
            else
            {
                DispatchFlagsPtr[index] = 0;
            }
        }
    }
}
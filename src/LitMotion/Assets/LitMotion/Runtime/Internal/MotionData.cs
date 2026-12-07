using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LitMotion.Collections;
using Unity.Burst.CompilerServices;
using Unity.Mathematics;

namespace LitMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionData
    {
        public struct MotionState
        {
            public MotionStatus Status;
            public MotionStatus PrevStatus;
            public bool IsPreserved;
            public bool IsInSequence;

            public ushort CompletedLoops;
            public ushort PrevCompletedLoops;

            public double Time;
            public float PlaybackSpeed;
            // One-based so a new or synchronously changed row has no pending output.
            public int PendingOutputIndex;

            public readonly bool WasStatusChanged => Status != PrevStatus;
            public readonly bool WasLoopCompleted => CompletedLoops > PrevCompletedLoops;

        }

        public struct MotionParameters
        {
            public float Duration;
            public Ease Ease;
#if LITMOTION_COLLECTIONS_2_0_OR_NEWER
            public NativeAnimationCurve AnimationCurve;
#else
            public UnsafeAnimationCurve AnimationCurve;
#endif
            public MotionTimeKind TimeKind;
            public float Delay;
            public int Loops;
            public DelayType DelayType;
            public LoopType LoopType;

            public readonly double TotalDuration
            {
                get
                {
                    if (Loops < 0) return double.PositiveInfinity;
                    return Delay * (DelayType == DelayType.EveryLoop ? Loops : 1) + Duration * Loops;
                }
            }
        }

        public MotionState State;
        public MotionParameters Parameters;

        public readonly double TimeSinceStart => State.Time - Parameters.Delay;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateSequence(double time, out float progress)
        {
            var duration = Parameters.Duration;
            if (Parameters.Ease == Ease.Linear && Parameters.LoopType == LoopType.Restart &&
                Parameters.Loops == 1 && Parameters.Delay == 0f &&
                duration > 0f && duration < float.PositiveInfinity && time <= duration * int.MaxValue)
            {
                State.PrevCompletedLoops = State.CompletedLoops;
                State.PrevStatus = State.Status;
                State.Time = time;
                State.CompletedLoops = time >= duration ? (ushort)1 : (ushort)0;
                State.Status = time < 0 ? MotionStatus.Delayed :
                    State.CompletedLoops == 0 ? MotionStatus.Playing : MotionStatus.Completed;
                progress = (float)math.clamp(time / duration, 0.0, 1.0);
                return;
            }

            Update(time, out progress);
        }

        public readonly bool TryGetPreviousLoopEnd(double time, out double endTime, out float progress)
        {
            var cycleDuration = Parameters.Duration + Parameters.Delay;
            if (Parameters.DelayType == DelayType.EveryLoop && Parameters.Delay > 0f &&
                cycleDuration > 0f && time >= cycleDuration)
            {
                var loops = (int)math.floor(time / cycleDuration);
                if (loops > 0)
                {
                    endTime = loops * (double)cycleDuration;
                    var completedLoops = loops - 1;
                    progress = Parameters.LoopType switch
                    {
                        LoopType.Flip when completedLoops % 2 == 1 => 1f - GetEasedValue(1f),
                        LoopType.Yoyo when completedLoops % 2 == 1 => GetEasedValue(0f),
                        LoopType.Incremental => GetEasedValue(1f) * loops,
                        _ => GetEasedValue(1f)
                    };
                    return true;
                }
            }

            endTime = default;
            progress = default;
            return false;
        }

        public void Update(double time, out float progress)
        {
            State.PrevCompletedLoops = State.CompletedLoops;
            State.PrevStatus = State.Status;

            State.Time = time;
            time = math.max(time, 0.0);

            double timeSinceStart = TimeSinceStart;
            float duration = Parameters.Duration;
            if (Parameters.Loops == 1 && Parameters.DelayType == DelayType.FirstLoop &&
                Parameters.LoopType == LoopType.Restart && State.Time >= 0.0 &&
                timeSinceStart > 0.0 && timeSinceStart < duration && duration < float.PositiveInfinity)
            {
                State.CompletedLoops = 0;
                State.Status = MotionStatus.Playing;
                progress = GetEasedValue((float)(timeSinceStart / duration));
                return;
            }

            double t;
            bool isCompleted;
            bool isDelayed;
            int completedLoops;
            int clampedCompletedLoops;

            if (Hint.Unlikely(Parameters.Duration <= 0f))
            {
                if (Parameters.DelayType == DelayType.FirstLoop || Parameters.Delay == 0f)
                {
                    isCompleted = Parameters.Loops >= 0 &&
                        (TimeSinceStart > 0f || (State.IsInSequence && TimeSinceStart == 0.0));
                    if (isCompleted)
                    {
                        t = 1f;
                        completedLoops = Parameters.Loops;
                    }
                    else
                    {
                        t = 0f;
                        completedLoops = TimeSinceStart < 0f ? -1 : 0;
                    }
                    clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                    isDelayed = TimeSinceStart < 0;
                }
                else
                {
                    completedLoops = (int)math.floor(time / Parameters.Delay);
                    clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                    isCompleted = Parameters.Loops >= 0 && clampedCompletedLoops > Parameters.Loops - 1;
                    isDelayed = !isCompleted;
                    t = isCompleted ? 1f : 0f;
                }
            }
            else
            {
                if (Parameters.DelayType == DelayType.FirstLoop)
                {
                    completedLoops = (int)math.floor(TimeSinceStart / Parameters.Duration);
                    clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                    isCompleted = Parameters.Loops >= 0 && clampedCompletedLoops > Parameters.Loops - 1;
                    isDelayed = TimeSinceStart < 0f;

                    if (isCompleted)
                    {
                        t = 1f;
                    }
                    else
                    {
                        var currentLoopTime = TimeSinceStart - Parameters.Duration * clampedCompletedLoops;
                        t = math.clamp(currentLoopTime / Parameters.Duration, 0f, 1f);
                    }
                }
                else
                {
                    var currentLoopTime = math.fmod(time, Parameters.Duration + Parameters.Delay) - Parameters.Delay;
                    completedLoops = (int)math.floor(time / (Parameters.Duration + Parameters.Delay));
                    clampedCompletedLoops = GetClampedCompletedLoops(completedLoops);
                    isCompleted = Parameters.Loops >= 0 && clampedCompletedLoops > Parameters.Loops - 1;
                    isDelayed = currentLoopTime < 0;

                    if (isCompleted)
                    {
                        t = 1f;
                    }
                    else
                    {
                        t = math.clamp(currentLoopTime / Parameters.Duration, 0f, 1f);
                    }
                }
            }

            State.CompletedLoops = (ushort)clampedCompletedLoops;

            switch (Parameters.LoopType)
            {
                default:
                case LoopType.Restart:
                    progress = GetEasedValue((float)t);
                    break;
                case LoopType.Flip:
                    progress = GetEasedValue((float)t);
                    if ((clampedCompletedLoops + (int)t) % 2 == 1) progress = 1f - progress;
                    break;
                case LoopType.Incremental:
                    progress = GetEasedValue(1f) * clampedCompletedLoops + GetEasedValue((float)math.fmod(t, 1f));
                    break;
                case LoopType.Yoyo:
                    progress = (clampedCompletedLoops + (int)t) % 2 == 1
                        ? GetEasedValue((float)(1f - t))
                        : GetEasedValue((float)t);
                    break;
            }

            if (isCompleted)
            {
                State.Status = MotionStatus.Completed;
            }
            else if (isDelayed || State.Time < 0)
            {
                State.Status = MotionStatus.Delayed;
            }
            else
            {
                State.Status = MotionStatus.Playing;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Complete(out float progress)
        {
            State.Status = MotionStatus.Completed;
            State.Time = Parameters.TotalDuration;
            State.CompletedLoops = (ushort)Parameters.Loops;

            progress = GetEasedValue(Parameters.LoopType switch
            {
                LoopType.Restart => 1f,
                LoopType.Flip or LoopType.Yoyo => Parameters.Loops % 2 == 0 ? 0f : 1f,
                LoopType.Incremental => Parameters.Loops,
                _ => 1f
            });
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly int GetClampedCompletedLoops(int completedLoops)
        {
            return Parameters.Loops < 0
                ? math.max(0, completedLoops)
                : math.clamp(completedLoops, 0, Parameters.Loops);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly float GetEasedValue(float value)
        {
            return Parameters.Ease switch
            {
                Ease.CustomAnimationCurve => Parameters.AnimationCurve.Evaluate(value),
                _ => EaseUtility.Evaluate(value, Parameters.Ease)
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MotionValues<TValue> where TValue : unmanaged
    {
        public TValue Start;
        public TValue End;
    }
}

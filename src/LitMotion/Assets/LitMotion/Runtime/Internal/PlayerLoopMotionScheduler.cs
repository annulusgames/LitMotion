#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LitMotion
{
    internal sealed class PlayerLoopMotionScheduler : IMotionScheduler
    {
        public readonly PlayerLoopTiming playerLoopTiming;
        public readonly MotionTimeKind timeKind;

        internal PlayerLoopMotionScheduler(PlayerLoopTiming playerLoopTiming, MotionTimeKind timeKind)
        {
            this.playerLoopTiming = playerLoopTiming;
            this.timeKind = timeKind;
        }

        public MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var bindData = builder.GetCallbackData();
            return Schedule(in builder, in bindData);
        }

        internal MotionHandle Schedule<TValue, TOptions, TAdapter>(
            in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
#if UNITY_EDITOR
            if (!EditorApplication.isPlaying)
                return EditorMotionDispatcher.Schedule(in builder, in bindData, timeKind);
#endif
            if (playerLoopTiming == PlayerLoopTiming.Update)
                return MotionDispatcher.ScheduleUpdate(in builder, in bindData, timeKind);
            return MotionDispatcher.Schedule(in builder, playerLoopTiming, in bindData, timeKind);
        }
    }
}

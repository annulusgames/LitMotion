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
            return Schedule(ref builder, in bindData);
        }

        internal MotionHandle Schedule<TValue, TOptions, TAdapter>(
            ref MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            builder.buffer.TimeKind = timeKind;
            if (timeKind != MotionTimeKind.Time)
                builder.buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;

#if UNITY_EDITOR
            if (!EditorApplication.isPlaying)
                return EditorMotionDispatcher.Schedule(ref builder, in bindData);
#endif
            if (playerLoopTiming == PlayerLoopTiming.Update)
                return MotionDispatcher.ScheduleUpdate(ref builder, in bindData);
            return MotionDispatcher.Schedule(ref builder, playerLoopTiming, in bindData);
        }
    }
}

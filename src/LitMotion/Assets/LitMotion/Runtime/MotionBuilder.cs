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
using UnityEngine;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
    internal struct MotionBindData
    {
        public byte StateCount;
        public object UpdateAction;
        public object State0;
        public object State1;
        public object State2;
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup] // Managed object pool; safe to reuse between Play mode sessions.
#endif
    internal unsafe sealed class MotionBuilderBuffer<TValue, TOptions>
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
    {
        public const byte DirtyValueFields = 1 << 0;
        public const byte DirtyManagedFields = 1 << 1;
        public const byte DirtyScheduler = 1 << 2;
        public const byte DirtyBinding = 1 << 3;
        public const byte DirtyImmediateBind = 1 << 4;
        public const byte DirtyAll = DirtyValueFields | DirtyManagedFields | DirtyScheduler | DirtyImmediateBind;

        static MotionBuilderBuffer<TValue, TOptions> PoolRoot = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionBuilderBuffer<TValue, TOptions> Rent()
        {
            var result = PoolRoot;
            if (result == null)
            {
                return RentSlow();
            }
            var next = result.NextNode;
            PoolRoot = next;
            if (next != null) result.NextNode = null;
            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static MotionBuilderBuffer<TValue, TOptions> RentSlow()
        {
            return new();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Return(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            buffer.Version++;
            if (buffer.DirtyFlags != 0)
            {
                ResetDirtyFields(buffer);
            }

            if (buffer.Version != ushort.MaxValue)
            {
                var root = PoolRoot;
                if (root != null) buffer.NextNode = root;
                PoolRoot = buffer;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ResetDirtyFields(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            var flags = buffer.DirtyFlags;
            buffer.DirtyFlags = 0;

            if ((flags & DirtyValueFields) != 0)
            {
                buffer.Options = default;
                buffer.Ease = default;
                buffer.TimeKind = default;
                buffer.Delay = default;
                buffer.DelayType = default;
                buffer.Loops = 1;
                buffer.LoopType = default;
                buffer.CancelOnError = default;
                buffer.SkipValuesDuringDelay = default;
            }

            if ((flags & DirtyManagedFields) != 0)
            {
                if (buffer.AnimationCurve != null) buffer.AnimationCurve = null;
                if (buffer.OnLoopCompleteAction != null) buffer.OnLoopCompleteAction = null;
                if (buffer.OnCompleteAction != null) buffer.OnCompleteAction = null;
                if (buffer.OnCancelAction != null) buffer.OnCancelAction = null;

#if LITMOTION_DEBUG
                if (buffer.DebugName != null) buffer.DebugName = null;
#endif
            }

            if ((flags & DirtyBinding) != 0)
            {
                buffer.UpdateAction = null;
                if (buffer.State0 != null) buffer.State0 = null;
                if (buffer.State1 != null) buffer.State1 = null;
                if (buffer.State2 != null) buffer.State2 = null;
                buffer.StateCount = 0;
            }

            if ((flags & DirtyImmediateBind) != 0) buffer.ImmediateBind = true;
            if ((flags & DirtyScheduler) != 0) buffer.Scheduler = null;
        }

        public ushort Version;
        public byte DirtyFlags;
        public MotionBuilderBuffer<TValue, TOptions> NextNode;
        public TValue StartValue;
        public TValue EndValue;
        public TOptions Options;
        public float Duration;
        public Ease Ease;
        public MotionTimeKind TimeKind;
        public float Delay;
        public int Loops = 1;
        public DelayType DelayType;
        public LoopType LoopType;
        public bool CancelOnError;
        public bool SkipValuesDuringDelay;
        public bool ImmediateBind = true;

        public object State0;
        public object State1;
        public object State2;
        public byte StateCount;
        public object UpdateAction;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;
        public AnimationCurve AnimationCurve;
        public IMotionScheduler Scheduler;

#if LITMOTION_DEBUG
        public string DebugName;
#endif
    }

    /// <summary>
    /// Supports construction, scheduling, and binding of motion entities.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    /// <typeparam name="TAdapter">The type of adapter that support value animation</typeparam>
    public struct MotionBuilder<TValue, TOptions, TAdapter> : IDisposable
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionBuilder(MotionBuilderBuffer<TValue, TOptions> buffer)
        {
            this.buffer = buffer;
            this.version = buffer.Version;
        }

        internal ushort version;
        internal MotionBuilderBuffer<TValue, TOptions> buffer;

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="ease">The type of easing</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithEase(Ease ease)
        {
            CheckEaseType(ease);
            CheckBuffer();
            buffer.Ease = ease;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;
            return this;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="animationCurve">Animation curve</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithEase(AnimationCurve animationCurve)
        {
            CheckBuffer();
            buffer.AnimationCurve = animationCurve;
            buffer.Ease = Ease.CustomAnimationCurve;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields |
                MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
            return this;
        }

        /// <summary>
        /// Specify the delay time when the motion starts.
        /// </summary>
        /// <param name="delay">Delay time (seconds)</param>
        /// <param name="delayType">Delay type</param>
        /// <param name="skipValuesDuringDelay">Whether to skip updating values during the delay time</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithDelay(float delay, DelayType delayType = DelayType.FirstLoop, bool skipValuesDuringDelay = true)
        {
            CheckBuffer();
            buffer.Delay = delay;
            buffer.DelayType = delayType;
            buffer.SkipValuesDuringDelay = skipValuesDuringDelay;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;
            return this;
        }

        /// <summary>
        /// Specify the number of times the motion is repeated. If specified as less than 0, the motion will continue to play until manually completed or canceled.
        /// </summary>
        /// <param name="loops">Number of loops</param>
        /// <param name="loopType">Behavior at the end of each loop</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithLoops(int loops, LoopType loopType = LoopType.Restart)
        {
            CheckBuffer();
            buffer.Loops = loops;
            buffer.LoopType = loopType;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;
            return this;
        }

        /// <summary>
        /// Specify special parameters for each motion data.
        /// </summary>
        /// <param name="options">Option value to specify</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOptions(TOptions options)
        {
            CheckBuffer();
            buffer.Options = options;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;
            return this;
        }

        /// <summary>
        /// Specify the callback when canceled.
        /// </summary>
        /// <param name="callback">Callback when canceled</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnCancel(Action callback)
        {
            CheckBuffer();
            buffer.OnCancelAction += callback;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
            return this;
        }

        /// <summary>
        /// Specify the callback when playback ends.
        /// </summary>
        /// <param name="callback">Callback when playback ends</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnComplete(Action callback)
        {
            CheckBuffer();
            buffer.OnCompleteAction += callback;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
            return this;
        }

        /// <summary>
        /// Specify a callback to be performed when each loop finishes.
        /// </summary>
        /// <param name="callback">Callback to be performed when each loop finishes.</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithOnLoopComplete(Action<int> callback)
        {
            CheckBuffer();
            buffer.OnLoopCompleteAction += callback;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
            return this;
        }

        /// <summary>
        /// Cancel Motion when an exception occurs during Bind processing.
        /// </summary>
        /// <param name="cancelOnError">Whether to cancel on error</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithCancelOnError(bool cancelOnError = true)
        {
            CheckBuffer();
            buffer.CancelOnError = cancelOnError;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyValueFields;
            return this;
        }

        /// <summary>
        /// Bind values ​​immediately when scheduling the motion.
        /// </summary>
        /// <param name="immediateBind">Whether to bind on sheduling</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithImmediateBind(bool immediateBind = true)
        {
            CheckBuffer();
            buffer.ImmediateBind = immediateBind;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyImmediateBind;
            return this;
        }

        /// <summary>
        /// Specifies the scheduler that schedule the motion.
        /// </summary>
        /// <param name="scheduler">Scheduler</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithScheduler(IMotionScheduler scheduler)
        {
            CheckBuffer();
            buffer.Scheduler = scheduler;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyScheduler;
            return this;
        }

        /// <summary>
        /// Specifies the name that will be displayed in the debugger.
        /// </summary>
        /// <param name="debugName">Debug name</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionBuilder<TValue, TOptions, TAdapter> WithDebugName(string debugName)
        {
#if LITMOTION_DEBUG
            CheckBuffer();
            buffer.DebugName = debugName;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyManagedFields;
#endif
            return this;
        }

        /// <summary>
        /// Create motion and play it without binding it to a specific object.
        /// </summary>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle RunWithoutBinding()
        {
            CheckBuffer();
            MotionBindData bindData = default;
            return ScheduleMotion(in bindData);
        }

        /// <summary>
        /// Create motion and bind it to a specific object, property, etc.
        /// </summary>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind(Action<TValue> action)
        {
            CheckBuffer();
            var bindData = new MotionBindData
            {
                StateCount = 0,
                UpdateAction = action,
            };
            return ScheduleMotion(in bindData);
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState">Type of state</typeparam>
        /// <param name="state">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState>(TState state, Action<TValue, TState> action)
            where TState : class
        {
            CheckBuffer();
            var bindData = new MotionBindData
            {
                StateCount = 1,
                UpdateAction = action,
                State0 = state,
            };
            return ScheduleMotion(in bindData);
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState0">Type of state</typeparam>
        /// <typeparam name="TState1">Type of state</typeparam>
        /// <param name="state0">Motion state</param>
        /// <param name="state1">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            CheckBuffer();
            var bindData = new MotionBindData
            {
                StateCount = 2,
                UpdateAction = action,
                State0 = state0,
                State1 = state1,
            };
            return ScheduleMotion(in bindData);
        }

        /// <summary>
        /// Create motion and bind it to a specific object. Unlike the regular Bind method, it avoids allocation by closure by passing an object.
        /// </summary>
        /// <typeparam name="TState0">Type of state</typeparam>
        /// <typeparam name="TState1">Type of state</typeparam>
        /// <typeparam name="TState2">Type of state</typeparam>
        /// <param name="state0">Motion state</param>
        /// <param name="state1">Motion state</param>
        /// <param name="state2">Motion state</param>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Bind<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            CheckBuffer();
            var bindData = new MotionBindData
            {
                StateCount = 3,
                UpdateAction = action,
                State0 = state0,
                State1 = state1,
                State2 = state2,
            };
            return ScheduleMotion(in bindData);
        }

        /// <summary>
        /// Creates a MotionSettings from the values ​​set in the builder.
        /// </summary>
        /// <returns>Configured MotionSettings</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionSettings<TValue, TOptions> ToMotionSettings()
        {
            CheckBuffer();
            return new MotionSettings<TValue, TOptions>()
            {
                StartValue = buffer.StartValue,
                EndValue = buffer.EndValue,
                Duration = buffer.Duration,
                Options = buffer.Options,
                Ease = buffer.Ease,
                CustomEaseCurve = buffer.AnimationCurve,
                Delay = buffer.Delay,
                DelayType = buffer.DelayType,
                Loops = buffer.Loops,
                LoopType = buffer.LoopType,
                CancelOnError = buffer.CancelOnError,
                SkipValuesDuringDelay = buffer.SkipValuesDuringDelay,
                ImmediateBind = buffer.ImmediateBind,
                Scheduler = buffer.Scheduler,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleMotion()
        {
            var bindData = GetCallbackData();
            return ScheduleMotion(in bindData);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly MotionBindData GetCallbackData()
        {
            return new MotionBindData
            {
                StateCount = buffer.StateCount,
                UpdateAction = buffer.UpdateAction,
                State0 = buffer.StateCount >= 1 ? buffer.State0 : null,
                State1 = buffer.StateCount >= 2 ? buffer.State1 : null,
                State2 = buffer.StateCount >= 3 ? buffer.State2 : null,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionHandle ScheduleMotion(in MotionBindData bindData)
        {
            var scheduler = buffer.Scheduler;
            MotionHandle handle;

#if UNITY_EDITOR
            if (scheduler == null && !UnityEditor.EditorApplication.isPlaying)
                handle = EditorMotionDispatcher.Schedule(ref this, in bindData);
            else
#endif
            if (scheduler == null && MotionScheduler.DefaultScheduler == MotionScheduler.Update)
                handle = MotionDispatcher.ScheduleUpdate(ref this, in bindData);
            else
                handle = ScheduleWithScheduler(scheduler ?? MotionScheduler.DefaultScheduler, in bindData);

            if (MotionDebugger.Enabled)
            {
                MotionDebugger.AddTracking(handle, buffer.Scheduler);
            }

            Dispose();

            return handle;
        }

        MotionHandle ScheduleWithScheduler(IMotionScheduler scheduler, in MotionBindData bindData)
        {
            if (scheduler is PlayerLoopMotionScheduler playerLoop)
                return playerLoop.Schedule(ref this, in bindData);
            if (scheduler is ManualMotionDispatcherScheduler manual)
                return manual.Schedule(ref this, in bindData);

            SetCallbackData(in bindData);
            return scheduler.Schedule(ref this);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void SetCallbackData(in MotionBindData bindData)
        {
            if (bindData.UpdateAction == null && buffer.UpdateAction == null && buffer.StateCount == 0) return;
            buffer.StateCount = bindData.StateCount;
            if (bindData.State0 != null || buffer.State0 != null) buffer.State0 = bindData.State0;
            if (bindData.State1 != null || buffer.State1 != null) buffer.State1 = bindData.State1;
            if (bindData.State2 != null || buffer.State2 != null) buffer.State2 = bindData.State2;
            buffer.UpdateAction = bindData.UpdateAction;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyBinding;
        }

        /// <summary>
        /// Dispose this builder. You need to call this manually after calling Preserve or if you have never created a motion data.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            if (buffer == null) return;
            MotionBuilderBuffer<TValue, TOptions>.Return(buffer);
            buffer = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData(Action<TValue> action)
        {
            buffer.StateCount = 0;
            buffer.UpdateAction = action;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyBinding;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState>(TState state, Action<TValue, TState> action)
            where TState : class
        {
            buffer.StateCount = 1;
            buffer.State0 = state;
            buffer.UpdateAction = action;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyBinding;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            buffer.StateCount = 2;
            buffer.State0 = state0;
            buffer.State1 = state1;
            buffer.UpdateAction = action;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyBinding;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly void SetCallbackData<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            buffer.StateCount = 3;
            buffer.State0 = state0;
            buffer.State1 = state1;
            buffer.State2 = state2;
            buffer.UpdateAction = action;
            buffer.DirtyFlags |= MotionBuilderBuffer<TValue, TOptions>.DirtyBinding;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void CheckBuffer()
        {
            if (buffer == null || buffer.Version != version) ThrowInvalidBuffer();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidBuffer()
        {
            throw new InvalidOperationException("MotionBuilder is either not initialized or has already run a Build (or Bind).");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void CheckEaseType(Ease ease)
        {
            if (ease is Ease.CustomAnimationCurve) ThrowInvalidEaseType(ease);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidEaseType(Ease ease)
        {
            throw new ArgumentException($"Ease.{ease} cannot be specified directly.");
        }
    }
}
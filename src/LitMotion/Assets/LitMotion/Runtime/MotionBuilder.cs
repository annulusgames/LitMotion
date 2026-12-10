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
using System.Runtime.InteropServices;
using System.Threading;
using LitMotion.Collections;
using UnityEngine;

#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
    [StructLayout(LayoutKind.Auto)]
    internal struct MotionBindData
    {
        internal static readonly MotionBindData Empty;

        public byte StateCount;
        public object UpdateAction;
        public object State0;
        public object State1;
        public object State2;
    }

    /// <summary>
    /// Supports construction, scheduling, and binding of motion entities.
    /// </summary>
    /// <typeparam name="TValue">The type of value to animate</typeparam>
    /// <typeparam name="TOptions">The type of special parameters given to the motion data</typeparam>
    /// <typeparam name="TAdapter">The type of adapter that support value animation</typeparam>
    [StructLayout(LayoutKind.Auto)]
    public struct MotionBuilder<TValue, TOptions, TAdapter> : IDisposable
        where TValue : unmanaged
        where TOptions : unmanaged, IMotionOptions
        where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
    {
        [Flags]
        enum BuilderFlags : byte
        {
            HasConfiguration = 1 << 0,
            CancelOnError = 1 << 1,
            SkipValuesDuringDelay = 1 << 2,
            ImmediateBind = 1 << 3,
        }

        // Inline storage fits both endpoints of the built-in numeric and Unity vector types.
        [StructLayout(LayoutKind.Sequential, Size = InlineValues.Capacity)]
        struct InlineValues
        {
            internal const int Capacity = 32;
            ulong alignment;
        }

#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup]
#endif
        sealed class PooledValues : ILinkedPoolNode<PooledValues>
        {
            static LinkedPool<PooledValues> pool;
            PooledValues nextNode;
            MotionValues<TValue> values;
            int version = 1;

            public ref PooledValues NextNode => ref nextNode;
            internal int Version => Volatile.Read(ref version);

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal static PooledValues Rent(in TValue from, in TValue to)
            {
                if (!pool.TryPop(out var result)) result = new();
                result.values.Start = from;
                result.values.End = to;
                return result;
            }

            internal void Read(int expectedVersion, out MotionValues<TValue> result)
            {
                lock (this)
                {
                    if (version != expectedVersion) ThrowUninitialized();
                    result = values;
                }
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Return(int expectedVersion)
            {
                lock (this)
                {
                    if (version != expectedVersion) return;
                    Volatile.Write(ref version, version + 1);
                }
                // Retire the buffer before a version can recur.
                if (expectedVersion != int.MaxValue) pool.TryPush(this);
            }
        }

        readonly int valuesVersion;
        InlineValues inlineValues;
        readonly PooledValues pooledValues;
        MotionBindData callbackData;

        internal TOptions Options;
        internal float Duration;
        internal Ease Ease;
        internal float Delay;
        internal int Loops;
        internal DelayType DelayType;
        internal LoopType LoopType;
        BuilderFlags flags;

        internal Action<int> OnLoopCompleteAction;
        internal Action OnCompleteAction;
        internal Action OnCancelAction;
        internal AnimationCurve AnimationCurve;
        internal IMotionScheduler Scheduler;

#if LITMOTION_DEBUG
        internal string DebugName;
#endif

        internal bool HasConfiguration
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (flags & BuilderFlags.HasConfiguration) != 0;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => SetFlag(BuilderFlags.HasConfiguration, value);
        }

        internal bool CancelOnError
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (flags & BuilderFlags.CancelOnError) != 0;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => SetFlag(BuilderFlags.CancelOnError, value);
        }

        internal bool SkipValuesDuringDelay
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (flags & BuilderFlags.SkipValuesDuringDelay) != 0;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => SetFlag(BuilderFlags.SkipValuesDuringDelay, value);
        }

        internal bool ImmediateBind
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            readonly get => (flags & BuilderFlags.ImmediateBind) != 0;
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => SetFlag(BuilderFlags.ImmediateBind, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void SetFlag(BuilderFlags flag, bool value)
        {
            flags = value ? flags | flag : flags & ~flag;
        }

        static unsafe bool UsesPooledValues
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => sizeof(TValue) > InlineValues.Capacity / 2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal MotionBuilder(in TValue from, in TValue to, float duration)
        {
            this = default;
            if (!UsesPooledValues)
            {
                WriteInlineValues(in from, in to);
                valuesVersion = 1;
            }
            else
            {
                pooledValues = PooledValues.Rent(in from, in to);
                valuesVersion = pooledValues.Version;
            }
            Duration = duration;
            Loops = 1;
            flags = BuilderFlags.ImmediateBind;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal unsafe void WriteInlineValues(in TValue from, in TValue to)
        {
            System.Diagnostics.Debug.Assert(!UsesPooledValues);
            fixed (InlineValues* storage = &inlineValues)
            {
                var values = (MotionValues<TValue>*)storage;
                values->Start = from;
                values->End = to;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly unsafe void ReadValues(out MotionValues<TValue> values)
        {
            if (UsesPooledValues)
            {
                pooledValues.Read(valuesVersion, out values);
                return;
            }

            fixed (InlineValues* storage = &inlineValues)
                values = *(MotionValues<TValue>*)storage;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="ease">The type of easing</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithEase(Ease ease)
        {
            CheckEaseType(ease);
            CheckInitialized();
            Ease = ease;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify easing for motion.
        /// </summary>
        /// <param name="animationCurve">Animation curve</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithEase(AnimationCurve animationCurve)
        {
            CheckInitialized();
            AnimationCurve = animationCurve;
            Ease = Ease.CustomAnimationCurve;
            HasConfiguration = true;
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
        public MotionBuilder<TValue, TOptions, TAdapter> WithDelay(float delay, DelayType delayType = DelayType.FirstLoop, bool skipValuesDuringDelay = true)
        {
            CheckInitialized();
            Delay = delay;
            DelayType = delayType;
            SkipValuesDuringDelay = skipValuesDuringDelay;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify the number of times the motion is repeated. If specified as less than 0, the motion will continue to play until manually completed or canceled.
        /// </summary>
        /// <param name="loops">Number of loops</param>
        /// <param name="loopType">Behavior at the end of each loop</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithLoops(int loops, LoopType loopType = LoopType.Restart)
        {
            CheckInitialized();
            Loops = loops;
            LoopType = loopType;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify special parameters for each motion data.
        /// </summary>
        /// <param name="options">Option value to specify</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOptions(TOptions options)
        {
            CheckInitialized();
            Options = options;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify the callback when canceled.
        /// </summary>
        /// <param name="callback">Callback when canceled</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnCancel(Action callback)
        {
            CheckInitialized();
            OnCancelAction += callback;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify the callback when playback ends.
        /// </summary>
        /// <param name="callback">Callback when playback ends</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnComplete(Action callback)
        {
            CheckInitialized();
            OnCompleteAction += callback;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Specify a callback to be performed when each loop finishes.
        /// </summary>
        /// <param name="callback">Callback to be performed when each loop finishes.</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithOnLoopComplete(Action<int> callback)
        {
            CheckInitialized();
            OnLoopCompleteAction += callback;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Cancel Motion when an exception occurs during Bind processing.
        /// </summary>
        /// <param name="cancelOnError">Whether to cancel on error</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithCancelOnError(bool cancelOnError = true)
        {
            CheckInitialized();
            CancelOnError = cancelOnError;
            HasConfiguration = true;
            return this;
        }

        /// <summary>
        /// Bind values ​​immediately when scheduling the motion.
        /// </summary>
        /// <param name="immediateBind">Whether to bind on sheduling</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithImmediateBind(bool immediateBind = true)
        {
            CheckInitialized();
            ImmediateBind = immediateBind;
            return this;
        }

        /// <summary>
        /// Specifies the scheduler that schedule the motion.
        /// </summary>
        /// <param name="scheduler">Scheduler</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithScheduler(IMotionScheduler scheduler)
        {
            CheckInitialized();
            Scheduler = scheduler;
            return this;
        }

        /// <summary>
        /// Specifies the name that will be displayed in the debugger.
        /// </summary>
        /// <param name="debugName">Debug name</param>
        /// <returns>This builder to allow chaining multiple method calls.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionBuilder<TValue, TOptions, TAdapter> WithDebugName(string debugName)
        {
#if LITMOTION_DEBUG
            CheckInitialized();
            DebugName = debugName;
            HasConfiguration = true;
#endif
            return this;
        }

        /// <summary>
        /// Create motion and play it without binding it to a specific object.
        /// </summary>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionHandle RunWithoutBinding()
        {
            CheckInitialized();
            return ScheduleMotion(in MotionBindData.Empty);
        }

        /// <summary>
        /// Create motion and bind it to a specific object, property, etc.
        /// </summary>
        /// <param name="action">Action that handles binding</param>
        /// <returns>Handle of the created motion data.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionHandle Bind(Action<TValue> action)
        {
            CheckInitialized();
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
        public readonly MotionHandle Bind<TState>(TState state, Action<TValue, TState> action)
            where TState : class
        {
            CheckInitialized();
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
        public readonly MotionHandle Bind<TState0, TState1>(TState0 state0, TState1 state1, Action<TValue, TState0, TState1> action)
            where TState0 : class
            where TState1 : class
        {
            CheckInitialized();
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
        public readonly MotionHandle Bind<TState0, TState1, TState2>(TState0 state0, TState1 state1, TState2 state2, Action<TValue, TState0, TState1, TState2> action)
            where TState0 : class
            where TState1 : class
            where TState2 : class
        {
            CheckInitialized();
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
            CheckInitialized();
            ReadValues(out var values);
            return new MotionSettings<TValue, TOptions>()
            {
                StartValue = values.Start,
                EndValue = values.End,
                Duration = Duration,
                Options = Options,
                Ease = Ease,
                CustomEaseCurve = AnimationCurve,
                Delay = Delay,
                DelayType = DelayType,
                Loops = Loops,
                LoopType = LoopType,
                CancelOnError = CancelOnError,
                SkipValuesDuringDelay = SkipValuesDuringDelay,
                ImmediateBind = ImmediateBind,
                Scheduler = Scheduler,
            };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal readonly MotionBindData GetCallbackData()
        {
            CheckInitialized();
            return callbackData;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly MotionHandle ScheduleMotion(in MotionBindData bindData)
        {
            var scheduler = Scheduler;
            MotionHandle handle;

#if UNITY_EDITOR
            if (scheduler == null && !UnityEditor.EditorApplication.isPlaying)
                handle = EditorMotionDispatcher.Schedule(in this, in bindData);
            else
#endif
            if (scheduler == null && MotionScheduler.DefaultScheduler == MotionScheduler.Update)
                handle = MotionDispatcher.ScheduleUpdate(in this, in bindData);
            else
                handle = ScheduleWithScheduler(scheduler ?? MotionScheduler.DefaultScheduler, in bindData);

            if (MotionDebugger.Enabled)
            {
                MotionDebugger.AddTracking(handle, scheduler);
            }

            if (UsesPooledValues) pooledValues.Return(valuesVersion);
            return handle;
        }

        readonly MotionHandle ScheduleWithScheduler(IMotionScheduler scheduler, in MotionBindData bindData)
        {
            if (scheduler is PlayerLoopMotionScheduler playerLoop)
                return playerLoop.Schedule(in this, in bindData);
            if (scheduler is ManualMotionDispatcherScheduler manual)
                return manual.Schedule(in this, in bindData);

            var builder = this;
            builder.callbackData = bindData;
            return scheduler.Schedule(ref builder);
        }

        /// <summary>
        /// Clears this builder and releases any pooled endpoints. Scheduled motions remain valid.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            if (UsesPooledValues && valuesVersion != 0) pooledValues.Return(valuesVersion);
            this = default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void CheckInitialized()
        {
            if (valuesVersion == 0 || (UsesPooledValues && pooledValues.Version != valuesVersion))
                ThrowUninitialized();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowUninitialized()
        {
            throw new InvalidOperationException("MotionBuilder is not initialized, has been disposed, or has already used its pooled endpoints.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CheckEaseType(Ease ease)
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

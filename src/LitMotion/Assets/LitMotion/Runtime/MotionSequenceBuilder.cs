using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using LitMotion.Adapters;
using LitMotion.Collections;
using Unity.Mathematics;
using UnityEngine;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup] // Managed object pool; safe to reuse between Play mode sessions.
#endif
    internal sealed class MotionSequenceBuilderSource : ILinkedPoolNode<MotionSequenceBuilderSource>
    {
        static LinkedPool<MotionSequenceBuilderSource> pool;

        public static MotionSequenceBuilderSource Rent()
        {
            if (!pool.TryPop(out var result)) result = new();
            result.ClockBuilder = LMotion.Create(0.0, 0.0, 0f);
            return result;
        }

        public static void Return(MotionSequenceBuilderSource source)
        {
            if (source.buffer != null)
            {
                ArrayPool<MotionSequenceItem>.Shared.Return(source.buffer, clearArray: true);
            }

            source.version++;
            source.buffer = null;
            source.tail = 0;
            source.lastTail = 0;
            source.count = 0;
            source.duration = 0;
            source.ClockBuilder = default;

            pool.TryPush(source);
        }

        public ref MotionSequenceBuilderSource NextNode => ref next;
        public ushort Version => version;

        internal MotionBuilder<double, NoOptions, DoubleMotionAdapter> ClockBuilder;

        MotionSequenceBuilderSource next;
        ushort version;
        MotionSequenceItem[] buffer;
        int count;
        double tail;
        double lastTail;
        double duration;

        public void Append(MotionHandle handle)
        {
            var storage = MotionManager.AddToSequence(handle, out var motionDuration, out var initialDelay);
            AddItem(new MotionSequenceItem(tail, tail + initialDelay, handle, storage, count));
            AppendInterval(motionDuration);
        }

        public void AppendInterval(double interval)
        {
            lastTail = tail;
            tail += interval;
            duration = Math.Max(duration, tail);
        }

        public void Insert(double position, MotionHandle handle)
        {
            var storage = MotionManager.AddToSequence(handle, out var motionDuration, out var initialDelay);
            AddItem(new MotionSequenceItem(position, position + initialDelay, handle, storage, count));
            duration = Math.Max(duration, position + motionDuration);
        }

        public void Join(MotionHandle handle)
        {
            Insert(lastTail, handle);
        }

        public MotionHandle Schedule()
        {
            var clockDuration = (float)duration;
            // Round up so the clock cannot complete before the last child boundary.
            if (clockDuration < duration) clockDuration = math.asfloat(math.asint(clockDuration) + 1);
            var builder = ClockBuilder;
            builder.WriteInlineValues(0.0, duration);
            builder.Duration = clockDuration;

            var source = MotionSequenceSource.Rent();
            builder.OnCompleteAction = source.OnCompleteDelegate + builder.OnCompleteAction;
            builder.OnCancelAction = source.OnCancelDelegate + builder.OnCancelAction;
            builder.HasConfiguration = true;
            var useClockTime = duration > 0 && builder.Delay == 0 && builder.Loops == 1 &&
                builder.LoopType == LoopType.Restart && builder.Ease == Ease.Linear;
            var handle = builder.Bind(source, (x, source) => source.Time = x);

            source.Initialize(handle, buffer, count, duration, useClockTime);
            buffer = null;
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void AddItem(in MotionSequenceItem item)
        {
            if (buffer == null)
            {
                buffer = ArrayPool<MotionSequenceItem>.Shared.Rent(32);
            }
            else if (buffer.Length == count)
            {
                var newBuffer = ArrayPool<MotionSequenceItem>.Shared.Rent(count * 2);
                buffer.CopyTo(newBuffer.AsSpan(0, count));
                ArrayPool<MotionSequenceItem>.Shared.Return(buffer, clearArray: true);
                buffer = newBuffer;
            }

            buffer[count] = item;
            count++;
        }
    }

    public struct MotionSequenceBuilder : IDisposable
    {
        internal MotionSequenceBuilderSource source;
        internal ushort version;

        internal MotionSequenceBuilder(MotionSequenceBuilderSource source)
        {
            this.source = source;
            this.version = source.Version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionSequenceBuilder Append(MotionHandle handle)
        {
            CheckIsDisposed();
            source.Append(handle);
            return this;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionSequenceBuilder AppendInterval(float interval)
        {
            CheckIsDisposed();
            source.AppendInterval(interval);
            return this;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionSequenceBuilder Insert(float position, MotionHandle handle)
        {
            CheckIsDisposed();
            source.Insert(position, handle);
            return this;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly MotionSequenceBuilder Join(MotionHandle handle)
        {
            CheckIsDisposed();
            source.Join(handle);
            return this;
        }

        /// <summary>Sets the easing of the sequence's timeline.</summary>
        public readonly MotionSequenceBuilder WithEase(Ease ease)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithEase(ease);
            return this;
        }

        /// <summary>Sets a custom easing curve for the sequence's timeline.</summary>
        public readonly MotionSequenceBuilder WithEase(AnimationCurve animationCurve)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithEase(animationCurve);
            return this;
        }

        /// <summary>Sets the delay for the sequence.</summary>
        public readonly MotionSequenceBuilder WithDelay(float delay, DelayType delayType = DelayType.FirstLoop, bool skipValuesDuringDelay = true)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithDelay(delay, delayType, skipValuesDuringDelay);
            return this;
        }

        /// <summary>Sets how the sequence loops. A negative loop count repeats indefinitely.</summary>
        public readonly MotionSequenceBuilder WithLoops(int loops, LoopType loopType = LoopType.Restart)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithLoops(loops, loopType);
            return this;
        }

        /// <summary>Adds a callback for when the sequence is canceled.</summary>
        public readonly MotionSequenceBuilder WithOnCancel(Action callback)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithOnCancel(callback);
            return this;
        }

        /// <summary>Adds a callback for when the sequence completes.</summary>
        public readonly MotionSequenceBuilder WithOnComplete(Action callback)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithOnComplete(callback);
            return this;
        }

        /// <summary>Adds a callback for when each loop of the sequence completes.</summary>
        public readonly MotionSequenceBuilder WithOnLoopComplete(Action<int> callback)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithOnLoopComplete(callback);
            return this;
        }

        /// <summary>Sets whether to cancel the sequence if its binding throws an exception.</summary>
        public readonly MotionSequenceBuilder WithCancelOnError(bool cancelOnError = true)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithCancelOnError(cancelOnError);
            return this;
        }

        /// <summary>Sets whether to bind the sequence immediately when scheduled.</summary>
        public readonly MotionSequenceBuilder WithImmediateBind(bool immediateBind = true)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithImmediateBind(immediateBind);
            return this;
        }

        /// <summary>Sets the scheduler for the sequence.</summary>
        public readonly MotionSequenceBuilder WithScheduler(IMotionScheduler scheduler)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithScheduler(scheduler);
            return this;
        }

        /// <summary>Sets the name shown for the sequence in the debugger.</summary>
        public readonly MotionSequenceBuilder WithDebugName(string debugName)
        {
            CheckIsDisposed();
            source.ClockBuilder.WithDebugName(debugName);
            return this;
        }

        /// <summary>Schedules the configured sequence.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MotionHandle Run()
        {
            CheckIsDisposed();
            var handle = source.Schedule();
            Dispose();
            return handle;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            CheckIsDisposed();
            MotionSequenceBuilderSource.Return(source);
            source = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly void CheckIsDisposed()
        {
            if (source == null || source.Version != version)
            {
                throw new InvalidOperationException("MotionSequenceBuilder is not initialized, has been disposed, or has already run.");
            }
        }
    }
}

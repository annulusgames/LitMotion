using System;
using NUnit.Framework;
using UnityEngine;

namespace LitMotion.Tests.Runtime
{
    public class ImmediateBindTest
    {
        struct CountingOptions : IMotionOptions
        {
            public int Count;
        }

        struct CountingAdapter : IMotionAdapter<float, CountingOptions>
        {
            public float Evaluate(ref float startValue, ref float endValue, ref CountingOptions options, in MotionEvaluationContext context)
            {
                return options.Count++;
            }
        }

        [Test]
        public void Test_DefaultImmediateBindPersistsAdapterOptions()
        {
            var previousScheduler = MotionScheduler.DefaultScheduler;
            MotionScheduler.DefaultScheduler = MotionScheduler.Update;
            var value = -1f;
            var motion = default(MotionHandle);

            try
            {
                motion = LMotion.Create<float, CountingOptions, CountingAdapter>(0f, 1f, 1f)
                    .Bind(x => value = x);
                Assert.That(value, Is.EqualTo(0f));
                motion.Time = 0.25;
                Assert.That(value, Is.EqualTo(1f));
            }
            finally
            {
                motion.TryCancel();
                MotionScheduler.DefaultScheduler = previousScheduler;
            }
        }

        sealed class ForwardingScheduler : IMotionScheduler
        {
            readonly IMotionScheduler scheduler;

            public ForwardingScheduler(IMotionScheduler scheduler)
            {
                this.scheduler = scheduler;
            }

            public MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
                where TValue : unmanaged
                where TOptions : unmanaged, IMotionOptions
                where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
            {
                return scheduler.Schedule(ref builder);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Test_RetryWithNullBindingClearsFailedAction(bool forward)
        {
            var dispatcher = new ManualMotionDispatcher();
            var scheduler = forward ? new ForwardingScheduler(dispatcher.Scheduler) : dispatcher.Scheduler;
            var builder = LMotion.Create(0f, 1f, 1f).WithScheduler(scheduler);

            try
            {
                Assert.Throws<InvalidOperationException>(() => builder.Bind(_ => throw new InvalidOperationException()));
                var motion = builder.Bind((Action<float>)null);
                Assert.That(motion.IsActive(), Is.True);
            }
            finally
            {
                builder.Dispose();
                dispatcher.Reset();
            }
        }

        [Test]
        public void Test_ImmediateBindKeepsInitialEase()
        {
            var dispatcher = new ManualMotionDispatcher();
            var curve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
            var builder = LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler);
            var value = -1f;
            var motion = builder.Bind(x =>
            {
                value = x;
                if (x == 0f) builder.WithEase(curve);
            });

            try
            {
                Assert.That(MotionManager.GetDataRef(motion).Parameters.Ease, Is.EqualTo(Ease.Linear));
                dispatcher.Update(0.25);
                Assert.That(value, Is.EqualTo(0.25f));
            }
            finally
            {
                dispatcher.Reset();
            }
        }

        struct MutatingThrowingAdapter : IMotionAdapter<float, NoOptions>
        {
            public float Evaluate(ref float startValue, ref float endValue, ref NoOptions options, in MotionEvaluationContext context)
            {
                startValue += 5f;
                throw new InvalidOperationException();
            }
        }

        [Test]
        public void Test_FailedImmediateEvaluationKeepsBuilderValues()
        {
            var dispatcher = new ManualMotionDispatcher();
            var builder = LMotion.Create<float, NoOptions, MutatingThrowingAdapter>(1f, 2f, 1f)
                .WithScheduler(dispatcher.Scheduler);

            try
            {
                Assert.Throws<InvalidOperationException>(() => builder.Bind(_ => { }));
                Assert.That(builder.ToMotionSettings().StartValue, Is.EqualTo(1f));
            }
            finally
            {
                builder.Dispose();
                dispatcher.Reset();
            }
        }

        [Test]
        public void Test_RetryingBindWithFewerStatesDoesNotKeepOldReferences()
        {
            var dispatcher = new ManualMotionDispatcher();
            var builder = LMotion.Create(0f, 1f, 1f).WithScheduler(new ForwardingScheduler(dispatcher.Scheduler));
            var state = new object();

            try
            {
                Assert.Throws<InvalidOperationException>(() => builder.Bind(state, state, state,
                    (_, _, _, _) => throw new InvalidOperationException()));
                var handle = builder.Bind(_ => { });
                ref var data = ref MotionManager.GetManagedDataRef(handle);

                Assert.That(data.State0, Is.Null);
                Assert.That(data.State1, Is.Null);
                Assert.That(data.State2, Is.Null);
            }
            finally
            {
                builder.Dispose();
                dispatcher.Reset();
            }
        }

        [Test]
        public void Test_ImmediateBindKeepsCurveKeysEvenWhenCallbackRewindsStorage()
        {
            var dispatcher = new ManualMotionDispatcher();
            var curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
            var first = true;
            var value = -1f;
            var handle = LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler).WithEase(curve).Bind(x =>
            {
                value = x;
                if (!first) return;
                first = false;
                dispatcher.Reset();
                curve.keys = AnimationCurve.Constant(0f, 1f, 1f).keys;
            });

            Assert.That(value, Is.Zero);
            handle.Time = 0.5;
            Assert.That(value, Is.EqualTo(0.5f).Within(0.00001f));
            dispatcher.Reset();
        }

        [Test]
        public void Test_ImmediateBindCanCreateAnotherMotionInTheSameStorage()
        {
            var dispatcher = new ManualMotionDispatcher();
            float outer = -1f, nested = -1f;
            var handle = LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler).Bind(x =>
            {
                outer = x;
                if (x == 0f)
                    LMotion.Create(10f, 20f, 1f).WithScheduler(dispatcher.Scheduler).Bind(y => nested = y);
            });

            dispatcher.Update(0.5);
            Assert.That(handle.IsActive(), Is.True);
            Assert.That(outer, Is.EqualTo(0.5f));
            Assert.That(nested, Is.EqualTo(15f));
            dispatcher.Reset();
        }

        [Test]
        public void Test_ImmediateBind()
        {
            var value = 0f;

            var motion = LMotion.Create(1f, 0f, 1f)
                .WithImmediateBind(false)
                .Bind(x => value = x);

            motion.Cancel();

            Assert.That(value, Is.EqualTo(0f));

            value = 0f;

            motion = LMotion.Create(1f, 0f, 1f)
                .WithImmediateBind()
                .Bind(x => value = x);

            motion.Cancel();

            Assert.That(value, Is.EqualTo(1f));
        }

        [Test]
        public void Test_ImmediateBind_AnimationCurve()
        {
            var curve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);

            var value = 0f;
            var motion = LMotion.Create(0f, 1f, 1f)
                .WithEase(curve)
                .WithImmediateBind()
                .Bind(x => value = x);

            motion.Cancel();

            Assert.That(value, Is.EqualTo(1f));
        }
    }
}

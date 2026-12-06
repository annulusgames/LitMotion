using NUnit.Framework;
using UnityEngine.TestTools.Utils;

namespace LitMotion.Tests.Runtime
{
    public class ManualMotionDispatcherTests
    {
        [Test]
        public void Test_Update()
        {
            var dispatcher = new ManualMotionDispatcher();

            var x = 0f;
            var isCompleted = false;
            LMotion.Create(0f, 10f, 1f)
                .WithScheduler(dispatcher.Scheduler)
                .WithOnComplete(() => isCompleted = true)
                .Bind(v => x = v);

            dispatcher.Update(0.5);
            Assert.That(x, Is.EqualTo(5f).Using(FloatEqualityComparer.Instance));
            dispatcher.Update(0.5);
            Assert.That(x, Is.EqualTo(10f).Using(FloatEqualityComparer.Instance));
            Assert.That(isCompleted, Is.True);
        }

        [Test]
        public void Test_UpdateAfterStorageBecomesEmpty()
        {
            var dispatcher = new ManualMotionDispatcher();
            var handle = LMotion.Create(0f, 1f, 1f)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(_ => { });

            dispatcher.Update(1.0);
            dispatcher.Update(1.0);
            Assert.That(handle.IsActive(), Is.False);
            dispatcher.Update(10.0);

            var value = 0f;
            LMotion.Create(0f, 10f, 1f)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(x => value = x);

            dispatcher.Update(0.5);
            Assert.That(value, Is.EqualTo(5f).Using(FloatEqualityComparer.Instance));
        }

        [Test]
        public void Test_UpdateClearsCompletedIndicesBetweenStorages()
        {
            var dispatcher = new ManualMotionDispatcher();
            var canceled = LMotion.Create(0f, 1f, 1f)
                .WithScheduler(dispatcher.Scheduler)
                .RunWithoutBinding();
            canceled.Cancel();

            var handles = new MotionHandle[17];
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = LMotion.Create(0d, 1d, 1f)
                    .WithScheduler(dispatcher.Scheduler)
                    .RunWithoutBinding();
            }

            dispatcher.Update(0.5);

            foreach (var handle in handles)
            {
                Assert.That(handle.IsActive(), Is.True);
            }
        }

        [Test]
        public void Test_GrowingAndRemovingMotionsKeepsValuesAndOptionsWithHandle()
        {
            var dispatcher = new ManualMotionDispatcher();
            var handles = new MotionHandle[40];
            var values = new int[handles.Length];
            for (int i = 0; i < handles.Length; i++)
            {
                int index = i;
                var rounding = i % 2 == 0 ? RoundingMode.ToNegativeInfinity : RoundingMode.ToPositiveInfinity;
                handles[i] = LMotion.Create(i, i * 2 + 2, 1f)
                    .WithRoundingMode(rounding)
                    .WithScheduler(dispatcher.Scheduler)
                    .Bind(value => values[index] = value);
            }

            handles[0].Cancel();
            dispatcher.Update(0.5);
            Assert.That(handles[0].IsValid(), Is.False);
            Assert.That(values[39], Is.EqualTo(60));
            dispatcher.Update(0.25);
            Assert.That(values[39], Is.EqualTo(70));

            handles[39].Time = 0.25;
            Assert.That(values[39], Is.EqualTo(50));
            handles[39].Complete();
            Assert.That(values[39], Is.EqualTo(80));
            dispatcher.Reset();
        }

        [Test]
        public void Test_Time()
        {
            var dispatcher = new ManualMotionDispatcher();

            var x = 0f;
            var handle = LMotion.Create(0f, 10f, 1f)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(v => x = v)
                .Preserve();

            dispatcher.Update(1.0);
            Assert.That(x, Is.EqualTo(10f).Using(FloatEqualityComparer.Instance));
            dispatcher.Time = 0;
            Assert.That(x, Is.EqualTo(0f).Using(FloatEqualityComparer.Instance));

            handle.Cancel();
        }
    }
}

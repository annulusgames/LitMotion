using LitMotion.Extensions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Utils;

namespace LitMotion.Tests.Runtime
{
    public class ManualMotionDispatcherTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void Test_TransformBinding(bool immediateBind)
        {
            var dispatcher = new ManualMotionDispatcher();
            var target = new GameObject();
            try
            {
                var start = Vector3.one;
                var end = Vector3.one * 3f;
                var handle = LMotion.Create(start, end, 1f)
                    .WithScheduler(dispatcher.Scheduler)
                    .WithImmediateBind(immediateBind)
                    .BindToPosition(target.transform);

                Assert.That(target.transform.position, Is.EqualTo(immediateBind ? start : Vector3.zero));
                dispatcher.Update(0.5);
                Assert.That(target.transform.position, Is.EqualTo(Vector3.one * 2f));
                handle.Complete();
                Assert.That(target.transform.position, Is.EqualTo(end));
            }
            finally
            {
                dispatcher.Reset();
                Object.DestroyImmediate(target);
            }
        }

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

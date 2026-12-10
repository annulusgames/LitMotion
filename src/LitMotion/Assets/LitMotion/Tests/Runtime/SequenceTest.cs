using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LitMotion.Tests.Runtime
{
    public class SequenceTest
    {
        readonly ManualMotionDispatcher dispatcher = new();

        [TearDown]
        public void ResetDispatcher()
        {
            dispatcher.Reset();
        }

        struct CountingAdapter : IMotionAdapter<float, NoOptions>
        {
            public float Evaluate(ref float startValue, ref float endValue, ref NoOptions options, in MotionEvaluationContext context)
            {
                return ++startValue;
            }
        }

        [UnityTest]
        public IEnumerator Test_Append()
        {
            var x = 0f;
            var y = 0f;

            LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => x = v))
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => y = v))
                .Run();

            yield return new WaitForSeconds(0.21f);
            Assert.That(x, Is.EqualTo(1f));
            yield return new WaitForSeconds(0.21f);
            Assert.That(y, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator Test_Join()
        {
            var x = 0f;
            var y = 0f;

            LSequence.Create()
                .Join(LMotion.Create(0f, 1f, 0.2f).Bind(v => x = v))
                .Join(LMotion.Create(0f, 1f, 0.2f).Bind(v => y = v))
                .Run();

            yield return new WaitForSeconds(0.21f);
            Assert.That(x, Is.EqualTo(1f));
            Assert.That(y, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator Test_Insert()
        {
            var x = 0f;
            var y = 0f;

            LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => x = v))
                .Insert(0.1f, LMotion.Create(0f, 1f, 0.2f).Bind(v => y = v))
                .Run();

            yield return new WaitForSeconds(0.21f);
            Assert.That(x, Is.EqualTo(1f));
            yield return new WaitForSeconds(0.11f);
            Assert.That(y, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator Test_AppendInterval()
        {
            var x = 0f;

            LSequence.Create()
                .AppendInterval(0.2f)
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => x = v))
                .Run();

            yield return new WaitForSeconds(0.19f);
            Assert.That(x, Is.EqualTo(0f));
            yield return new WaitForSeconds(0.22f);
            Assert.That(x, Is.EqualTo(1f));
        }

        [UnityTest]
        public IEnumerator Test_Nested_Sequence()
        {
            var x = 0f;
            var y = 0f;

            var sequence1 = LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => x = v))
                .Append(LMotion.Create(1f, 0f, 0.2f).Bind(v => x = v))
                .Run();

            var sequence2 = LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 0.2f).Bind(v => y = v))
                .Append(LMotion.Create(1f, 0f, 0.2f).Bind(v => y = v))
                .Run();

            var handle = LSequence.Create()
                .Append(sequence1)
                .Append(sequence2)
                .Run();

            yield return new WaitForSeconds(0.2f);
            Assert.That(x, Is.GreaterThan(0.9f));
            Assert.That(y, Is.EqualTo(0f));
            yield return new WaitForSeconds(0.2f);
            Assert.That(x, Is.EqualTo(0f));
            Assert.That(y, Is.LessThan(0.1f));
            yield return new WaitForSeconds(0.2f);
            Assert.That(x, Is.EqualTo(0f));
            Assert.That(y, Is.GreaterThan(0.9f));
            yield return new WaitForSeconds(0.2f);
            Assert.That(x, Is.EqualTo(0f));
            Assert.That(y, Is.EqualTo(0f));
        }

        [Test]
        public void Test_SeekRewindsChildBeforeItsDelay()
        {
            var value = 0f;
            var child = LMotion.Create(0f, 4f, 1f)
                .WithDelay(0.5f)
                .Bind(x => value = x);
            var sequence = LSequence.Create()
                .AppendInterval(1f)
                .Append(child)
                .Run()
                .Preserve();

            try
            {
                sequence.Time = 2.5;
                Assert.That(value, Is.EqualTo(4f));

                sequence.Time = 1.25;
                Assert.That(value, Is.EqualTo(0f));

                sequence.Time = 2.0;
                Assert.That(value, Is.EqualTo(2f));
            }
            finally
            {
                sequence.Cancel();
            }
        }

        [Test]
        public void Test_SeekRewindsNestedSequenceBeforeItsStart()
        {
            var value = 0f;
            var nested = LSequence.Create()
                .Append(LMotion.Create(0f, 4f, 1f).Bind(x => value = x))
                .Run();
            var sequence = LSequence.Create()
                .AppendInterval(1f)
                .Append(nested)
                .Run()
                .Preserve();

            try
            {
                sequence.Time = 2.0;
                Assert.That(value, Is.EqualTo(4f));

                sequence.Time = 0.5;
                Assert.That(value, Is.EqualTo(0f));

                sequence.Time = 1.5;
                Assert.That(value, Is.EqualTo(2f));
            }
            finally
            {
                sequence.Cancel();
            }
        }

        [Test]
        public void Test_SeekAppliesNextChildAtItsStart()
        {
            var value = 0f;
            var sequence = LSequence.Create()
                .Append(LMotion.Create(0f, 4f, 1f).Bind(x => value = x))
                .Append(LMotion.Create(8f, 12f, 1f).Bind(x => value = x))
                .Run()
                .Preserve();

            try
            {
                sequence.Time = 2.0;
                Assert.That(value, Is.EqualTo(12f));

                sequence.Time = 1.0;
                Assert.That(value, Is.EqualTo(8f));

                sequence.Time = 0.5;
                Assert.That(value, Is.EqualTo(2f));
            }
            finally
            {
                sequence.Cancel();
            }
        }

        [Test]
        public void Test_SeekIntoChildDelayKeepsPreviousTrackValue()
        {
            var value = -1f;
            var first = LMotion.Create(0f, 4f, 1f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            var second = LMotion.Create(8f, 12f, 1f)
                .WithDelay(0.5f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            var sequence = LSequence.Create().Append(first).Append(second)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            sequence.Time = 2.0;
            Assert.That(value, Is.EqualTo(10f));
            sequence.Time = 1.25;
            Assert.That(value, Is.EqualTo(4f));
            sequence.Time = 1.5;
            Assert.That(value, Is.EqualTo(8f));
            sequence.Cancel();
        }

        [Test]
        public void Test_SeekResolvesExactBoundaryAndEqualStartsInInsertionOrder()
        {
            var builder = LSequence.Create();
            var value = -1f;
            var writes = 0;
            for (int i = 0; i < 40; i++)
            {
                builder.Insert(1f, LMotion.Create((float)i, i + 1f, 1f)
                    .WithDelay(0)
                    .WithImmediateBind(false)
                    .WithScheduler(dispatcher.Scheduler)
                    .Bind(x => { value = x; writes++; }));
            }
            var sequence = builder.WithScheduler(dispatcher.Scheduler).Run().Preserve();
            sequence.Time = 1.0 - 1e-10;
            Assert.That(writes, Is.Zero);
            sequence.Time = 1.0;
            Assert.That(writes, Is.EqualTo(40));
            Assert.That(value, Is.EqualTo(39f));
            sequence.Cancel();
        }

        [TestCase(LoopType.Restart, 10f)]
        [TestCase(LoopType.Flip, 0f)]
        [TestCase(LoopType.Yoyo, 0f)]
        [TestCase(LoopType.Incremental, 20f)]
        public void Test_SeekIntoRepeatDelayRestoresPreviousLoopEnd(LoopType loop, float expected)
        {
            var value = -1f;
            var loopCount = 0;
            var completeCount = 0;
            var child = LMotion.Create(0f, 10f, 1f)
                .WithDelay(0.5f, DelayType.EveryLoop)
                .WithLoops(3, loop)
                .WithOnLoopComplete(n => loopCount = n)
                .WithOnComplete(() => completeCount++)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(x => value = x);
            var sequence = LSequence.Create().Append(child)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();

            dispatcher.Time = 3.25;
            Assert.That(value, Is.EqualTo(expected));
            Assert.That(loopCount, Is.EqualTo(2));
            sequence.Time = 4.5;
            Assert.That(completeCount, Is.EqualTo(1));
            sequence.Time = 3.25;
            Assert.That(value, Is.EqualTo(expected));
            Assert.That(completeCount, Is.EqualTo(1));
            sequence.Time = 4.5;
            Assert.That(completeCount, Is.EqualTo(2));
            sequence.Cancel();
        }

        [Test]
        public void Test_ZeroDurationChildCompletesAtItsStart()
        {
            var value = -1f;
            var completed = 0;
            var child = LMotion.Create(2f, 4f, 0f)
                .WithImmediateBind(false)
                .WithOnComplete(() => completed++)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(x => value = x);
            var sequence = LSequence.Create().AppendInterval(1f).Append(child)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            sequence.Time = 1;
            Assert.That(value, Is.EqualTo(4f));
            Assert.That(completed, Is.EqualTo(1));
            sequence.Time = 0.5;
            Assert.That(value, Is.EqualTo(2f));
            sequence.Time = 1;
            Assert.That(completed, Is.EqualTo(2));
            sequence.Cancel();
        }

        [Test]
        public void Test_SeekMatchesAnalyticTimeline()
        {
            const int count = 48;
            var builder = LSequence.Create();
            var values = new float[count];
            for (int i = 0; i < count; i++)
            {
                int index = i;
                builder.Insert((i % 9) * 0.125f, LMotion.Create(0f, 1f, 0.25f + (i % 7) * 0.125f)
                    .WithDelay((i % 4) * 0.125f)
                    .WithScheduler(dispatcher.Scheduler).Bind(x => values[index] = x));
            }

            var sequence = builder.WithScheduler(dispatcher.Scheduler).Run().Preserve();
            var random = new System.Random(451);
            for (int sample = 0; sample < 128; sample++)
            {
                double time = random.Next(0, 36) * 0.0625;
                sequence.Time = time;
                for (int i = 0; i < count; i++)
                {
                    double start = ((i % 9) + (i % 4)) * 0.125;
                    double duration = 0.25 + (i % 7) * 0.125;
                    var expected = (float)Math.Min(Math.Max((time - start) / duration, 0), 1);
                    Assert.That(values[i], Is.EqualTo(expected).Within(1e-6f), $"Child {i} at {time}");
                }
            }
            sequence.Cancel();
        }

        [Test]
        public void Test_ReentrantSeekKeepsNewestPosition()
        {
            var sequence = default(MotionHandle);
            var value = -1f;
            var first = LMotion.Create(0f, 1f, 1f)
                .WithImmediateBind(false)
                .WithScheduler(dispatcher.Scheduler).Bind(x =>
                {
                    if (x > 0.5f) sequence.Time = 0.25;
                });
            var second = LMotion.Create(0f, 1f, 1f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            sequence = LSequence.Create().Append(first).Join(second)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            sequence.Time = 0.75;
            Assert.That(sequence.Time, Is.EqualTo(0.25));
            Assert.That(value, Is.EqualTo(0.25f));
            sequence.Cancel();
        }

        [Test]
        public void Test_SeekEvaluatesCustomAdapterDuringSkippedDelay()
        {
            var value = -1f;
            var child = LMotion.Create<float, NoOptions, CountingAdapter>(0f, 1f, 1f)
                .WithDelay(0.5f)
                .WithImmediateBind(false)
                .WithScheduler(dispatcher.Scheduler)
                .Bind(x => value = x);
            var sequence = LSequence.Create().Append(child)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            sequence.Time = 0.25;
            Assert.That(value, Is.EqualTo(-1f));
            sequence.Time = 0.5;
            Assert.That(value, Is.EqualTo(2f));
            sequence.Cancel();
        }

        [Test]
        public void Test_SeekRewindsSequenceBeforeItsOwnDelay()
        {
            var value = -1f;
            var child = LMotion.Create(0f, 2f, 2f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            var sequence = LSequence.Create().Append(child)
                .WithScheduler(dispatcher.Scheduler)
                .WithDelay(0.5f)
                .Run()
                .Preserve();
            sequence.Time = 1.5;
            Assert.That(value, Is.EqualTo(1f));
            sequence.Time = 0.25;
            Assert.That(value, Is.EqualTo(0f));
            sequence.Cancel();
        }

        [Test]
        public void Test_SeekRespectsSequenceEasing()
        {
            var value = -1f;
            var child = LMotion.Create(0f, 2f, 2f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            var sequence = LSequence.Create().Append(child)
                .WithScheduler(dispatcher.Scheduler)
                .WithEase(Ease.InQuad)
                .Run()
                .Preserve();
            sequence.Time = 1.0;
            Assert.That(value, Is.EqualTo(0.5f));
            sequence.Time = 2.0;
            Assert.That(value, Is.EqualTo(2f));
            sequence.Time = 0.5;
            Assert.That(value, Is.EqualTo(0.125f));
            sequence.Cancel();
        }

        [Test]
        public void Test_CancelDuringSeekStopsRemainingWrites()
        {
            var sequence = default(MotionHandle);
            var writes = 0;
            var first = LMotion.Create(0f, 1f, 1f)
                .WithImmediateBind(false)
                .WithScheduler(dispatcher.Scheduler).Bind(_ => sequence.Cancel());
            var second = LMotion.Create(0f, 1f, 1f)
                .WithImmediateBind(false)
                .WithScheduler(dispatcher.Scheduler).Bind(_ => writes++);
            sequence = LSequence.Create().Append(first).Join(second)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            sequence.Time = 0.5;
            Assert.That(sequence.IsActive(), Is.False);
            Assert.That(writes, Is.Zero);
        }

        [Test]
        public void Test_SeekSkipsChildCanceledBySetterError()
        {
            var value = -1f;
            var first = LMotion.Create(0f, 1f, 1f)
                .WithImmediateBind(false)
                .WithCancelOnError()
                .WithScheduler(dispatcher.Scheduler)
                .Bind(_ => throw new Exception("Sequence setter failed"));
            var second = LMotion.Create(0f, 1f, 1f)
                .WithScheduler(dispatcher.Scheduler).Bind(x => value = x);
            var sequence = LSequence.Create().Append(first).Join(second)
                .WithScheduler(dispatcher.Scheduler)
                .Run()
                .Preserve();
            LogAssert.Expect(LogType.Exception, "Exception: Sequence setter failed");
            sequence.Time = 0.25;
            dispatcher.Update(0);
            Assert.That(first.IsValid(), Is.False);
            sequence.Time = 0.75;
            Assert.That(value, Is.EqualTo(0.75f));
            sequence.Cancel();
        }

        [Test]
        public void Test_SequenceSettingsAndCallbacks()
        {
            var value = 0f;
            var completedLoop = 0;
            var completed = 0;
            var canceled = 0;
            var child = LMotion.Create(0f, 1f, 1f).Bind(x => value = x);

            var sequence = LSequence.Create()
                .Append(child)
                .WithEase(AnimationCurve.Linear(0f, 0f, 1f, 0.5f))
                .WithLoops(2, LoopType.Yoyo)
                .WithScheduler(dispatcher.Scheduler)
                .WithOnLoopComplete(loop => completedLoop = loop)
                .WithOnComplete(() => completed++)
                .WithOnComplete(() => completed++)
                .WithOnCancel(() => canceled++)
                .Run();

            sequence.Time = 0.5;
            Assert.That(value, Is.EqualTo(0.25f).Within(0.0001f));
            sequence.Time = 1.5;
            Assert.That(completedLoop, Is.EqualTo(1));
            sequence.Time = 2;
            Assert.That(completed, Is.EqualTo(2));
            Assert.That(canceled, Is.Zero);
        }

        [Test]
        public void Test_Complete()
        {
            var flag1 = false;
            var flag2 = false;
            var x = 0f;
            var y = 0f;

            var handle = LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 1f)
                    .WithOnComplete(() => flag1 = true)
                    .Bind(v => x = v))
                .Append(LMotion.Create(0f, 1f, 1f)
                    .WithOnComplete(() => flag2 = true)
                    .Bind(v => y = v))
                .Run();

            handle.Complete();

            Assert.IsTrue(flag1);
            Assert.IsTrue(flag2);
            Assert.That(x, Is.EqualTo(1f));
            Assert.That(y, Is.EqualTo(1f));
        }

        [Test]
        public void Test_Cancel()
        {
            var flag1 = false;
            var flag2 = false;
            var sequenceCanceled = false;

            var handle = LSequence.Create()
                .Append(LMotion.Create(0f, 1f, 1f)
                    .WithOnCancel(() => flag1 = true)
                    .RunWithoutBinding())
                .Append(LMotion.Create(0f, 1f, 1f)
                    .WithOnCancel(() => flag2 = true)
                    .RunWithoutBinding())
                .WithOnCancel(() => sequenceCanceled = flag1 && flag2)
                .Run();

            handle.Cancel();

            Assert.IsTrue(flag1);
            Assert.IsTrue(flag2);
            Assert.IsTrue(sequenceCanceled);
        }


        [UnityTest]
        public IEnumerator Test_Error_AppendRunningMotion()
        {
            var handle = LMotion.Create(0f, 1f, 10f).RunWithoutBinding();
            yield return null;

            Assert.Throws<ArgumentException>(() =>
            {
                LSequence.Create()
                    .Append(handle)
                    .Run();
            }, "Cannot add a running motion to a sequence.");
        }

        [Test]
        public void Test_Error_UseMotionHandleInSequence()
        {
            var handle = LMotion.Create(0f, 1f, 10f).RunWithoutBinding();
            LSequence.Create()
                .Append(handle)
                .Run();

            Assert.Throws<InvalidOperationException>(() =>
            {
                handle.Complete();
            }, "Cannot access the motion in sequence.");

            Assert.Throws<InvalidOperationException>(() =>
            {
                handle.Cancel();
            }, "Cannot access the motion in sequence.");

            Assert.Throws<InvalidOperationException>(() =>
            {
                handle.Time = 0;
            }, "Cannot access the motion in sequence.");
        }
    }
}

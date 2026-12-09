using LitMotion.Adapters;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Utils;

namespace LitMotion.Tests.Runtime
{
    public class ManualMotionDispatcherTests
    {
        [TestCase(1)]
        [TestCase(1024)]
        [TestCase(1025)]
        public void Test_Update(int count)
        {
            var dispatcher = new ManualMotionDispatcher();

            var x = 0f;
            var completedCount = 0;
            for (int i = 0; i < count; i++)
            {
                LMotion.Create(0f, 10f, 1f)
                    .WithScheduler(dispatcher.Scheduler)
                    .WithOnComplete(() => completedCount++)
                    .Bind(v => x = v);
            }

            dispatcher.Update(0.5);
            Assert.That(x, Is.EqualTo(5f).Using(FloatEqualityComparer.Instance));
            dispatcher.Update(0.5);
            Assert.That(x, Is.EqualTo(10f).Using(FloatEqualityComparer.Instance));
            Assert.That(completedCount, Is.EqualTo(count));
            dispatcher.Reset();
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
        public void Test_ReusingColdDataClearsPreviousStatesAndCallbacks()
        {
            var dispatcher = new ManualMotionDispatcher();
            var storage = dispatcher.GetOrCreateRunner<float, NoOptions, FloatMotionAdapter>().Storage;
            var scheduler = dispatcher.Scheduler;
            var growOnUpdate = false;
            var first = LMotion.Create(0f, 1f, 1f).WithScheduler(scheduler).WithImmediateBind(false).Bind(_ =>
            {
                if (growOnUpdate) dispatcher.EnsureStorageCapacity<float, NoOptions, FloatMotionAdapter>(64);
            });
            Assert.That(storage.ColdDataArray, Is.Null);
            Assert.That(storage.ExtraBindingStates, Is.Null);

            var state0 = new object();
            var state1 = new object();
            var oldCompletions = 0;
            var old = LMotion.Create(0f, 1f, 1f).WithScheduler(scheduler).WithOnComplete(() => oldCompletions++)
                .Bind(state0, state1, new object(), (_, _, _, _) => { });
            var coldIndex = MotionManager.GetManagedDataRef(old).ColdDataIndex;
            old.Cancel();
            dispatcher.Update(0);

            object observed = null;
            var next = LMotion.Create(0f, 1f, 1f).WithScheduler(scheduler).WithOnCancel(() => { })
                .WithImmediateBind(false).Bind(state0, state1, (_, _, state) => observed = state);
            Assert.That(MotionManager.GetManagedDataRef(next).ColdDataIndex, Is.EqualTo(coldIndex));
            Assert.That(MotionManager.TryGetColdData(next, out var cold), Is.True);
            Assert.That(cold.OnCompleteAction, Is.Null);
            Assert.That(MotionManager.GetDebugInfo(next).ExtraBindingStates.State2, Is.Null);
            growOnUpdate = true;
            dispatcher.Update(0.25);
            Assert.That(observed, Is.SameAs(state1));

            observed = null;
            first.Cancel();
            dispatcher.Update(0.25);
            Assert.That(observed, Is.SameAs(state1));
            Assert.That(oldCompletions, Is.Zero);
            dispatcher.Reset();
        }

        [Test]
        public void Test_CompleteDiscardsCallbacksAfterBindingResetsStorage()
        {
            var dispatcher = new ManualMotionDispatcher();
            var completions = 0;
            var handle = LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false)
                .WithOnComplete(() => completions++)
                .Bind(_ => dispatcher.Reset());

            handle.Complete();

            Assert.That(completions, Is.Zero);
            Assert.That(handle.IsValid(), Is.False);
        }

        [Test]
        public void Test_UpdateOutputShrinksWithAPlayingMotionAndGrowsAgain()
        {
            var dispatcher = new ManualMotionDispatcher();
            var storage = dispatcher.GetOrCreateRunner<float, NoOptions, FloatMotionAdapter>().Storage;
            float value = 0;
            LMotion.Create(0f, 10f, 10f).WithScheduler(dispatcher.Scheduler)
                .WithEase(AnimationCurve.Linear(0f, 0f, 1f, 0.5f)).Bind(x => value = x);
            for (int i = 0; i < 32; i++)
                LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();

            dispatcher.Update(1);
            Assert.That(storage.GetUpdateOutput(33).Length, Is.GreaterThanOrEqualTo(33));
            dispatcher.Update(0);
            dispatcher.Update(0);
            Assert.That(storage.Count, Is.EqualTo(1));
            Assert.That(storage.GetUpdateOutput(1).Length, Is.EqualTo(1));

            for (int i = 0; i < 32; i++)
                LMotion.Create(0f, 1f, 10f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();
            dispatcher.Update(1);
            Assert.That(storage.GetUpdateOutput(33).Length, Is.GreaterThanOrEqualTo(33));
            Assert.That(value, Is.EqualTo(1f).Within(0.00001f));
            dispatcher.Reset();
        }

        [Test]
        public void Test_BatchedUpdateDoesNotPublishSupersededOutput()
        {
            var dispatcher = new ManualMotionDispatcher();
            MotionHandle seek = default;
            MotionHandle complete = default;
            MotionHandle cancel = default;
            float seekValue = 0f;
            float completeValue = 0f;
            int canceledUpdates = 0;
            int completions = 0;

            LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(_ =>
                {
                    seek.Time = 0.75;
                    complete.Complete();
                    cancel.Cancel();
                });
            for (int i = 1; i < 17; i++)
                LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();

            seek = LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(x => seekValue = x.x);
            complete = LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).WithOnComplete(() => completions++).Bind(x => completeValue = x.x);
            cancel = LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(_ => canceledUpdates++);
            for (int i = 3; i < 17; i++)
                LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();

            dispatcher.Update(0.25);

            Assert.That(seekValue, Is.EqualTo(0.75f));
            Assert.That(completeValue, Is.EqualTo(1f));
            Assert.That(completions, Is.EqualTo(1));
            Assert.That(canceledUpdates, Is.Zero);
            dispatcher.Reset();
        }

        [TestCase(1, 0)]
        [TestCase(17, 0)]
        [TestCase(1, 64)]
        [TestCase(17, 64)]
        public void Test_NestedUpdateSupersedesEarlierOutput(int count, int growth)
        {
            var dispatcher = new ManualMotionDispatcher();
            bool nested = false;
            float value = 0f;
            LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(_ =>
                {
                    if (nested) return;
                    nested = true;
                    for (int i = 0; i < growth; i++)
                        LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();
                    dispatcher.Update(0.5);
                });
            LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(x => value = x.x);
            for (int i = 1; i < count; i++)
            {
                LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();
                LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();
            }

            dispatcher.Update(0.25);

            Assert.That(value, Is.EqualTo(0.75f));
            Assert.That(dispatcher.Time, Is.EqualTo(0.75));
            dispatcher.Reset();
        }

        [TestCase(-0.25, 0f, 0)]
        [TestCase(0.5, 0.4375f, 0)]
        [TestCase(1.25, 1f, 1)]
        public void Test_SingleLoopEasingWithDelay(double delta, float expected, int expectedCompletions)
        {
            var dispatcher = new ManualMotionDispatcher();
            float value = 0f;
            int completions = 0;
            LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler)
                .WithDelay(0.25f).WithEase(Ease.OutQuad)
                .WithOnComplete(() => completions++).Bind(x => value = x);

            dispatcher.Update(delta);

            Assert.That(value, Is.EqualTo(expected).Using(FloatEqualityComparer.Instance));
            Assert.That(completions, Is.EqualTo(expectedCompletions));
            dispatcher.Reset();
        }

        [Test]
        public void Test_ResetDuringBatchedUpdateDiscardsPreparedOutputs()
        {
            var dispatcher = new ManualMotionDispatcher();
            MotionHandle replacement = default;
            int staleUpdates = 0;
            float value = 0f;

            LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler)
                .WithImmediateBind(false).Bind(_ =>
                {
                    dispatcher.Reset();
                    replacement = LMotion.Create(Vector3.zero, Vector3.one, 1f)
                        .WithScheduler(dispatcher.Scheduler).WithImmediateBind(false).Bind(x => value = x.x);
                });
            for (int i = 1; i < 17; i++)
                LMotion.Create(0d, 1d, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();

            for (int i = 0; i < 17; i++)
                LMotion.Create(Vector3.zero, Vector3.one, 1f).WithScheduler(dispatcher.Scheduler)
                    .WithImmediateBind(false).Bind(_ => staleUpdates++);

            dispatcher.Update(0.25);

            Assert.That(replacement.IsValid(), Is.True);
            Assert.That(staleUpdates, Is.Zero);
            Assert.That(value, Is.Zero);
            dispatcher.Update(0.5);
            Assert.That(value, Is.EqualTo(0.5f));
            dispatcher.Reset();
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

        [TestCase(4)]
        [TestCase(1025)]
        public void Test_UpdateRemovesCompletedMotionsAfterDenseIndicesChange(int count)
        {
            var dispatcher = new ManualMotionDispatcher();
            var first = LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler).RunWithoutBinding();
            var handles = new MotionHandle[count];
            int completed = 0;
            float value = 0f;
            for (int i = 0; i < handles.Length; i++)
            {
                handles[i] = i == 1
                    ? LMotion.Create(0f, 10f, 1f).WithScheduler(dispatcher.Scheduler).Bind(x => value = x)
                    : LMotion.Create(0f, 1f, 0.25f).WithScheduler(dispatcher.Scheduler)
                        .WithOnComplete(() => completed++).RunWithoutBinding();
            }

            first.Cancel();
            dispatcher.Update(0.0);
            Assert.That(first.IsValid(), Is.False);

            dispatcher.Update(0.25);
            Assert.That(completed, Is.EqualTo(count - 1));
            Assert.That(handles[count - 1].IsValid(), Is.True);

            dispatcher.Update(0.25);
            for (int i = 0; i < handles.Length; i++)
                Assert.That(handles[i].IsValid(), Is.EqualTo(i == 1));
            Assert.That(value, Is.EqualTo(5f));
            Assert.That(completed, Is.EqualTo(count - 1));
            dispatcher.Reset();
        }

        [TestCase(16)]
        [TestCase(32)]
        public void Test_SparseSetGrowthMakesAllAllocatedSlotsAvailable(int initialCount)
        {
            var sparseSet = new SparseSetCore(32);
            for (int i = 0; i < initialCount; i++) sparseSet.Alloc(i);

            sparseSet.EnsureCapacity(33);
            Assert.That(sparseSet.Capacity, Is.EqualTo(64));

            for (int i = initialCount; i < 64; i++) sparseSet.Alloc(i);
            Assert.That(sparseSet.Capacity, Is.EqualTo(64));

            sparseSet.Alloc(64);
            Assert.That(sparseSet.Capacity, Is.EqualTo(128));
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
        public void Test_CurveAllocatorIsCreatedOnlyForCustomEase()
        {
            var dispatcher = new ManualMotionDispatcher();
            var storage = dispatcher.GetOrCreateRunner<float, NoOptions, FloatMotionAdapter>().Storage;
            Assert.That(storage.HasCurveAllocator, Is.False);

            LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler)
                .WithEase(Ease.InQuad).RunWithoutBinding();
            dispatcher.Update(0.25);
            dispatcher.Reset();
            Assert.That(storage.HasCurveAllocator, Is.False);

            var value = 0f;
            LMotion.Create(0f, 1f, 1f).WithScheduler(dispatcher.Scheduler)
                .WithEase(AnimationCurve.Linear(0f, 0f, 1f, 1f)).Bind(x => value = x);
            Assert.That(storage.HasCurveAllocator, Is.True);
            dispatcher.Update(0.5);
            Assert.That(value, Is.EqualTo(0.5f).Within(0.00001f));
            dispatcher.Reset();
        }

        [Test]
        public void Test_CustomEaseTrackingAfterRemovalAndReset()
        {
            var dispatcher = new ManualMotionDispatcher();
            var storage = dispatcher.GetOrCreateRunner<float, NoOptions, FloatMotionAdapter>().Storage;
            var curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);

            MotionHandle AddCustomMotion()
            {
                return LMotion.Create(0f, 1f, 1f)
                    .WithEase(curve)
                    .WithScheduler(dispatcher.Scheduler)
                    .RunWithoutBinding();
            }

            var first = AddCustomMotion();
            var second = AddCustomMotion();
            Assert.That(storage.HasCustomEase, Is.True);

            first.Cancel();
            dispatcher.Update(0.5);
            Assert.That(storage.HasCustomEase, Is.True);

            second.Cancel();
            dispatcher.Update(0.5);
            Assert.That(storage.HasCustomEase, Is.False);

            AddCustomMotion();
            dispatcher.Reset();
            Assert.That(storage.HasCustomEase, Is.False);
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

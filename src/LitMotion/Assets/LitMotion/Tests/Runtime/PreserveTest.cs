using System;
using LitMotion.Adapters;
using Unity.Collections;
using NUnit.Framework;

namespace LitMotion.Tests.Runtime
{
    public class PreserveTest
    {
        [Test]
        public void Test_BuilderCopiesCanBeConfiguredAndScheduledIndependently()
        {
            var dispatcher = new ManualMotionDispatcher();
            var builder = LMotion.Create(0, 10, 1f).WithScheduler(dispatcher.Scheduler);
            var copy = builder;
            copy = copy.WithRoundingMode(RoundingMode.AwayFromZero).WithLoops(2);

            try
            {
                var settings = builder.ToMotionSettings();
                Assert.That(settings.Loops, Is.EqualTo(1));
                Assert.That(settings.Options.RoundingMode, Is.EqualTo(RoundingMode.ToEven));
                Assert.That(copy.ToMotionSettings().Options.RoundingMode, Is.EqualTo(RoundingMode.AwayFromZero));

                var first = builder.RunWithoutBinding();
                var second = builder.RunWithoutBinding();
                builder.Dispose();
                Assert.Throws<InvalidOperationException>(() => builder.RunWithoutBinding());
                var third = copy.RunWithoutBinding();

                Assert.That(first.IsActive(), Is.True);
                Assert.That(second, Is.Not.EqualTo(first));
                Assert.That(third.TotalDuration, Is.EqualTo(2f));
            }
            finally
            {
                dispatcher.Reset();
            }
        }

        [Test]
        public void Test_PooledEndpointsCanBeRetriedAndStaleCopiesCannotReturnThem()
        {
            var dispatcher = new ManualMotionDispatcher();
            var from = new FixedString4096Bytes("first");
            var to = new FixedString4096Bytes("last");
            var builder = LMotion.Create<FixedString4096Bytes, StringOptions, FixedString4096BytesMotionAdapter>(
                in from, in to, 1f).WithScheduler(dispatcher.Scheduler);
            var stale = builder;

            try
            {
                Assert.Throws<InvalidOperationException>(() => builder.Bind(_ => throw new InvalidOperationException()));
                Assert.That(builder.ToMotionSettings().EndValue, Is.EqualTo(to));
                var observed = default(FixedString4096Bytes);
                var handle = builder.Bind(value => observed = value);
                Assert.That(observed, Is.EqualTo(from));
                Assert.Throws<InvalidOperationException>(() => stale.RunWithoutBinding());

                var next = LMotion.Create<FixedString4096Bytes, StringOptions, FixedString4096BytesMotionAdapter>(
                    in to, in from, 1f).WithScheduler(dispatcher.Scheduler);
                try
                {
                    stale.Dispose();
                    Assert.That(next.ToMotionSettings().StartValue, Is.EqualTo(to));
                    handle.Time = 1;
                    Assert.That(observed, Is.EqualTo(to));
                }
                finally
                {
                    next.Dispose();
                }
            }
            finally
            {
                builder.Dispose();
                dispatcher.Reset();
            }
        }
    }
}

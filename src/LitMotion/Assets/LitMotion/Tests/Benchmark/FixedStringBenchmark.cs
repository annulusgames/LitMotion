using LitMotion.Adapters;
using NUnit.Framework;
using Unity.Collections;
using Unity.PerformanceTesting;

namespace LitMotion.Tests.Benchmark
{
    public class FixedStringBenchmark
    {
        [TestCase(16)]
        [TestCase(4093)]
        [Performance]
        public void InterpolateAscii(int length)
        {
            var start = new FixedString4096Bytes(new string('a', length));
            var end = new FixedString4096Bytes(new string('b', length));
            var adapter = new FixedString4096BytesMotionAdapter();
            var options = default(StringOptions);
            var context = new MotionEvaluationContext { Progress = 0.5f };
            Measure.Method(() => adapter.Evaluate(ref start, ref end, ref options, context))
                .WarmupCount(10)
                .MeasurementCount(30)
                .IterationsPerMeasurement(1000)
                .Run();
        }

        [Test]
        public void InterpolateAsciiAtCapacity()
        {
            CheckCapacity<FixedString32Bytes, FixedString32BytesMotionAdapter>();
            CheckCapacity<FixedString64Bytes, FixedString64BytesMotionAdapter>();
            CheckCapacity<FixedString128Bytes, FixedString128BytesMotionAdapter>();
            CheckCapacity<FixedString512Bytes, FixedString512BytesMotionAdapter>();
            CheckCapacity<FixedString4096Bytes, FixedString4096BytesMotionAdapter>();
        }

        static void CheckCapacity<T, TAdapter>()
            where T : unmanaged, INativeList<byte>, IUTF8Bytes
            where TAdapter : unmanaged, IMotionAdapter<T, StringOptions>
        {
            var capacity = default(T).Capacity;
            var start = new string('a', capacity);
            var end = new string('b', capacity);
            var split = (capacity - 1) / 2;
            Check<T, TAdapter>(start, end, 0.5f, end.Substring(0, split) + start.Substring(split));
            Check<T, TAdapter>(start, "b", 0.5f, "b" + start.Substring(split));
            Check<T, TAdapter>("a", end, 0.5f, end.Substring(0, split));
            Check<T, TAdapter>(start, "", -0.1f, start);
            Check<T, TAdapter>("", end, 1.1f, end);
            Check<T, TAdapter>("", "", 0.5f, "");
        }

        [TestCase("日本語", "🚀ab", "🚀a語")]
        [TestCase("a😀c", "XYZ", "XYc")]
        [TestCase("abc", "éñö", "éñc")]
        public void InterpolateUtf8(string start, string end, string expected)
        {
            Check<FixedString32Bytes, FixedString32BytesMotionAdapter>(start, end, 0.5f, expected);
        }

        static void Check<T, TAdapter>(string start, string end, float progress, string expected)
            where T : unmanaged, INativeList<byte>, IUTF8Bytes
            where TAdapter : unmanaged, IMotionAdapter<T, StringOptions>
        {
            var startValue = default(T);
            var endValue = default(T);
            startValue.CopyFrom(start);
            endValue.CopyFrom(end);
            var options = default(StringOptions);
            var context = new MotionEvaluationContext { Progress = progress };
            var actual = default(TAdapter).Evaluate(ref startValue, ref endValue, ref options, context);
            Assert.That(actual.ToString(), Is.EqualTo(expected));
        }
    }
}

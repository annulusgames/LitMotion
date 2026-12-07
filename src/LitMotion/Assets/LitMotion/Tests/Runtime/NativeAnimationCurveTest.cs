using System;
using LitMotion.Collections;
using NUnit.Framework;
using Unity.Collections;
using UnityEngine;
using UnityEngine.TestTools.Utils;

namespace LitMotion.Tests.Runtime
{
    public class NativeAnimationCurveTest
    {
        [Test]
        public void Test_NativeAnimationCurve_Evaluate()
        {
            var curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            using var native = new NativeAnimationCurve(curve, Allocator.Temp);
            for (int i = 0; i < 100; i++)
            {
                var t = Mathf.InverseLerp(0, 99, i);
                Assert.That(curve.Evaluate(t), Is.EqualTo(native.Evaluate(t)).Using(FloatEqualityComparer.Instance));
            }
        }

        [Test]
        public void Test_UnsafeAnimationCurve_Evaluate()
        {
            var curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            using var native = new UnsafeAnimationCurve(curve, Allocator.Temp);
            for (int i = 0; i < 100; i++)
            {
                var t = Mathf.InverseLerp(0, 99, i);
                Assert.That(curve.Evaluate(t), Is.EqualTo(native.Evaluate(t)).Using(FloatEqualityComparer.Instance));
            }
        }

        [TestCase(WeightedMode.None)]
        [TestCase(WeightedMode.Both)]
        public void Test_CurveEvaluationMatchesUnityAcrossSegments(WeightedMode weightedMode)
        {
            var keys = new[]
            {
                new Keyframe(0f, 0f, 0f, 2f),
                new Keyframe(0.19f, 0.47f, 1f, -0.25f),
                new Keyframe(0.54f, 0.35f, 0f, 1.2f),
                new Keyframe(1f, 1f, 1f, 0f)
            };
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].weightedMode = weightedMode;
                keys[i].inWeight = 0.21f;
                keys[i].outWeight = 0.48f;
            }

            var curve = new AnimationCurve(keys);
            using var native = new NativeAnimationCurve(curve, Allocator.Temp);
            using var unsafeCurve = new UnsafeAnimationCurve(curve, Allocator.Temp);

            foreach (var key in keys) AssertSample(key.time);
            for (int i = 0; i <= 256; i++) AssertSample(i / 256f);

            void AssertSample(float time)
            {
                var expected = curve.Evaluate(time);
                Assert.That(native.Evaluate(time), Is.EqualTo(expected).Within(0.00001f));
                Assert.That(unsafeCurve.Evaluate(time), Is.EqualTo(expected).Within(0.00001f));
            }
        }

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        [Test]
        public void Test_NativeAnimationCurve_Dispose()
        {
            var curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            var native = new NativeAnimationCurve(curve, Allocator.Temp);

            native.Dispose();

            try
            {
                native.Evaluate(0f);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Assert.Fail();
        }

        [Test]
        public void Test_NativeAnimationCurve_Dispose_RewindableAllocator()
        {
            var curve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
            var allocator = RewindableAllocatorFactory.CreateAllocator();
            var native = new NativeAnimationCurve(curve, allocator.Allocator.Handle);

            allocator.Allocator.Rewind();

            try
            {
                native.Evaluate(0f);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            Assert.Fail();
        }
#endif
    }
}

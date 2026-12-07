#if LITMOTION_TEST_TMP
using System.Collections;
using LitMotion.Extensions;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.TestTools;

namespace LitMotion.Tests.Runtime
{
    public class TMPMeshCacheTest
    {
        [UnityTest]
        public IEnumerator WorldTextReusesAndRefreshesBaseVertices() => CheckMeshCache(false);

        [UnityTest]
        public IEnumerator CanvasTextReusesAndRefreshesBaseVertices() => CheckMeshCache(true);

        static IEnumerator CheckMeshCache(bool ui)
        {
            if (TMP_Settings.defaultFontAsset == null) Assert.Ignore("TMP essential resources are required.");

            var root = new GameObject("TMP mesh cache test");
            var dispatcher = new ManualMotionDispatcher();
            try
            {
                TMP_Text text;
                if (ui)
                {
                    root.AddComponent<Canvas>();
                    var child = new GameObject("Text");
                    child.transform.SetParent(root.transform, false);
                    text = child.AddComponent<TextMeshProUGUI>();
                }
                else
                {
                    text = root.AddComponent<TextMeshPro>();
                }

                text.rectTransform.sizeDelta = new Vector2(5000, 1000);
                text.text = "ABC";
                text.ForceMeshUpdate();
                var originalX = text.textInfo.meshInfo[0].vertices[0].x;
                int rebuilds = 0;
                text.OnPreRenderText += _ => rebuilds++;
                var handle = LMotion.Create(0f, 4f, 1f).WithScheduler(dispatcher.Scheduler)
                    .BindToTMPCharPositionX(text, 0).Preserve();

                dispatcher.Update(0.25);
                yield return null;
                yield return null;
                AssertVertexX(text, originalX + 1);

                var before = rebuilds;
                dispatcher.Update(0.25);
                yield return null;
                yield return null;
                AssertVertexX(text, originalX + 2);
                Assert.That(rebuilds, Is.EqualTo(before));

                text.text = new string('W', 64);
                text.geometrySortingOrder = VertexSortingOrder.Reverse;
                text.OnPreRenderText += info =>
                {
                    var vertices = info.meshInfo[0].vertices;
                    for (int i = 0; i < info.meshInfo[0].vertexCount; i++)
                        vertices[i].x += 7;
                };
                text.ForceMeshUpdate();
                Assert.That(text.textInfo.characterCount, Is.EqualTo(64));
                var regeneratedX = text.textInfo.meshInfo[0].vertices[0].x;
                dispatcher.Update(0.25);
                yield return null;
                yield return null;
                AssertVertexX(text, regeneratedX + 3);

                handle.Time = 0.125;
                yield return null;
                yield return null;
                AssertVertexX(text, regeneratedX + 0.5f);
            }
            finally
            {
                dispatcher.Reset();
                Object.Destroy(root);
            }
        }

        static void AssertVertexX(TMP_Text text, float expected)
        {
            var mesh = text.textInfo.meshInfo[0];
            Assert.That(mesh.vertices[0].x, Is.EqualTo(expected).Within(0.001f));
            Assert.That(mesh.mesh.vertices[0].x, Is.EqualTo(expected).Within(0.001f));
        }
    }
}
#endif

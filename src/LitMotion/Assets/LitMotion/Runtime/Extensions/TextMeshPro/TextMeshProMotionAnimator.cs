#if LITMOTION_SUPPORT_TMP
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using TMPro;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LitMotion.Extensions
{
    public delegate void TMPCharacterMotionUpdateAction<T>(T value, int index, ref TMPMotionCharacter character);

    public struct TMPMotionCharacter
    {
        public Vector3 Position;
        public Vector3 Scale;
        public Quaternion Rotation;
        public Color Color;
    }

    /// <summary>
    /// Wrapper class for animating individual characters in TextMeshPro.
    /// </summary>
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    internal sealed partial class TextMeshProMotionAnimator
    {
#if UNITY_7000_0_OR_NEWER && UNITY_EDITOR
        // Auto statics cleanup clears the state before each Play mode,
        // so re-register the update callback here instead of on assembly load.
        [UnityEngine.OnEnteringPlayMode]
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
#endif
        static void Init()
        {
#if !UNITY_7000_0_OR_NEWER
#if UNITY_EDITOR
            var domainReloadDisabled = EditorSettings.enterPlayModeOptionsEnabled && EditorSettings.enterPlayModeOptions.HasFlag(EnterPlayModeOptions.DisableDomainReload);
            if (!domainReloadDisabled && initialized) return;
#else
            if (initialized) return;
#endif
#endif
            PlayerLoopHelper.OnUpdate += UpdateAnimators;
            initialized = true;
        }

#if UNITY_EDITOR
        [InitializeOnLoadMethod]
        static void InitEditor()
        {
            EditorApplication.update += UpdateAnimatorsEditor;
        }
#endif

        static bool initialized;
        static TextMeshProMotionAnimator rootNode;

        internal static TextMeshProMotionAnimator Get(TMP_Text text)
        {
            if (textToAnimator.TryGetValue(text, out var animator))
            {
                animator.Reset();
                animator.refCount++;
                return animator;
            }

            // get or create animator
            animator = rootNode ?? new();
            rootNode = animator.nextNode;
            animator.nextNode = null;

            // set target
            animator.target = text;
            animator.hasGeneratedMesh = false;
            animator.Reset();

            // increment ref count
            animator.refCount++;

            // add to array
            if (tail == animators.Length)
            {
                Array.Resize(ref animators, tail * 2);
            }
            animators[tail] = animator;
            tail++;

            if (textToAnimator.Count == 0)
                TMPro_EventManager.TEXT_CHANGED_EVENT.Add(OnTextChanged);
            textToAnimator.Add(text, animator);

            return animator;
        }

        internal static void Return(TextMeshProMotionAnimator animator)
        {
            animator.nextNode = rootNode;
            rootNode = animator;

            textToAnimator.Remove(animator.target);
            if (textToAnimator.Count == 0)
                TMPro_EventManager.TEXT_CHANGED_EVENT.Remove(OnTextChanged);
            animator.target = null;
        }

        static readonly Dictionary<TMP_Text, TextMeshProMotionAnimator> textToAnimator = new();
        static TextMeshProMotionAnimator[] animators = new TextMeshProMotionAnimator[8];
        static int tail;

        static void OnTextChanged(UnityEngine.Object changed)
        {
            if (changed is TMP_Text text && textToAnimator.TryGetValue(text, out var animator))
            {
                animator.hasGeneratedMesh = true;
                animator.needsVertexSnapshot = true;
            }
        }

        static void UpdateAnimators()
        {
            var j = tail - 1;

            for (int i = 0; i < animators.Length; i++)
            {
                var animator = animators[i];
                if (animator != null)
                {
                    if (!animator.TryUpdate())
                    {
                        Return(animator);
                        animators[i] = null;
                    }
                    else
                    {
                        continue;
                    }
                }

                while (i < j)
                {
                    var fromTail = animators[j];
                    if (fromTail != null)
                    {
                        if (!fromTail.TryUpdate())
                        {
                            Return(fromTail);
                            animators[j] = null;
                            j--;
                            continue;
                        }
                        else
                        {
                            animators[i] = fromTail;
                            animators[j] = null;
                            j--;
                            goto NEXT_LOOP;
                        }
                    }
                    else
                    {
                        j--;
                    }
                }

                tail = i;
                break;

            NEXT_LOOP:
                continue;
            }
        }

#if UNITY_EDITOR
        static void UpdateAnimatorsEditor()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }
            UpdateAnimators();
        }
#endif

        public TextMeshProMotionAnimator()
        {
            charInfoArray = new TMPMotionCharacter[32];
            for (int i = 0; i < charInfoArray.Length; i++)
            {
                charInfoArray[i].Color = Color.white;
                charInfoArray[i].Rotation = Quaternion.identity;
                charInfoArray[i].Scale = Vector3.one;
                charInfoArray[i].Position = Vector3.zero;
            }

            updateAction = UpdateCore;
            completeAction = CompleteCore;
        }

        TMP_Text target;
        internal readonly Action updateAction;
        internal readonly Action completeAction;
        internal TMPMotionCharacter[] charInfoArray;
        Vector3[][] originalVertices;
        bool hasGeneratedMesh;
        bool needsVertexSnapshot;
        bool isDirty;
        int refCount;

        TextMeshProMotionAnimator nextNode;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int length)
        {
            var prevLength = charInfoArray.Length;
            if (length > prevLength)
            {
                Array.Resize(ref charInfoArray, length);

                if (length > prevLength)
                {
                    for (int i = prevLength; i < length; i++)
                    {
                        charInfoArray[i].Color = new(target.color.r, target.color.g, target.color.b, target.color.a);
                        charInfoArray[i].Rotation = Quaternion.identity;
                        charInfoArray[i].Scale = Vector3.one;
                        charInfoArray[i].Position = Vector3.zero;
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update()
        {
            TryUpdate();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetDirty()
        {
            isDirty = true;
        }

        public void Reset()
        {
            for (int i = 0; i < charInfoArray.Length; i++)
            {
                charInfoArray[i].Color = new(target.color.r, target.color.g, target.color.b, target.color.a);
                charInfoArray[i].Rotation = Quaternion.identity;
                charInfoArray[i].Scale = Vector3.one;
                charInfoArray[i].Position = Vector3.zero;
            }

            isDirty = false;
        }


        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool TryUpdate()
        {
            if (target == null || refCount <= 0) return false;

            if (isDirty)
            {
                UpdateCore();
            }

            return true;
        }

        void UpdateCore()
        {
            if (target == null || !target.isActiveAndEnabled) return;

            if (!hasGeneratedMesh || target.havePropertiesChanged)
            {
                hasGeneratedMesh = false;
                target.ForceMeshUpdate();
                if (!hasGeneratedMesh) return;
            }

            var textInfo = target.textInfo;
            EnsureCapacity(textInfo.characterCount);
            if (needsVertexSnapshot)
            {
                CaptureOriginalVertices(textInfo);
                needsVertexSnapshot = false;
            }

            for (int i = 0; i < textInfo.characterCount; i++)
            {
                ref var charInfo = ref textInfo.characterInfo[i];
                if (!charInfo.isVisible) continue;

                var materialIndex = charInfo.materialReferenceIndex;
                var vertexIndex = charInfo.vertexIndex;

                ref var colors = ref textInfo.meshInfo[materialIndex].colors32;
                ref var motionCharInfo = ref charInfoArray[i];

                var charColor = motionCharInfo.Color;
                for (int n = 0; n < 4; n++)
                {
                    colors[vertexIndex + n] = charColor;
                }

                var verts = textInfo.meshInfo[materialIndex].vertices;
                var source = originalVertices[materialIndex];
                var center = (source[vertexIndex] + source[vertexIndex + 2]) * 0.5f;

                var charRotation = motionCharInfo.Rotation;
                var charScale = motionCharInfo.Scale;
                var charOffset = motionCharInfo.Position;
                for (int n = 0; n < 4; n++)
                {
                    var vert = source[vertexIndex + n];
                    var dir = vert - center;
                    verts[vertexIndex + n] = center +
                        charRotation * new Vector3(dir.x * charScale.x, dir.y * charScale.y, dir.z * charScale.z) +
                        charOffset;
                }
            }

            for (int i = 0; i < textInfo.materialCount; i++)
            {
                if (textInfo.meshInfo[i].mesh == null) continue;
                textInfo.meshInfo[i].mesh.colors32 = textInfo.meshInfo[i].colors32;
                textInfo.meshInfo[i].mesh.vertices = textInfo.meshInfo[i].vertices;
                target.UpdateGeometry(textInfo.meshInfo[i].mesh, i);
            }

            isDirty = false;
        }

        void CaptureOriginalVertices(TMP_TextInfo textInfo)
        {
            if (originalVertices == null || originalVertices.Length < textInfo.materialCount)
                Array.Resize(ref originalVertices, textInfo.materialCount);

            // Snapshot after TMP has finished sorting geometry and invoking pre-render effects.
            for (int i = 0; i < textInfo.materialCount; i++)
            {
                var vertices = textInfo.meshInfo[i].vertices;
                if (vertices == null) continue;
                if (originalVertices[i] == null || originalVertices[i].Length < vertices.Length)
                    originalVertices[i] = new Vector3[vertices.Length];
                Array.Copy(vertices, originalVertices[i], vertices.Length);
            }
        }

        void CompleteCore()
        {
            UpdateCore();
            refCount--;
        }
    }
}
#endif
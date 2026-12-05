// Unity 7 also diagnoses directives in inactive branches. Suppress only this
// legacy guard so older Unity keeps its original development-build behavior.
#pragma warning disable UAC0009
#if UNITY_7000_0_OR_NEWER
#if UNITY_ENABLE_CHECKS || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#elif DEVELOPMENT_BUILD || UNITY_EDITOR
#define LITMOTION_DEBUG
#endif
#pragma warning restore UAC0009

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace LitMotion
{
    public enum TransformBindTarget : byte
    {
        Position,
        LocalPosition,
        LocalScale,
        Rotation,
        LocalRotation
    }

    /// <summary>
    /// A structure that holds motion managed data.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    public unsafe struct ManagedMotionData
    {
        public const byte TransformStateCount = byte.MaxValue;

        public bool CancelOnError;
        public bool SkipValuesDuringDelay;
        public byte StateCount;
        public TransformBindTarget TransformTarget;
        public object State0;
        public object State1;
        public object State2;
        public object UpdateAction;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;

#if LITMOTION_DEBUG
        public string DebugName;
#endif

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateUnsafe<TValue>(in TValue value) where TValue : unmanaged
        {
            switch (StateCount)
            {
                case 0:
                    UnsafeUtility.As<object, Action<TValue>>(ref UpdateAction)?.Invoke(value);
                    break;
                case 1:
                    UnsafeUtility.As<object, Action<TValue, object>>(ref UpdateAction)?.Invoke(value, State0);
                    break;
                case 2:
                    UnsafeUtility.As<object, Action<TValue, object, object>>(ref UpdateAction)?.Invoke(value, State0, State1);
                    break;
                case 3:
                    UnsafeUtility.As<object, Action<TValue, object, object, object>>(ref UpdateAction)?.Invoke(value, State0, State1, State2);
                    break;
                case TransformStateCount:
                    UpdateTransform(TransformTarget, value);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void UpdateTransform<TValue>(TransformBindTarget target, TValue value) where TValue : unmanaged
        {
            // Only the typed Transform extensions register these bindings.
            switch (target)
            {
                case TransformBindTarget.Position:
                    UnsafeUtility.As<object, Transform>(ref State0).position = UnsafeUtility.As<TValue, Vector3>(ref value);
                    break;
                case TransformBindTarget.LocalPosition:
                    UnsafeUtility.As<object, Transform>(ref State0).localPosition = UnsafeUtility.As<TValue, Vector3>(ref value);
                    break;
                case TransformBindTarget.LocalScale:
                    UnsafeUtility.As<object, Transform>(ref State0).localScale = UnsafeUtility.As<TValue, Vector3>(ref value);
                    break;
                case TransformBindTarget.Rotation:
                    UnsafeUtility.As<object, Transform>(ref State0).rotation = UnsafeUtility.As<TValue, Quaternion>(ref value);
                    break;
                case TransformBindTarget.LocalRotation:
                    UnsafeUtility.As<object, Transform>(ref State0).localRotation = UnsafeUtility.As<TValue, Quaternion>(ref value);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnCancel()
        {
            try
            {
                OnCancelAction?.Invoke();
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnComplete()
        {
            try
            {
                OnCompleteAction?.Invoke();
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnLoopComplete(int completedLoops)
        {
            try
            {
                OnLoopCompleteAction?.Invoke(completedLoops);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }
    }
}
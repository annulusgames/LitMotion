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

namespace LitMotion
{
    /// <summary>
    /// Managed binding data used during each update.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal unsafe struct HotManagedMotionData
    {
        public object UpdateAction;
        public object State0;
        public int ColdDataIndex; // -1 if no cold data allocated
        public byte StateCount;
        public bool CancelOnError;
        public bool SkipValuesDuringDelay;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UpdateUnsafe<TValue>(in TValue value, ColdManagedMotionData[] coldArray) where TValue : unmanaged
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
                {
                    ref var cold = ref coldArray[ColdDataIndex];
                    UnsafeUtility.As<object, Action<TValue, object, object>>(ref UpdateAction)?.Invoke(value, State0, cold.State1);
                    break;
                }
                case 3:
                {
                    ref var cold = ref coldArray[ColdDataIndex];
                    UnsafeUtility.As<object, Action<TValue, object, object, object>>(ref UpdateAction)?.Invoke(value, State0, cold.State1, cold.State2);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Cold managed data allocated on demand only when callbacks, extra states, or debug names are used.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct ColdManagedMotionData
    {
        public object State1;
        public object State2;
        public Action<int> OnLoopCompleteAction;
        public Action OnCompleteAction;
        public Action OnCancelAction;
#if LITMOTION_DEBUG
        public string DebugName;
#endif
        internal int NextFree;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnCancel()
        {
            if (OnCancelAction == null) return;
            try
            {
                OnCancelAction.Invoke();
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnComplete()
        {
            if (OnCompleteAction == null) return;
            try
            {
                OnCompleteAction.Invoke();
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void InvokeOnLoopComplete(int completedLoops)
        {
            if (OnLoopCompleteAction == null) return;
            try
            {
                OnLoopCompleteAction.Invoke(completedLoops);
            }
            catch (Exception ex)
            {
                MotionDispatcher.GetUnhandledExceptionHandler()?.Invoke(ex);
            }
        }
    }
}

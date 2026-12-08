using System;
using System.Runtime.CompilerServices;
using LitMotion.Collections;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    internal static partial class MotionManager
    {
        static FastListCore<IMotionStorage> list;

        public static int MotionTypeCount { get; private set; }

        public static void Register<TValue, TOptions, TAdapter>(MotionStorage<TValue, TOptions, TAdapter> storage)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            list.Add(storage);
            MotionTypeCount++;
        }

        internal static void ReleaseUpdateBuffers()
        {
            foreach (var storage in list.AsSpan())
                storage.ReleaseUpdateBuffers();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref MotionData GetDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            return ref list[handle.StorageId].GetDataRef(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref HotManagedMotionData GetManagedDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            return ref list[handle.StorageId].GetManagedDataRef(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref ColdManagedMotionData GetOrCreateColdDataRef(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            return ref list[handle.StorageId].GetOrCreateColdDataRef(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryGetColdData(MotionHandle handle, out ColdManagedMotionData coldData, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].TryGetColdData(handle, out coldData, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MotionDebugInfo GetDebugInfo(MotionHandle handle)
        {
            CheckTypeId(handle);
            return list[handle.StorageId].GetDebugInfo(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Complete(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].Complete(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryComplete(MotionHandle handle, bool checkIsInSequence = true)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount) return false;
            return list[handle.StorageId].TryComplete(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Cancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].Cancel(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool TryCancel(MotionHandle handle, bool checkIsInSequence = true)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount) return false;
            return list[handle.StorageId].TryCancel(handle, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsValid(MotionHandle handle)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount) return false;
            return list[handle.StorageId].IsValid(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsActive(MotionHandle handle)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount) return false;
            return list[handle.StorageId].IsActive(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsPlaying(MotionHandle handle)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount) return false;
            return list[handle.StorageId].IsPlaying(handle);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void SetTime(MotionHandle handle, double time, bool checkIsInSequence = true)
        {
            CheckTypeId(handle);
            list[handle.StorageId].SetTime(handle, time, checkIsInSequence);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IMotionStorage AddToSequence(MotionHandle handle, out double motionDuration, out float initialDelay)
        {
            CheckTypeId(handle);
            var storage = list[handle.StorageId];
            storage.AddToSequence(handle, out motionDuration, out initialDelay);
            return storage;
        }

        // For MotionTracker
        public static (Type ValueType, Type OptionsType, Type AdapterType) GetMotionType(MotionHandle handle)
        {
            CheckTypeId(handle);
            var storageType = list[handle.StorageId].GetType();
            var valueType = storageType.GenericTypeArguments[0];
            var optionsType = storageType.GenericTypeArguments[1];
            var adapterType = storageType.GenericTypeArguments[2];
            return (valueType, optionsType, adapterType);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void CheckTypeId(in MotionHandle handle)
        {
            if (handle.StorageId < 0 || handle.StorageId >= MotionTypeCount)
            {
                throw new ArgumentException("Invalid type id.");
            }
        }
    }
}

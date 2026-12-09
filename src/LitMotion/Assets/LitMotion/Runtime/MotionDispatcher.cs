using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using LitMotion.Collections;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

#if UNITY_EDITOR
using UnityEditor;
#endif

namespace LitMotion
{
    /// <summary>
    /// Motion dispatcher.
    /// </summary>
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    public static partial class MotionDispatcher
    {
#if UNITY_7000_0_OR_NEWER
        [AutoStaticsCleanup]
#endif
        static partial class StorageCache<TValue, TOptions, TAdapter>
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            public static MotionStorage<TValue, TOptions, TAdapter> initialization;
            public static MotionStorage<TValue, TOptions, TAdapter> earlyUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> fixedUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> preUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> update;
            public static MotionStorage<TValue, TOptions, TAdapter> preLateUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> postLateUpdate;
            public static MotionStorage<TValue, TOptions, TAdapter> timeUpdate;

            public static MotionStorage<TValue, TOptions, TAdapter> GetOrCreate(PlayerLoopTiming playerLoopTiming)
            {
                return playerLoopTiming switch
                {
                    PlayerLoopTiming.Initialization => CreateIfNull(ref initialization),
                    PlayerLoopTiming.EarlyUpdate => CreateIfNull(ref earlyUpdate),
                    PlayerLoopTiming.FixedUpdate => CreateIfNull(ref fixedUpdate),
                    PlayerLoopTiming.PreUpdate => CreateIfNull(ref preUpdate),
                    PlayerLoopTiming.Update => CreateIfNull(ref update),
                    PlayerLoopTiming.PreLateUpdate => CreateIfNull(ref preLateUpdate),
                    PlayerLoopTiming.PostLateUpdate => CreateIfNull(ref postLateUpdate),
                    PlayerLoopTiming.TimeUpdate => CreateIfNull(ref timeUpdate),
                    _ => null,
                };
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static MotionStorage<TValue, TOptions, TAdapter> CreateIfNull(ref MotionStorage<TValue, TOptions, TAdapter> storage)
            {
                if (storage == null)
                {
                    storage = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
                    MotionManager.Register(storage);
                }
                return storage;
            }
        }

#if UNITY_7000_0_OR_NEWER
        [AutoStaticsCleanup]
#endif
        static partial class RunnerCache<TValue, TOptions, TAdapter>
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            public static UpdateRunner<TValue, TOptions, TAdapter> initialization;
            public static UpdateRunner<TValue, TOptions, TAdapter> earlyUpdate;
            public static UpdateRunner<TValue, TOptions, TAdapter> fixedUpdate;
            public static UpdateRunner<TValue, TOptions, TAdapter> preUpdate;
            public static UpdateRunner<TValue, TOptions, TAdapter> update;
            public static UpdateRunner<TValue, TOptions, TAdapter> preLateUpdate;
            public static UpdateRunner<TValue, TOptions, TAdapter> postLateUpdate;
            public static UpdateRunner<TValue, TOptions, TAdapter> timeUpdate;

            public static (UpdateRunner<TValue, TOptions, TAdapter> runner, bool isCreated) GetOrCreate(PlayerLoopTiming playerLoopTiming, MotionStorage<TValue, TOptions, TAdapter> storage)
            {
                return playerLoopTiming switch
                {
                    PlayerLoopTiming.Initialization => CreateIfNull(playerLoopTiming, ref initialization, storage),
                    PlayerLoopTiming.EarlyUpdate => CreateIfNull(playerLoopTiming, ref earlyUpdate, storage),
                    PlayerLoopTiming.FixedUpdate => CreateIfNull(playerLoopTiming, ref fixedUpdate, storage),
                    PlayerLoopTiming.PreUpdate => CreateIfNull(playerLoopTiming, ref preUpdate, storage),
                    PlayerLoopTiming.Update => CreateIfNull(playerLoopTiming, ref update, storage),
                    PlayerLoopTiming.PreLateUpdate => CreateIfNull(playerLoopTiming, ref preLateUpdate, storage),
                    PlayerLoopTiming.PostLateUpdate => CreateIfNull(playerLoopTiming, ref postLateUpdate, storage),
                    PlayerLoopTiming.TimeUpdate => CreateIfNull(playerLoopTiming, ref timeUpdate, storage),
                    _ => default,
                };
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static (UpdateRunner<TValue, TOptions, TAdapter>, bool) CreateIfNull(PlayerLoopTiming playerLoopTiming, ref UpdateRunner<TValue, TOptions, TAdapter> runner, MotionStorage<TValue, TOptions, TAdapter> storage)
            {
                if (runner == null)
                {
                    if (playerLoopTiming == PlayerLoopTiming.FixedUpdate)
                    {
                        runner = new UpdateRunner<TValue, TOptions, TAdapter>(storage, Time.fixedTimeAsDouble, Time.fixedUnscaledTimeAsDouble, Time.realtimeSinceStartupAsDouble);
                    }
                    else
                    {
                        runner = new UpdateRunner<TValue, TOptions, TAdapter>(storage, Time.timeAsDouble, Time.unscaledTimeAsDouble, Time.realtimeSinceStartupAsDouble);
                    }
                    GetRunnerList(playerLoopTiming).Add(runner);
                    return (runner, true);
                }
                return (runner, false);
            }
        }

        static FastListCore<IUpdateRunner> initializationRunners;
        static FastListCore<IUpdateRunner> earlyUpdateRunners;
        static FastListCore<IUpdateRunner> fixedUpdateRunners;
        static FastListCore<IUpdateRunner> preUpdateRunners;
        static FastListCore<IUpdateRunner> updateRunners;
        static FastListCore<IUpdateRunner> preLateUpdateRunners;
        static FastListCore<IUpdateRunner> postLateUpdateRunners;
        static FastListCore<IUpdateRunner> timeUpdateRunners;

        internal static FastListCore<IUpdateRunner> EmptyList = FastListCore<IUpdateRunner>.Empty;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ref FastListCore<IUpdateRunner> GetRunnerList(PlayerLoopTiming playerLoopTiming)
        {
            // FastListCore<T> must be passed as ref
            switch (playerLoopTiming)
            {
                default:
                    return ref EmptyList;
                case PlayerLoopTiming.Initialization:
                    return ref initializationRunners;
                case PlayerLoopTiming.EarlyUpdate:
                    return ref earlyUpdateRunners;
                case PlayerLoopTiming.FixedUpdate:
                    return ref fixedUpdateRunners;
                case PlayerLoopTiming.PreUpdate:
                    return ref preUpdateRunners;
                case PlayerLoopTiming.Update:
                    return ref updateRunners;
                case PlayerLoopTiming.PreLateUpdate:
                    return ref preLateUpdateRunners;
                case PlayerLoopTiming.PostLateUpdate:
                    return ref postLateUpdateRunners;
                case PlayerLoopTiming.TimeUpdate:
                    return ref timeUpdateRunners;
            };
        }

#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup] // Keeps a user-registered handler across Play mode transitions.
#endif
        static Action<Exception> unhandledException = DefaultUnhandledExceptionHandler;
#if UNITY_7000_0_OR_NEWER
        [NoAutoStaticsCleanup] // Immutable lookup table.
#endif
        static readonly PlayerLoopTiming[] playerLoopTimings = (PlayerLoopTiming[])Enum.GetValues(typeof(PlayerLoopTiming));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init()
        {
            Clear();
        }

        /// <summary>
        /// Set handling of unhandled exceptions.
        /// </summary>
        public static void RegisterUnhandledExceptionHandler(Action<Exception> unhandledExceptionHandler)
        {
            unhandledException = unhandledExceptionHandler;
        }

        /// <summary>
        /// Get handling of unhandled exceptions.
        /// </summary>
        public static Action<Exception> GetUnhandledExceptionHandler()
        {
            return unhandledException;
        }

        static void DefaultUnhandledExceptionHandler(Exception exception)
        {
            Debug.LogException(exception);
        }

        /// <summary>
        /// Cancel all motions.
        /// </summary>
        public static void Clear()
        {
            foreach (var playerLoopTiming in playerLoopTimings)
            {
                // Sync with the current time so the next Update does not see the whole elapsed time as one delta.
                var isFixed = playerLoopTiming == PlayerLoopTiming.FixedUpdate;
                var time = isFixed ? Time.fixedTimeAsDouble : Time.timeAsDouble;
                var unscaledTime = isFixed ? Time.fixedUnscaledTimeAsDouble : Time.unscaledTimeAsDouble;
                var span = GetRunnerList(playerLoopTiming).AsSpan();
                for (int i = 0; i < span.Length; i++)
                {
                    span[i].Reset(time, unscaledTime, Time.realtimeSinceStartupAsDouble);
                }
            }
        }

        /// <summary>
        /// Ensures the storage capacity until it reaches at least `capacity`.
        /// </summary>
        /// <param name="capacity">The minimum capacity to ensure.</param>
        public static void EnsureStorageCapacity<TValue, TOptions, TAdapter>(int capacity)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            foreach (var playerLoopTiming in playerLoopTimings)
            {
                StorageCache<TValue, TOptions, TAdapter>.GetOrCreate(playerLoopTiming).EnsureCapacity(capacity);
            }
#if UNITY_EDITOR
            EditorMotionDispatcher.EnsureStorageCapacity<TValue, TOptions, TAdapter>(capacity);
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static MotionHandle ScheduleUpdate<TValue, TOptions, TAdapter>(in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData, MotionTimeKind timeKind = MotionTimeKind.Time)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var runner = RunnerCache<TValue, TOptions, TAdapter>.update;
            if (runner != null) return runner.Storage.Create(in builder, in bindData, timeKind);
            return Schedule(in builder, PlayerLoopTiming.Update, in bindData, timeKind);
        }

        internal static MotionHandle Schedule<TValue, TOptions, TAdapter>(in MotionBuilder<TValue, TOptions, TAdapter> builder, PlayerLoopTiming playerLoopTiming, in MotionBindData bindData, MotionTimeKind timeKind = MotionTimeKind.Time)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = StorageCache<TValue, TOptions, TAdapter>.GetOrCreate(playerLoopTiming);
            RunnerCache<TValue, TOptions, TAdapter>.GetOrCreate(playerLoopTiming, storage);
            return storage.Create(in builder, in bindData, timeKind);
        }

        internal static void Update(PlayerLoopTiming playerLoopTiming)
        {
#if UNITY_EDITOR
            if (!EditorApplication.isPlaying) return;
#endif
            var runners = GetRunnerList(playerLoopTiming).AsSpan();
            if (runners.IsEmpty) return;
            if (playerLoopTiming == PlayerLoopTiming.FixedUpdate)
                MotionUpdateBatch.Update(runners, Time.fixedTimeAsDouble, Time.fixedUnscaledTimeAsDouble, Time.realtimeSinceStartupAsDouble);
            else
                MotionUpdateBatch.Update(runners, Time.timeAsDouble, Time.unscaledTimeAsDouble, Time.realtimeSinceStartupAsDouble);
        }
    }

#if UNITY_EDITOR
#if UNITY_7000_0_OR_NEWER
    [AutoStaticsCleanup]
#endif
    internal static partial class EditorMotionDispatcher
    {
#if UNITY_7000_0_OR_NEWER
        [AutoStaticsCleanup]
#endif
        static partial class Cache<TValue, TOptions, TAdapter>
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            static MotionStorage<TValue, TOptions, TAdapter> storage;
            static UpdateRunner<TValue, TOptions, TAdapter> updateRunner;

            public static MotionStorage<TValue, TOptions, TAdapter> GetOrCreateStorage()
            {
                if (storage == null)
                {
                    storage = new MotionStorage<TValue, TOptions, TAdapter>(MotionManager.MotionTypeCount);
                    MotionManager.Register(storage);
                }
                return storage;
            }

            public static void InitUpdateRunner()
            {
                if (updateRunner == null)
                {
                    var time = EditorApplication.timeSinceStartup;
                    updateRunner = new UpdateRunner<TValue, TOptions, TAdapter>(storage, time, time, time);
                    updateRunners.Add(updateRunner);
                }
            }
        }

        static FastListCore<IUpdateRunner> updateRunners;

        public static MotionHandle Schedule<TValue, TOptions, TAdapter>(ref MotionBuilder<TValue, TOptions, TAdapter> builder)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var bindData = builder.GetCallbackData();
            return Schedule(in builder, in bindData);
        }

        internal static MotionHandle Schedule<TValue, TOptions, TAdapter>(in MotionBuilder<TValue, TOptions, TAdapter> builder, in MotionBindData bindData, MotionTimeKind timeKind = MotionTimeKind.Time)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            var storage = Cache<TValue, TOptions, TAdapter>.GetOrCreateStorage();
            Cache<TValue, TOptions, TAdapter>.InitUpdateRunner();
            return storage.Create(in builder, in bindData, timeKind);
        }

        public static void EnsureStorageCapacity<TValue, TOptions, TAdapter>(int capacity)
            where TValue : unmanaged
            where TOptions : unmanaged, IMotionOptions
            where TAdapter : unmanaged, IMotionAdapter<TValue, TOptions>
        {
            Cache<TValue, TOptions, TAdapter>.GetOrCreateStorage().EnsureCapacity(capacity);
        }

        [InitializeOnLoadMethod]
        static void Init()
        {
            EditorApplication.update += Update;
        }

        static void Update()
        {
            var time = EditorApplication.timeSinceStartup;
            MotionUpdateBatch.Update(updateRunners.AsSpan(), time, time, Time.realtimeSinceStartupAsDouble);
        }
    }
#endif
}

using System;
using System.Buffers;
using LitMotion.Collections;
#if UNITY_7000_0_OR_NEWER
using Unity.Scripting.LifecycleManagement;
#endif

namespace LitMotion
{
    internal struct MotionSequenceItem : IComparable<MotionSequenceItem>
    {
        public MotionSequenceItem(double position, double startPosition, MotionHandle handle, IMotionStorage storage, int order)
        {
            Position = position;
            StartPosition = startPosition;
            Handle = handle;
            Storage = storage;
            this.order = order;
        }

        public double Position;
        public double StartPosition;
        public MotionHandle Handle;
        public IMotionStorage Storage;
        readonly int order;

        public int CompareTo(MotionSequenceItem other)
        {
            var comparison = StartPosition.CompareTo(other.StartPosition);
            return comparison != 0 ? comparison : order.CompareTo(other.order);
        }
    }

#if UNITY_7000_0_OR_NEWER
    [NoAutoStaticsCleanup] // Managed object pool; safe to reuse between Play mode sessions.
#endif
    internal sealed class MotionSequenceSource : ILinkedPoolNode<MotionSequenceSource>
    {
        static LinkedPool<MotionSequenceSource> pool;

        public static MotionSequenceSource Rent()
        {
            if (!pool.TryPop(out var result)) result = new();
            return result;
        }

        public static void Return(MotionSequenceSource source)
        {
            if (source.itemBuffer != null)
            {
                ArrayPool<MotionSequenceItem>.Shared.Return(source.itemBuffer, clearArray: true);
                source.itemBuffer = null;
            }

            source.itemCount = default;
            source.duration = default;
            source.time = default;
            source.seekVersion++;

            pool.TryPush(source);
        }

        public void Initialize(MotionHandle handle, MotionSequenceItem[] itemBuffer, int itemCount, double duration, bool useClockTime)
        {
            this.handle = handle;
            this.itemCount = itemCount;
            this.itemBuffer = itemBuffer;
            this.duration = duration;
            this.time = 0;
            this.useClockTime = useClockTime;

            if (itemBuffer != null) Array.Sort(itemBuffer, 0, itemCount);
        }

        MotionSequenceSource()
        {
            onCompleteDelegate = OnComplete;
            onCancelDelegate = OnCancel;
        }

        readonly Action onCompleteDelegate;
        readonly Action onCancelDelegate;
        MotionSequenceSource next;

        MotionHandle handle;
        MotionSequenceItem[] itemBuffer;
        int itemCount;
        double duration;
        double time;
        bool useClockTime;
        int seekVersion;

        public ref MotionSequenceSource NextNode => ref next;

        public Action OnCompleteDelegate => onCompleteDelegate;
        public Action OnCancelDelegate => onCancelDelegate;

        public ReadOnlySpan<MotionSequenceItem> Items => itemBuffer.AsSpan(0, itemCount);

        public double Time
        {
            get => time;
            set
            {
                if (itemCount == 0) return;
                if (useClockTime)
                {
                    ref var clock = ref MotionManager.GetDataRef(handle, false).State;
                    value = clock.Status == MotionStatus.Completed ? duration : Math.Min(Math.Max(clock.Time, 0), duration);
                }
                time = value;
                var version = ++seekVersion;

                var span = Items;
                var index = span.Length - 1;
                while (index >= 0)
                {
                    var item = span[index];
                    if (item.StartPosition <= value) break;
                    item.Storage.SetTime(item.Handle, value - item.Position, false);
                    if (version != seekVersion) return;
                    index--;
                }

                foreach (var item in span[..(index + 1)])
                {
                    item.Storage.SetTime(item.Handle, value - item.Position, false);
                    if (version != seekVersion) return;
                }
            }
        }

        public double Duration => duration;

        void OnComplete()
        {
            if (!handle.IsValid()) return;
            ref var state = ref MotionManager.GetDataRef(handle, false).State;
            if (state.Status != MotionStatus.Completed || state.IsPreserved) return;
            OnCancel();
        }

        void OnCancel()
        {
            seekVersion++;
            var items = Items;
            itemCount = 0;
            foreach (var item in items)
            {
                item.Storage.TryCancel(item.Handle, false);
            }

            Return(this);
        }
    }
}

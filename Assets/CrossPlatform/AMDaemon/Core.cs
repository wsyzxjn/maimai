using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public static class Core
    {
        private static IStorage storage;
        private static bool bookkeepingLoaded;
        internal static IStorage Storage
        {
            get
            {
                if (storage == null)
                {
#if UNITY_WEBGL && !UNITY_EDITOR
                    UseStorage(new WebGlStorageBridge());
#else
                    UseStorage(new FileSystemStorage(Path.Combine(CrossPlatformPaths.WritableRoot, "amdaemon")));
#endif
                }
                return storage;
            }
        }
        public static void UseStorage(IStorage value)
        {
            if (value == null) throw new ArgumentNullException(nameof(value));
            value.Initialize();
            storage = value;
            bookkeepingLoaded = false;
            InitializeBookkeeping();
        }
        private static void InitializeBookkeeping()
        {
            if (!storage.IsReady || bookkeepingLoaded) return;
            Credit.Reload();
            Sequence.RestartClock();
            bookkeepingLoaded = true;
        }
        public static bool IsReady
        {
            get
            {
                if (!Storage.IsReady) return false;
                InitializeBookkeeping();
                return true;
            }
        }
        public static Action<DaemonException> ExceptionHook { get; set; }
        public static event Action<NextProcess> ExitRequested;
        public static event Action RebootRequested;
        public static void Execute()
        {
            Input.AdvanceFrame();
            if (IsReady) Sequence.Tick();
        }
        public static void Kill(NextProcess nextProcess)
        {
            Sequence.Flush();
            ExitRequested?.Invoke(nextProcess);
        }
        public static void Reboot()
        {
            Sequence.Flush();
            RebootRequested?.Invoke();
        }
    }

    public sealed class DaemonException : Exception
    {
        public DaemonException(string message = "") : base(message) { }
    }

    public class ErrorInfo
    {
        public bool IsOccurred { get; internal set; }
        public int Number { get; internal set; }
        public string Message { get; internal set; } = "";
        public DateTime Time { get; internal set; }
    }
    public static class Error
    {
        public static ErrorInfo Info { get; } = new ErrorInfo();
        public static bool IsOccurred => Info.IsOccurred;
        public static int Number => Info.Number;
        public static string Message => Info.Message;
        public static DateTime Time => Info.Time;
        public static bool Set(int number)
        {
            Info.Number = number;
            Info.Message = "Error " + number;
            Info.Time = DateTime.Now;
            Info.IsOccurred = number != 0 && !CrossPlatformRuntimeConfig.Current.IsIgnoreError;
            return true;
        }
    }

    public class LazyCollection<T> : IList<T>
    {
        private readonly Func<int> count;
        private readonly Func<int, T> get;
        private readonly Dictionary<int, T> cache;
        public LazyCollection(Func<int> countGenerator, Func<int, T> valueGenerater, bool cacheEnabled = false)
        {
            count = countGenerator;
            get = valueGenerater;
            if (cacheEnabled) cache = new Dictionary<int, T>();
        }
        internal static LazyCollection<T> Of(params T[] items) => new LazyCollection<T>(() => items.Length, i => items[i]);
        public int Count => count();
        public T this[int index]
        {
            get
            {
                if ((uint)index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
                if (cache == null) return get(index);
                if (!cache.TryGetValue(index, out var item)) cache[index] = item = get(index);
                return item;
            }
        }
        public IEnumerator<T> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public int IndexOf(T item)
        {
            for (int i = 0; i < Count; i++) if (EqualityComparer<T>.Default.Equals(this[i], item)) return i;
            return -1;
        }
        public bool Contains(T item) => IndexOf(item) >= 0;
        public void CopyTo(T[] array, int arrayIndex)
        {
            foreach (T item in this) array[arrayIndex++] = item;
        }
        public bool IsReadOnly => true;
        T IList<T>.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
        void ICollection<T>.Add(T item) => throw new NotSupportedException();
        void ICollection<T>.Clear() => throw new NotSupportedException();
        bool ICollection<T>.Remove(T item) => throw new NotSupportedException();
        void IList<T>.RemoveAt(int index) => throw new NotSupportedException();
        void IList<T>.Insert(int index, T item) => throw new NotSupportedException();
    }
}

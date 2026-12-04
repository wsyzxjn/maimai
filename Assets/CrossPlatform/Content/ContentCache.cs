using System;
using System.Collections.Generic;

namespace Maimai.CrossPlatform.Content
{
    internal static class ContentCacheBudget
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        internal const int TextureMb = 96, AudioMb = 48;
#else
        internal const int TextureMb = 256, AudioMb = 128;
#endif
    }

    // Eviction drops only our reference. A playing AudioSource or visible Sprite can still own the asset.
    internal sealed class ContentCache<T>
    {
        private sealed class Entry
        {
            internal T Value;
            internal long Size;
            internal LinkedListNode<string> Node;
        }
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        private readonly LinkedList<string> order = new LinkedList<string>();
        internal event Action Evicted;
        private long bytes, budget;
        internal ContentCache(int mb) => budget = mb * 1048576L;
        internal bool TryGet(string key, out T value)
        {
            if (entries.TryGetValue(key, out var entry))
            {
                order.Remove(entry.Node);
                order.AddLast(entry.Node);
                value = entry.Value;
                return true;
            }
            value = default;
            return false;
        }
        internal T Add(string key, T value, long size)
        {
            if (entries.TryGetValue(key, out var previous))
            {
                bytes -= previous.Size;
                order.Remove(previous.Node);
            }
            entries[key] = new Entry { Value = value, Size = size, Node = order.AddLast(key) };
            bytes += size;
            Trim();
            return value;
        }
        internal void SetBudget(int mb) { budget = Math.Max(0, mb) * 1048576L; Trim(); }
        internal void RemoveWhere(Func<string, T, bool> remove)
        {
            for (var node = order.First; node != null;)
            {
                var next = node.Next;
                if (remove(node.Value, entries[node.Value].Value))
                {
                    bytes -= entries[node.Value].Size;
                    entries.Remove(node.Value);
                    order.Remove(node);
                }
                node = next;
            }
        }
        private void Trim()
        {
            if (bytes <= budget) return;
            while (bytes > budget && order.First != null)
            {
                string key = order.First.Value;
                bytes -= entries[key].Size;
                entries.Remove(key);
                order.RemoveFirst();
            }
            Evicted?.Invoke();
        }
    }
}

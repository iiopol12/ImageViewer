using System;
using System.Collections.Generic;
using System.Linq;

namespace ImageViewer.Helpers
{
    public sealed class LruCache<TKey, TValue> where TKey : notnull
    {
        private readonly object _syncRoot = new();
        private readonly int _capacity;
        private readonly long? _maxWeight;
        private readonly Func<TValue, long>? _getWeight;
        private readonly Dictionary<TKey, CacheItem> _items;
        private readonly LinkedList<TKey> _lru = new();
        private long _totalWeight;

        private sealed class CacheItem
        {
            public CacheItem(TValue value, LinkedListNode<TKey> node, long weight)
            {
                Value = value;
                Node = node;
                Weight = weight;
            }

            public TValue Value { get; set; }
            public LinkedListNode<TKey> Node { get; }
            public long Weight { get; set; }
        }

        public LruCache(
            int capacity,
            IEqualityComparer<TKey>? comparer = null,
            long? maxWeight = null,
            Func<TValue, long>? getWeight = null)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "LRU cache capacity must be greater than zero.");
            }

            if (maxWeight.HasValue && maxWeight.Value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxWeight), "LRU cache max weight must be greater than zero.");
            }

            if (maxWeight.HasValue && getWeight == null)
            {
                throw new ArgumentException("A weight function is required when max weight is set.", nameof(getWeight));
            }

            _capacity = capacity;
            _maxWeight = maxWeight;
            _getWeight = getWeight;
            _items = new Dictionary<TKey, CacheItem>(comparer);
        }

        public bool TryGetValue(TKey key, out TValue? value)
        {
            lock (_syncRoot)
            {
                if (!_items.TryGetValue(key, out var item))
                {
                    value = default;
                    return false;
                }

                Touch(item.Node);
                value = item.Value;
                return true;
            }
        }

        public void Set(TKey key, TValue value)
        {
            lock (_syncRoot)
            {
                var weight = GetWeight(value);
                if (_items.TryGetValue(key, out var existing))
                {
                    _totalWeight -= existing.Weight;
                    existing.Value = value;
                    existing.Weight = weight;
                    _totalWeight += weight;
                    Touch(existing.Node);
                    EvictIfNeeded();
                    return;
                }

                var node = new LinkedListNode<TKey>(key);
                _lru.AddFirst(node);
                _items[key] = new CacheItem(value, node, weight);
                _totalWeight += weight;
                EvictIfNeeded();
            }
        }

        public bool Remove(TKey key)
        {
            lock (_syncRoot)
            {
                return RemoveNoLock(key);
            }
        }

        public void Rename(TKey oldKey, TKey newKey)
        {
            lock (_syncRoot)
            {
                if (_items.Comparer.Equals(oldKey, newKey))
                {
                    return;
                }

                if (!_items.TryGetValue(oldKey, out var item))
                {
                    return;
                }

                RemoveNoLock(newKey);
                _items.Remove(oldKey);
                item.Node.Value = newKey;
                _items[newKey] = item;
                Touch(item.Node);
            }
        }

        public IReadOnlyList<TKey> KeysSnapshot()
        {
            lock (_syncRoot)
            {
                return _items.Keys.ToList();
            }
        }

        public void Clear()
        {
            lock (_syncRoot)
            {
                _items.Clear();
                _lru.Clear();
                _totalWeight = 0;
            }
        }

        private long GetWeight(TValue value)
        {
            if (_getWeight == null)
            {
                return 1;
            }

            return Math.Max(1, _getWeight(value));
        }

        private bool RemoveNoLock(TKey key)
        {
            if (!_items.TryGetValue(key, out var item))
            {
                return false;
            }

            _lru.Remove(item.Node);
            _items.Remove(key);
            _totalWeight -= item.Weight;
            return true;
        }

        private void Touch(LinkedListNode<TKey> node)
        {
            if (node.List == _lru && node != _lru.First)
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }
        }

        private void EvictIfNeeded()
        {
            while (_items.Count > _capacity || IsOverWeightLimit())
            {
                var oldest = _lru.Last;
                if (oldest == null)
                {
                    return;
                }

                RemoveNoLock(oldest.Value);
            }
        }

        private bool IsOverWeightLimit()
        {
            return _maxWeight.HasValue &&
                   _totalWeight > _maxWeight.Value &&
                   _items.Count > 1;
        }
    }
}

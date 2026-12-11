using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Baird.NewUi.Remote
{
    /// <summary>
    /// The opaque refs the phone app is given instead of what they stand for (cards, titles, channels: things with stream URLs and
    /// provider ids in them). The most recently used are kept, up to a bound; an older ref is simply unknown ("out of date").
    /// </summary>
    public sealed class PhoneRefs
    {
        public const int DefaultCapacity = 2000;

        private sealed record Entry(string Id, string? Key, object Target);

        private readonly int _capacity;
        private readonly object _gate = new();
        private readonly LinkedList<Entry> _order = new(); // most recently used first
        private readonly Dictionary<string, LinkedListNode<Entry>> _byId = new();
        private readonly Dictionary<string, string> _byKey = new();

        public PhoneRefs(int capacity = DefaultCapacity) => _capacity = Math.Max(1, capacity);

        /// <summary>
        /// A new ref (16 random hex characters) for <paramref name="target"/>. With a <paramref name="key"/> (what the target is, e.g. a
        /// title's identity), the same thing keeps its ref as results update, so the phone's list and artwork stay put; the ref then
        /// stands for the newest target. A keyed ref is made from its key, so it is the same after Baird restarts (an update) and the
        /// phone's cached pictures (<c>art/&lt;ref&gt;</c>) still serve; only a ref this set has handed out is ever known.
        /// </summary>
        public string Add(object target, string? key = null)
        {
            lock (_gate)
            {
                if (key != null && _byKey.TryGetValue(key, out var known) && _byId.TryGetValue(known, out var node))
                {
                    _order.Remove(node);
                    _byId[known] = _order.AddFirst(node.Value with { Target = target });
                    return known;
                }
                string id = key != null ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("phone-ref:" + key)), 0, 8).ToLowerInvariant() : "";
                while (id.Length == 0 || _byId.ContainsKey(id)) id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
                _byId[id] = _order.AddFirst(new Entry(id, key, target));
                if (key != null) _byKey[key] = id;
                while (_byId.Count > _capacity && _order.Last is { } oldest)
                {
                    _order.RemoveLast();
                    _byId.Remove(oldest.Value.Id);
                    if (oldest.Value.Key is { } k && _byKey.TryGetValue(k, out var kid) && kid == oldest.Value.Id) _byKey.Remove(k);
                }
                return id;
            }
        }

        /// <summary>What a ref stands for, when it is still known and is a <typeparamref name="T"/>; using it makes it the newest.</summary>
        public bool TryGet<T>(string id, out T target)
        {
            lock (_gate)
            {
                if (_byId.TryGetValue(id, out var node) && node.Value.Target is T t)
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    target = t;
                    return true;
                }
            }
            target = default!;
            return false;
        }
    }
}

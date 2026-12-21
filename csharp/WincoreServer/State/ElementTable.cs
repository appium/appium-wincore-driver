using System.Collections;
using System.Diagnostics.CodeAnalysis;
using WincoreServer.Uia3;

namespace WincoreServer.State;

/// <summary>
/// Element ids handed out to the client, bounded by evicting the least recently used ones.
/// An evicted id behaves like an unknown one. Enumeration does not count as use.
/// </summary>
public sealed class ElementTable(int capacity = ElementTable.DefaultCapacity)
    : IEnumerable<KeyValuePair<string, IUIAutomationElement>>
{
    public const int DefaultCapacity = 10_000;

    private sealed class Entry
    {
        public required string Id { get; init; }
        public required IUIAutomationElement Element { get; init; }
        public long Batch { get; set; }
    }

    private readonly Dictionary<string, LinkedListNode<Entry>> _nodes = new();
    // Least recently used first.
    private readonly LinkedList<Entry> _usage = new();
    private long _batch;
    private bool _batchHasIds;

    public int Count => _nodes.Count;

    /// <summary>Adds the id, keeping the element already stored under it, and marks it as used.</summary>
    public void Register(string id, IUIAutomationElement element)
    {
        if (_nodes.TryGetValue(id, out var node))
        {
            Touch(node);
        }
        else
        {
            node = _usage.AddLast(new Entry { Id = id, Element = element });
            _nodes.Add(id, node);
        }
        node.Value.Batch = _batch;
        _batchHasIds = true;
    }

    public bool TryGetValue(string id, [MaybeNullWhen(false)] out IUIAutomationElement element)
    {
        if (!_nodes.TryGetValue(id, out var node))
        {
            element = null;
            return false;
        }
        Touch(node);
        element = node.Value.Element;
        return true;
    }

    public bool ContainsKey(string id) => _nodes.ContainsKey(id);

    /// <summary>
    /// Call once per request, after all its ids are registered. Those ids are never evicted here,
    /// even above capacity. A request that registered nothing evicts nothing, so reading one
    /// element of an oversized response keeps the rest.
    /// </summary>
    public void Trim()
    {
        if (!_batchHasIds) return;
        while (Count > capacity && _usage.First is { } oldest && oldest.Value.Batch != _batch)
        {
            _usage.RemoveFirst();
            _nodes.Remove(oldest.Value.Id);
        }
        _batch++;
        _batchHasIds = false;
    }

    public void Clear()
    {
        _nodes.Clear();
        _usage.Clear();
    }

    public IEnumerator<KeyValuePair<string, IUIAutomationElement>> GetEnumerator() =>
        _usage.Select(e => KeyValuePair.Create(e.Id, e.Element)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Touch(LinkedListNode<Entry> node)
    {
        _usage.Remove(node);
        _usage.AddLast(node);
    }
}

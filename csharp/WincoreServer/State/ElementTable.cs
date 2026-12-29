using System.Collections;
using System.Diagnostics.CodeAnalysis;
using WincoreServer.Uia3;

namespace WincoreServer.State;

/// <summary>
/// Element ids handed out to the client, bounded by evicting the least recently used responses.
/// An evicted id behaves like an unknown one. Call <see cref="Trim"/> once per request.
/// </summary>
public sealed class ElementTable(int capacity = ElementTable.DefaultCapacity, int reserve = ElementTable.DefaultReserve)
    : IEnumerable<KeyValuePair<string, IUIAutomationElement>>
{
    /// <summary>Ids kept, not counting the latest response that is larger than this on its own.</summary>
    public const int DefaultCapacity = 10_000;

    /// <summary>Ids of the latest small responses, kept even when larger ones fill the capacity.</summary>
    public const int DefaultReserve = 1_000;

    // Ids used and evicted together. An id belongs to the largest response that returned it,
    // so partly overlapping lists can still split.
    private sealed class Response
    {
        public Response() => Node = new LinkedListNode<Response>(this);

        public LinkedListNode<Response> Node { get; }
        public LinkedList<string> Ids { get; } = new();
        // The last request that must not evict this response.
        public long KeptBy { get; set; }
    }

    private sealed class Entry
    {
        public required IUIAutomationElement Element { get; set; }
        public required LinkedListNode<string> Id { get; init; }
        // Null until the request that added the id ends.
        public Response? Response { get; set; }
    }

    private readonly Dictionary<string, Entry> _entries = new();
    // Least recently used first.
    private readonly LinkedList<Response> _responses = new();
    // Ids of the current request, in the order returned.
    private readonly List<Entry> _returned = new();
    private Response? _oversized;
    private long _request = 1;
    private bool _added;
    private string? _warning;

    /// <summary>Number of ids held.</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Adds the id to the current response. The element replaces one already stored under the id:
    /// a RuntimeId can be reused, so the stored element may be gone while the new one is live.
    /// </summary>
    public void Register(string id, IUIAutomationElement element)
    {
        if (!_entries.TryGetValue(id, out var entry))
        {
            entry = new Entry { Element = element, Id = new LinkedListNode<string>(id) };
            _entries.Add(id, entry);
            _added = true;
        }
        else
        {
            entry.Element = element;
            if (entry.Response != null) Use(entry.Response);
        }
        _returned.Add(entry);
    }

    /// <summary>Gets the element and marks its whole response as used.</summary>
    public bool TryGetValue(string id, [MaybeNullWhen(false)] out IUIAutomationElement element)
    {
        if (!_entries.TryGetValue(id, out var entry))
        {
            element = null;
            return false;
        }
        if (entry.Response != null) Use(entry.Response);
        element = entry.Element;
        return true;
    }

    /// <summary>True when the id is held. Does not count as use.</summary>
    public bool ContainsKey(string id) => _entries.ContainsKey(id);

    /// <summary>
    /// Ends the request: evicts down to capacity if it added ids. Never evicted here are the
    /// responses it registered or used, the latest one larger than the capacity and the reserve.
    /// </summary>
    public void Trim()
    {
        if (_returned.Count > 0) Commit();
        if (_added) Evict();
        _added = false;
        _request++;
    }

    /// <summary>The warning left by <see cref="Trim"/> about an oversized response, if any.</summary>
    public string? TakeWarning()
    {
        var warning = _warning;
        _warning = null;
        return warning;
    }

    /// <summary>Forgets all ids.</summary>
    public void Clear()
    {
        _entries.Clear();
        _responses.Clear();
        _returned.Clear();
        _oversized = null;
        _added = false;
        _warning = null;
    }

    /// <summary>Least recently used first. Does not count as use.</summary>
    public IEnumerator<KeyValuePair<string, IUIAutomationElement>> GetEnumerator() =>
        _responses.SelectMany(r => r.Ids).Select(id => KeyValuePair.Create(id, _entries[id].Element)).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private void Use(Response response)
    {
        response.KeptBy = _request;
        if (response.Node.List != null) _responses.Remove(response.Node);
        _responses.AddLast(response.Node);
    }

    private void Commit()
    {
        var returned = _returned.Distinct().ToList();
        _returned.Clear();
        var response = new Response();
        foreach (var entry in returned)
        {
            var previous = entry.Response;
            var oversized = returned.Count > capacity;
            if (previous != null && !oversized && previous.Ids.Count >= returned.Count) continue;
            if (previous != null)
            {
                previous.Ids.Remove(entry.Id);
                if (previous.Ids.Count == 0) _responses.Remove(previous.Node);
            }
            response.Ids.AddLast(entry.Id);
            entry.Response = response;
        }
        if (response.Ids.Count > 0) Use(response);
        if (returned.Count <= capacity) return;
        _oversized = response;
        _warning = $"The response holds {returned.Count} element ids, more than the limit of {capacity}. " +
            "They are kept until another such response replaces them; consider a narrower selector.";
    }

    private void Evict()
    {
        var limit = capacity + (_oversized?.Ids.Count ?? 0);
        KeepLatestSmall();
        var node = _responses.First;
        while (node != null && Count > limit)
        {
            var response = node.Value;
            var next = node.Next;
            if (response.KeptBy != _request && response != _oversized)
            {
                // Last ids first: clients tend to iterate from the start.
                while (Count > limit && response.Ids.Last is { } id)
                {
                    response.Ids.RemoveLast();
                    _entries.Remove(id.Value);
                }
                if (response.Ids.Count == 0) _responses.Remove(node);
            }
            node = next;
        }
    }

    private void KeepLatestSmall()
    {
        var left = reserve;
        for (var node = _responses.Last; node != null && left > 0; node = node.Previous)
        {
            var response = node.Value;
            if (response.KeptBy == _request || response == _oversized || response.Ids.Count > left) continue;
            left -= response.Ids.Count;
            response.KeptBy = _request;
        }
    }
}

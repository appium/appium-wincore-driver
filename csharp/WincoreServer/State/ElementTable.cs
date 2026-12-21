using System.Collections;
using System.Diagnostics.CodeAnalysis;
using WincoreServer.Uia3;

namespace WincoreServer.State;

/// <summary>
/// Element ids handed out to the client, bounded by evicting the least recently used responses.
/// An evicted id behaves like an unknown one. Call <see cref="Trim"/> once per request.
/// </summary>
public sealed class ElementTable(int capacity = ElementTable.DefaultCapacity)
    : IEnumerable<KeyValuePair<string, IUIAutomationElement>>
{
    /// <summary>Ids kept, not counting the latest response that is larger than this on its own.</summary>
    public const int DefaultCapacity = 10_000;

    // Ids of one request, used and evicted together: a client iterating a list keeps all of it.
    private sealed class Response
    {
        public Response() => Node = new LinkedListNode<Response>(this);

        public LinkedListNode<Response> Node { get; }
        public LinkedList<string> Ids { get; } = new();
        public long UsedBy { get; set; }
    }

    private sealed class Entry
    {
        public required IUIAutomationElement Element { get; init; }
        public required LinkedListNode<string> Id { get; init; }
        public required Response Response { get; set; }
    }

    private readonly Dictionary<string, Entry> _entries = new();
    // Least recently used first.
    private readonly LinkedList<Response> _responses = new();
    private Response? _current;
    private Response? _oversized;
    private long _request = 1;
    private bool _added;
    private string? _warning;

    /// <summary>Number of ids held.</summary>
    public int Count => _entries.Count;

    /// <summary>
    /// Adds the id to the current response, keeping the element already stored under it.
    /// </summary>
    public void Register(string id, IUIAutomationElement element)
    {
        _current ??= new Response();
        if (!_entries.TryGetValue(id, out var entry))
        {
            var node = _current.Ids.AddLast(id);
            _entries.Add(id, new Entry { Element = element, Id = node, Response = _current });
            _added = true;
        }
        else if (entry.Response != _current)
        {
            MoveToCurrent(entry);
        }
        Use(_current);
    }

    /// <summary>Gets the element and marks its whole response as used.</summary>
    public bool TryGetValue(string id, [MaybeNullWhen(false)] out IUIAutomationElement element)
    {
        if (!_entries.TryGetValue(id, out var entry))
        {
            element = null;
            return false;
        }
        Use(entry.Response);
        element = entry.Element;
        return true;
    }

    /// <summary>True when the id is held. Does not count as use.</summary>
    public bool ContainsKey(string id) => _entries.ContainsKey(id);

    /// <summary>
    /// Ends the request: evicts down to capacity if it added ids. Responses it registered or used
    /// are never evicted here, nor is the latest response larger than the capacity.
    /// </summary>
    public void Trim()
    {
        if (_current != null && _current.Ids.Count > capacity)
        {
            _oversized = _current;
            _warning = $"The response holds {_current.Ids.Count} element ids, more than the limit of {capacity}. " +
                "They are kept until another such response replaces them; consider a narrower selector.";
        }
        if (_added) Evict();
        _current = null;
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
        _current = null;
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
        response.UsedBy = _request;
        if (response.Node.List != null) _responses.Remove(response.Node);
        _responses.AddLast(response.Node);
    }

    private void MoveToCurrent(Entry entry)
    {
        var previous = entry.Response;
        previous.Ids.Remove(entry.Id);
        if (previous.Ids.Count == 0) _responses.Remove(previous.Node);
        _current!.Ids.AddLast(entry.Id);
        entry.Response = _current;
    }

    private void Evict()
    {
        var limit = capacity + (_oversized?.Ids.Count ?? 0);
        var node = _responses.First;
        while (node != null && Count > limit)
        {
            var response = node.Value;
            var next = node.Next;
            if (response.UsedBy != _request && response != _oversized)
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
}

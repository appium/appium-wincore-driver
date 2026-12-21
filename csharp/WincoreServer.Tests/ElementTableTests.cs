using WincoreServer.Server;
using WincoreServer.State;
using Xunit;

namespace WincoreServer.Tests;

public class ElementTableTests
{
    private readonly ElementTable _table = new(capacity: 3);

    private void Request(params string[] ids)
    {
        foreach (var id in ids) _table.Register(id, new FakeElement().Element);
        _table.Trim();
    }

    private string[] Ids() => _table.Select(e => e.Key).ToArray();

    [Fact]
    public void EvictsLeastRecentlyRegisteredIds()
    {
        Request("a", "b", "c");
        Request("d", "e");

        Assert.Equal(["c", "d", "e"], Ids());
    }

    [Fact]
    public void UsedAndRefoundIds_AreKept()
    {
        Request("a", "b", "c");

        Assert.True(_table.TryGetValue("a", out _));
        Request("b");
        Request("d");

        Assert.Equal(["a", "b", "d"], Ids());
    }

    [Fact]
    public void ResponseLargerThanCapacity_KeepsAllItsIds()
    {
        Request("old");
        Request("a", "b", "c", "d", "e");

        Assert.Equal(["a", "b", "c", "d", "e"], Ids());
    }

    [Fact]
    public void RequestWithoutNewIds_DoesNotShrinkAnOversizedResponse()
    {
        Request("a", "b", "c", "d", "e");

        Assert.True(_table.TryGetValue("a", out _));
        _table.Trim();

        Assert.Equal(5, _table.Count);
    }

    [Fact]
    public void RefoundIdsInAResponse_AreNotEvicted()
    {
        Request("a", "b", "c");
        Request("d", "e", "f", "a");

        Assert.Equal(["d", "e", "f", "a"], Ids());
    }

    [Fact]
    public void OversizedResponse_LeavesAWarningOnce()
    {
        Request("a", "b", "c", "d");

        Assert.Contains("4 element ids, more than the limit of 3", _table.TakeWarning());
        Assert.Null(_table.TakeWarning());
    }

    [Fact]
    public void ResponseWithinCapacity_LeavesNoWarning()
    {
        Request("a", "b", "c");
        Request("d", "d", "d", "d");

        Assert.Null(_table.TakeWarning());
    }

    [Fact]
    public void Dispatcher_TrimsAfterACommand()
    {
        var state = new SessionState();
        var element = new FakeElement().Element;
        for (var i = 0; i < ElementTable.DefaultCapacity; i++) state.ElementTable.Register($"{i}", element);
        state.ElementTable.Trim();
        state.ElementTable.Register("new", element);

        new CommandDispatcher().Execute("checkRootElementNotNull", state, null);

        Assert.Equal(ElementTable.DefaultCapacity, state.ElementTable.Count);
        Assert.False(state.ElementTable.ContainsKey("0"));
    }

    [Fact]
    public void Register_KeepsTheStoredElement()
    {
        var first = new FakeElement().Element;
        _table.Register("a", first);
        _table.Register("a", new FakeElement().Element);

        Assert.True(_table.TryGetValue("a", out var stored));
        Assert.Same(first, stored);
    }
}

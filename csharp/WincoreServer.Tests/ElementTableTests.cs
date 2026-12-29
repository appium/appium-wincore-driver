using System.Text.Json;
using WincoreServer.Server;
using WincoreServer.State;
using WincoreServer.Uia3;
using Xunit;

namespace WincoreServer.Tests;

public class ElementTableTests
{
    private readonly ElementTable _table = new(capacity: 3, reserve: 0);

    private void Request(params string[] ids)
    {
        foreach (var id in ids) _table.Register(id, new FakeElement().Element);
        _table.Trim();
    }

    private void Use(string id)
    {
        Assert.True(_table.TryGetValue(id, out _));
        _table.Trim();
    }

    private string[] Ids() => _table.Select(e => e.Key).ToArray();

    [Fact]
    public void EvictsLeastRecentlyUsedResponses()
    {
        Request("a");
        Request("b");
        Request("c");
        Request("d", "e");

        Assert.Equal(["c", "d", "e"], Ids());
    }

    [Fact]
    public void UsedAndRefoundIds_AreKept()
    {
        Request("a");
        Request("b");
        Request("c");

        Use("a");
        Request("b");
        Request("d");

        Assert.Equal(["a", "b", "d"], Ids());
    }

    [Fact]
    public void EvictsTheEndOfAResponseFirst()
    {
        Request("a", "b", "c");
        Request("d");

        Assert.Equal(["a", "b", "d"], Ids());
    }

    [Fact]
    public void ChildFindsWhileIteratingAList_DoNotEvictTheRestOfIt()
    {
        var table = new ElementTable(capacity: 6, reserve: 0);
        string[] rows = ["r0", "r1", "r2", "r3"];
        foreach (var row in rows) table.Register(row, new FakeElement().Element);
        table.Trim();

        foreach (var row in rows)
        {
            Assert.True(table.TryGetValue(row, out _));
            table.Register($"{row}-x", new FakeElement().Element);
            table.Register($"{row}-y", new FakeElement().Element);
            table.Trim();
        }

        Assert.All(rows, row => Assert.True(table.ContainsKey(row)));
        Assert.Equal(6, table.Count);
    }

    [Fact]
    public void RequestKeepsTheIdsItUsed()
    {
        Request("container");

        Assert.True(_table.TryGetValue("container", out _));
        Request("a", "b", "c");

        Assert.True(_table.ContainsKey("container"));
    }

    [Fact]
    public void OversizedResponse_IsKeptThroughLaterRequests()
    {
        Request("a", "b", "c", "d", "e");

        Request("f");
        Request("g", "h", "i");
        Request("j");

        Assert.Equal(["a", "b", "c", "d", "e"], Ids().Where(id => string.CompareOrdinal(id, "f") < 0));
        Assert.Equal(8, _table.Count);
    }

    [Fact]
    public void NewerOversizedResponse_ReplacesTheOlderOne()
    {
        Request("a", "b", "c", "d");
        Request("e", "f", "g", "h");

        Assert.Equal(["a", "b", "c", "e", "f", "g", "h"], Ids());
        Request("i");

        Assert.Equal(["e", "f", "g", "h", "i"], Ids().Where(id => string.CompareOrdinal(id, "e") >= 0));
        Assert.Equal(7, _table.Count);
    }

    [Fact]
    public void RequestWithoutNewIds_EvictsNothing()
    {
        Request("a", "b", "c", "d");
        Request("e", "f", "g", "h");
        var held = _table.Count;

        Request("a");

        Assert.Equal(held, _table.Count);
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
    public void SingleFinds_SurviveAListThatFillsTheCapacity()
    {
        var table = new ElementTable(capacity: 4, reserve: 2);
        void Add(params string[] ids)
        {
            foreach (var id in ids) table.Register(id, new FakeElement().Element);
            table.Trim();
        }

        Add("r0", "r1", "r2");
        foreach (var child in new[] { "cell", "button" })
        {
            Assert.True(table.TryGetValue("r0", out _));
            Add(child);
        }

        Assert.True(table.ContainsKey("cell"));
        Assert.True(table.ContainsKey("button"));
    }

    [Fact]
    public void IdFoundAgainByASmallerResponse_StaysInItsList()
    {
        Request("a", "b");
        Request("b");
        Request("c");

        Use("a");
        Request("d");

        Assert.Equal(["a", "b", "d"], Ids());
    }

    [Fact]
    public void IdFoundAgainByALargerResponse_MovesToIt()
    {
        Request("a");
        Request("a", "b");
        Request("c");

        Use("b");
        Request("d");

        Assert.Equal(["a", "b", "d"], Ids());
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
        Assert.False(state.ElementTable.ContainsKey($"{ElementTable.DefaultCapacity - 1}"));
    }

    [Fact]
    public void Register_ReplacesTheStoredElement()
    {
        _table.Register("a", new FakeElement().Element);
        _table.Trim();
        var latest = new FakeElement().Element;
        _table.Register("a", latest);
        _table.Trim();

        Assert.True(_table.TryGetValue("a", out var stored));
        Assert.Same(latest, stored);
        Assert.Equal(1, _table.Count);
    }

    [Fact]
    public void RebuiltElementWithTheSameRuntimeId_IsUsableAfterItIsFoundAgain()
    {
        var state = new SessionState();
        var old = ElementWithRuntimeId(42, 7);
        old.Fake.Members["GetCurrentPropertyValue"] = _ => throw FakeElement.ElementNotAvailable();
        var rebuilt = ElementWithRuntimeId(42, 7);
        rebuilt.Properties[UIA.NamePropertyId] = "rebuilt";

        var oldId = state.SaveElementAndReturnId(old.Element);
        var newId = state.SaveElementAndReturnId(rebuilt.Element);

        Assert.Equal(oldId, newId);
        var parameters = JsonSerializer.SerializeToElement(new { elementId = newId, property = "Name" });
        Assert.Equal("rebuilt", new CommandDispatcher().Execute("getProperty", state, parameters));
    }

    private static FakeElement ElementWithRuntimeId(params int[] runtimeId)
    {
        var element = new FakeElement();
        element.Fake.Members["GetRuntimeId"] = _ => runtimeId;
        return element;
    }
}

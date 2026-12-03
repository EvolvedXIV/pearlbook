using System.Collections.Generic;
using System.Linq;
using Pearlbook.Research.Model;
using Xunit;

namespace Pearlbook.Tests;

public class PageTrackerTests
{
    [Fact]
    public void CountIncreasesInsideASessionArePages()
    {
        var t = new PageTracker();
        t.Sample(0, 0, out _);
        t.Begin(100, "agent show", 0);
        Assert.NotNull(t.Sample(400, 10, out _));
        Assert.Null(t.Sample(450, 10, out _));
        Assert.NotNull(t.Sample(700, 20, out _));
        Assert.NotNull(t.Sample(1000, 23, out _));
        t.End(2000);

        var s = Assert.Single(t.Sessions);
        Assert.Equal("10,10,3", s.PageSizes);
        Assert.Equal(300, s.FirstPageAfterMs);
        Assert.Equal(900, s.LastPageAfterMs);
        Assert.Equal(new[] { 300.0, 300.0 }, s.Gaps);
        Assert.Equal(23, s.LastCount);
        Assert.Equal(2000, s.EndMs);
        Assert.Null(t.Current);
    }

    [Fact]
    public void ADropIsAClearNotAPage()
    {
        var t = new PageTracker();
        t.Begin(0, "agent show", 50);
        Assert.Null(t.Sample(10, 0, out var cleared));
        Assert.True(cleared);
        Assert.NotNull(t.Sample(300, 10, out _));
        var s = t.Sessions[0];
        Assert.Equal(new[] { 10.0 }, s.ClearedAtMs);
        Assert.Equal("10", s.PageSizes);
    }

    [Fact]
    public void PagesWhileClosedAreUnattributed()
    {
        var t = new PageTracker();
        t.Sample(0, 0, out _);
        t.Sample(100, 10, out _);
        Assert.Single(t.Unattributed);
        Assert.Empty(t.Sessions);
    }

    [Fact]
    public void BeginEndsThePreviousSession()
    {
        var t = new PageTracker();
        t.Begin(0, "agent show", 0);
        t.Begin(500, "addon setup", 0);
        Assert.Equal(500, t.Sessions[0].EndMs);
        Assert.Equal(2, t.Sessions[1].Number);
    }
}

public class FriendDiffTests
{
    private static FriendSnapshot F(int index, ulong id, ulong state = 0, ushort world = 1, byte job = 19) =>
        new(index, id, "Name" + id, 1, world, 0, job, state, 0, null);

    private static Dictionary<ulong, FriendSnapshot> D(params FriendSnapshot[] f) => f.ToDictionary(x => x.ContentId);

    [Fact]
    public void ReportsChangedFieldsOfFriendsInBoth()
    {
        var changes = FriendDiff.Compare(D(F(0, 1), F(1, 2)), D(F(0, 1, state: 0x8000), F(1, 2, world: 5), F(2, 3)));
        Assert.Contains(changes, c => c is { ContentId: 1, Field: "State", Old: "0x0", New: "0x8000" });
        Assert.Contains(changes, c => c is { ContentId: 2, Field: "CurrentWorld", Old: "1", New: "5" });
        Assert.DoesNotContain(changes, c => c.ContentId == 3);
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void StatusRequestCollectsChangesWithinTheWindow()
    {
        var t = new StatusRequestTracker();
        t.OnRequest(1000, 7, "Pearlbook", true);
        var change = new FriendChange(7, "State", "0x0", "0x8000");
        Assert.NotNull(t.OnChange(1250, change));
        Assert.Null(t.OnChange(1000 + StatusRequestTracker.WindowMs + 1, change));
        Assert.Null(t.OnChange(1300, change with { ContentId = 8 }));
        var r = Assert.Single(t.Records);
        Assert.Equal(250, Assert.Single(r.Changes).AfterMs);
    }
}

public class RowMappingTests
{
    private static RowCapture Capture(string[] proxy, string[] index, string[] rows, string[]? buffers = null)
    {
        var ids = proxy.Select((n, i) => (n, id: (ulong)(100 + i))).ToDictionary(p => p.n, p => p.id);
        return new RowCapture(0, "test",
            proxy.Select((n, i) => new FriendSnapshot(i, ids[n], n, 1, 1, 0, 19, 0, 0, null)).ToList(),
            index.Select((n, i) => new IndexSnapshot(i, ids[n], 1)).ToList(),
            rows.Select((n, i) => new RowSnapshot(i, n, 90, 0, 0, "", "")).ToList(),
            0, -1, -1, -1, buffers ?? []);
    }

    [Fact]
    public void RowsInProxyOrder()
    {
        var m = RowMapping.Analyze(Capture(["A", "B", "C"], ["A", "B", "C"], ["A", "B", "C"]), new Labels());
        Assert.Equal(3, m.RowsAtSameProxyIndex);
        Assert.Equal(3, m.RowsMatchingIndexData);
        Assert.True(m.IndexDataInProxyOrder);
        Assert.Empty(m.Mismatches);
    }

    [Fact]
    public void RowsFollowingTheIndexNotTheProxy()
    {
        var m = RowMapping.Analyze(Capture(["A", "B", "C"], ["C", "A", "B"], ["C", "A", "B"]), new Labels());
        Assert.Equal(0, m.RowsAtSameProxyIndex);
        Assert.Equal(3, m.RowsMatchingIndexData);
        Assert.False(m.IndexDataInProxyOrder);
    }

    [Fact]
    public void GroupMarksInRowNamesStillMatch()
    {
        var m = RowMapping.Analyze(Capture(["Ann Lee", "Bob Ray"], ["Ann Lee", "Bob Ray"], ["\u2605Ann Lee", "Bob Ray"]), new Labels());
        Assert.Equal(2, m.RowsAtSameProxyIndex);
        Assert.Empty(m.Mismatches);
    }

    [Fact]
    public void NameBuffersAreComparedBySlot()
    {
        var m = RowMapping.Analyze(Capture(["A", "B"], ["A", "B"], ["B", "A"], ["\u2666A", "B", ""]), new Labels());
        Assert.Equal(2, m.NameBuffersFilled);
        Assert.Equal(2, m.NameBuffersAtProxySlot);
        Assert.Equal(0, m.NameBuffersAtRowSlot);
    }

    [Fact]
    public void UnknownNamesAreMismatches()
    {
        var m = RowMapping.Analyze(Capture(["A"], ["A"], ["Z"]), new Labels());
        Assert.Equal(0, m.RowsMatchedByName);
        Assert.Single(m.Mismatches);
    }
}

public class ReportTests
{
    [Fact]
    public void ReportHidesNamesUnlessAsked()
    {
        var data = new ResearchData();
        data.Labels.Remember(42, "Secret Name");
        data.Names[42] = "Secret Name";
        data.StatusRequests.OnRequest(10, 42, "game", true);
        data.Log(10, EventKind.StatusRequest, $"status request set for {data.Labels.For(42)}");

        var hidden = data.BuildReport("header", includeNames: false);
        Assert.DoesNotContain("Secret Name", hidden);
        Assert.Contains("F001", hidden);

        var shown = data.BuildReport("header", includeNames: true);
        Assert.Contains("Secret Name", shown);
    }

    [Fact]
    public void LabelsAreStableAndOrdered()
    {
        var labels = new Labels();
        Assert.Equal("F001", labels.For(9));
        Assert.Equal("F002", labels.For(3));
        Assert.Equal("F001", labels.For(9));
        Assert.Equal("-", labels.For(0));
        labels.Remember(3, "Bob");
        Assert.Equal("F002", labels.ForName("Bob"));
        Assert.Equal("?", labels.ForName("Nobody"));
        Assert.Equal("F002", labels.ForName("\u2663Bob"));
    }

    [Fact]
    public void EventLogIsCapped()
    {
        var data = new ResearchData();
        for (var i = 0; i < ResearchData.MaxEvents + 5; i++) data.Log(i, EventKind.Note, "x");
        Assert.Equal(ResearchData.MaxEvents, data.Events.Count);
        Assert.Equal(5, data.DroppedEvents);
    }

    [Theory]
    [InlineData(0, "not a date")]
    [InlineData(1700000000, "2023-11-14 22:13 UTC")]
    public void TimeStampsReadAsDates(int value, string expected) => Assert.Equal(expected, ResearchData.AsDate(value));
}

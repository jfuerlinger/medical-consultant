using FhirWeb;

namespace FhirAgent.Tests;

/// <summary>Tests für den Donut "Kontakte nach Art": Zählung je Encounter.class und Segmente.</summary>
public class EncounterStatsTests
{
    static EncounterSummary Encounter(string? cls) => new("2026-01-01", cls, null, null, null, null);

    [Fact]
    public void CountByClass_GroupsByClassAsDelivered()
    {
        var counts = EncounterStats.CountByClass([Encounter("AMB"), Encounter("EMER"), Encounter("AMB"), Encounter("amb")]);

        Assert.Equal([new ClassCount("AMB", 2), new ClassCount("EMER", 1), new ClassCount("amb", 1)], counts);
    }

    [Fact]
    public void CountByClass_NullOrEmptyCountsAsOhneAngabe()
    {
        var counts = EncounterStats.CountByClass([Encounter(null), Encounter(""), Encounter("AMB")]);

        Assert.Equal([new ClassCount("ohne Angabe", 2), new ClassCount("AMB", 1)], counts);
    }

    [Fact]
    public void CountByClass_SortedByCountDescendingThenName()
    {
        var counts = EncounterStats.CountByClass(
            [Encounter("WELL"), Encounter("IMP"), Encounter("AMB"), Encounter("EMER"), Encounter("EMER"), Encounter("WELL"), Encounter("WELL")]);

        Assert.Equal(["WELL", "EMER", "AMB", "IMP"], counts.Select(c => c.Class));
        Assert.Equal(7, counts.Sum(c => c.Count));
    }

    [Fact]
    public void CountByClass_EmptyList_ReturnsEmpty()
    {
        Assert.Empty(EncounterStats.CountByClass([]));
        Assert.Empty(EncounterStats.Segments([]));
    }

    [Fact]
    public void Segments_ProportionalLengthsOffsetsAndRepeatingColors()
    {
        var segments = EncounterStats.Segments(
            [new("A", 8), new("B", 4), new("C", 4), new("D", 2), new("E", 2)]);

        Assert.Equal([40, 20, 20, 10, 10], segments.Select(s => Math.Round(s.Length, 6)));
        Assert.Equal([0, 40, 60, 80, 90], segments.Select(s => Math.Round(s.Offset, 6)));
        Assert.Equal([1, 2, 3, 4, 1], segments.Select(s => s.Color));
    }

    [Fact]
    public void Segments_SingleClass_FullCircle()
    {
        var segment = Assert.Single(EncounterStats.Segments([new("AMB", 20)]));
        Assert.Equal(100, segment.Length);
        Assert.Equal(0, segment.Offset);
    }
}

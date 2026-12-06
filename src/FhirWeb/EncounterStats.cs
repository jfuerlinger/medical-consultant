using FhirData;

namespace FhirWeb;

/// <summary>Anzahl Kontakte einer Art (Encounter.class.code wie geliefert).</summary>
public sealed record ClassCount(string Class, int Count);

/// <summary>Ein Donut-Segment auf einem Kreis mit pathLength 100: Länge, Startversatz und Farbe 1–4 (--c1 … --c4).</summary>
public sealed record DonutSegment(string Class, int Count, double Length, double Offset, int Color);

/// <summary>Reine Logik für den Donut "Kontakte nach Art".</summary>
public static class EncounterStats
{
    public const string NoClass = "ohne Angabe";

    /// <summary>Anzahl je Art, absteigend nach Anzahl, dann nach Name; fehlende oder leere Art als "ohne Angabe".</summary>
    public static List<ClassCount> CountByClass(IEnumerable<EncounterSummary> encounters) =>
        encounters
            .GroupBy(e => string.IsNullOrEmpty(e.Class) ? NoClass : e.Class)
            .Select(g => new ClassCount(g.Key, g.Count()))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Class, StringComparer.Ordinal)
            .ToList();

    /// <summary>Segmente in der Reihenfolge der Zählung; Farben wiederholen sich ab der fünften Art.</summary>
    public static List<DonutSegment> Segments(IReadOnlyList<ClassCount> counts)
    {
        var total = counts.Sum(c => c.Count);
        var segments = new List<DonutSegment>();
        var offset = 0.0;
        for (var i = 0; i < counts.Count; i++)
        {
            var length = 100.0 * counts[i].Count / total;
            segments.Add(new DonutSegment(counts[i].Class, counts[i].Count, length, offset, i % 4 + 1));
            offset += length;
        }
        return segments;
    }
}

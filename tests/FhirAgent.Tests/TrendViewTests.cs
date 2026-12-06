using FhirWeb;

namespace FhirAgent.Tests;

/// <summary>Tests für die Hauptkarte der Akte: Query-Werte, Zeitraumfilter, letzter Wert und Delta.</summary>
public class TrendViewTests
{
    static readonly DateOnly Today = new(2026, 12, 5);

    static List<TrendPoint> Points(params string[] dates) => dates.Select(d => new TrendPoint(d, 6, "%")).ToList();

    static List<string> Filtered(TimeRange range, params string[] dates) =>
        TrendView.Filter(Points(dates), p => p.Date, range, Today).Select(p => p.Date).ToList();

    [Theory]
    [InlineData("hba1c", Metric.HbA1c)]
    [InlineData("blutdruck", Metric.BloodPressure)]
    [InlineData(null, Metric.HbA1c)]
    [InlineData("", Metric.HbA1c)]
    [InlineData("foo", Metric.HbA1c)]
    [InlineData("Blutdruck", Metric.HbA1c)]
    public void ParseMetric_UnknownFallsBackToHbA1c(string? value, Metric expected) =>
        Assert.Equal(expected, TrendView.ParseMetric(value));

    [Theory]
    [InlineData("1j", TimeRange.OneYear)]
    [InlineData("5j", TimeRange.FiveYears)]
    [InlineData("alles", TimeRange.All)]
    [InlineData(null, TimeRange.All)]
    [InlineData("bar", TimeRange.All)]
    [InlineData("1w", TimeRange.All)]
    public void ParseRange_UnknownFallsBackToAll(string? value, TimeRange expected) =>
        Assert.Equal(expected, TrendView.ParseRange(value));

    [Fact]
    public void QueryValues_RoundTrip()
    {
        foreach (var metric in Enum.GetValues<Metric>())
            Assert.Equal(metric, TrendView.ParseMetric(TrendView.QueryValue(metric)));
        foreach (var range in Enum.GetValues<TimeRange>())
            Assert.Equal(range, TrendView.ParseRange(TrendView.QueryValue(range)));
    }

    [Fact]
    public void Filter_OneYear_KeepsBoundaryDate() =>
        Assert.Equal(["2025-12-05", "2026-06-01"], Filtered(TimeRange.OneYear, "2025-12-04", "2025-12-05", "2026-06-01"));

    [Fact]
    public void Filter_FiveYears_KeepsBoundaryDate() =>
        Assert.Equal(["2021-12-05", "2024-01-01"], Filtered(TimeRange.FiveYears, "2021-12-04", "2021-12-05", "2024-01-01"));

    [Fact]
    public void Filter_All_KeepsEverything() =>
        Assert.Equal(["1990", "2000-05", "2026-12-05"], Filtered(TimeRange.All, "1990", "2000-05", "2026-12-05"));

    [Fact]
    public void Filter_PartialDates_StartOfYearOrMonth()
    {
        // "2025-12" = 2025-12-01 liegt vor der Grenze 2025-12-05, "2026" = 2026-01-01 danach
        Assert.Equal(["2026"], Filtered(TimeRange.OneYear, "2025-12", "2026"));
        // Grenze am Monatsanfang: "2021-12" = 2021-12-01 bei heute 2026-12-01 eingeschlossen
        Assert.Equal(["2021-12"], TrendView.Filter(Points("2021-11", "2021-12"), p => p.Date, TimeRange.FiveYears, new DateOnly(2026, 12, 1))
            .Select(p => p.Date));
    }

    [Fact]
    public void Filter_NothingInRange_ReturnsEmpty() =>
        Assert.Empty(Filtered(TimeRange.OneYear, "2020-01-01", "2024-05-05"));

    [Fact]
    public void Latest_GermanFormatWithUnit()
    {
        Assert.Equal("6,4 %", TrendView.Latest(new TrendPoint("2026-01-01", 6.4, "%")));
        Assert.Equal("7 %", TrendView.Latest(new TrendPoint("2026-01-01", 7.0, "%")));
        Assert.Equal("5,5", TrendView.Latest(new TrendPoint("2026-01-01", 5.5, null)));
        Assert.Equal("132/84,5 mm[Hg]", TrendView.Latest(new BloodPressurePoint("2026-01-01", 132, 84.5, "mm[Hg]")));
    }

    [Fact]
    public void Delta_NoneWithLessThanTwoPoints()
    {
        Assert.Null(TrendView.Delta(new List<TrendPoint>()));
        Assert.Null(TrendView.Delta([new TrendPoint("2026-01-01", 6.4, "%")]));
        Assert.Null(TrendView.Delta(new List<BloodPressurePoint>()));
        Assert.Null(TrendView.Delta([new BloodPressurePoint("2026-01-01", 120, 80, "mm[Hg]")]));
    }

    [Fact]
    public void Delta_LastMinusSecondToLast()
    {
        Assert.Equal("−0,3", TrendView.Delta([new TrendPoint("2025-01-01", 7.0, "%"), new TrendPoint("2025-06-01", 6.7, "%"), new TrendPoint("2026-01-01", 6.4, "%")]));
        Assert.Equal("+1,25", TrendView.Delta([new TrendPoint("2025-01-01", 5.5, "%"), new TrendPoint("2026-01-01", 6.75, "%")]));
        Assert.Equal("±0", TrendView.Delta([new TrendPoint("2025-01-01", 6.4, "%"), new TrendPoint("2026-01-01", 6.4, "%")]));
    }

    [Fact]
    public void Delta_BloodPressure_SystolicSlashDiastolic()
    {
        Assert.Equal("+4/−2", TrendView.Delta([new BloodPressurePoint("2025-01-01", 128, 86, "mm[Hg]"), new BloodPressurePoint("2026-01-01", 132, 84, "mm[Hg]")]));
        Assert.Equal("±0/+1", TrendView.Delta([new BloodPressurePoint("2025-01-01", 120, 80, "mm[Hg]"), new BloodPressurePoint("2026-01-01", 120, 81, "mm[Hg]")]));
    }

    [Theory]
    [InlineData(-0.3, "−0,3")]
    [InlineData(4, "+4")]
    [InlineData(0, "±0")]
    [InlineData(0.004, "±0")]
    [InlineData(-0.004, "±0")]
    [InlineData(1.23456, "+1,23")]
    [InlineData(-12.5, "−12,5")]
    public void FormatDelta_GermanWithSign(double delta, string expected) =>
        Assert.Equal(expected, TrendView.FormatDelta(delta));
}

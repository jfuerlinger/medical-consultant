using System.Globalization;
using FhirData;

namespace FhirWeb;

/// <summary>Messgröße der Hauptkarte (Query-Parameter <c>messung</c>).</summary>
public enum Metric { HbA1c, BloodPressure }

/// <summary>Zeitraum der Hauptkarte (Query-Parameter <c>zeitraum</c>).</summary>
public enum TimeRange { OneYear, FiveYears, All }

/// <summary>
/// Reine Logik der Hauptkarte in der Akte: Query-Werte, Zeitraumfilter, letzter Wert und Delta zur vorherigen Messung.
/// Anzeigezahlen de-DE, ohne Bewertung der Richtung.
/// </summary>
public static class TrendView
{
    static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");

    /// <summary><c>blutdruck</c> → Blutdruck, alles andere (auch fehlend oder unbekannt) → HbA1c.</summary>
    public static Metric ParseMetric(string? value) => value == "blutdruck" ? Metric.BloodPressure : Metric.HbA1c;

    /// <summary><c>1j</c>, <c>5j</c>, sonst (auch fehlend oder unbekannt) alles.</summary>
    public static TimeRange ParseRange(string? value) => value switch
    {
        "1j" => TimeRange.OneYear,
        "5j" => TimeRange.FiveYears,
        _ => TimeRange.All,
    };

    public static string QueryValue(Metric metric) => metric == Metric.BloodPressure ? "blutdruck" : "hba1c";

    public static string QueryValue(TimeRange range) => range switch
    {
        TimeRange.OneYear => "1j",
        TimeRange.FiveYears => "5j",
        _ => "alles",
    };

    // FHIR erlaubt Teil-Daten ("2020", "2020-03"): auf den Monats- bzw. Jahresanfang legen
    public static DateOnly ParseDate(string date) => date.Length switch
    {
        4 => new DateOnly(int.Parse(date, CultureInfo.InvariantCulture), 1, 1),
        7 => DateOnly.ParseExact(date, "yyyy-MM", CultureInfo.InvariantCulture),
        _ => DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary>Punkte ab heute minus 1 bzw. 5 Jahre (Grenzdatum eingeschlossen); bei <see cref="TimeRange.All"/> alle.</summary>
    public static List<T> Filter<T>(IReadOnlyList<T> points, Func<T, string> date, TimeRange range, DateOnly today)
    {
        if (range == TimeRange.All) return [.. points];
        var from = today.AddYears(range == TimeRange.OneYear ? -1 : -5);
        return points.Where(p => ParseDate(date(p)) >= from).ToList();
    }

    /// <summary>Letzter Wert mit Einheit wie geliefert, z. B. "6,4 %".</summary>
    public static string Latest(TrendPoint point) => WithUnit(Number(point.Value), point.Unit);

    /// <summary>Letzter Blutdruck als "systolisch/diastolisch Einheit", z. B. "132/84 mm[Hg]".</summary>
    public static string Latest(BloodPressurePoint point) =>
        WithUnit($"{Number(point.Systolic)}/{Number(point.Diastolic)}", point.Unit);

    /// <summary>Letzter minus vorletzter Wert, z. B. "−0,3"; null bei weniger als zwei Punkten.</summary>
    public static string? Delta(IReadOnlyList<TrendPoint> points) =>
        points.Count < 2 ? null : FormatDelta(points[^1].Value - points[^2].Value);

    /// <summary>Delta systolisch/diastolisch, z. B. "+4/−2"; null bei weniger als zwei Punkten.</summary>
    public static string? Delta(IReadOnlyList<BloodPressurePoint> points) =>
        points.Count < 2
            ? null
            : $"{FormatDelta(points[^1].Systolic - points[^2].Systolic)}/{FormatDelta(points[^1].Diastolic - points[^2].Diastolic)}";

    /// <summary>Auf höchstens 2 Nachkommastellen gerundet, mit "+" oder "−" (U+2212); keine Änderung als "±0".</summary>
    public static string FormatDelta(double delta)
    {
        var rounded = Math.Round(delta, 2);
        if (rounded == 0) return "±0";
        return (rounded > 0 ? "+" : "−") + Number(Math.Abs(rounded));
    }

    static string Number(double value) => value.ToString(German);

    static string WithUnit(string value, string? unit) => string.IsNullOrEmpty(unit) ? value : $"{value} {unit}";
}

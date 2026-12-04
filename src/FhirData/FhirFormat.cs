using System.Globalization;
using System.Text.Json.Nodes;

namespace FhirData;

/// <summary>Helfer, die FHIR-JSON-Felder in kompakte Strings umwandeln (für Agent und Web-UI).</summary>
public static class FhirFormat
{
    public static string? Str(JsonNode? node, string key) => node?[key]?.GetValue<string>();

    /// <summary>Kürzt FHIR-Datum/-Zeitpunkt auf YYYY-MM-DD.</summary>
    public static string? Date(string? fhirDate) => fhirDate is { Length: >= 10 } ? fhirDate[..10] : fhirDate;

    /// <summary>Anzeigetext eines CodeableConcept: text, sonst coding[0].display, sonst coding[0].code.</summary>
    public static string? Text(JsonNode? concept) =>
        concept?["text"]?.GetValue<string>() ?? concept?["coding"]?[0]?["display"]?.GetValue<string>()
        ?? concept?["coding"]?[0]?["code"]?.GetValue<string>();

    public static string? Code(JsonNode? concept) => concept?["coding"]?[0]?["code"]?.GetValue<string>();

    public static string PersonName(JsonNode p)
    {
        var name = p["name"]?[0];
        var given = string.Join(" ", (name?["given"]?.AsArray() ?? []).Select(g => g?.GetValue<string>()));
        return $"{given} {name?["family"]?.GetValue<string>()}".Trim();
    }

    /// <summary>Wert als kompakter String, inkl. Komponenten (z. B. Blutdruck "128/84 mm[Hg]").</summary>
    public static string? Value(JsonNode o)
    {
        if (o["valueQuantity"] is { } q) return Quantity(q);
        if (o["valueCodeableConcept"] is { } cc) return Text(cc);
        if (o["valueString"] is { } s) return s.GetValue<string>();

        if (o["component"]?.AsArray() is { Count: > 0 } components)
        {
            // Blutdruck kompakt als systolisch/diastolisch
            var sys = components.FirstOrDefault(c => Code(c?["code"]) == "8480-6")?["valueQuantity"];
            var dia = components.FirstOrDefault(c => Code(c?["code"]) == "8462-4")?["valueQuantity"];
            if (sys is not null && dia is not null)
                return $"{Num(sys)}/{Num(dia)} {sys["unit"]?.GetValue<string>()}";

            return string.Join("; ", components.Select(c => $"{Text(c?["code"])}: {(c?["valueQuantity"] is { } cq ? Quantity(cq) : Text(c?["valueCodeableConcept"]))}"));
        }
        return null;
    }

    static string Quantity(JsonNode q) => $"{Num(q)} {q["unit"]?.GetValue<string>()}".Trim();

    static string Num(JsonNode q) =>
        Math.Round(q["value"]!.GetValue<double>(), 1).ToString(CultureInfo.InvariantCulture);
}

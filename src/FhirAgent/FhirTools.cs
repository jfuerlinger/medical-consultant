using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FhirAgent;

/// <summary>
/// Die Tools, die das Modell aufrufen darf. Jedes Tool fragt HAPI FHIR ab und
/// kürzt das Bundle auf kompaktes JSON (nur klinisch relevante Felder), um das Kontextfenster zu schonen.
/// </summary>
public sealed class FhirTools(FhirClient fhir)
{
    const int MaxSeriesPoints = 40;
    const int MaxEncounters = 20;

    static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Blutdruck: Einzelwerte stecken in Synthea als Komponenten im Panel 85354-9
    static readonly Dictionary<string, string> LoincAliases = new()
    {
        ["8480-6"] = "85354-9", // systolisch
        ["8462-4"] = "85354-9", // diastolisch
    };

    /// <summary>Tool-Schemas im Ollama/OpenAI-Format für den "tools"-Parameter.</summary>
    public static JsonArray Definitions => [
        Tool("search_patient",
            "Sucht Patienten nach Namen (Vor- und/oder Nachname). Liefert patient_id, Name, Geschlecht, Geburtsdatum. " +
            "Immer zuerst aufrufen, um die patient_id zu ermitteln.",
            new() { ["name"] = Prop("string", "Name oder Namensteil, z. B. 'Maria Huber' oder 'Huber'") },
            ["name"]),
        Tool("get_conditions",
            "Liefert die Diagnosen/Erkrankungen (FHIR Condition) eines Patienten mit Status (active/resolved) und Datum.",
            new() { ["patient_id"] = Prop("string", "FHIR-ID des Patienten aus search_patient") },
            ["patient_id"]),
        Tool("get_observations",
            "Liefert Labor- und Vitalwerte (FHIR Observation). Ohne loinc_code: jeweils der letzte Wert pro Messgröße (Übersicht). " +
            "Mit loinc_code: Zeitreihe dieser Messgröße. Wichtige LOINC-Codes: 4548-4 HbA1c, 85354-9 Blutdruck (systolisch/diastolisch), " +
            "2339-0 Glukose, 2093-3 Cholesterin gesamt, 2085-9 HDL, 18262-6 LDL, 2571-8 Triglyceride, 39156-5 BMI, " +
            "29463-7 Körpergewicht, 8867-4 Herzfrequenz, 33914-3 eGFR, 2160-0 Kreatinin.",
            new()
            {
                ["patient_id"] = Prop("string", "FHIR-ID des Patienten aus search_patient"),
                ["loinc_code"] = Prop("string", "Optional: LOINC-Code der Messgröße, z. B. '4548-4'"),
                ["date_from"] = Prop("string", "Optional: nur Werte ab diesem Datum (YYYY-MM-DD)"),
            },
            ["patient_id"]),
        Tool("get_medications",
            "Liefert Medikamentenverordnungen (FHIR MedicationRequest) mit Status (active = aktuell, stopped = abgesetzt), " +
            "Verordnungsdatum und Verordnungsgrund (Diagnose).",
            new() { ["patient_id"] = Prop("string", "FHIR-ID des Patienten aus search_patient") },
            ["patient_id"]),
        Tool("get_encounters",
            $"Liefert die letzten {MaxEncounters} Arztbesuche/Kontakte (FHIR Encounter) mit Datum, Art, Grund und Einrichtung.",
            new() { ["patient_id"] = Prop("string", "FHIR-ID des Patienten aus search_patient") },
            ["patient_id"]),
    ];

    /// <summary>Führt einen Tool-Call aus. Fehler werden als Text ans Modell zurückgegeben, nicht geworfen.</summary>
    public async Task<string> ExecuteAsync(string name, JsonObject args, CancellationToken ct)
    {
        try
        {
            object result = name switch
            {
                "search_patient" => await SearchPatientAsync(Required(args, "name"), ct),
                "get_conditions" => await GetConditionsAsync(PatientId(args), ct),
                "get_observations" => await GetObservationsAsync(PatientId(args), Optional(args, "loinc_code"), Optional(args, "date_from"), ct),
                "get_medications" => await GetMedicationsAsync(PatientId(args), ct),
                "get_encounters" => await GetEncountersAsync(PatientId(args), ct),
                _ => new { error = $"Unbekanntes Tool '{name}'." },
            };
            return JsonSerializer.Serialize(result, Compact);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
        {
            return JsonSerializer.Serialize(new { error = ex.Message }, Compact);
        }
    }

    // ───────────────────────────── Tools ─────────────────────────────

    async Task<object> SearchPatientAsync(string name, CancellationToken ct)
    {
        // Mehrere "name"-Parameter = UND-Verknüpfung, jeder Teil muss auf einen Namensteil passen
        var query = string.Join("&", name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => "name=" + Uri.EscapeDataString(part)));
        var patients = await fhir.SearchAsync($"Patient?{query}&_count=10", ct, maxResources: 10);

        return new
        {
            count = patients.Count,
            patients = patients.Select(p => new
            {
                patient_id = Str(p, "id"),
                name = PersonName(p),
                gender = Str(p, "gender"),
                birth_date = Str(p, "birthDate"),
                deceased = Str(p, "deceasedDateTime")?[..10],
                city = p["address"]?[0]?["city"]?.GetValue<string>(),
            }),
        };
    }

    async Task<object> GetConditionsAsync(string patientId, CancellationToken ct)
    {
        var conditions = await fhir.SearchAsync($"Condition?patient={patientId}&_count=200", ct);

        // Synthea legt chronische Diagnosen oft mehrfach an → pro Code zusammenfassen
        var grouped = conditions
            .GroupBy(c => Code(c["code"]) ?? Text(c["code"]))
            .Select(g =>
            {
                var latest = g.OrderByDescending(c => Str(c, "onsetDateTime")).First();
                return new
                {
                    diagnosis = Text(latest["code"]),
                    snomed = Code(latest["code"]),
                    status = Code(latest["clinicalStatus"]),
                    onset = Date(Str(latest, "onsetDateTime")),
                    resolved = Date(Str(latest, "abatementDateTime")),
                    occurrences = g.Count() > 1 ? g.Count() : (int?)null,
                };
            })
            .OrderBy(c => c.status == "active" ? 0 : 1)
            .ThenByDescending(c => c.onset)
            .ToList();

        return new { count = grouped.Count, conditions = grouped };
    }

    async Task<object> GetObservationsAsync(string patientId, string? loinc, string? dateFrom, CancellationToken ct)
    {
        var url = $"Observation?patient={patientId}&_sort=-date&_count=200";
        if (loinc is not null)
        {
            loinc = LoincAliases.GetValueOrDefault(loinc, loinc);
            url += "&code=http://loinc.org|" + Uri.EscapeDataString(loinc);
        }
        if (dateFrom is not null)
        {
            if (!DateOnly.TryParse(dateFrom, CultureInfo.InvariantCulture, out _))
                throw new ArgumentException($"date_from '{dateFrom}' ist kein Datum im Format YYYY-MM-DD.");
            url += "&date=ge" + dateFrom;
        }

        var observations = await fhir.SearchAsync(url, ct);

        if (loinc is null)
        {
            // Übersicht: nur der jüngste Wert je Messgröße (Liste ist bereits nach Datum absteigend sortiert)
            var latest = observations
                .GroupBy(o => Code(o["code"]))
                .Select(g => g.First())
                .Select(o => new { name = Text(o["code"]), loinc = Code(o["code"]), date = Date(Str(o, "effectiveDateTime")), value = Value(o) })
                .Where(o => o.value is not null)
                .ToList();
            return new { mode = "latest value per measurement", count = latest.Count, observations = latest };
        }

        var series = observations
            .Select(o => new { date = Date(Str(o, "effectiveDateTime")), value = Value(o) })
            .ToList();
        return new
        {
            mode = "time series (newest first)",
            name = observations.Count > 0 ? Text(observations[0]["code"]) : null,
            loinc,
            total = series.Count,
            truncated = series.Count > MaxSeriesPoints ? $"nur die {MaxSeriesPoints} neuesten Werte" : null,
            values = series.Take(MaxSeriesPoints),
        };
    }

    async Task<object> GetMedicationsAsync(string patientId, CancellationToken ct)
    {
        // Diagnosen mitladen, um reasonReference (Condition/xyz) in Klartext aufzulösen
        var requestsTask = fhir.SearchAsync($"MedicationRequest?patient={patientId}&_sort=-authoredon&_count=200", ct);
        var conditionsTask = fhir.SearchAsync($"Condition?patient={patientId}&_count=200&_elements=code", ct);
        await Task.WhenAll(requestsTask, conditionsTask);

        var conditionNames = conditionsTask.Result.ToDictionary(c => "Condition/" + Str(c, "id"), c => Text(c["code"]));

        // Wiederholte Verordnungen desselben Medikaments zusammenfassen
        var meds = requestsTask.Result
            .GroupBy(m => (Text(m["medicationCodeableConcept"]), Str(m, "status")))
            .Select(g =>
            {
                var latest = g.First(); // bereits nach authoredOn absteigend sortiert
                return new
                {
                    medication = g.Key.Item1,
                    status = g.Key.Item2,
                    last_prescribed = Date(Str(latest, "authoredOn")),
                    first_prescribed = g.Count() > 1 ? Date(Str(g.Last(), "authoredOn")) : null,
                    prescriptions = g.Count(),
                    reason = (latest["reasonReference"]?.AsArray() ?? [])
                        .Select(r => conditionNames.GetValueOrDefault(r?["reference"]?.GetValue<string>() ?? ""))
                        .FirstOrDefault(r => r is not null)
                        ?? Text(latest["reasonCode"]?[0]),
                    dosage = latest["dosageInstruction"]?[0]?["text"]?.GetValue<string>(),
                };
            })
            .OrderBy(m => m.status == "active" ? 0 : 1)
            .ThenByDescending(m => m.last_prescribed)
            .ToList();

        return new { count = meds.Count, medications = meds };
    }

    async Task<object> GetEncountersAsync(string patientId, CancellationToken ct)
    {
        var encounters = await fhir.SearchAsync($"Encounter?patient={patientId}&_sort=-date&_count={MaxEncounters}", ct, maxResources: MaxEncounters);
        return new
        {
            note = $"die {MaxEncounters} neuesten Kontakte",
            encounters = encounters.Select(e => new
            {
                date = Date(e["period"]?["start"]?.GetValue<string>()),
                @class = e["class"]?["code"]?.GetValue<string>(),
                type = Text(e["type"]?[0]),
                reason = Text(e["reasonCode"]?[0]),
                facility = e["serviceProvider"]?["display"]?.GetValue<string>(),
                practitioner = e["participant"]?[0]?["individual"]?["display"]?.GetValue<string>(),
            }),
        };
    }

    // ─────────────────────────── Helfer ───────────────────────────

    static JsonObject Tool(string name, string description, JsonObject properties, string[] required) => new()
    {
        ["type"] = "function",
        ["function"] = new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["parameters"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JsonArray(required.Select(r => (JsonNode)r!).ToArray()),
            },
        },
    };

    static JsonObject Prop(string type, string description) => new() { ["type"] = type, ["description"] = description };

    static string Required(JsonObject args, string key) =>
        Optional(args, key) ?? throw new ArgumentException($"Parameter '{key}' fehlt.");

    static string? Optional(JsonObject args, string key)
    {
        var node = args[key];
        var value = node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node?.ToJsonString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Akzeptiert "123" und "Patient/123" (Modelle liefern gern beides).</summary>
    static string PatientId(JsonObject args)
    {
        var id = Required(args, "patient_id");
        id = id.StartsWith("Patient/", StringComparison.OrdinalIgnoreCase) ? id[8..] : id;
        if (!id.All(c => char.IsLetterOrDigit(c) || c is '-' or '.'))
            throw new ArgumentException($"Ungültige patient_id '{id}'. Erst search_patient aufrufen.");
        return id;
    }

    static string? Str(JsonNode? node, string key) => node?[key]?.GetValue<string>();

    static string? Date(string? fhirDate) => fhirDate is { Length: >= 10 } ? fhirDate[..10] : fhirDate;

    static string? Text(JsonNode? concept) =>
        concept?["text"]?.GetValue<string>() ?? concept?["coding"]?[0]?["display"]?.GetValue<string>()
        ?? concept?["coding"]?[0]?["code"]?.GetValue<string>();

    static string? Code(JsonNode? concept) => concept?["coding"]?[0]?["code"]?.GetValue<string>();

    static string PersonName(JsonNode p)
    {
        var name = p["name"]?[0];
        var given = string.Join(" ", (name?["given"]?.AsArray() ?? []).Select(g => g?.GetValue<string>()));
        return $"{given} {name?["family"]?.GetValue<string>()}".Trim();
    }

    /// <summary>Wert als kompakter String, inkl. Komponenten (z. B. Blutdruck "128/84 mm[Hg]").</summary>
    static string? Value(JsonNode o)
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

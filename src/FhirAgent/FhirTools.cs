using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FhirData;
using static FhirData.FhirFormat;

namespace FhirAgent;

/// <summary>
/// Die Tools, die das Modell aufrufen darf. Jedes Tool fragt HAPI FHIR ab und
/// kürzt das Bundle auf kompaktes JSON (nur klinisch relevante Felder), um das Kontextfenster zu schonen.
/// </summary>
public sealed class FhirTools(FhirClient fhir)
{
    const int MaxSeriesPoints = 40;
    const int MaxEncounters = FhirRecords.MaxEncounters;

    readonly FhirRecords records = new(fhir);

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
        var patients = await records.SearchPatientsAsync(name, 10, ct);

        return new
        {
            count = patients.Count,
            patients = patients.Select(p => new
            {
                patient_id = p.Id,
                name = p.Name,
                gender = p.Gender,
                birth_date = p.BirthDate,
                deceased = p.Deceased,
                city = p.City,
            }),
        };
    }

    async Task<object> GetConditionsAsync(string patientId, CancellationToken ct)
    {
        var conditions = (await records.GetConditionsAsync(patientId, ct))
            .Select(c => new
            {
                diagnosis = c.Diagnosis,
                snomed = c.Snomed,
                status = c.Status,
                onset = c.Onset,
                resolved = c.Resolved,
                occurrences = c.Occurrences,
            })
            .ToList();

        return new { count = conditions.Count, conditions };
    }

    async Task<object> GetObservationsAsync(string patientId, string? loinc, string? dateFrom, CancellationToken ct)
    {
        if (dateFrom is not null && !DateOnly.TryParse(dateFrom, CultureInfo.InvariantCulture, out _))
            throw new ArgumentException($"date_from '{dateFrom}' ist kein Datum im Format YYYY-MM-DD.");

        if (loinc is null)
        {
            // Übersicht: nur der jüngste Wert je Messgröße
            var latest = (await records.GetLatestObservationsAsync(patientId, ct, dateFrom))
                .Select(o => new { name = o.Name, loinc = o.Loinc, date = o.Date, value = o.Value })
                .ToList();
            return new { mode = "latest value per measurement", count = latest.Count, observations = latest };
        }

        loinc = LoincAliases.GetValueOrDefault(loinc, loinc);
        var url = $"Observation?patient={patientId}&_sort=-date&_count=200&code=http://loinc.org|" + Uri.EscapeDataString(loinc);
        if (dateFrom is not null)
            url += "&date=ge" + dateFrom;

        var observations = await fhir.SearchAsync(url, ct);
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
        var meds = (await records.GetMedicationsAsync(patientId, ct))
            .Select(m => new
            {
                medication = m.Medication,
                status = m.Status,
                last_prescribed = m.LastPrescribed,
                first_prescribed = m.FirstPrescribed,
                prescriptions = m.Prescriptions,
                reason = m.Reason,
                dosage = m.Dosage,
            })
            .ToList();

        return new { count = meds.Count, medications = meds };
    }

    async Task<object> GetEncountersAsync(string patientId, CancellationToken ct)
    {
        var encounters = await records.GetEncountersAsync(patientId, ct);
        return new
        {
            note = $"die {MaxEncounters} neuesten Kontakte",
            encounters = encounters.Select(e => new
            {
                date = e.Date,
                @class = e.Class,
                type = e.Type,
                reason = e.Reason,
                facility = e.Facility,
                practitioner = e.Practitioner,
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
    static string PatientId(JsonObject args) =>
        FhirRecords.TryPatientId(Required(args, "patient_id"), out var id)
            ? id
            : throw new ArgumentException($"Ungültige patient_id '{id}'. Erst search_patient aufrufen.");
}

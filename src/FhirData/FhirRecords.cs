using System.Globalization;
using System.Text.Json.Nodes;
using static FhirData.FhirFormat;

namespace FhirData;

public sealed record PatientSummary(string? Id, string Name, string? Gender, string? BirthDate, string? Deceased, string? City);

public sealed record ConditionSummary(string? Diagnosis, string? Snomed, string? Status, string? Onset, string? Resolved, int? Occurrences);

public sealed record ObservationSummary(string? Name, string? Loinc, string? Date, string? Value);

public sealed record MedicationSummary(
    string? Medication, string? Status, string? LastPrescribed, string? FirstPrescribed, int Prescriptions, string? Reason, string? Dosage);

public sealed record EncounterSummary(string? Date, string? Class, string? Type, string? Reason, string? Facility, string? Practitioner);

public sealed record TrendPoint(string Date, double Value, string? Unit);

public sealed record BloodPressurePoint(string Date, double Systolic, double Diastolic, string? Unit);

/// <summary>
/// Liest Patientendaten über den FhirClient und bereitet sie als Anzeigemodelle auf
/// (Duplikate zusammengefasst, aktive Einträge zuerst). Gemeinsame Grundlage für FhirTools und die Web-UI.
/// </summary>
public sealed class FhirRecords(FhirClient fhir)
{
    public const int MaxEncounters = 20;
    public const int MaxTrendPoints = 200;

    /// <summary>
    /// Akzeptiert "123" und "Patient/123". <paramref name="id"/> ist die ID ohne Präfix;
    /// gültig (true) nur aus Buchstaben, Ziffern, '-' und '.', damit nichts in die Such-URL gelangt.
    /// </summary>
    public static bool TryPatientId(string input, out string id)
    {
        id = input.StartsWith("Patient/", StringComparison.OrdinalIgnoreCase) ? input[8..] : input;
        return id.Length > 0 && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '.');
    }

    /// <summary>Sucht nach Namensteilen (UND-verknüpft); ohne Namen die ersten Patienten des Servers.</summary>
    public async Task<List<PatientSummary>> SearchPatientsAsync(string? name, int limit, CancellationToken ct)
    {
        // Mehrere "name"-Parameter = UND-Verknüpfung, jeder Teil muss auf einen Namensteil passen
        var query = string.Join("&", (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => "name=" + Uri.EscapeDataString(part)));
        var url = query.Length > 0 ? $"Patient?{query}&_count={limit}" : $"Patient?_count={limit}";
        var patients = await fhir.SearchAsync(url, ct, maxResources: limit);
        return patients.Select(ToPatient).ToList();
    }

    /// <summary>Einzelner Patient per ID, null wenn es ihn nicht gibt.</summary>
    public async Task<PatientSummary?> GetPatientAsync(string patientId, CancellationToken ct)
    {
        var patients = await fhir.SearchAsync($"Patient?_id={Checked(patientId)}", ct, maxResources: 1);
        return patients.Count > 0 ? ToPatient(patients[0]) : null;
    }

    public async Task<List<ConditionSummary>> GetConditionsAsync(string patientId, CancellationToken ct)
    {
        var conditions = await fhir.SearchAsync($"Condition?patient={Checked(patientId)}&_count=200", ct);

        // Synthea legt chronische Diagnosen oft mehrfach an → pro Code zusammenfassen
        return conditions
            .GroupBy(c => Code(c["code"]) ?? Text(c["code"]))
            .Select(g =>
            {
                var latest = g.OrderByDescending(c => Str(c, "onsetDateTime")).First();
                return new ConditionSummary(
                    Diagnosis: Text(latest["code"]),
                    Snomed: Code(latest["code"]),
                    Status: Code(latest["clinicalStatus"]),
                    Onset: Date(Str(latest, "onsetDateTime")),
                    Resolved: Date(Str(latest, "abatementDateTime")),
                    Occurrences: g.Count() > 1 ? g.Count() : null);
            })
            .OrderBy(c => c.Status == "active" ? 0 : 1)
            .ThenByDescending(c => c.Onset)
            .ToList();
    }

    /// <summary>
    /// Übersicht: der jüngste Wert je Messgröße, Einträge ohne Wert entfallen.
    /// Optional nur Werte ab <paramref name="dateFrom"/> (YYYY-MM-DD).
    /// </summary>
    public async Task<List<ObservationSummary>> GetLatestObservationsAsync(string patientId, CancellationToken ct, string? dateFrom = null)
    {
        var url = $"Observation?patient={Checked(patientId)}&_sort=-date&_count=200";
        if (dateFrom is not null)
        {
            if (!DateOnly.TryParse(dateFrom, CultureInfo.InvariantCulture, out _))
                throw new ArgumentException($"'{dateFrom}' ist kein Datum im Format YYYY-MM-DD.");
            url += "&date=ge" + dateFrom;
        }

        var observations = await fhir.SearchAsync(url, ct);

        // Liste ist bereits nach Datum absteigend sortiert
        return observations
            .GroupBy(o => Code(o["code"]))
            .Select(g => g.First())
            .Select(o => new ObservationSummary(Text(o["code"]), Code(o["code"]), Date(Str(o, "effectiveDateTime")), Value(o)))
            .Where(o => o.Value is not null)
            .ToList();
    }

    /// <summary>Verlauf HbA1c (LOINC 4548-4): die <see cref="MaxTrendPoints"/> neuesten Werte, ältester zuerst.</summary>
    public async Task<List<TrendPoint>> GetHbA1cTrendAsync(string patientId, CancellationToken ct)
    {
        var observations = await GetTrendObservationsAsync(patientId, "4548-4", ct);
        return observations
            .Select(o => (Date: Date(Str(o, "effectiveDateTime")), Quantity: o["valueQuantity"]))
            .Where(o => o.Date is not null && Number(o.Quantity) is not null)
            .Select(o => new TrendPoint(o.Date!, Number(o.Quantity)!.Value, Str(o.Quantity, "unit")))
            .OrderBy(p => p.Date, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Verlauf Blutdruck (Panel LOINC 85354-9, Komponenten 8480-6 systolisch / 8462-4 diastolisch):
    /// die <see cref="MaxTrendPoints"/> neuesten Werte, ältester zuerst.
    /// </summary>
    public async Task<List<BloodPressurePoint>> GetBloodPressureTrendAsync(string patientId, CancellationToken ct)
    {
        var observations = await GetTrendObservationsAsync(patientId, "85354-9", ct);
        return observations
            .Select(o =>
            {
                var components = o["component"]?.AsArray() ?? [];
                return (
                    Date: Date(Str(o, "effectiveDateTime")),
                    Sys: components.FirstOrDefault(c => Code(c?["code"]) == "8480-6")?["valueQuantity"],
                    Dia: components.FirstOrDefault(c => Code(c?["code"]) == "8462-4")?["valueQuantity"]);
            })
            .Where(o => o.Date is not null && Number(o.Sys) is not null && Number(o.Dia) is not null)
            .Select(o => new BloodPressurePoint(o.Date!, Number(o.Sys)!.Value, Number(o.Dia)!.Value, Str(o.Sys, "unit")))
            .OrderBy(p => p.Date, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<List<MedicationSummary>> GetMedicationsAsync(string patientId, CancellationToken ct)
    {
        patientId = Checked(patientId);

        // Diagnosen mitladen, um reasonReference (Condition/xyz) in Klartext aufzulösen
        var requestsTask = fhir.SearchAsync($"MedicationRequest?patient={patientId}&_sort=-authoredon&_count=200", ct);
        var conditionsTask = fhir.SearchAsync($"Condition?patient={patientId}&_count=200&_elements=code", ct);
        await Task.WhenAll(requestsTask, conditionsTask);

        var conditionNames = conditionsTask.Result.ToDictionary(c => "Condition/" + Str(c, "id"), c => Text(c["code"]));

        // Wiederholte Verordnungen desselben Medikaments zusammenfassen
        return requestsTask.Result
            .GroupBy(m => (Text(m["medicationCodeableConcept"]), Str(m, "status")))
            .Select(g =>
            {
                var latest = g.First(); // bereits nach authoredOn absteigend sortiert
                return new MedicationSummary(
                    Medication: g.Key.Item1,
                    Status: g.Key.Item2,
                    LastPrescribed: Date(Str(latest, "authoredOn")),
                    FirstPrescribed: g.Count() > 1 ? Date(Str(g.Last(), "authoredOn")) : null,
                    Prescriptions: g.Count(),
                    Reason: (latest["reasonReference"]?.AsArray() ?? [])
                        .Select(r => conditionNames.GetValueOrDefault(r?["reference"]?.GetValue<string>() ?? ""))
                        .FirstOrDefault(r => r is not null)
                        ?? Text(latest["reasonCode"]?[0]),
                    Dosage: latest["dosageInstruction"]?[0]?["text"]?.GetValue<string>());
            })
            .OrderBy(m => m.Status == "active" ? 0 : 1)
            .ThenByDescending(m => m.LastPrescribed)
            .ToList();
    }

    /// <summary>Die neuesten <see cref="MaxEncounters"/> Kontakte.</summary>
    public async Task<List<EncounterSummary>> GetEncountersAsync(string patientId, CancellationToken ct)
    {
        var encounters = await fhir.SearchAsync(
            $"Encounter?patient={Checked(patientId)}&_sort=-date&_count={MaxEncounters}", ct, maxResources: MaxEncounters);
        return encounters.Select(e => new EncounterSummary(
                Date: Date(e["period"]?["start"]?.GetValue<string>()),
                Class: e["class"]?["code"]?.GetValue<string>(),
                Type: Text(e["type"]?[0]),
                Reason: Text(e["reasonCode"]?[0]),
                Facility: e["serviceProvider"]?["display"]?.GetValue<string>(),
                Practitioner: e["participant"]?[0]?["individual"]?["display"]?.GetValue<string>()))
            .ToList();
    }

    /// <summary>Die neuesten Observations eines LOINC-Codes (absteigend nach Datum, höchstens <see cref="MaxTrendPoints"/>).</summary>
    Task<List<JsonObject>> GetTrendObservationsAsync(string patientId, string loinc, CancellationToken ct) =>
        fhir.SearchAsync(
            $"Observation?patient={Checked(patientId)}&code=http://loinc.org|{loinc}&_sort=-date&_count={MaxTrendPoints}",
            ct, maxResources: MaxTrendPoints);

    /// <summary>valueQuantity.value als Zahl, sonst null.</summary>
    static double? Number(JsonNode? quantity) =>
        quantity?["value"] is JsonValue v && v.TryGetValue<double>(out var number) ? number : null;

    static PatientSummary ToPatient(JsonObject p) => new(
        Id: Str(p, "id"),
        Name: PersonName(p),
        Gender: Str(p, "gender"),
        BirthDate: Str(p, "birthDate"),
        Deceased: Str(p, "deceasedDateTime")?[..10],
        City: p["address"]?[0]?["city"]?.GetValue<string>());

    /// <summary>Jede ID, die in eine Such-URL geht, wird geprüft (auch wenn der Aufrufer das schon getan hat).</summary>
    static string Checked(string patientId) =>
        TryPatientId(patientId, out var id) ? id : throw new ArgumentException($"Ungültige Patienten-ID '{id}'.");
}

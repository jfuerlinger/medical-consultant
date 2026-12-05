using System.Net;
using System.Text.Json.Nodes;

namespace FhirAgent.Tests;

/// <summary>Tests für die gemeinsame Aufbereitung FhirRecords gegen einen gefälschten FHIR-Server (nur synthetische Daten).</summary>
public class FhirRecordsTests
{
    readonly FakeFhirHandler handler = new();
    readonly FhirRecords records;
    readonly CancellationToken ct = CancellationToken.None;

    public FhirRecordsTests()
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://fhir.test/fhir/") };
        records = new FhirRecords(new FhirClient(http));
    }

    /// <summary>Query-Parameter einer angefragten URL, unescaped, in Reihenfolge.</summary>
    static List<(string Key, string Value)> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Select(p => (Uri.UnescapeDataString(p[0]), Uri.UnescapeDataString(p.Length > 1 ? p[1] : "")))
            .ToList();

    static string Param(Uri uri, string key) => Query(uri).Single(p => p.Key == key).Value;

    static JsonObject Patient(string id, string family, params string[] given) => new()
    {
        ["resourceType"] = "Patient",
        ["id"] = id,
        ["name"] = new JsonArray(new JsonObject { ["family"] = family, ["given"] = new JsonArray(given.Select(g => (JsonNode)g!).ToArray()) }),
        ["gender"] = "male",
        ["birthDate"] = "1948-11-02",
        ["deceasedDateTime"] = "2023-07-15T04:12:00+02:00",
        ["address"] = new JsonArray(new JsonObject { ["city"] = "Graz" }),
    };

    static JsonObject Condition(string id, string code, string text, string status, string onset) => new()
    {
        ["resourceType"] = "Condition",
        ["id"] = id,
        ["clinicalStatus"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["code"] = status }) },
        ["code"] = new JsonObject
        {
            ["text"] = text,
            ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://snomed.info/sct", ["code"] = code }),
        },
        ["onsetDateTime"] = onset,
    };

    static JsonObject Observation(string code, string text, string date, double? value = null, string unit = "")
    {
        var observation = new JsonObject
        {
            ["resourceType"] = "Observation",
            ["code"] = new JsonObject
            {
                ["text"] = text,
                ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://loinc.org", ["code"] = code }),
            },
            ["effectiveDateTime"] = date,
        };
        if (value is not null) observation["valueQuantity"] = new JsonObject { ["value"] = value, ["unit"] = unit };
        return observation;
    }

    static JsonObject Component(string code, double value) => new()
    {
        ["code"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://loinc.org", ["code"] = code }) },
        ["valueQuantity"] = new JsonObject { ["value"] = value, ["unit"] = "mm[Hg]" },
    };

    static JsonObject MedicationRequest(string medication, string status, string authoredOn, string? reasonReference = null)
    {
        var request = new JsonObject
        {
            ["resourceType"] = "MedicationRequest",
            ["status"] = status,
            ["medicationCodeableConcept"] = new JsonObject { ["text"] = medication },
            ["authoredOn"] = authoredOn,
            ["dosageInstruction"] = new JsonArray(new JsonObject { ["text"] = "1x täglich (Test)" }),
        };
        if (reasonReference is not null)
            request["reasonReference"] = new JsonArray(new JsonObject { ["reference"] = reasonReference });
        return request;
    }

    static JsonObject Encounter(string start) => new()
    {
        ["resourceType"] = "Encounter",
        ["class"] = new JsonObject { ["code"] = "AMB" },
        ["type"] = new JsonArray(new JsonObject { ["text"] = "Testkontrolle" }),
        ["period"] = new JsonObject { ["start"] = start },
        ["reasonCode"] = new JsonArray(new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["display"] = "Testanlass" }) }),
        ["serviceProvider"] = new JsonObject { ["display"] = "Testklinik Süd" },
        ["participant"] = new JsonArray(new JsonObject { ["individual"] = new JsonObject { ["display"] = "Dr. Test Beispiel" } }),
    };

    // ───────────────────────────── Patientensuche ─────────────────────────────

    [Fact]
    public async Task SearchPatients_TwoWords_SendsAndParametersWithLimit()
    {
        handler.Respond("Patient");

        await records.SearchPatientsAsync("Test&Muster  Huber", 20, ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/fhir/Patient", request.AbsolutePath);
        Assert.Equal(["Test&Muster", "Huber"], Query(request).Where(p => p.Key == "name").Select(p => p.Value));
        Assert.Contains("name=Test%26Muster", request.Query);
        Assert.Equal("20", Param(request, "_count"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SearchPatients_WithoutName_ListsFirstPatients(string? name)
    {
        handler.Respond("Patient");

        await records.SearchPatientsAsync(name, 20, ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("?_count=20", request.Query);
    }

    [Fact]
    public async Task SearchPatients_MoreThanLimitInBundle_ReturnsLimit()
    {
        handler.Respond("Patient", Enumerable.Range(0, 25).Select(i => Patient($"syn-{i}", "Test", "Person")).ToArray());

        var patients = await records.SearchPatientsAsync(null, 20, ct);

        Assert.Equal(20, patients.Count);
    }

    [Fact]
    public async Task SearchPatients_MapsFields()
    {
        handler.Respond("Patient", Patient("syn-pat-2", "Muster", "Franz", "Testmann"));

        var patient = Assert.Single(await records.SearchPatientsAsync("Franz", 20, ct));

        Assert.Equal(new PatientSummary("syn-pat-2", "Franz Testmann Muster", "male", "1948-11-02", "2023-07-15", "Graz"), patient);
    }

    // ───────────────────────────── Einzelpatient ─────────────────────────────

    [Fact]
    public async Task GetPatient_Found_QueriesById()
    {
        handler.Respond("Patient", Patient("syn-pat-2", "Muster", "Franz"));

        var patient = await records.GetPatientAsync("syn-pat-2", ct);

        Assert.Equal("Franz Muster", patient?.Name);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/fhir/Patient", request.AbsolutePath);
        Assert.Equal("syn-pat-2", Param(request, "_id"));
    }

    [Fact]
    public async Task GetPatient_NotFound_ReturnsNull()
    {
        handler.Respond("Patient");

        Assert.Null(await records.GetPatientAsync("gibtesnicht", ct));
    }

    // ───────────────────────────── Patienten-ID ─────────────────────────────

    [Theory]
    [InlineData("123", "123")]
    [InlineData("syn-pat.1", "syn-pat.1")]
    [InlineData("Patient/123", "123")]
    [InlineData("patient/123", "123")]
    public void TryPatientId_Valid(string input, string expected)
    {
        Assert.True(FhirRecords.TryPatientId(input, out var id));
        Assert.Equal(expected, id);
    }

    [Theory]
    [InlineData("1&x=2")]
    [InlineData("1%26x%3D2")]
    [InlineData("1 2")]
    [InlineData("../Condition")]
    [InlineData("")]
    public void TryPatientId_Invalid(string input) =>
        Assert.False(FhirRecords.TryPatientId(input, out _));

    [Fact]
    public async Task InjectedPatientId_ThrowsWithoutRequest()
    {
        handler.Respond("Patient").Respond("Condition");

        await Assert.ThrowsAsync<ArgumentException>(() => records.GetPatientAsync("1&x=2", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => records.GetConditionsAsync("1&x=2", ct));

        Assert.Empty(handler.Requests);
    }

    // ───────────────────────────── Diagnosen ─────────────────────────────

    [Fact]
    public async Task GetConditions_GroupsByCode_ActiveFirst_CountsOccurrences()
    {
        handler.Respond("Condition",
            Condition("c1", "10001", "Testdiagnose A", "resolved", "2010-02-01T08:00:00+01:00"),
            Condition("c2", "20002", "Testdiagnose B", "active", "2005-06-01T08:00:00+01:00"),
            Condition("c3", "10001", "Testdiagnose A", "resolved", "2019-04-10T08:00:00+01:00"),
            Condition("c4", "30003", "Testdiagnose C", "active", "2015-01-01T08:00:00+01:00"));

        var conditions = await records.GetConditionsAsync("123", ct);

        Assert.Equal("123", Param(Assert.Single(handler.Requests), "patient"));
        Assert.Equal(["30003", "20002", "10001"], conditions.Select(c => c.Snomed));
        Assert.Equal([null, null, 2], conditions.Select(c => c.Occurrences));
        Assert.Equal("2019-04-10", conditions[2].Onset);
    }

    // ───────────────────────────── Beobachtungen ─────────────────────────────

    [Fact]
    public async Task GetLatestObservations_NewestValuePerCode_BloodPressureAsSysDia()
    {
        var panel = Observation("85354-9", "Blutdruck", "2024-03-03T10:00:00+01:00");
        panel["component"] = new JsonArray(Component("8480-6", 128), Component("8462-4", 84));
        handler.Respond("Observation",
            Observation("4548-4", "HbA1c", "2024-05-02T09:00:00+02:00", 7.1, "%"),
            panel,
            Observation("4548-4", "HbA1c", "2023-11-20T09:00:00+01:00", 6.5, "%"),
            Observation("99999-9", "Ohne Wert", "2023-10-01T09:00:00+02:00"));

        var observations = await records.GetLatestObservationsAsync("123", ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("-date", Param(request, "_sort"));
        Assert.Equal(
            [new("HbA1c", "4548-4", "2024-05-02", "7.1 %"), new ObservationSummary("Blutdruck", "85354-9", "2024-03-03", "128/84 mm[Hg]")],
            observations);
    }

    // ───────────────────────────── Verläufe ─────────────────────────────

    static JsonObject BloodPressure(string date, params JsonObject[] components)
    {
        var panel = Observation("85354-9", "Blutdruck", date);
        panel["component"] = new JsonArray(components);
        return panel;
    }

    [Fact]
    public async Task GetHbA1cTrend_SortedAscending_QueriesNewestByCode()
    {
        handler.Respond("Observation",
            Observation("4548-4", "HbA1c", "2024-05-02T09:00:00+02:00", 7.14, "%"),
            Observation("4548-4", "HbA1c", "2023-11-20T09:00:00+01:00", 6.5, "%"),
            Observation("4548-4", "HbA1c", "2015-03-01T09:00:00+01:00", 5.9, "%"));

        var trend = await records.GetHbA1cTrendAsync("123", ct);

        Assert.Equal(
            [new("2015-03-01", 5.9, "%"), new("2023-11-20", 6.5, "%"), new TrendPoint("2024-05-02", 7.14, "%")],
            trend);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/fhir/Observation", request.AbsolutePath);
        Assert.Equal("123", Param(request, "patient"));
        Assert.Equal("http://loinc.org|4548-4", Param(request, "code"));
        Assert.Equal("-date", Param(request, "_sort"));
        Assert.Equal("200", Param(request, "_count"));
    }

    [Fact]
    public async Task GetBloodPressureTrend_SysDiaFromComponents_QueriesPanelCode()
    {
        handler.Respond("Observation",
            BloodPressure("2024-03-03T10:00:00+01:00", Component("8480-6", 128), Component("8462-4", 84)),
            BloodPressure("2022-01-10T10:00:00+01:00", Component("8462-4", 79.5), Component("8480-6", 121)));

        var trend = await records.GetBloodPressureTrendAsync("123", ct);

        Assert.Equal(
            [new("2022-01-10", 121, 79.5, "mm[Hg]"), new BloodPressurePoint("2024-03-03", 128, 84, "mm[Hg]")],
            trend);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://loinc.org|85354-9", Param(request, "code"));
        Assert.Equal("-date", Param(request, "_sort"));
        Assert.Equal("200", Param(request, "_count"));
    }

    [Fact]
    public async Task Trends_EmptyBundle_ReturnEmptyLists()
    {
        handler.Respond("Observation");

        Assert.Empty(await records.GetHbA1cTrendAsync("123", ct));
        Assert.Empty(await records.GetBloodPressureTrendAsync("123", ct));
    }

    [Fact]
    public async Task Trends_WithoutNumbers_AreSkipped()
    {
        var withoutDate = Observation("4548-4", "HbA1c", "2020-01-01", 6.0, "%");
        withoutDate.Remove("effectiveDateTime");
        handler.Respond("Observation",
            Observation("4548-4", "HbA1c", "2024-05-02T09:00:00+02:00", 7.1, "%"),
            Observation("4548-4", "HbA1c", "2023-11-20T09:00:00+01:00"),
            withoutDate);

        Assert.Equal([new TrendPoint("2024-05-02", 7.1, "%")], await records.GetHbA1cTrendAsync("123", ct));

        handler.Respond("Observation",
            BloodPressure("2024-03-03T10:00:00+01:00", Component("8480-6", 128), Component("8462-4", 84)),
            BloodPressure("2023-03-03T10:00:00+01:00", Component("8480-6", 131)));

        Assert.Equal([new BloodPressurePoint("2024-03-03", 128, 84, "mm[Hg]")], await records.GetBloodPressureTrendAsync("123", ct));
    }

    [Fact]
    public async Task Trends_InjectedPatientId_ThrowWithoutRequest()
    {
        handler.Respond("Observation");

        await Assert.ThrowsAsync<ArgumentException>(() => records.GetHbA1cTrendAsync("1&x=2", ct));
        await Assert.ThrowsAsync<ArgumentException>(() => records.GetBloodPressureTrendAsync("1&x=2", ct));

        Assert.Empty(handler.Requests);
    }

    // ───────────────────────────── Medikation ─────────────────────────────

    [Fact]
    public async Task GetMedications_GroupsPrescriptions_ResolvesReason_ActiveFirst()
    {
        handler.Respond("MedicationRequest",
            MedicationRequest("Testmedikament B 10 MG", "stopped", "2024-01-01T10:00:00+01:00"),
            MedicationRequest("Testmedikament A 500 MG", "active", "2023-05-01T10:00:00+02:00", "Condition/syn-cond-1"),
            MedicationRequest("Testmedikament A 500 MG", "active", "2019-01-15T10:00:00+01:00"));
        handler.Respond("Condition", Condition("syn-cond-1", "10001", "Testdiagnose aus Condition", "active", "2018-01-01"));

        var meds = await records.GetMedicationsAsync("123", ct);

        Assert.Equal(["/fhir/Condition", "/fhir/MedicationRequest"], handler.Requests.Select(r => r.AbsolutePath).Order());
        Assert.Equal(2, meds.Count);
        Assert.Equal(
            new MedicationSummary("Testmedikament A 500 MG", "active", "2023-05-01", "2019-01-15", 2, "Testdiagnose aus Condition", "1x täglich (Test)"),
            meds[0]);
        Assert.Equal("stopped", meds[1].Status);
        Assert.Null(meds[1].FirstPrescribed);
        Assert.Null(meds[1].Reason);
    }

    // ───────────────────────────── Kontakte ─────────────────────────────

    [Fact]
    public async Task GetEncounters_MapsFields()
    {
        handler.Respond("Encounter", Encounter("2024-02-29T14:30:00+01:00"));

        var encounter = Assert.Single(await records.GetEncountersAsync("123", ct));

        Assert.Equal(new EncounterSummary("2024-02-29", "AMB", "Testkontrolle", "Testanlass", "Testklinik Süd", "Dr. Test Beispiel"), encounter);
        Assert.Equal("-date", Param(Assert.Single(handler.Requests), "_sort"));
    }

    [Fact]
    public async Task GetEncounters_25InBundle_ReturnsAtMost20()
    {
        var start = new DateTime(2024, 6, 1);
        handler.Respond("Encounter", Enumerable.Range(0, 25).Select(i => Encounter(start.AddDays(-i).ToString("yyyy-MM-dd"))).ToArray());

        var encounters = await records.GetEncountersAsync("123", ct);

        Assert.Equal(20, encounters.Count);
        Assert.Equal("20", Param(Assert.Single(handler.Requests), "_count"));
    }

    // ───────────────────────────── Fehler ─────────────────────────────

    [Fact]
    public async Task ServerError_Throws()
    {
        handler.Respond("Condition", HttpStatusCode.InternalServerError, "interner Testfehler");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => records.GetConditionsAsync("123", ct));
        Assert.Contains("500", ex.Message);
    }
}

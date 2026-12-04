using System.Net;
using System.Text.Json.Nodes;

namespace FhirAgent.Tests;

/// <summary>Tests für FhirTools.ExecuteAsync gegen einen gefälschten FHIR-Server (nur synthetische Daten).</summary>
public class FhirToolsTests
{
    readonly FakeFhirHandler handler = new();
    readonly FhirTools tools;

    public FhirToolsTests()
    {
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://fhir.test/fhir/") };
        tools = new FhirTools(new FhirClient(http));
    }

    async Task<JsonNode> Execute(string name, JsonObject args) =>
        JsonNode.Parse(await tools.ExecuteAsync(name, args, CancellationToken.None))!;

    /// <summary>Query-Parameter einer angefragten URL, unescaped, in Reihenfolge.</summary>
    static List<(string Key, string Value)> Query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .Select(p => (Uri.UnescapeDataString(p[0]), Uri.UnescapeDataString(p.Length > 1 ? p[1] : "")))
            .ToList();

    static string Param(Uri uri, string key) => Query(uri).Single(p => p.Key == key).Value;

    static string? Str(JsonNode? node) => node?.GetValue<string>();

    // ───────────────────────────── patient_id ─────────────────────────────

    [Theory]
    [InlineData("123")]
    [InlineData("Patient/123")]
    [InlineData("patient/123")]
    public async Task PatientId_PlainAndPrefixed_QueryPatient123(string patientId)
    {
        handler.Respond("Condition");

        var result = await Execute("get_conditions", new() { ["patient_id"] = patientId });

        Assert.Null(result["error"]);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/fhir/Condition", request.AbsolutePath);
        Assert.Equal("123", Param(request, "patient"));
    }

    [Fact]
    public async Task PatientId_WithQueryInjection_ReturnsErrorWithoutRequest()
    {
        handler.Respond("Condition");

        var result = await Execute("get_conditions", new() { ["patient_id"] = "1&x=2" });

        Assert.NotNull(Str(result["error"]));
        Assert.Empty(handler.Requests);
    }

    // ───────────────────────────── search_patient ─────────────────────────────

    [Fact]
    public async Task SearchPatient_DoubleSpace_SendsTwoNameParameters()
    {
        handler.Respond("Patient");

        await Execute("search_patient", new() { ["name"] = "Maria  Huber" });

        var request = Assert.Single(handler.Requests);
        var names = Query(request).Where(p => p.Key == "name").Select(p => p.Value).ToList();
        Assert.Equal(["Maria", "Huber"], names);
        Assert.Contains("name=Maria", request.Query);
        Assert.Contains("name=Huber", request.Query);
        Assert.Equal("10", Param(request, "_count"));
    }

    [Fact]
    public async Task SearchPatient_SpecialCharacter_IsUrlEscaped()
    {
        handler.Respond("Patient");

        await Execute("search_patient", new() { ["name"] = "Test&Muster Huber" });

        var request = Assert.Single(handler.Requests);
        Assert.Contains("name=Test%26Muster", request.Query);
        Assert.Equal(["Test&Muster", "Huber"], Query(request).Where(p => p.Key == "name").Select(p => p.Value));
    }

    [Fact]
    public async Task SearchPatient_MapsPatientFields()
    {
        handler.Respond("Patient", new JsonObject
        {
            ["resourceType"] = "Patient",
            ["id"] = "syn-pat-1",
            ["name"] = new JsonArray(new JsonObject { ["family"] = "Huber", ["given"] = new JsonArray("Maria", "Testine") }),
            ["gender"] = "female",
            ["birthDate"] = "1956-03-14",
            ["address"] = new JsonArray(new JsonObject { ["city"] = "Wien" }),
        });

        var result = await Execute("search_patient", new() { ["name"] = "Maria Huber" });

        Assert.Equal(1, result["count"]!.GetValue<int>());
        var patient = result["patients"]![0]!;
        Assert.Equal("syn-pat-1", Str(patient["patient_id"]));
        Assert.Equal("Maria Testine Huber", Str(patient["name"]));
        Assert.Equal("female", Str(patient["gender"]));
        Assert.Equal("1956-03-14", Str(patient["birth_date"]));
        Assert.Equal("Wien", Str(patient["city"]));
        Assert.Null(patient["deceased"]);
    }

    // ───────────────────────────── get_conditions ─────────────────────────────

    static JsonObject Condition(string id, string code, string text, string status, string onset, string? abatement = null)
    {
        var condition = new JsonObject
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
        if (abatement is not null) condition["abatementDateTime"] = abatement;
        return condition;
    }

    [Fact]
    public async Task GetConditions_GroupsByCode_LatestDecides_ActiveFirst()
    {
        handler.Respond("Condition",
            Condition("c1", "10001", "Testdiagnose A", "active", "2010-02-01T08:00:00+01:00"),
            Condition("c2", "20002", "Testdiagnose B", "active", "2005-06-01T08:00:00+01:00"),
            Condition("c3", "10001", "Testdiagnose A", "resolved", "2019-04-10T08:00:00+01:00", "2020-01-05T08:00:00+01:00"));

        var result = await Execute("get_conditions", new() { ["patient_id"] = "123" });

        Assert.Equal("123", Param(Assert.Single(handler.Requests), "patient"));
        Assert.Equal(2, result["count"]!.GetValue<int>());
        var conditions = result["conditions"]!.AsArray();

        // active (älter) vor resolved (jünger)
        Assert.Equal("20002", Str(conditions[0]!["snomed"]));
        Assert.Equal("active", Str(conditions[0]!["status"]));
        Assert.Null(conditions[0]!["occurrences"]);

        var grouped = conditions[1]!;
        Assert.Equal("10001", Str(grouped["snomed"]));
        Assert.Equal(2, grouped["occurrences"]!.GetValue<int>());
        Assert.Equal("resolved", Str(grouped["status"]));
        Assert.Equal("2019-04-10", Str(grouped["onset"]));
        Assert.Equal("2020-01-05", Str(grouped["resolved"]));
    }

    // ───────────────────────────── get_observations ─────────────────────────────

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

    [Theory]
    [InlineData("8480-6")]
    [InlineData("8462-4")]
    public async Task GetObservations_BloodPressureAlias_QueriesPanelCode(string loinc)
    {
        handler.Respond("Observation");

        var result = await Execute("get_observations", new() { ["patient_id"] = "123", ["loinc_code"] = loinc });

        Assert.Equal("85354-9", Str(result["loinc"]));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://loinc.org|85354-9", Param(request, "code"));
    }

    [Fact]
    public async Task GetObservations_InvalidDateFrom_ReturnsErrorWithoutRequest()
    {
        handler.Respond("Observation");

        var result = await Execute("get_observations", new() { ["patient_id"] = "123", ["date_from"] = "gestern" });

        Assert.NotNull(Str(result["error"]));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetObservations_ValidDateFrom_AddsDateParameter()
    {
        handler.Respond("Observation");

        await Execute("get_observations", new() { ["patient_id"] = "123", ["date_from"] = "2024-01-31" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal("ge2024-01-31", Param(request, "date"));
        Assert.Contains("date=ge2024-01-31", request.Query);
        Assert.Equal("-date", Param(request, "_sort"));
    }

    [Fact]
    public async Task GetObservations_WithoutCode_ReturnsLatestValuePerCode()
    {
        // Bundle ist (wie vom Server mit _sort=-date) bereits absteigend nach Datum sortiert
        handler.Respond("Observation",
            Observation("4548-4", "HbA1c", "2024-05-02T09:00:00+02:00", 7.1, "%"),
            Observation("29463-7", "Körpergewicht", "2024-04-01T09:00:00+02:00", 82.4, "kg"),
            Observation("4548-4", "HbA1c", "2023-11-20T09:00:00+01:00", 6.5, "%"),
            Observation("99999-9", "Ohne Wert", "2023-10-01T09:00:00+02:00"));

        var result = await Execute("get_observations", new() { ["patient_id"] = "123" });

        Assert.Equal("latest value per measurement", Str(result["mode"]));
        Assert.DoesNotContain(Query(Assert.Single(handler.Requests)), p => p.Key == "code");
        var observations = result["observations"]!.AsArray();
        Assert.Equal(2, result["count"]!.GetValue<int>());
        Assert.Equal(2, observations.Count);

        var hba1c = Assert.Single(observations, o => Str(o!["loinc"]) == "4548-4")!;
        Assert.Equal("7.1 %", Str(hba1c["value"]));
        Assert.Equal("2024-05-02", Str(hba1c["date"]));
        var weight = Assert.Single(observations, o => Str(o!["loinc"]) == "29463-7")!;
        Assert.Equal("82.4 kg", Str(weight["value"]));
        Assert.DoesNotContain(observations, o => Str(o!["loinc"]) == "99999-9");
    }

    [Fact]
    public async Task GetObservations_TimeSeriesOver40_IsTruncated()
    {
        var start = new DateTime(2024, 6, 1);
        var values = Enumerable.Range(0, 45)
            .Select(i => Observation("2339-0", "Glukose", start.AddDays(-i).ToString("yyyy-MM-dd"), 100 + i, "mg/dL"))
            .ToArray();
        handler.Respond("Observation", values);

        var result = await Execute("get_observations", new() { ["patient_id"] = "123", ["loinc_code"] = "2339-0" });

        Assert.Equal(45, result["total"]!.GetValue<int>());
        Assert.Equal(40, result["values"]!.AsArray().Count);
        Assert.NotNull(result["truncated"]);
        Assert.Equal("2024-06-01", Str(result["values"]![0]!["date"]));
        Assert.Equal("Glukose", Str(result["name"]));
    }

    [Fact]
    public async Task GetObservations_BloodPressureComponents_FormatAsSystolicDiastolic()
    {
        var panel = Observation("85354-9", "Blutdruck", "2024-03-03T10:00:00+01:00");
        panel["component"] = new JsonArray(Component("8480-6", 128), Component("8462-4", 84));
        handler.Respond("Observation", panel);

        var result = await Execute("get_observations", new() { ["patient_id"] = "123", ["loinc_code"] = "85354-9" });

        Assert.Equal(1, result["total"]!.GetValue<int>());
        Assert.Null(result["truncated"]);
        Assert.Equal("128/84 mm[Hg]", Str(result["values"]![0]!["value"]));
    }

    // ───────────────────────────── get_medications ─────────────────────────────

    static JsonObject MedicationRequest(string medication, string status, string authoredOn, string? reasonReference = null, string? reasonCode = null)
    {
        var request = new JsonObject
        {
            ["resourceType"] = "MedicationRequest",
            ["status"] = status,
            ["medicationCodeableConcept"] = new JsonObject { ["text"] = medication },
            ["authoredOn"] = authoredOn,
        };
        if (reasonReference is not null)
            request["reasonReference"] = new JsonArray(new JsonObject { ["reference"] = reasonReference });
        if (reasonCode is not null)
            request["reasonCode"] = new JsonArray(new JsonObject { ["text"] = reasonCode });
        return request;
    }

    [Fact]
    public async Task GetMedications_GroupsPrescriptions_ResolvesReasons()
    {
        // nach authoredOn absteigend, wie vom Server mit _sort=-authoredon
        handler.Respond("MedicationRequest",
            MedicationRequest("Testmedikament A 500 MG", "active", "2023-05-01T10:00:00+02:00", reasonReference: "Condition/syn-cond-1"),
            MedicationRequest("Testmedikament B 10 MG", "stopped", "2022-02-02T10:00:00+01:00",
                reasonReference: "Condition/unbekannt", reasonCode: "Testgrund aus reasonCode"),
            MedicationRequest("Testmedikament A 500 MG", "active", "2021-03-01T10:00:00+01:00"),
            MedicationRequest("Testmedikament A 500 MG", "active", "2019-01-15T10:00:00+01:00"));
        handler.Respond("Condition",
            Condition("syn-cond-1", "10001", "Testdiagnose aus Condition", "active", "2018-01-01"),
            Condition("syn-cond-2", "20002", "Andere Testdiagnose", "active", "2017-01-01"));

        var result = await Execute("get_medications", new() { ["patient_id"] = "123" });

        var paths = handler.Requests.Select(r => r.AbsolutePath).Order().ToList();
        Assert.Equal(["/fhir/Condition", "/fhir/MedicationRequest"], paths);
        Assert.All(handler.Requests, r => Assert.Equal("123", Param(r, "patient")));

        Assert.Equal(2, result["count"]!.GetValue<int>());
        var meds = result["medications"]!.AsArray();

        var grouped = Assert.Single(meds, m => Str(m!["medication"]) == "Testmedikament A 500 MG")!;
        Assert.Equal(3, grouped["prescriptions"]!.GetValue<int>());
        Assert.Equal("2023-05-01", Str(grouped["last_prescribed"]));
        Assert.Equal("2019-01-15", Str(grouped["first_prescribed"]));
        Assert.Equal("Testdiagnose aus Condition", Str(grouped["reason"]));

        var single = Assert.Single(meds, m => Str(m!["medication"]) == "Testmedikament B 10 MG")!;
        Assert.Equal(1, single["prescriptions"]!.GetValue<int>());
        Assert.Null(single["first_prescribed"]);
        Assert.Equal("Testgrund aus reasonCode", Str(single["reason"]));
    }

    // ───────────────────────────── get_encounters ─────────────────────────────

    static JsonObject Encounter(string start) => new()
    {
        ["resourceType"] = "Encounter",
        ["class"] = new JsonObject { ["code"] = "AMB" },
        ["type"] = new JsonArray(new JsonObject { ["text"] = "Testkontrolle" }),
        ["period"] = new JsonObject { ["start"] = start },
        ["reasonCode"] = new JsonArray(new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["display"] = "Testanlass" }) }),
        ["serviceProvider"] = new JsonObject { ["display"] = "Testklinik Nord" },
        ["participant"] = new JsonArray(new JsonObject { ["individual"] = new JsonObject { ["display"] = "Dr. Test Muster" } }),
    };

    [Fact]
    public async Task GetEncounters_MapsFields()
    {
        handler.Respond("Encounter", Encounter("2024-02-29T14:30:00+01:00"));

        var result = await Execute("get_encounters", new() { ["patient_id"] = "123" });

        var request = Assert.Single(handler.Requests);
        Assert.Equal("20", Param(request, "_count"));
        Assert.Contains("_count=20", request.Query);

        var encounter = Assert.Single(result["encounters"]!.AsArray())!;
        Assert.Equal("2024-02-29", Str(encounter["date"]));
        Assert.Equal("AMB", Str(encounter["class"]));
        Assert.Equal("Testkontrolle", Str(encounter["type"]));
        Assert.Equal("Testanlass", Str(encounter["reason"]));
        Assert.Equal("Testklinik Nord", Str(encounter["facility"]));
        Assert.Equal("Dr. Test Muster", Str(encounter["practitioner"]));
    }

    [Fact]
    public async Task GetEncounters_25InBundle_ReturnsNewest20()
    {
        var start = new DateTime(2024, 6, 1);
        handler.Respond("Encounter", Enumerable.Range(0, 25).Select(i => Encounter(start.AddDays(-i).ToString("yyyy-MM-dd"))).ToArray());

        var result = await Execute("get_encounters", new() { ["patient_id"] = "123" });

        var encounters = result["encounters"]!.AsArray();
        Assert.Equal(20, encounters.Count);
        Assert.Equal("2024-06-01", Str(encounters[0]!["date"]));
    }

    // ───────────────────────────── Fehler ─────────────────────────────

    [Fact]
    public async Task UnknownTool_ReturnsError()
    {
        var result = await Execute("delete_patient", new() { ["patient_id"] = "123" });

        Assert.NotNull(Str(result["error"]));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("search_patient")]
    [InlineData("get_conditions")]
    [InlineData("get_observations")]
    [InlineData("get_medications")]
    [InlineData("get_encounters")]
    public async Task MissingRequiredParameter_ReturnsError(string tool)
    {
        var result = await Execute(tool, []);

        Assert.NotNull(Str(result["error"]));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ServerError_ReturnsError()
    {
        handler.Respond("Condition", HttpStatusCode.InternalServerError, "interner Testfehler");

        var result = await Execute("get_conditions", new() { ["patient_id"] = "123" });

        Assert.Contains("500", Str(result["error"]));
    }
}

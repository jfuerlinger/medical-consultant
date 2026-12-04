# medical-consultant – MedGemma Tool-Calling gegen HAPI FHIR

Lokales Test-Setup: ein LLM (MedGemma 2 via Ollama) beantwortet klinische Fragen, indem es per
Tool-Calling eine FHIR-Akte abfragt. **Ausschließlich synthetische Daten (Synthea), keine echten Patientendaten.**

## Architektur

```
                 ┌──────────────────────────────── macOS (M4, 32 GB) ────────────────────────────────┐
                 │                                                                                    │
  Frage ──►  ┌───┴──────────────────┐  POST /api/chat (messages + tools)   ┌────────────────────────┐ │
             │  FhirAgent (.NET 11) │ ───────────────────────────────────► │  Ollama  :11434        │ │
             │                      │ ◄─────────────── tool_calls / Antwort│  medgemma2:e4b / 26b   │ │
             │  AgentLoop           │                                      │  gemma4:26b            │ │
             │   ├ max. Iterationen │                                      └────────────────────────┘ │
             │   └ Konsolen-Logging │                                                                 │
             │  FhirTools           │  GET Patient/Condition/Observation/  ┌────────────────────────┐ │
             │   └ Bundle kürzen    │      MedicationRequest/Encounter     │  HAPI FHIR R4  :8080   │ │
             │                      │ ───────────────────────────────────► │  (Container)           │ │
  Antwort ◄──└───┬──────────────────┘ ◄──────────────── FHIR-Bundle (JSON) └──────────┬─────────────┘ │
                 │                                                                    │ JDBC          │
                 │   Synthea (Java, Region AT) ── FHIR-Transaktions-Bundles ──►  ┌────▼───────────┐   │
                 │   scripts/generate-patients.ps1 + scripts/load-fhir.ps1      │ PostgreSQL 16  │   │
                 │                                                              │ Volume         │   │
                 │                                                              │ hapi-pgdata    │   │
                 │                                                              └────────────────┘   │
                 └────────────────────────────────────────────────────────────────────────────────────┘
```

**Agent-Loop:** Frage + Tool-Schemas an Ollama → Modell liefert `tool_calls` → `FhirTools` führt FHIR-Suchen aus,
kürzt die Bundles auf kompaktes JSON (nur relevante Felder, Duplikate zusammengefasst) → Ergebnis als
`role: tool`-Nachricht zurück → Wiederholung bis zur finalen Antwort oder `--max-iterations` (Default 8).

| Tool | FHIR-Abfrage | Kürzung |
|---|---|---|
| `search_patient(name)` | `Patient?name=…&name=…` | ID, Name, Geschlecht, Geburtsdatum, Ort |
| `get_conditions(patient_id)` | `Condition?patient=…` | pro SNOMED-Code zusammengefasst, aktive zuerst |
| `get_observations(patient_id, loinc_code?, date_from?)` | `Observation?patient=…&code=…&date=ge…` | ohne Code: letzter Wert je Messgröße; mit Code: Zeitreihe (max. 40) |
| `get_medications(patient_id)` | `MedicationRequest?patient=…` + `Condition` | pro Medikament/Status zusammengefasst, Grund aufgelöst |
| `get_encounters(patient_id)` | `Encounter?patient=…&_sort=-date` | die 20 neuesten |

## Voraussetzungen

- Podman (läuft hier bereits) **oder** Docker Desktop – `compose.yaml` funktioniert mit beiden
- Ollama ≥ 0.40, Java (für Synthea), .NET 11 SDK, PowerShell 7 (`pwsh`) für die Skripte
- Modelle: `ollama pull medgemma2:e4b`, optional `medgemma2:26b`, `gemma4:26b`

> Alle Befehle unten sind für **pwsh** (Backtick `` ` `` = Zeilenfortsetzung). In zsh vorher `pwsh` starten.

## Start / Stop

```powershell
# FHIR-Server starten (erster Start ~1–2 min bis Schema angelegt)
podman compose up -d
# bereit, wenn das CapabilityStatement kommt:
Invoke-RestMethod http://localhost:8080/fhir/metadata | Select-Object fhirVersion, status

# stoppen (Daten bleiben im Volume)
podman compose stop

# komplett entfernen inkl. Daten
podman compose down -v
```

Web-UI von HAPI: <http://localhost:8080>

## Testdaten erzeugen und laden (einmalig)

```powershell
./scripts/generate-patients.ps1 -Count 50 -Region Wien
./scripts/load-fhir.ps1
```

## Agent ausführen

```powershell
cd src/FhirAgent

# einzelne Frage
dotnet run -- --question "Welche Diagnosen hat Patient Shalanda Barton?"

# die drei Standard-Testfragen für einen Patienten
dotnet run -- --patient "Ezekiel Walter"

# Modellvergleich → Markdown-Report in results/
dotnet run -- `
    --patient "Ezekiel Walter" `
    --models medgemma2:e4b,medgemma2:26b,gemma4:26b

# interaktiv
dotnet run
```

Weitere Optionen: `dotnet run -- --help` (`--think`, `--verbose`, `--max-iterations`, `--num-ctx`, …).

Ein Patient mit Diabetes/Hypertonie lässt sich so finden:

```powershell
# Patienten mit Diabetes mellitus Typ 2 (SNOMED 44054006)
(Invoke-RestMethod "http://localhost:8080/fhir/Patient?_has:Condition:patient:code=44054006").entry.resource |
    ForEach-Object { "$($_.id)  $($_.name[0].given -join ' ') $($_.name[0].family)" }
```

## Tests

```powershell
dotnet test tests/FhirAgent.Tests/FhirAgent.Tests.csproj
```

Die xUnit-Tests prüfen `FhirTools` gegen einen gefälschten FHIR-Server mit synthetischen Bundles;
dafür müssen weder der FHIR-Server noch Ollama laufen.

## Ausblick: Übertragung auf Azure (nicht umgesetzt)

| Lokal | Azure |
|---|---|
| HAPI FHIR + PostgreSQL | **Azure Health Data Services – FHIR-Service** (R4, gleiche REST-Such-API) |
| Synthea-Bundles per POST laden | `$import` (Bulk, NDJSON aus Storage) oder Transaction-Bundles; Synthea kann NDJSON exportieren |
| Ollama + MedGemma | **Microsoft Foundry**: MedGemma aus dem Foundry-Modellkatalog (Managed Compute) bzw. Healthcare-AI-Modelle; alternativ Azure OpenAI-Modelle als Vergleich |
| `HttpClient` ohne Auth | Managed Identity + `Azure.Identity` (`DefaultAzureCredential`), Rolle *FHIR Data Reader* (Least Privilege, nur lesen) |
| eigener Agent-Loop | 1:1 portierbar (OpenAI-kompatibles Tool-Schema). Alternativ **Foundry Agent Service** mit den 5 Tools als OpenAPI-/Function-Tools oder Microsoft Agent Framework (.NET) |
| Konsolen-Log | Application Insights / OpenTelemetry (GenAI-Semantik), Foundry Tracing |

Zu beachten: Bei echten Daten DSGVO/Art. 9 (Gesundheitsdaten), EU-Region, Private Endpoints, kein Logging
von PHI im Klartext, Medizinprodukte-Regulierung (MDR) sobald klinische Entscheidungen unterstützt werden.

## Bekannte Eigenheiten der Synthea-Daten

- Bei `-Seed 42`, Wien, 40–85 Jahre gut geeignete Testpatienten: **Ezekiel Walter**, **Shalanda Barton**
  (Diabetes Typ 2, KHK, viele HbA1c-/RR-Werte im letzten Jahr).
- Namen sind US-typisch (synthea-international übernimmt nur Geografie, Versorger und Demografie).
- Synthea erzeugt teils klinisch unplausible Werte (z. B. HbA1c 3,9 % bei insulinpflichtigem Diabetiker) und
  alte, nie abgesetzte Verordnungen mit Status `active` – gut, um zu prüfen, ob ein Modell Auffälligkeiten erkennt.
- Diagnosen enthalten auch soziale Befunde (SNOMED „(finding)/(situation)“, z. B. „Stress“, „Medication review due“).

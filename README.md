# medical-consultant – MedGemma Tool-Calling gegen HAPI FHIR

Lokales Test-Setup: ein LLM (MedGemma 2 via Ollama) beantwortet klinische Fragen, indem es per
Tool-Calling eine FHIR-Akte abfragt. **Ausschließlich synthetische Daten (Synthea), keine echten Patientendaten.**

## Architektur

```
                 ┌──────────────────────────────── macOS (M4, 32 GB) ────────────────────────────────┐
                 │  Aspire App Host (src/AppHost, `aspire run`) – Dashboard, Podman als Runtime       │
                 │                                                                                    │
  Frage ──►  ┌───┴──────────────────┐  POST /api/chat (messages + tools)   ┌────────────────────────┐ │
             │  FhirAgent (.NET 11) │ ───────────────────────────────────► │  Ollama  :11434        │ │
             │  Ressource fhir-agent│ ◄─────────────── tool_calls / Antwort│  extern, nativ (Metal) │ │
             │  (Start per Knopf)   │                                      │  medgemma2 / gemma4    │ │
             │  AgentLoop (FhirData)│                                      └────────────────────────┘ │
             │   ├ max. Iterationen │                                                                 │
             │   └ IAgentLog→Konsole│                                                                 │
             │  FhirTools (FhirData)│  GET Patient/Condition/Observation/  ┌────────────────────────┐ │
             │   └ Bundle kürzen    │      MedicationRequest/Encounter     │  HAPI FHIR R4  :8080   │ │
             │                      │ ───────────────────────────────────► │  Container `hapi`      │ │
  Antwort ◄──└───┬──────────────────┘ ◄──────────────── FHIR-Bundle (JSON) └──────────┬─────────────┘ │
                 │                                                                    │ JDBC          │
                 │   Synthea (Java, Region AT) ── FHIR-Transaktions-Bundles ──►  ┌────▼─────────────┐ │
                 │   scripts/generate-patients.ps1 + scripts/load-fhir.ps1      │ PostgreSQL       │ │
                 │                                                              │ (Aspire-Image)   │ │
                 │                                                              │ Volume medical-  │ │
                 │                                                              │ consultant-pgdata│ │
                 │                                                              └──────────────────┘ │
                 └────────────────────────────────────────────────────────────────────────────────────┘
```

Daneben läuft im App Host die Web-UI **FhirWeb** (Ressource `fhir-web`, <http://localhost:5280>). Sie liest per
GET dieselben FHIR-Ressourcen wie die `FhirTools` und nutzt dafür die gemeinsame Bibliothek `src/FhirData/`
(FHIR-Client und Aufbereitung), sodass Agent und UI dieselben Daten gleich zeigen.

Auch Agent-Loop (`AgentLoop`), Tools (`FhirTools`) und Ollama-Client (`OllamaClient`) liegen in `src/FhirData/`.
Die Konsole (`src/FhirAgent/`) und das Chat-Panel der Web-UI nutzen denselben Loop; er schreibt nicht selbst auf die
Konsole, sondern meldet seine Schritte über `IAgentLog` (die Konsole bildet das auf ihr farbiges Logging ab).

Der **Aspire App Host** (`src/AppHost/`) orchestriert die lokale Infrastruktur:

- **PostgreSQL** mit dem Standard-Image der Aspire-Integration und dem benannten Volume `medical-consultant-pgdata`
  (Datenbanken `hapi` für HAPI und `chat`, Ressource `chatdb`, für den Chat-Verlauf der Web-UI). Benutzer und
  Passwort sind Secret-Parameter aus den user-secrets.
- **HAPI FHIR** (R4) als Container auf Port 8080; startet erst, wenn die Datenbank bereit ist, und gilt als healthy,
  sobald `/fhir/metadata` antwortet.
- **Ollama** als externer Dienst auf dem Host (`http://localhost:11434`), bewusst kein Container: Container unter
  macOS haben keinen Metal-Zugriff, die Modelle würden nur auf der CPU laufen.
- **FhirAgent** als Ressource `fhir-agent`, die nicht automatisch startet, sondern auf Knopfdruck im Dashboard.
- **FhirWeb** als Ressource `fhir-web` (Web-UI, siehe unten), startet automatisch, sobald HAPI healthy und die
  Datenbank `chat` bereit ist, und bekommt wie `fhir-agent` die Ollama-URL (`OLLAMA_URL`) für das Chat-Panel sowie
  den Connection String `ConnectionStrings__chatdb`.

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

- Podman (Container-Runtime für den App Host)
- Aspire CLI 17.x: Installation per `curl -sSL https://aspire.dev/install.sh | bash`, prüfen mit `aspire --version`
- Ollama ≥ 0.40 (nativ auf dem Host), .NET 11 SDK, PowerShell 7 (`pwsh`) für die Skripte, Java (für Synthea)
- Modelle: `ollama pull medgemma2:e4b`, optional `medgemma2:26b`, `gemma4:26b`

> Alle Befehle unten sind für **pwsh** (Backtick `` ` `` = Zeilenfortsetzung). In zsh vorher `pwsh` starten.

## Secrets setzen (einmalig)

Die DB-Zugangsdaten sind Secret-Parameter des App Hosts und liegen in den user-secrets, nicht im Repo:

```powershell
dotnet user-secrets set "Parameters:postgres-user" "<benutzer>" --project src/AppHost
dotnet user-secrets set "Parameters:postgres-password" "<passwort>" --project src/AppHost
```

> PostgreSQL übernimmt Benutzer und Passwort nur beim ersten Anlegen des Volumes. Ein später geändertes Passwort
> greift erst, wenn das Volume neu angelegt wird (siehe „Daten zurücksetzen“).

## Start / Stop

```powershell
# App Host aus dem Repo-Root starten (erster HAPI-Start ~1–2 min bis Schema angelegt);
# die Dashboard-URL (mit Login-Token) steht in der Konsolenausgabe
aspire run

# bereit, wenn das CapabilityStatement kommt (oder `hapi` im Dashboard healthy ist):
Invoke-RestMethod http://localhost:8080/fhir/metadata | Select-Object fhirVersion, status

# stoppen: Ctrl+C im Terminal von `aspire run` (Daten bleiben im Volume)
```

Web-UI von HAPI: <http://localhost:8080>

## Testdaten erzeugen und laden (einmalig)

```powershell
./scripts/generate-patients.ps1 -Count 50 -Region Wien
./scripts/load-fhir.ps1
```

## Daten zurücksetzen

```powershell
# App Host stoppen (Ctrl+C), dann:
podman volume rm medical-consultant-pgdata
aspire run
./scripts/load-fhir.ps1
```

## Umstieg von der alten compose-Installation

Früher liefen HAPI und PostgreSQL 16 über `compose.yaml` mit dem Volume `hapi-pgdata`. Dieses Volume wird nicht
übernommen: Der App Host nutzt das aktuelle Standard-Image der Aspire-Integration (eine neuere PostgreSQL-Hauptversion,
die das Datenformat von 16 nicht direkt lesen kann) und andere Zugangsdaten. Die Daten sind synthetisch und lassen sich
neu laden. Alte Container und Volume einmalig entfernen (Port 8080 muss frei sein):

```powershell
podman rm -f hapi-fhir hapi-postgres
podman volume rm medical-consultant_hapi-pgdata   # Name prüfen: podman volume ls
```

Danach Secrets setzen, `aspire run` starten und die Testdaten neu laden (`./scripts/load-fhir.ps1`).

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

Aus dem Dashboard: Ressource `fhir-agent` starten. Sie stellt die Frage aus `Parameters:agent-question`
(`src/AppHost/appsettings.json`), schreibt Antwort und Tool-Calls ins Log und beendet sich.

Die Basis-URLs kommen aus `--fhir`/`--ollama`, sonst aus den Umgebungsvariablen `FHIR_URL`/`OLLAMA_URL`
(setzt der App Host), sonst aus den Defaults `http://localhost:8080/fhir/` bzw. `http://localhost:11434`.
Ein `dotnet run` ohne URL-Argumente funktioniert daher neben dem laufenden App Host.

Weitere Optionen: `dotnet run -- --help` (`--think`, `--verbose`, `--max-iterations`, `--num-ctx`, …).

Ein Patient mit Diabetes/Hypertonie lässt sich so finden:

```powershell
# Patienten mit Diabetes mellitus Typ 2 (SNOMED 44054006)
(Invoke-RestMethod "http://localhost:8080/fhir/Patient?_has:Condition:patient:code=44054006").entry.resource |
    ForEach-Object { "$($_.id)  $($_.name[0].given -join ' ') $($_.name[0].family)" }
```

## Web-UI

`src/FhirWeb/` ist eine Blazor-Web-App (statisches Server-Rendering, kein JavaScript-Framework), die die FHIR-Daten
**nur lesend** anzeigt; nur das Chat-Panel der Akte läuft interaktiv (Interactive Server). Verbindliche Vorlage für
Aussehen und Anordnung ist der freigegebene Entwurf in `docs/design/` (Mockups `akte.html`, `akte-dunkel.html`,
`patienten.html`):

- **Rahmen** (alle Seiten): oben der klebende Hinweisbalken, darunter die indigo Kopfleiste „Medical Consultant“
  (Links „Patienten“ und „Einstellungen“), links eine schmale Navigation (aktiver Eintrag als helle Pille; in der Akte
  „Patientenakte“ und „Patientenliste“, sonst ohne „Patientenakte“), Inhalte als Karten (Radius 18px, Abstand 20px).
  Schrift ist Outfit, selbst gehostet unter `wwwroot/fonts/` mit Lizenz `OFL.txt` (SIL Open Font License); die App
  lädt nichts von fremden Servern, Icons sind Inline-SVG. Unter ca. 900px steht alles untereinander: die Navigation
  als Zeile, der Chat unter der Akte; bei 360px Breite scrollt keine Seite waagrecht, Tabellen scrollen in ihrer Karte.

- **Patientenliste** (`/`): die ersten 20 Patienten bzw. die Namenssuche (mehrere Wörter = alle müssen passen),
  höchstens 20 Treffer, mit Name (mit Initialen-Badge), Geschlecht, Geburtsdatum, Sterbedatum und Ort.
- **Akte** (`/patient/{id}`): drei Spalten (Navigation, Akte, Chat). Oben eine Tab-Leiste mit Ankern auf die
  Abschnitte (Übersicht, Diagnosen, Medikation, Beobachtungen, Kontakte) und rechts davon die Stammdaten (Name,
  Geschlecht, Geburts-, ggf. Sterbedatum, Ort). Darunter:
  - **Hauptkarte**: Umschalter HbA1c (LOINC 4548-4) / Blutdruck (Panel 85354-9) und Zeitraum 1J / 5J / Alles als
    einfache Links mit den Query-Parametern `messung` (`hba1c` | `blutdruck`, Standard `hba1c`) und `zeitraum`
    (`1j` | `5j` | `alles`, Standard `alles`); unbekannte Werte gelten als Standard. 1J/5J behalten Werte ab heute
    minus 1 bzw. 5 Jahre (Server-Datum, Grenztag eingeschlossen, Teil-Daten als Jahres- bzw. Monatsanfang). Groß der
    letzte Wert im Zeitraum (de-DE, Blutdruck als „systolisch/diastolisch Einheit“), daneben das **Delta-Badge**:
    letzter minus vorletzter Wert im Zeitraum, auf höchstens 2 Nachkommastellen, mit „+“/„−“ bzw. „±0“ und dem Zusatz
    „seit letzter Messung“ (Blutdruck z. B. „+4/−2“). Ab weniger als zwei Werten im Zeitraum entfällt es; die Farbe
    ist neutral, ohne Bewertung der Richtung. Ohne Werte im Zeitraum: „Keine Werte im gewählten Zeitraum.“
  - darunter ein zweispaltiges Raster: Donut **„Kontakte nach Art“** (Anzahl je `Encounter.class` wie geliefert,
    fehlend = „ohne Angabe“, Grundlage sind die 20 neuesten Kontakte), Diagnosen und Medikation als **gruppierte,
    aufklappbare Listen** („Aktiv“ / „Nicht aktiv“ mit Anzahl; Diagnosen beide offen, bei der Medikation „Nicht aktiv“
    zugeklappt; Status, Daten, Verordnungen, Grund und Dosierung stehen in der Zeile) und die Beobachtungen (letzter
    Wert je Messgröße mit Datum).
  - zuletzt die Tabelle der 20 neuesten Kontakte als breite Karte. Jede Karte lädt ihre Daten selbst und zeigt
    Lade-, Leer- und Fehlerzustand.
- **Diagramme**: serverseitig gerenderte SVGs ohne JavaScript (Donut ebenso), x-Achse zeitproportional, je Diagramm höchstens die
  200 neuesten Werte. Unter jedem Diagramm stehen die Werte als aufklappbare Tabelle („Werte als Tabelle“,
  Textalternative).
- **Chat-Panel** „Fragen an das Modell“ (Karte rechts neben der Akte, unter ca. 900px darunter; Fragen als Blasen in
  der Markenfarbe, Antworten in hellem Indigo): Fragen zum geöffneten
  Patienten gehen an den Agent-Loop. Der Patientenbezug ist fest (die `patient_id` der Seite steht im System-Prompt,
  `search_patient` entfällt), Rückfragen beziehen sich auf die bisherigen Fragen und Antworten (höchstens die letzten
  10 Runden, ohne Tool-Ergebnisse). Unter jeder Antwort stehen die Tool-Aufrufe mit Name, Argumenten und Dauer, das
  Ergebnis ist aufklappbar („Ergebnis“); während eine Frage läuft, erscheinen sie live und die Eingabe ist gesperrt
  („Modell arbeitet …“). Antworten erscheinen als reiner Text, ohne Markdown.
- **Verlauf**: je Patient in der PostgreSQL-Datenbank `chat` (EF Core, `EfChatStore`): Frage, Antwort, Modell,
  Zeitpunkt und Tool-Aufrufe in Reihenfolge. Das Schema folgt den EF-Core-Migrations in `src/FhirWeb/Migrations/`;
  die Web-App wendet fehlende Migrations beim ersten Zugriff selbst an (`Migrate`). Der Verlauf ist zwischen Tabs geteilt und überlebt Neustarts von Web-App und
  App Host; nur erfolgreiche Antworten kommen hinein, „Verlauf löschen“ löscht ihn dauerhaft für den Patienten. Ohne
  `ConnectionStrings:chatdb` (z. B. `dotnet run --project src/FhirWeb`) liegt er im Arbeitsspeicher und ist nach
  einem Neustart leer.
- **Einstellungen** (`/settings`, Link „Einstellungen“ in der Kopfzeile und der linken Navigation): Modell für das Chat-Panel per Dropdown aus
  den in Ollama installierten Modellen (`GET /api/tags`, höchstens 10 s), vorausgewählt ist das aktuelle Modell.
  Gespeichert wird nur ein Name, der exakt in der beim Speichern frisch geholten Liste steht; alles andere wird
  abgelehnt. Formular-POST mit Antiforgery-Token, keine interaktive Komponente. Die Wahl liegt in der Tabelle
  `app_settings` (Schlüssel `model`) der Datenbank `chat` und überlebt Neustarts; ohne `ConnectionStrings:chatdb`
  liegt sie im Arbeitsspeicher. Sie wirkt ab der nächsten Frage, auch in schon offenen Tabs: das Chat-Panel liest das
  Modell zu Beginn jeder Frage neu, Antwort, gespeicherte Runde und Fehlermeldung nennen das benutzte Modell.
- **Schemaänderung**: Modell in `src/FhirWeb/ChatDb.cs` ändern, dann eine Migration erzeugen (Tool aus
  `dotnet-tools.json`; der Connection String wird dabei nur für den Provider gebraucht, nicht verbunden):

  ```powershell
  dotnet tool restore
  dotnet ef migrations add <Name> --project src/FhirWeb --output-dir Migrations -- --ConnectionStrings:chatdb="Host=localhost;Database=chat"
  ```

  `EfChatStoreTests` schlagen fehl, solange das Modell eine Änderung ohne Migration enthält.
- **Verbindungsabbruch** (z. B. Neustart der Web-App): ein deutscher Hinweis unten auf der Seite, nach erfolglosen
  Verbindungsversuchen mit Knopf „Neu laden“.

Hell oder dunkel folgt der Systemeinstellung (`prefers-color-scheme`); alle Farben sind die CSS-Variablen der Mockups
(`--bg`, `--card`, `--text`, `--muted`, `--brand`, `--accent`, `--soft`, `--c1`…`--c4` u. a.) in `wwwroot/app.css`,
Textkontrast mindestens 4.5:1 in beiden Modi; einen eigenen Umschalter gibt es nicht.

Start mit dem App Host: `aspire run`, dann läuft die Ressource `fhir-web` unter <http://localhost:5280>.
Einzeln neben einem laufenden HAPI (Default `http://localhost:8080/fhir/`, sonst `FHIR_URL` setzen):

```powershell
dotnet run --project src/FhirWeb
```

Für das Chat-Panel muss **Ollama laufen** und das Modell installiert sein. Das Modell kommt von der Seite
Einstellungen; solange dort keins gespeichert ist, gilt der Standard aus `Agent:Model` in
`src/FhirWeb/appsettings.json` (`medgemma2:e4b`), überschreibbar per Umgebungsvariable `Agent__Model`; die
Ollama-URL aus `OLLAMA_URL` (setzt der App Host), sonst `http://localhost:11434`. Fehler zeigt das Panel auf Deutsch,
die Akte bleibt sichtbar und der Verlauf unverändert (Ausnahme: Datenbank, siehe unter der Tabelle):

| Fall | Meldung |
|---|---|
| Ollama nicht erreichbar | „Ollama ist nicht erreichbar (*OLLAMA_URL*).“ |
| Modell fehlt (HTTP 404) | „Das Modell „*Modell*“ ist in Ollama nicht installiert. Installieren mit: ollama pull *Modell*“ |
| Zeitüberschreitung (10 min) | „Zeitüberschreitung: Das Modell hat nicht rechtzeitig geantwortet.“ |
| keine finale Antwort | „Keine finale Antwort nach 8 Iterationen. Bitte die Frage anders formulieren.“ |
| sonstiger Fehler | „Die Frage konnte nicht beantwortet werden (Fehler bei Ollama oder dem FHIR-Server).“ |
| Datenbank `chat` nicht erreichbar | „Der Chat-Verlauf ist nicht erreichbar (Datenbank). Fragen und Antworten werden gerade nicht gespeichert.“ |
| Einstellung nicht lesbar (Datenbank; auch auf `/settings`) | „Die Einstellungen sind nicht erreichbar (Datenbank). Es gilt das Standardmodell „*Agent:Model*“.“ |

Die Seite Einstellungen meldet zusätzlich (Details nur im Server-Log):

| Fall | Meldung |
|---|---|
| Ollama nicht erreichbar oder keine Antwort in 10 s | „Ollama ist nicht erreichbar (*OLLAMA_URL*). Die Modellliste kann nicht geladen werden.“ (kein Dropdown, Speichern gesperrt) |
| Ollama antwortet mit einem Fehler | „Ollama antwortet mit einem Fehler (*OLLAMA_URL*). Die Modellliste kann nicht geladen werden.“ |
| keine Modelle installiert | „In Ollama ist kein Modell installiert.“ (Speichern gesperrt) |
| eingestelltes Modell fehlt in der Liste | „Das eingestellte Modell „*Modell*“ ist in Ollama nicht installiert.“ |
| Wert nicht in der Liste (z. B. manipuliert) | „Das Modell „*Wert*“ ist in Ollama nicht installiert. Nichts gespeichert.“ |
| Speichern ohne Modellliste | „Nichts gespeichert: Die Modellliste von Ollama ist nicht verfügbar.“ |
| Datenbank beim Speichern nicht erreichbar | „Die Einstellung konnte nicht gespeichert werden (Datenbank).“ |

Ist die Datenbank weg, zeigt das Panel einen leeren Verlauf, Fragen bleiben möglich (ohne Rückbezug auf den
gespeicherten Verlauf). Antworten, die nicht gespeichert werden konnten, bleiben bis zum Neuladen der Seite hinter dem
gespeicherten Verlauf sichtbar, auch wenn die Datenbank zwischendurch wieder erreichbar ist. Scheitert zugleich die
Frage selbst (z. B. Ollama nicht erreichbar), zeigt das Panel deren Meldung statt der Datenbank-Meldung. Die Meldung
zur Einstellung steht immer zusätzlich darunter.

Die UI lauscht nur auf localhost, hat kein Login und schreibt nichts nach FHIR. Jede Seite trägt den Hinweis
„Synthetische Daten – kein Medizinprodukt, keine klinischen Entscheidungen“: Sie ist ausschließlich für die
synthetischen Synthea-Daten gedacht. Ist der FHIR-Server nicht erreichbar, zeigt sie einen Fehlertext; Details stehen
nur im Server-Log.

## Tests

```powershell
dotnet test tests/FhirAgent.Tests/FhirAgent.Tests.csproj
```

Die xUnit-Tests prüfen `FhirTools` (`FhirToolsTests`) und die gemeinsame Aufbereitung `FhirRecords` aus
`src/FhirData/` (`FhirRecordsTests`: Patientensuche, Einzelpatient, ID-Prüfung, Diagnosen, Beobachtungen,
Verläufe HbA1c/Blutdruck, Medikation, Kontakte, Serverfehler) gegen einen gefälschten FHIR-Server mit synthetischen
Bundles. `AgentLoopTests` prüfen den Agent-Loop gegen ein gefälschtes Ollama (`FakeOllamaHandler`): Antwort mit und
ohne Tool-Aufruf, erfasste Tool-Aufrufe, Verlauf (höchstens 10 Runden), Patientenbezug im System-Prompt und die
Fehlerarten (Ollama nicht erreichbar, Modell fehlt, maximale Iterationen). `InMemoryChatStoreTests` prüfen den
Chat-Verlauf der Web-UI (Anhängen, getrennt je Patient, Löschen). `EfChatStoreTests` prüfen den Datenbank-Speicher
gegen SQLite im Arbeitsspeicher (Schema ohne manuellen Schritt, erneuter Versuch nach Fehler, Reihenfolge,
Tool-Aufrufe, Trennung je Patient, Löschen, zweite Instanz nach „Neustart“, Zeitpunkt mit Zeitzone) und dass die
PostgreSQL-Migrations zum Modell passen und `AddAppSettings` enthalten (ohne Verbindung), es ist kein PostgreSQL nötig.
`EfSettingsStoreTests` (SQLite) und `InMemorySettingsStoreTests` prüfen den Speicher der Modellwahl (leer, speichern,
überschreiben, „Neustart“, erneuter Schema-Versuch), `ModelSettingsTests` das aktuelle Modell (Standard, gespeicherter
Wert, Standard bei Datenbankfehler) und die Prüfung beim Speichern (nur exakt ein Name aus der Liste),
`OllamaModelListTests` das Lesen der Modellliste aus `/api/tags` (Namen, leer, nicht erreichbar, Nicht-2xx).
`TrendViewTests` prüfen die Hauptkarte der Akte (`TrendView`: Query-Werte mit Rückfall auf den Standard, Zeitraumfilter
1J/5J/Alles mit Grenztag und Teil-Daten, letzter Wert und Delta in de-DE), `EncounterStatsTests` den Donut
(`EncounterStats`: Zählung je Art, „ohne Angabe“, Sortierung, Summe, Segmente, leere Liste). Dafür müssen weder
der FHIR-Server noch Ollama laufen.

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

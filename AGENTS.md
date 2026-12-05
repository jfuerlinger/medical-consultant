# medical-consultant

LLM tool-calling against a HAPI FHIR R4 server, synthetic Synthea data only
(never real patient data). Details and architecture: `README.md` (German).

- `src/AppHost/` – Aspire App Host: PostgreSQL (databases `hapi`, `chat`) + HAPI FHIR containers, Ollama
  (external), FhirWeb (auto start), FhirAgent (explicit start);
  `aspire.config.json` points at it
- `src/FhirData/` – class library shared by agent and UI: FHIR client, the
  record preparation (`FhirRecords`, `FhirFormat`, patient-ID validation) and
  the agent: `AgentLoop` (history, patient context, tool-call records, logging
  via `IAgentLog`), `FhirTools`, `OllamaClient`
- `src/FhirAgent/` – .NET 11 console app only: CLI, console logging (`Log`,
  `ConsoleAgentLog`) and `ServiceUrls`
- `src/FhirWeb/` – read-only Blazor web UI (static SSR + stream rendering),
  resource `fhir-web`, http://localhost:5280 only; the binding UI design is
  the approved mockups in `docs/design/` (Outfit self-hosted under
  `wwwroot/fonts/`, no external resources); the agent chat panel
  (`AgentChat`, Interactive Server, history per patient via `IChatStore`:
  `EfChatStore` in PostgreSQL database `chat`, resource `chatdb`, EF Core
  migrations in `src/FhirWeb/Migrations/` applied on first access;
  `InMemoryChatStore` without a `chatdb` connection string) is the only
  interactive component; the settings page `/settings` (static SSR form POST)
  picks the chat model from Ollama `/api/tags` and stores it via
  `ModelSettings`/`ISettingsStore` in table `app_settings` of `chatdb` (in
  memory without a connection string); `Agent:Model` is only the default
- `tests/FhirAgent.Tests/` – xUnit tests for `FhirTools`, `FhirRecords` (fake
  FHIR handler), `AgentLoop` (fake Ollama handler), the chat stores
  (`InMemoryChatStore`, `EfChatStore` against in-memory SQLite), the settings
  stores (`InMemorySettingsStore`, `EfSettingsStore`), `ModelSettings` (default,
  validation on save), the Ollama model list (`OllamaModelListTests`), the
  record's main card and donut logic (`TrendViewTests`, `EncounterStatsTests`)
  and `ServiceUrls`
- `scripts/` – PowerShell 7: generate and load test patients
- `results/` – model comparison reports

## Setup

A fresh checkout needs no env files. Requires the .NET 11 SDK, PowerShell 7,
Podman and the Aspire CLI 17.x; `dotnet build` restores dependencies. The web
UI runs standalone with `dotnet run --project src/FhirWeb` (http://localhost:5280,
override with `--urls`) and needs a FHIR server (`FHIR_URL`, default
http://localhost:8080/fhir/) to show data; its chat panel also needs Ollama
(`OLLAMA_URL`, default http://localhost:11434; model from the settings page,
default `Agent:Model`, fallback `medgemma2:e4b`). Standalone it needs no database: without
`ConnectionStrings:chatdb` the chat history stays in memory. Running the agent
needs Ollama and the FHIR server (`aspire run` from the repo root, port 8080, after setting the DB
secrets `Parameters:postgres-user`/`Parameters:postgres-password` with
`dotnet user-secrets set ... --project src/AppHost`); builds and checks need
neither. A change to the chat schema (`src/FhirWeb/ChatDb.cs`) needs a new
migration: `dotnet tool restore`, then `dotnet ef migrations add <Name>
--project src/FhirWeb --output-dir Migrations --
--ConnectionStrings:chatdb="Host=localhost;Database=chat"` (no connection is
made); `EfChatStoreTests` fail while one is missing.

## Validation

`bash factory/checks.sh` from the repo or worktree root. It runs:

- `dotnet build <project>` for every tracked `*.csproj`
- `dotnet test <project>` for every tracked `*Tests.csproj`
- a PowerShell parse check of every tracked `*.ps1`
- that `aspire.config.json` points at a tracked `*AppHost.csproj`

## Software factory

`/factory run` builds every open GitHub issue labeled `factory` through
intake → spec → build → gate → review → approve, one PR per issue. State is in
`factory/jobs/` (gitignored); `factory/bin/job` is its only writer. Checks:
`factory/checks.sh`. Dashboard: `cd factory && python3 -m http.server`, then
open http://localhost:8000/dashboard.html.

Each job works in its own git worktree, a full checkout of the repo at
`.worktrees/<job-id>` (gitignored). A tool run from the repo root that doesn't
read `.gitignore` sees those copies too; exclude `.worktrees/` in its config.
Never start a second App Host from a worktree: its containers use fixed ports
(8080) and a fixed volume name (`medical-consultant-pgdata`). `aspire.config.json`
makes `aspire run` in the repo root pick only the main App Host, not the copies
under `.worktrees/`.

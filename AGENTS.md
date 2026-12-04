# medical-consultant

LLM tool-calling against a HAPI FHIR R4 server, synthetic Synthea data only
(never real patient data). Details and architecture: `README.md` (German).

- `src/AppHost/` – Aspire App Host: PostgreSQL + HAPI FHIR containers, Ollama
  (external), FhirAgent (explicit start); `aspire.config.json` points at it
- `src/FhirAgent/` – .NET 11 console app (agent loop, FHIR tools, Ollama client)
- `tests/FhirAgent.Tests/` – xUnit tests for `FhirTools` (fake FHIR handler) and `ServiceUrls`
- `scripts/` – PowerShell 7: generate and load test patients
- `results/` – model comparison reports

## Setup

A fresh checkout needs no env files. Requires the .NET 11 SDK, PowerShell 7,
Podman and the Aspire CLI 17.x; `dotnet build` restores dependencies. There is
no dev server and no web UI of our own. Running the agent needs Ollama and the
FHIR server (`aspire run` from the repo root, port 8080, after setting the DB
secrets `Parameters:postgres-user`/`Parameters:postgres-password` with
`dotnet user-secrets set ... --project src/AppHost`); builds and checks need
neither.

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

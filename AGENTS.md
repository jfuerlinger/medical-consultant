# medical-consultant

LLM tool-calling against a HAPI FHIR R4 server, synthetic Synthea data only
(never real patient data). Details and architecture: `README.md` (German).

- `src/FhirAgent/` – .NET 11 console app (agent loop, FHIR tools, Ollama client)
- `tests/FhirAgent.Tests/` – xUnit tests for `FhirTools` against a fake FHIR handler
- `scripts/` – PowerShell 7: generate and load test patients
- `compose.yaml` – HAPI FHIR + PostgreSQL
- `results/` – model comparison reports

## Setup

A fresh checkout needs no env files. Requires the .NET 11 SDK, PowerShell 7 and
Podman; `dotnet build` restores dependencies. There is no dev server and no web
UI. Running the agent needs Ollama and the FHIR server (`podman compose up -d`,
port 8080); builds and checks need neither. The containers have fixed names and
ports, so don't start a second stack from a worktree.

## Validation

`bash factory/checks.sh` from the repo or worktree root. It runs:

- `dotnet build <project>` for every tracked `*.csproj`
- `dotnet test <project>` for every tracked `*Tests.csproj`
- a PowerShell parse check of every tracked `*.ps1`
- `podman compose config`

## Software factory

`/factory run` builds every open GitHub issue labeled `factory` through
intake → spec → build → gate → review → approve, one PR per issue. State is in
`factory/jobs/` (gitignored); `factory/bin/job` is its only writer. Checks:
`factory/checks.sh`. Dashboard: `cd factory && python3 -m http.server`, then
open http://localhost:8000/dashboard.html.

Each job works in its own git worktree, a full checkout of the repo at
`.worktrees/<job-id>` (gitignored). A tool run from the repo root that doesn't
read `.gitignore` sees those copies too; exclude `.worktrees/` in its config.

#!/usr/bin/env bash
# The repo's checks. Exit 0 only when the branch is fit to review.
#
# The gate runs this script from the main checkout with the job's worktree as
# the working directory. Keep it fast, deterministic and non-interactive: no
# watch modes, no prompts, nothing that rewrites files.
set -euo pipefail

# .NET: build every project, then run test projects (*Tests.csproj) once they exist.
while IFS= read -r project; do
  dotnet build "$project" --nologo </dev/null
done < <(git ls-files '*.csproj')

while IFS= read -r project; do
  dotnet test "$project" --nologo </dev/null
done < <(git ls-files '*Tests.csproj')

# PowerShell scripts must parse.
pwsh -NoProfile -NonInteractive -Command '
  $failed = $false
  foreach ($file in git ls-files "*.ps1") {
    $errors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseFile((Resolve-Path $file), [ref]$null, [ref]$errors)
    if ($errors) { $errors | ForEach-Object { Write-Host "$file : $_" }; $failed = $true }
  }
  if ($failed) { exit 1 }
'

# Infrastructure: a branch has compose.yaml (validate it) or the Aspire App Host
# that replaces it. Having neither fails.
if [[ -f compose.yaml ]]; then
  podman compose config >/dev/null
else
  # aspire.config.json must point at a tracked *AppHost.csproj (built above).
  apphost=$(python3 -c 'import json; print(json.load(open("aspire.config.json"))["appHost"]["path"])')
  if [[ $apphost != *AppHost.csproj ]] || ! git ls-files --error-unmatch -- "$apphost" >/dev/null; then
    echo "aspire.config.json does not point at a tracked *AppHost.csproj: $apphost" >&2
    exit 1
  fi
fi

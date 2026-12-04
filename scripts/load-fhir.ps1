#!/usr/bin/env pwsh
# Lädt die Synthea-Bundles als FHIR-Transaktionen in HAPI.
# Reihenfolge wichtig: erst Krankenhäuser/Ärzte, weil Patienten-Bundles per Conditional Reference darauf verweisen.
param(
    [string] $FhirBase = 'http://localhost:8080/fhir'
)
$ErrorActionPreference = 'Stop'
$fhirDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'synthea/output/fhir'

$infra    = Get-ChildItem $fhirDir -Filter '*Information*.json' | Sort-Object Name   # hospitalInformation*, practitionerInformation*
$patients = Get-ChildItem $fhirDir -Filter '*.json' | Where-Object Name -notlike '*Information*'
$all      = @($infra) + @($patients)

$i = 0; $failed = 0
foreach ($file in $all) {
    $i++
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $null = Invoke-RestMethod -Method Post -Uri $FhirBase `
            -ContentType 'application/fhir+json; charset=utf-8' `
            -InFile $file.FullName -TimeoutSec 600
        Write-Host ("[{0,3}/{1}] OK   {2} ({3:N1} s)" -f $i, $all.Count, $file.Name, $sw.Elapsed.TotalSeconds)
    }
    catch {
        $failed++
        Write-Host ("[{0,3}/{1}] FAIL {2}: {3}" -f $i, $all.Count, $file.Name, $_.Exception.Message) -ForegroundColor Red
    }
}

# Kontrolle: Anzahl Ressourcen je Typ
foreach ($type in 'Patient', 'Condition', 'Observation', 'MedicationRequest', 'Encounter') {
    $total = (Invoke-RestMethod "$FhirBase/$type`?_summary=count").total
    Write-Host ("{0,-18} {1,8}" -f $type, $total)
}
if ($failed -gt 0) { Write-Host "$failed Bundles fehlgeschlagen" -ForegroundColor Red; exit 1 }

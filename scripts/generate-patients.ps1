#!/usr/bin/env pwsh
# Erzeugt synthetische Patienten mit Synthea (Region Österreich) als FHIR-R4-Bundles.
# Beispiel:  ./scripts/generate-patients.ps1 -Count 50 -Region Wien
param(
    [int]    $Count  = 50,
    [string] $Region = 'Wien',          # Bundesland, z. B. Wien, Steiermark, Oberösterreich
    [int]    $Seed   = 42,              # gleicher Seed → gleiche Patienten
    [string] $Ages   = '40-85'          # ältere Patienten → mehr chronische Erkrankungen (Diabetes, Hypertonie)
)
$ErrorActionPreference = 'Stop'
$root    = Split-Path $PSScriptRoot -Parent
$dir     = Join-Path $root 'synthea'
$jar     = Join-Path $dir 'synthea-with-dependencies.jar'
$overlay = Join-Path $dir 'overlay'
$output  = Join-Path $dir 'output'

# 1) Synthea-Jar (einmalig)
if (-not (Test-Path $jar)) {
    Write-Host 'Lade Synthea …'
    curl -L -C - -o $jar 'https://github.com/synthetichealth/synthea/releases/download/master-branch-latest/synthea-with-dependencies.jar'
}

# 2) Österreich-Konfiguration aus synthea-international (einmalig).
#    Die Dateien liegen im Classpath VOR dem Jar und überschreiben so die US-Defaults.
$base  = 'https://raw.githubusercontent.com/synthetichealth/synthea-international/master/at/src/main/resources'
$files = 'synthea.properties',
         'geography/demographics.csv', 'geography/timezones.csv', 'geography/zipcodes.csv',
         'payers/insurance_companies.csv', 'payers/insurance_eligibilities.csv', 'payers/insurance_plans.csv',
         'providers/hospitals.csv', 'providers/primary_care_facilities.csv', 'providers/urgent_care_facilities.csv'
foreach ($f in $files) {
    $target = Join-Path $overlay $f
    if (-not (Test-Path $target)) {
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        Write-Host "Lade AT-Konfiguration: $f"
        Invoke-WebRequest "$base/$f" -OutFile $target
    }
}

# 3) Generieren (alte Ausgabe vorher löschen, sonst landen Bundles doppelt in HAPI)
if (Test-Path $output) { Remove-Item -Recurse -Force $output }

java -cp "${overlay}:${jar}" App `
    -p $Count -s $Seed -a $Ages `
    --exporter.baseDirectory $output `
    --exporter.fhir.export true `
    --exporter.hospital.fhir.export true `
    --exporter.practitioner.fhir.export true `
    --exporter.ccda.export false `
    --exporter.csv.export false `
    --generate.append_numbers_to_person_names false `
    $Region
if ($LASTEXITCODE -ne 0) { throw "Synthea fehlgeschlagen (Exit $LASTEXITCODE)" }

$bundles = Get-ChildItem (Join-Path $output 'fhir') -Filter *.json
Write-Host "`nFertig: $($bundles.Count) FHIR-Bundles in $output/fhir" -ForegroundColor Green

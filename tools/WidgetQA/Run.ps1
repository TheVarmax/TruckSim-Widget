param([ValidateSet("Smoke","Bench","License")] [string]$Scenario="Smoke")
$ErrorActionPreference="Stop"
$root=Join-Path ([IO.Path]::GetTempPath()) ("WidgetQA-"+[Guid]::NewGuid().ToString("N"))
$project=Join-Path $PSScriptRoot "..\..\TruckSim Widget.csproj"
Write-Host "QA output $root"
dotnet build $project -c Debug -m:1 -nr:false -p:WidgetScenario=$Scenario -p:CustomAfterMicrosoftCommonTargets="$PSScriptRoot\WidgetQA.targets" -p:EnableTruckSimPublicDesktopActivation=true -o "$root\bin" -v:q
if ($LASTEXITCODE) {throw "QA build failed"}
$env:TSW_DEV_LOCALAPPDATA=$root
$env:TSW_DEV_API_URL="http://127.0.0.1:1"
$env:TSW_DEV_LIVE_TB=$null
$env:TSW_DEV_TELEMETRY_SCRIPT=$null
if ($Scenario -eq "Bench") {$env:TSW_DEV_TELEMETRY_SCRIPT=Join-Path $PSScriptRoot "bench.jsonl"}
& "$root\bin\TruckSim Widget.exe" | Tee-Object "$root\report.txt"
if ($LASTEXITCODE) {throw "QA failed"}

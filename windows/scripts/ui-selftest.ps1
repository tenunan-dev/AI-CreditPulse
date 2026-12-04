# UI smoke (Windows only, run in CI after build.ps1): starts the published app
# with --selftest. The app uses a throwaway data folder, renders the main
# window with every editor expanded and the flyout, cycles the palettes, and
# fails on any WPF data-binding error. Prints the JSON report.
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$Exe = Join-Path $Root "dist\publish\AICreditPulse.exe"
$Report = Join-Path $Root "dist\selftest.json"
Remove-Item $Report -ErrorAction SilentlyContinue

$proc = Start-Process $Exe -ArgumentList "--selftest=$Report" -PassThru
if (-not $proc.WaitForExit(120000)) {
    $proc.Kill()
    Write-Host "FAIL  self-test did not finish within 120 s"
    exit 1
}

if (Test-Path $Report) {
    $json = Get-Content $Report -Raw | ConvertFrom-Json
    foreach ($c in $json.checks) {
        $mark = if ($c.pass) { "PASS" } else { "FAIL" }
        Write-Host ("{0}  {1}{2}" -f $mark, $c.name, $(if ($c.detail) { " — $($c.detail)" } else { "" }))
    }
    foreach ($b in $json.bindingErrors) { Write-Host "BINDING  $b" }
} else {
    Write-Host "no report written"
}

if ($proc.ExitCode -ne 0) { Write-Host "self-test failed (exit $($proc.ExitCode))"; exit 1 }
Write-Host "ui self-test passed"

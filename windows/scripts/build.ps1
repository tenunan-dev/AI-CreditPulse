# Build the Windows 11 agent and NSIS installer on a Windows build host.
# Requires the .NET 10 SDK (pinned by windows/global.json) and NSIS 3
# (winget install NSIS.NSIS).
$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $Root
$Version = if ($env:VERSION) { $env:VERSION } else { "0.2.0" }

Write-Host "== Core smoke suite =="
dotnet run --project tests/AICreditPulse.Core.Smoke/AICreditPulse.Core.Smoke.csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "== Publish self-contained win-x64 (folder, ReadyToRun) =="
Remove-Item -Recurse -Force dist/publish -ErrorAction SilentlyContinue
dotnet publish src/AICreditPulse.App/AICreditPulse.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:Version=$Version -o dist/publish
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-ChildItem dist/publish -Filter *.pdb -Recurse | Remove-Item -Force

Write-Host "== Install manifest =="
# Files first, then directories deepest-first (trailing "\" = directory). The
# installer and uninstaller delete exactly these paths and nothing else.
$Publish = (Resolve-Path dist/publish).Path.TrimEnd('\') + '\'
$Files = Get-ChildItem $Publish -Recurse -File |
    ForEach-Object { $_.FullName.Substring($Publish.Length) } |
    Sort-Object -CaseSensitive
$Dirs = Get-ChildItem $Publish -Recurse -Directory |
    ForEach-Object { $_.FullName.Substring($Publish.Length) } |
    Sort-Object @{ Expression = { ($_ -split '\\').Count }; Descending = $true }, @{ Expression = { $_ } } |
    ForEach-Object { "$_\" }
$Manifest = Join-Path $Root "dist\install-manifest.txt"
[System.IO.File]::WriteAllText($Manifest, ((@($Files) + @($Dirs)) -join "`r`n") + "`r`n")
Write-Host "$(@($Files).Count + @($Dirs).Count) entries"

$Makensis = (Get-Command makensis.exe -ErrorAction SilentlyContinue).Source
if (-not $Makensis) {
    $Candidates = @(
        "$env:ProgramFiles\NSIS\makensis.exe",
        "${env:ProgramFiles(x86)}\NSIS\makensis.exe"
    )
    $Makensis = $Candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Makensis) {
    Write-Host "makensis not found — the app is in dist/publish/."
    Write-Host "Install NSIS 3 to build the Setup + Uninstall package."
    exit 0
}

Write-Host "== Build installer + uninstaller =="
& $Makensis `
  "-DAPP_VERSION=$Version" `
  "-DPUBLISH_DIR=$Root\dist\publish" `
  "-DMANIFEST=$Manifest" `
  "-DOUT_FILE=$Root\dist\AI-CreditPulse-Setup-$Version.exe" `
  "-DAPP_ICON=$Root\src\AICreditPulse.App\Assets\app.ico" `
  "$Root\installer\AI-CreditPulse.nsi"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "== Checksums =="
Get-FileHash "dist\AI-CreditPulse-Setup-$Version.exe", "dist\publish\AICreditPulse.exe" -Algorithm SHA256 |
    ForEach-Object { "$($_.Hash.ToLower())  $($_.Path)" } |
    Tee-Object "dist\SHA256SUMS-$Version.txt"

<#
.SYNOPSIS
  Builds the Rust native engine, packs every OilGas.Net package (libraries, CLI tool, templates) and
  optionally pushes them to nuget.org.

.DESCRIPTION
  The API key is never stored in the repository. Provide it with -ApiKey, the NUGET_API_KEY environment
  variable, or -ApiKeyFile pointing to a local credentials file whose first non-empty line (or a line of the
  form "nuget...=KEY" / "KEY") contains the key.

.EXAMPLE
  ./build/publish-nuget.ps1                       # pack only, into ./artifacts
  ./build/publish-nuget.ps1 -Push -ApiKeyFile C:\path\PackageCredentials.txt
#>
param(
    [switch]$Push,
    [string]$ApiKey = $env:NUGET_API_KEY,
    [string]$ApiKeyFile,
    [string]$Source = "https://api.nuget.org/v3/index.json",
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
New-Item -ItemType Directory -Force $artifacts | Out-Null

Write-Host "==> Building Rust native engine" -ForegroundColor DarkYellow
if (Get-Command cargo -ErrorAction SilentlyContinue) {
    Push-Location (Join-Path $root "native/oilgas-native")
    $prev = $ErrorActionPreference; $ErrorActionPreference = "Continue"   # cargo reports progress on stderr
    cargo build --release 2>&1 | ForEach-Object { "$_" } | Out-Host
    $ErrorActionPreference = $prev
    Pop-Location
    if ($LASTEXITCODE -ne 0) { throw "cargo build failed" }
} else { Write-Warning "cargo not found: packages will ship without the native binary (managed fallback only)." }

Write-Host "==> Packing" -ForegroundColor DarkYellow
$projects = @(Get-ChildItem (Join-Path $root "src") -Filter *.csproj -Recurse) +
            @(Get-Item (Join-Path $root "tools/OilGas.Cli/OilGas.Cli.csproj")) +
            @(Get-Item (Join-Path $root "templates/OilGas.Templates/OilGas.Templates.csproj"))
foreach ($p in $projects) {
    dotnet pack $p.FullName -c $Configuration -o $artifacts --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "pack failed: $($p.Name)" }
}
Get-ChildItem $artifacts -Filter *.nupkg | ForEach-Object { Write-Host "  $($_.Name)" }

if (-not $Push) { Write-Host "Packages are in $artifacts. Re-run with -Push to publish."; exit 0 }

if (-not $ApiKey -and $ApiKeyFile) {
    $line = Get-Content $ApiKeyFile | Where-Object { $_ -match '\S' } | Where-Object { $_ -match 'oy2|nuget' } | Select-Object -First 1
    if (-not $line) { $line = (Get-Content $ApiKeyFile | Where-Object { $_ -match '\S' } | Select-Object -First 1) }
    $ApiKey = ($line -split '[:=]\s*' | Select-Object -Last 1).Trim()
}
if (-not $ApiKey) { throw "No API key. Pass -ApiKey, set NUGET_API_KEY or use -ApiKeyFile." }

Write-Host "==> Pushing to $Source" -ForegroundColor DarkYellow
Get-ChildItem $artifacts -Filter *.nupkg | ForEach-Object {
    dotnet nuget push $_.FullName --api-key $ApiKey --source $Source --skip-duplicate
}

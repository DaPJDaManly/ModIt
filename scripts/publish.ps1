<#
.SYNOPSIS
  Builds a release of the ModIt desktop app (with its bundled plugins) into a folder, and optionally signs it.

.DESCRIPTION
  Output goes outside the repository (default: %LOCALAPPDATA%\ModIt-build\publish\<version>), because the repository
  may live in a cloud-synced folder. Signing is skipped unless a certificate is given: code signing needs the
  project owner's certificate (or Azure Trusted Signing) and is not configured in this repository.

.EXAMPLE
  ./scripts/publish.ps1
  ./scripts/publish.ps1 -SelfContained
  ./scripts/publish.ps1 -CertificateThumbprint 0123ABCD... -TimestampUrl http://timestamp.digicert.com
#>
param(
    [string]$Output = (Join-Path $env:LOCALAPPDATA "ModIt-build\publish"),
    [switch]$SelfContained,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$version = (Select-String -Path (Join-Path $root "src\ModIt.Core\ModItApp.cs") -Pattern 'AppVersion = "([^"]+)"').Matches[0].Groups[1].Value
$target = Join-Path $Output $version
if (Test-Path $target) { Remove-Item -Recurse -Force $target }

$sc = if ($SelfContained) { "true" } else { "false" }
dotnet publish (Join-Path $root "src\ModIt.Desktop\ModIt.Desktop.csproj") -c Release -r win-x64 --self-contained $sc -o $target -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$plugins = Get-ChildItem (Join-Path $target "plugins") -Directory
if ($plugins.Count -eq 0) { throw "No bundled plugins in the publish output" }
Write-Host "Published ModIt $version to $target with plugins: $($plugins.Name -join ', ')"

if ($CertificateThumbprint) {
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if (-not $signtool) { throw "signtool.exe not found (install the Windows SDK)" }
    $files = Get-ChildItem $target -Recurse -Include *.exe, *.dll | Where-Object { $_.Name -like "ModIt*" }
    & $signtool.Source sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $files.FullName
    if ($LASTEXITCODE -ne 0) { throw "signing failed" }
    Write-Host "Signed $($files.Count) file(s)."
} else {
    Write-Host "Not signed (no certificate given). Windows SmartScreen will warn users about unsigned builds."
}

<#
.SYNOPSIS
  Builds a portable release of the ModIt desktop app: ModIt.exe, its bundled plugins, and a private copy of the
  .NET runtime, so it runs on PCs without .NET installed. Optionally zips and signs it.

.DESCRIPTION
  The app and its plugins are framework-dependent and both run on the private runtime in the "dotnet" subfolder:
  ModIt.exe finds it through AppHostDotNetSearch=AppRelative (no global install needed), and the plugin host starts
  plugins with that folder's dotnet.exe (the plugins run in their own sandboxed processes, so they need a dotnet host;
  a self-contained build has none). The runtime is copied from this PC's .NET installation (MIT-licensed, may be
  redistributed).

  Output goes outside the repository (default: %LOCALAPPDATA%\ModIt-build\publish\<version>), because the repository
  may live in a cloud-synced folder. Signing is skipped unless a certificate is given.

.EXAMPLE
  ./scripts/publish.ps1
  ./scripts/publish.ps1 -Zip
  ./scripts/publish.ps1 -UseInstalledRuntime     # smaller; every PC needs the .NET 10 Runtime installed
#>
param(
    [string]$Output = (Join-Path $env:LOCALAPPDATA "ModIt-build\publish"),
    [switch]$Zip,
    [switch]$UseInstalledRuntime,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$version = (Select-String -Path (Join-Path $root "src\ModIt.Core\ModItApp.cs") -Pattern 'AppVersion = "([^"]+)"').Matches[0].Groups[1].Value
$target = Join-Path $Output $version
if (Test-Path $target) { Remove-Item -Recurse -Force $target }

# Start from clean release outputs: leftovers from an earlier build (e.g. a self-contained one) would otherwise be
# copied into every bundled plugin folder.
Get-ChildItem (Join-Path $env:LOCALAPPDATA "ModIt-build\artifacts\bin") -Directory -ErrorAction SilentlyContinue |
    ForEach-Object { Get-ChildItem $_.FullName -Directory -Filter "release*" } | Remove-Item -Recurse -Force

$searchArgs = if ($UseInstalledRuntime) { @() } else { @("-p:AppHostDotNetSearch=AppRelative", "-p:AppHostRelativeDotNet=dotnet") }
dotnet publish (Join-Path $root "src\ModIt.Desktop\ModIt.Desktop.csproj") -c Release -r win-x64 --self-contained false -o $target -p:DebugType=none @searchArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

$plugins = Get-ChildItem (Join-Path $target "plugins") -Directory
if ($plugins.Count -eq 0) { throw "No bundled plugins in the publish output" }

if (-not $UseInstalledRuntime) {
    # Private runtime: the exact Microsoft.NETCore.App version the app was built against, in the standard dotnet layout.
    $runtimeVersion = (Get-Content (Join-Path $target "ModIt.runtimeconfig.json") | ConvertFrom-Json).runtimeOptions.includedFrameworks
    if (-not $runtimeVersion) { $runtimeVersion = (Get-Content (Join-Path $target "ModIt.runtimeconfig.json") | ConvertFrom-Json).runtimeOptions.framework }
    $wanted = $runtimeVersion.version
    $dotnetRoot = Split-Path -Parent (Get-Command dotnet).Source
    $shared = Join-Path $dotnetRoot "shared\Microsoft.NETCore.App"
    $available = Get-ChildItem $shared -Directory | Where-Object { $_.Name -like "$($wanted.Split('.')[0]).*" } | Sort-Object { [version]$_.Name } -Descending
    if (-not $available) { throw "No .NET $($wanted.Split('.')[0]) runtime found under $shared" }
    $rt = $available[0].Name
    $fxr = Get-ChildItem (Join-Path $dotnetRoot "host\fxr") -Directory | Sort-Object { [version]($_.Name -replace '-.*$', '') } -Descending | Select-Object -First 1
    $private = Join-Path $target "dotnet"
    New-Item -ItemType Directory -Force (Join-Path $private "shared\Microsoft.NETCore.App"), (Join-Path $private "host\fxr") | Out-Null
    Copy-Item (Join-Path $dotnetRoot "dotnet.exe") $private
    foreach ($f in "LICENSE.txt", "ThirdPartyNotices.txt") { if (Test-Path (Join-Path $dotnetRoot $f)) { Copy-Item (Join-Path $dotnetRoot $f) $private } }
    Copy-Item $fxr.FullName (Join-Path $private "host\fxr") -Recurse
    Copy-Item (Join-Path $shared $rt) (Join-Path $private "shared\Microsoft.NETCore.App") -Recurse
    Write-Host "Included private .NET runtime $rt (host fxr $($fxr.Name))."
}

Write-Host "Published ModIt $version to $target with plugins: $($plugins.Name -join ', ')"

if ($CertificateThumbprint) {
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if (-not $signtool) { throw "signtool.exe not found (install the Windows SDK)" }
    $files = Get-ChildItem $target -Recurse -Include *.exe, *.dll | Where-Object { $_.Name -like "ModIt*" }
    & $signtool.Source sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $files.FullName
    if ($LASTEXITCODE -ne 0) { throw "signing failed" }
    Write-Host "Signed $($files.Count) file(s)."
} else {
    Write-Host "Not signed. On first run Windows SmartScreen may say 'Windows protected your PC': choose More info, then Run anyway."
}

if ($Zip) {
    $zipPath = Join-Path $Output "ModIt-$version-win-x64.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path (Join-Path $target "*") -DestinationPath $zipPath
    Write-Host ("Zipped to {0} ({1:N0} MB)." -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
}

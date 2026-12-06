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
  ./scripts/publish.ps1 -Zip                     # also the checksum and ModIt-Setup.exe
  ./scripts/publish.ps1 -Release                 # all that, published as a GitHub release (new AppVersion each time)
  ./scripts/publish.ps1 -UseInstalledRuntime     # smaller; every PC needs the .NET 10 Runtime installed
#>
param(
    [string]$Output = (Join-Path $env:LOCALAPPDATA "ModIt-build\publish"),
    [switch]$Zip,
    [switch]$Release,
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

if ($Zip -or $Release) {
    $zipPath = Join-Path $Output "ModIt-$version-win-x64.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path (Join-Path $target "*") -DestinationPath $zipPath
    Write-Host ("Zipped to {0} ({1:N0} MB)." -f $zipPath, ((Get-Item $zipPath).Length / 1MB))

    # The checksum ModIt Setup checks the download against.
    $hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$zipPath.sha256" -Value "$hash  $(Split-Path -Leaf $zipPath)" -Encoding ascii -NoNewline

    # ModIt Setup: a native exe (no .NET needed); a trimmed single file where the C++ build tools aren't installed.
    $setupOut = Join-Path $Output "setup"
    if (Test-Path $setupOut) { Remove-Item -Recurse -Force $setupOut }
    $installerDir = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
    if (Test-Path $installerDir) { $env:PATH = "$env:PATH;$installerDir" } # the native linker step looks for vswhere.exe
    $setupProject = Join-Path $root "installer\ModIt.Setup\ModIt.Setup.csproj"
    dotnet publish $setupProject -c Release -o $setupOut -p:PublishAot=true -p:DebugType=none
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Native build unavailable (install Visual Studio's 'Desktop development with C++'); building a single-file setup instead."
        dotnet publish $setupProject -c Release -o $setupOut -p:PublishSingleFile=true -p:SelfContained=true -p:PublishTrimmed=true -p:DebugType=none
        if ($LASTEXITCODE -ne 0) { throw "building ModIt Setup failed" }
    }
    $setupExe = Join-Path $Output "ModIt-Setup.exe"
    Copy-Item (Join-Path $setupOut "ModIt-Setup.exe") $setupExe -Force
    if ($CertificateThumbprint) {
        & $signtool.Source sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $setupExe
        if ($LASTEXITCODE -ne 0) { throw "signing ModIt Setup failed" }
    }
    Write-Host ("ModIt Setup: {0} ({1:N1} MB)." -f $setupExe, ((Get-Item $setupExe).Length / 1MB))
}

if ($Release) {
    # A GitHub release ModIt Setup installs from: the app zip, its checksum and the setup exe, with this version's notes.
    $tag = "v$version"
    gh release view $tag 2>$null | Out-Null
    if ($LASTEXITCODE -eq 0) { throw "Release $tag already exists. Raise AppVersion (src/ModIt.Core/ModItApp.cs) before releasing again." }
    if (git -C $root status --porcelain) { throw "Commit (and push) your changes before releasing." }
    git -C $root fetch -q origin main
    if (git -C $root rev-list --count "origin/main..HEAD" -ne "0") { throw "Push your commits to main before releasing." }

    # This version's What's New entries, without the comment at the top.
    $notes = (Get-Content (Join-Path $root "documentation\WHATS_NEW.md") -Raw) -replace '(?s)<!--.*?-->', ''
    $blocks = [regex]::Split($notes, '(?m)^(?=## )') | Where-Object { $_ -match "(?m)^Version: $([regex]::Escape($version))\s*$" }
    $notesFile = Join-Path $Output "release-notes.md"
    $intro = "Download **ModIt-Setup.exe** and run it: it installs ModIt for your Windows account (no administrator rights) and updates it when run again. Or unzip the zip anywhere and run ModIt.exe.`n`n"
    Set-Content -Path $notesFile -Value ($intro + ($blocks -join "`n").Trim()) -Encoding utf8

    $prerelease = if ($version -match '-') { @("--prerelease") } else { @() }
    gh release create $tag $zipPath "$zipPath.sha256" $setupExe --title "ModIt $version" --notes-file $notesFile --target main @prerelease
    if ($LASTEXITCODE -ne 0) { throw "creating the GitHub release failed" }
    Write-Host "Released $tag."
}

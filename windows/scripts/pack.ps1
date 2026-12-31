param(
    # Defaults to the shared VERSION file. Override only for local update tests.
    [string]$Version,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
if (-not $Version) { $Version = & (Join-Path $PSScriptRoot 'read-version.ps1') }
$windowsRoot = Split-Path -Parent $PSScriptRoot
$repoRoot = Split-Path -Parent $windowsRoot
$appDirectory = Join-Path $windowsRoot 'build/package-app'
$releases = if ($OutputDirectory) { $OutputDirectory } else { Join-Path $windowsRoot 'build/releases' }
$command = Get-Command vpk -ErrorAction SilentlyContinue
if ($command) {
    $vpk = $command.Source
} else {
    $vpk = Join-Path $repoRoot 'private/vpk/vpk.exe'
    if (-not (Test-Path -LiteralPath $vpk)) { throw 'Velopack vpk 1.2.161 not found.' }
    $env:DOTNET_ROOT = Join-Path $repoRoot 'private/dotnet'
}

& (Join-Path $PSScriptRoot 'build-app.ps1') -OutputDirectory $appDirectory -Version $Version
$builtVersion = (Get-Item -LiteralPath (Join-Path $appDirectory 'TapAsk.exe')).VersionInfo.ProductVersion
if ($builtVersion -ne $Version) { throw "App version '$builtVersion' does not match package version '$Version'." }
& $vpk pack --packId TapAsk --packTitle TapAsk --packVersion $Version --packDir $appDirectory `
    --mainExe TapAsk.exe --runtime win-x64 --channel win --icon (Join-Path $windowsRoot 'src/TapAsk/Resources/TapAsk.ico') --outputDir $releases
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed with exit code $LASTEXITCODE" }

# Only the app needs its own .NET 10 runtime. The directory picker uses the
# .NET Framework included with Windows and embeds the unchanged Velopack EXE.
$setupProject = Join-Path $windowsRoot 'src/TapAsk.Setup/TapAsk.Setup.csproj'
$setupDirectory = Join-Path $windowsRoot 'build/setup'
$payloadDirectory = Join-Path $windowsRoot 'build/setup-payload'
New-Item -ItemType Directory -Force -Path $payloadDirectory | Out-Null
$payload = Join-Path $payloadDirectory 'Setup.exe'
Copy-Item -LiteralPath (Join-Path $releases 'TapAsk-win-Setup.exe') -Destination $payload -Force
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnet = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $repoRoot 'private/dotnet/dotnet.exe' }
& $dotnet publish $setupProject --configuration Release --framework net462 --output $setupDirectory `
    "-p:Version=$Version" '-p:IncludeSourceRevisionInInformationalVersion=false' "-p:SetupPayload=$payload" `
    '-p:DebugType=None' '-p:DebugSymbols=false'
if ($LASTEXITCODE -ne 0) { throw "Setup publish failed with exit code $LASTEXITCODE" }
$frontend = Get-Item -LiteralPath (Join-Path $setupDirectory 'TapAsk.Setup.exe')
$overhead = $frontend.Length - (Get-Item -LiteralPath $payload).Length
if ($overhead -le 0 -or $overhead -gt 1MB) { throw "Unexpected setup wrapper size: $overhead bytes. Check the embedded payload and runtime." }
Copy-Item -LiteralPath $frontend.FullName -Destination (Join-Path $releases 'TapAsk-win-Setup.exe') -Force
$checksums = foreach ($name in 'TapAsk-win-Setup.exe', 'TapAsk-win-Portable.zip', "TapAsk-$Version-full.nupkg") {
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $releases $name)).Hash.ToLowerInvariant()
    "$hash  $name`n"
}
Set-Content -LiteralPath (Join-Path $releases "TapAsk-$Version-win.sha256") -Value (-join $checksums) -Encoding Ascii -NoNewline
Write-Host "Local packages: $releases"

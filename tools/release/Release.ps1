<#
.SYNOPSIS
Builds a Kopiloom release with Velopack: Kopiloom-win-Setup.exe plus update packages.

.EXAMPLE
.\tools\release\Release.ps1 -Version 0.1.0
Builds into releases\ only. Install releases\Kopiloom-win-Setup.exe to try it.

.EXAMPLE
.\tools\release\Release.ps1 -Version 0.1.0 -Publish
Also uploads the release to GitHub, where installed copies find it. Runs only in the Release workflow on
GitHub Actions, which sets GITHUB_TOKEN (see docs/releasing.md). Add -Draft to leave the release unpublished.
Release notes come from docs\release-notes\<version>.md when that file exists, or from -Notes.

Two installers come out: Kopiloom-Setup.exe, which shows the install options (and takes them on the command line),
and Velopack's own Kopiloom-win-Setup.exe, which installs with the defaults.

Code signing is used when KOPILOOM_SIGN_PARAMS holds signtool.exe's signing options (see docs/releasing.md).
#>
param(
    [Parameter(Mandatory)][string]$Version,
    [switch]$Publish,
    [switch]$Draft,
    [string]$Notes
)
$ErrorActionPreference = 'Stop'

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$repoUrl = 'https://github.com/Mohamed-Effat/Kopiloom'
$publishDir = Join-Path $repo 'artifacts\publish'
$setupDir = Join-Path $repo 'artifacts\setup'
$releaseDir = Join-Path $repo 'releases'

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 0.1.0, not '$Version'." }
if ($Publish -and $env:GITHUB_ACTIONS -ne 'true') {
    throw 'Releases are published by the Release workflow on GitHub, not from this PC. See docs/releasing.md: gh workflow run release.yml -f version=' + $Version
}
if (-not $Notes) {
    $defaultNotes = Join-Path $repo "docs\release-notes\$Version.md"
    if (Test-Path $defaultNotes) { $Notes = $defaultNotes }
}
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw 'vpk is not installed. Run: dotnet tool install -g vpk --version 1.2.161'
}

Write-Host "Publishing Kopiloom $Version..."
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
# The app, the agent and kopi.exe go in one folder, which Velopack installs and replaces as a whole.
& (Join-Path $repo 'tools\build\Publish-Dev.ps1') -Output $publishDir -Version $Version | Out-Host
if (Test-Path $setupDir) { Remove-Item $setupDir -Recurse -Force }
dotnet publish (Join-Path $repo 'src\Kopiloom.Setup') -c Release -o $setupDir "-p:Version=$Version" -v q -nologo
if ($LASTEXITCODE) { throw 'Publishing the setup program failed.' }

$signArgs = if ($env:KOPILOOM_SIGN_PARAMS) { @('--signParams', $env:KOPILOOM_SIGN_PARAMS) } else { @() }

$token = $null
if ($Publish) {
    $token = $env:GITHUB_TOKEN
    if (-not $token) { throw 'GITHUB_TOKEN is not set. The Release workflow passes it to this script.' }
    # The previous release lets vpk build a delta package, so installed copies download only what changed.
    Write-Host 'Downloading the latest published release for delta packages...'
    vpk download github --repoUrl $repoUrl --token $token --outputDir $releaseDir
    if ($LASTEXITCODE) { throw 'vpk download failed.' }
}

Write-Host 'Packing...'
$pack = @(
    'pack',
    '--packId', 'Kopiloom',
    '--packVersion', $Version,
    '--packDir', $publishDir,
    '--mainExe', 'Kopiloom.exe',
    '--packTitle', 'Kopiloom',
    '--packAuthors', 'Mohamed Effat',
    '--icon', (Join-Path $repo 'src\Assets\Kopiloom.ico'),
    '--splashImage', (Join-Path $repo 'src\Assets\Kopiloom.png'),
    '--outputDir', $releaseDir
)
if ($Notes) { $pack += @('--releaseNotes', (Resolve-Path $Notes).Path) }
$pack += $signArgs
vpk @pack
if ($LASTEXITCODE) { throw 'vpk pack failed.' }

# Kopiloom-Setup.exe: the options window, with Velopack's Setup.exe appended, then its length and a marker
# (see src\Kopiloom.Setup\Installer.cs).
Write-Host 'Making Kopiloom-Setup.exe...'
$wrapper = Join-Path $releaseDir 'Kopiloom-Setup.exe'
$payload = [IO.File]::ReadAllBytes((Join-Path $releaseDir 'Kopiloom-win-Setup.exe'))
$out = [IO.File]::Create($wrapper)
try {
    $front = [IO.File]::ReadAllBytes((Join-Path $setupDir 'KopiloomSetup.exe'))
    $out.Write($front, 0, $front.Length)
    $out.Write($payload, 0, $payload.Length)
    $length = [BitConverter]::GetBytes([long]$payload.Length)
    $out.Write($length, 0, 8)
    $marker = [Text.Encoding]::ASCII.GetBytes('KOPISETP')
    $out.Write($marker, 0, 8)
}
finally { $out.Dispose() }
if ($env:KOPILOOM_SIGN_PARAMS) {
    # The Windows SDK puts signtool.exe in a folder per SDK version, which is not on PATH.
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool.exe was not found; install the Windows SDK.' }
    # The appended installer comes before the signature, so the signature covers it.
    Invoke-Expression "& `"$($signtool.FullName)`" sign $env:KOPILOOM_SIGN_PARAMS `"$wrapper`""
    if ($LASTEXITCODE) { throw 'Signing Kopiloom-Setup.exe failed.' }
}

if ($Publish) {
    Write-Host 'Uploading to GitHub...'
    $upload = @(
        'upload', 'github',
        '--repoUrl', $repoUrl,
        '--token', $token,
        '--outputDir', $releaseDir,
        '--releaseName', "Kopiloom $Version",
        '--tag', "v$Version",
        '--targetCommitish', (git -C $repo rev-parse HEAD)
    )
    if (-not $Draft) { $upload += '--publish' }
    vpk @upload
    if ($LASTEXITCODE) { throw 'vpk upload failed.' }
    # vpk uploads only Velopack's own files.
    $env:GH_TOKEN = $token
    gh release upload "v$Version" $wrapper --repo $repoUrl --clobber
    if ($LASTEXITCODE) { throw 'Uploading Kopiloom-Setup.exe failed.' }
    if ($Draft) { Write-Host "Draft created; publish it at $repoUrl/releases" }
    else { Write-Host "Published: $repoUrl/releases/tag/v$Version" }
}
else {
    Write-Host "Built locally in $releaseDir. Nothing was uploaded."
}

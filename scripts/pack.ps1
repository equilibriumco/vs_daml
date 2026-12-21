#Requires -Version 7.2
<#
.SYNOPSIS
    Release build plus packaging: the VSIX and every packable project's NuGet package
    end up in artifacts/packages, a CycloneDX SBOM of each in artifacts/sbom.

.DESCRIPTION
    Projects are not packable unless they opt in with IsPackable=true, so this only
    produces NuGet packages for the projects meant to ship as packages.

    The VSIX is checked before it is accepted: it must target VS 2026 on x64 only, carry our
    own assemblies, must not carry assemblies Visual Studio provides itself (shipping our copy
    of those breaks binding in the IDE), and every other third-party assembly needs a codeBase
    entry in the pkgdef for exactly the version it ships. The native parser must be there, for x64,
    with its licenses.
#>
[CmdletBinding()]
param(
    [string] $VsInstallationPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'lib\Toolchain.psm1') -Force

$root = Get-RepoRoot
$out = Join-Path $root 'artifacts\packages'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force -Path $out | Out-Null

& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Release -VsInstallationPath $VsInstallationPath `
    -Targets 'Build', 'Pack' -Properties @{ PackageOutputPath = $out }
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$vsix = @(Get-ChildItem (Join-Path $root 'src\Equilibrium.Daml.VisualStudio\bin\Release') -Recurse -Filter '*.vsix' -ErrorAction SilentlyContinue)
if (-not $vsix) {
    Write-Host 'Release build produced no VSIX.' -ForegroundColor Red
    exit 1
}
if ($vsix.Count -ne 1) {
    Write-Host "Expected one VSIX, found $($vsix.Count): $($vsix.Name -join ', ')" -ForegroundColor Red
    exit 1
}

Import-Module (Join-Path $PSScriptRoot 'lib\VsixContents.psm1') -Force
$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $root 'src\Equilibrium.Daml.VisualStudio\bin\Release\net48\Equilibrium.Daml.VisualStudio.dll')).FileVersion
$vsixProblems = @(Test-Vsix $vsix[0].FullName -ExpectedVersion $version)
if ($vsixProblems) {
    $vsixProblems | ForEach-Object { Write-Host "VSIX check: $_" -ForegroundColor Red }
    exit 1
}
Write-Host "VSIX check passed: $($vsix[0].Name) $version (stable API [17.14,), CoreEditor [18.0,), amd64, no VS-provided assemblies, codeBase for every third-party assembly, native parser for x64)"

# The listing goes out with the VSIX, so a listing that breaks the trademark rules stops the pack too.
Import-Module (Join-Path $PSScriptRoot 'lib\Marketplace.psm1') -Force
$marketplace = Join-Path $root 'src\Equilibrium.Daml.VisualStudio\Marketplace'
$listingProblems = @(Test-MarketplaceListing -PublishManifest (Join-Path $marketplace 'publishManifest.json') -VsixManifest (Join-Path $root 'src\Equilibrium.Daml.VisualStudio\source.extension.vsixmanifest'))
if ($listingProblems) {
    $listingProblems | ForEach-Object { Write-Host "Marketplace listing: $_" -ForegroundColor Red }
    exit 1
}
Write-Host 'Marketplace listing check passed.'
$vsix | Copy-Item -Destination $out

Get-ChildItem $out | ForEach-Object { Write-Host "  $($_.Name)" }

# All three packages and the VSIX, of one release: a package project that stopped packing, or
# packed another version, fails here rather than in the release workflow.
Import-Module (Join-Path $PSScriptRoot 'lib\Release.psm1') -Force
$release = Get-ReleaseVersion $out
Write-Host "Release $($release.NuGet) (VSIX $($release.Vsix))"

& (Join-Path $PSScriptRoot 'sbom.ps1') -Packages $out -Output (Join-Path $root 'artifacts\sbom')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Local packs reuse build number 0, and NuGet never looks again at a version it has extracted:
# an older copy in the machine's package folder wins over these packages in every restore that
# uses that folder. Only reported; deleting is the user's call.
Import-Module (Join-Path $PSScriptRoot 'lib\PackageCache.psm1') -Force
$machinePackages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$stale = @(Get-StalePackageCopy -Package (Get-ChildItem $out -Filter '*.nupkg').FullName -PackagesFolder $machinePackages)
foreach ($copy in $stale) {
    Write-Warning "$machinePackages holds another $($copy.Id) $($copy.Version) than this pack; restores that use it get that copy. With Visual Studio closed, delete $($copy.Folder)"
}

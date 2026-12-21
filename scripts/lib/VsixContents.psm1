# Validates package contents and reads assembly identities in a private temporary folder.
Set-StrictMode -Version Latest

# The Identity Id the Marketplace listing is registered under. Never change it once a version is out:
# the Marketplace keeps a deleted ID reserved and VS treats a new one as a different extension.
$ShippedId = 'Equilibrium.Daml.VisualStudio'

function Read-ZipText($Zip, [string] $Name) {
    $entry = $Zip.GetEntry($Name)
    if (-not $entry) { return $null }
    $reader = [System.IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

# Assembly name -> version of every codeBase entry in a .pkgdef.
function Get-CodeBases([string] $Pkgdef) {
    $result = @{}
    foreach ($section in ($Pkgdef -split '(?m)^\[') | Where-Object { $_ -match '^\$RootKey\$\\RuntimeConfiguration\\dependentAssembly\\codeBase\\' }) {
        if ($section -match '"name"="([^"]+)"' ) {
            $name = $Matches[1]
            $result[$name] = if ($section -match '"version"="([^"]+)"') { $Matches[1] } else { '' }
        }
    }
    $result
}

# Only the third-party assemblies we decided to ship may be there at all: YamlDotNet and the
# TimeProvider polyfill with our own codeBase entries, the Community Toolkit with the entry its
# targets write. Tests pass a list of their own.
$DefaultAllowed = @('YamlDotNet', 'Microsoft.Bcl.TimeProvider', 'Community.VisualStudio.Toolkit')

# The native libraries we ship, by their path in the VSIX, which is where the code looks for them.
$NativeLibraries = @('native/x64/daml_ts.dll')
$MachineAmd64 = 0x8664

# The machine a PE file is for, or 0 when the file is no PE file.
function Get-PeMachine([string] $Path) {
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 64 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return 0 }
    $header = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($header -lt 0 -or $header + 6 -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes, $header) -ne 0x4550) { return 0 }
    [BitConverter]::ToUInt16($bytes, $header + 4)
}

function Test-Vsix([string] $Path, [string] $ExpectedVersion, [string[]] $Allowed = $DefaultAllowed) {
    $problems = [System.Collections.Generic.List[string]]::new()
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Path)
    $scratch = Join-Path ([System.IO.Path]::GetTempPath()) ("daml-vsix-check-" + [guid]::NewGuid().ToString('N'))
    try {
        $entries = @($zip.Entries | ForEach-Object { $_.FullName })
        $manifestText = Read-ZipText $zip 'extension.vsixmanifest'
        if (-not $manifestText) { return @('no extension.vsixmanifest') }
        $manifest = [xml]$manifestText
        $pkgdef = Read-ZipText $zip 'Equilibrium.Daml.VisualStudio.pkgdef'
        if ($null -eq $pkgdef) { $pkgdef = '' }
        $codeBases = Get-CodeBases $pkgdef

        # A third-party assembly found only by probing can lose to another extension's copy of a
        # different version; each one needs an exact codeBase entry matching the file we ship.
        New-Item -ItemType Directory -Force -Path $scratch | Out-Null
        foreach ($dll in $zip.Entries | Where-Object { $_.Name -match '\.dll$' -and $_.Name -notmatch '^Equilibrium\.Daml\.' }) {
            $file = Join-Path $scratch $dll.Name
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($dll, $file, $true)
            if ($dll.FullName -in $NativeLibraries) {
                $machine = Get-PeMachine $file
                if ($machine -ne $MachineAmd64) { $problems.Add(('{0} is for machine 0x{1:X4}, expected x64 (0x{2:X4})' -f $dll.FullName, $machine, $MachineAmd64)) }
                continue
            }
            try { $identity = [System.Reflection.AssemblyName]::GetAssemblyName($file) }
            catch [System.BadImageFormatException] {
                $problems.Add("$($dll.FullName) isn't a .NET assembly, nor a native library this extension ships ($($NativeLibraries -join ', '))")
                continue
            }
            if ($identity.Name -notin $Allowed) { $problems.Add("$($dll.FullName) isn't one of the assemblies this extension ships ($($Allowed -join ', '))") }
            if (-not $codeBases.ContainsKey($identity.Name)) { $problems.Add("$($dll.FullName) has no codeBase entry in the pkgdef") }
            elseif ($codeBases[$identity.Name] -ne $identity.Version.ToString()) { $problems.Add("$($dll.FullName) is $($identity.Version) but its codeBase entry says $($codeBases[$identity.Name])") }
        }
        # A Release VSIX carries neither symbols nor the compiler's documentation files.
        foreach ($entry in $entries | Where-Object { $_ -match '\.(xml|pdb)$' -and $_ -ne '[Content_Types].xml' }) {
            $problems.Add("$entry doesn't belong in the VSIX")
        }
    }
    finally {
        $zip.Dispose()
        if (Test-Path $scratch) {
            Get-ChildItem -LiteralPath $scratch -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
            Remove-Item -LiteralPath $scratch
        }
    }

    $identity = $manifest.SelectSingleNode("//*[local-name()='Identity']")
    # Visual Studio updates an installed extension only from a VSIX with the same Id; a new Id
    # would install beside the old one, which keeps the users' settings.
    $id = if ($identity) { $identity.GetAttribute('Id') } else { '(none)' }
    if ($id -ne $ShippedId) { $problems.Add("the manifest has Id $id; releases so far shipped as $ShippedId") }
    # The manifest is written from the project's version, and a build that kept an older one
    # would ship it under the old number.
    if ($ExpectedVersion) {
        $version = if ($identity) { $identity.GetAttribute('Version') } else { '(none)' }
        if ($version -ne $ExpectedVersion) { $problems.Add("the manifest says version $version, the build $ExpectedVersion") }
    }

    $targets = @($manifest.PackageManifest.Installation.InstallationTarget)
    if (-not $targets) { $problems.Add('no InstallationTarget') }
    foreach ($target in $targets) {
        # VS 2026 uses the lower bound as an API version, not the product version.
        # Marketplace rejects 18.0 as experimental; our host APIs are on the stable 17.14 baseline.
        if ($target.Version -ne '[17.14,)') { $problems.Add("InstallationTarget $($target.Id) has range $($target.Version), expected stable API [17.14,)") }
        $arch = @($target.ProductArchitecture)
        if ($arch.Count -ne 1 -or $arch[0] -ne 'amd64') { $problems.Add("InstallationTarget $($target.Id) architectures '$($arch -join ', ')', expected amd64 only") }
    }

    # Keep the VS 2026-only product requirement independently of the stable API baseline.
    $editors = @($manifest.SelectNodes("//*[local-name()='Prerequisites']/*[local-name()='Prerequisite'][@Id='Microsoft.VisualStudio.Component.CoreEditor']"))
    if ($editors.Count -ne 1 -or $editors[0].GetAttribute('Version') -ne '[18.0,)') {
        $problems.Add('CoreEditor prerequisite missing or has the wrong product range, expected [18.0,)')
    }

    # The notices of the libraries we bundle have to travel with them.
    $required = @('Equilibrium.Daml.VisualStudio.dll', 'Equilibrium.Daml.VisualStudio.Core.dll', 'Equilibrium.Daml.VisualStudio.LanguageServer.dll', 'Equilibrium.Daml.VisualStudio.TreeSitter.dll', 'Equilibrium.Daml.Build.Core.dll',
        'Equilibrium.Daml.VisualStudio.pkgdef', 'LICENSE', 'NOTICE', 'native/x64/LICENSE.tree-sitter', 'native/x64/LICENSE.icu') + $NativeLibraries
    foreach ($own in $required) {
        if ($own -notin $entries) { $problems.Add("missing $own") }
    }
    # Visual Studio loads its own copies of these; ours would shadow or conflict with them.
    $vsProvided = '^(Microsoft\.VisualStudio\.|Microsoft\.CodeAnalysis|Microsoft\.ServiceHub\.|StreamJsonRpc|Newtonsoft\.Json|System\.Text\.Json|Microsoft\.Web\.WebView2|WebView2Loader|MessagePack|Nerdbank\.)'
    foreach ($entry in $entries) {
        $name = Split-Path $entry -Leaf
        if ($name -match '\.dll$' -and $name -match $vsProvided) { $problems.Add("ships VS-provided assembly $entry") }
    }
    $problems
}


Add-Type -AssemblyName System.IO.Compression.FileSystem
Export-ModuleMember -Function Test-Vsix

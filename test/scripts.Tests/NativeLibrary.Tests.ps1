Import-Module (Join-Path $PSScriptRoot '..\..\scripts\lib\NativeLibrary.psm1') -Force

# The files the library is built from, in a folder of their own.
function New-Sources([string] $Root) {
    $files = @{
        'grammar/tree-sitter-daml/grammar.js'        = 'grammar'
        'grammar/tree-sitter-daml/grammar/exp.js'    = "a`nb`n"
        'grammar/tree-sitter-daml/src/scanner.c'     = 'scanner'
        'grammar/tree-sitter-daml/src/unicode.h'     = 'unicode'
        'grammar/tree-sitter-daml/tree-sitter.json'  = '{}'
        'grammar/tree-sitter-daml/package-lock.json' = '{}'
        'grammar/tree-sitter-runtime.txt'            = 'version=1'
        'native/CMakeLists.txt'                      = 'cmake'
    }
    foreach ($name in $files.Keys) {
        $path = Join-Path $Root $name
        New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
        [IO.File]::WriteAllText($path, $files[$name])
    }
}

Describe 'Get-NativeLibraryKey' {
    BeforeEach {
        $root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Sources $root
        $before = Get-NativeLibraryKey $root
    }

    It 'stays the same when nothing changes, and with other line endings' {
        [IO.File]::WriteAllText((Join-Path $root 'grammar/tree-sitter-daml/grammar/exp.js'), "a`r`nb`r`n")
        Get-NativeLibraryKey $root | Should Be $before
    }

    It 'ignores what is generated or only tests the grammar' {
        [IO.File]::WriteAllText((Join-Path $root 'grammar/tree-sitter-daml/src/parser.c'), 'generated')
        [IO.File]::WriteAllText((Join-Path $root 'grammar/README.md'), 'text')
        Get-NativeLibraryKey $root | Should Be $before
    }

    It 'changes with <path>' -TestCases @(
        @{ path = 'grammar/tree-sitter-daml/grammar/exp.js' }
        @{ path = 'grammar/tree-sitter-daml/src/scanner.c' }
        @{ path = 'grammar/tree-sitter-runtime.txt' }
        @{ path = 'native/CMakeLists.txt' }
    ) {
        param($path)
        [IO.File]::WriteAllText((Join-Path $root $path), 'other')
        Get-NativeLibraryKey $root | Should Not Be $before
    }

    It 'changes when a runtime patch is added' {
        New-Item -ItemType Directory (Join-Path $root 'grammar/runtime-patches') | Out-Null
        [IO.File]::WriteAllText((Join-Path $root 'grammar/runtime-patches/a.patch'), 'patch')
        Get-NativeLibraryKey $root | Should Not Be $before
    }

    It 'fails when a source is missing' {
        Remove-Item (Join-Path $root 'grammar/tree-sitter-daml/src/scanner.c')
        { Get-NativeLibraryKey $root } | Should Throw 'scanner.c is missing'
    }
}

Describe 'Test-NativeLibraryCurrent' {
    BeforeEach {
        $folder = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $folder | Out-Null
        foreach ($name in 'daml_ts.dll', 'LICENSE.tree-sitter', 'LICENSE.icu') { Set-Content (Join-Path $folder $name) 'file' }
        Set-Content (Join-Path $folder 'daml_ts.key') 'abc'
    }

    It 'accepts the library built from the same sources' {
        Test-NativeLibraryCurrent $folder 'abc' | Should Be $true
    }

    It 'rejects one built from others' {
        Test-NativeLibraryCurrent $folder 'def' | Should Be $false
    }

    It 'rejects a library whose licenses are not next to it' {
        Remove-Item (Join-Path $folder 'LICENSE.icu')
        Test-NativeLibraryCurrent $folder 'abc' | Should Be $false
    }

    It 'rejects a library without a key, and a key without a library' {
        Remove-Item (Join-Path $folder 'daml_ts.key')
        Test-NativeLibraryCurrent $folder 'abc' | Should Be $false
        Set-Content (Join-Path $folder 'daml_ts.key') 'abc'
        Remove-Item (Join-Path $folder 'daml_ts.dll')
        Test-NativeLibraryCurrent $folder 'abc' | Should Be $false
    }
}

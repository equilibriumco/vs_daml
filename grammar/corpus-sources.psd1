# Where the real-world Daml corpus for the grammar comes from (scripts/collect-corpus.ps1).
# Every source is pinned to a commit; Paths are the folders whose .daml files are taken. The
# corpus itself (grammar/test/real-world/) isn't committed: it is collected again from these pins.
@{
    MinimumFiles = 500

    Sources = @(
        @{
            Name        = 'daml'
            Repository  = 'https://github.com/digital-asset/daml'
            # The branch the 3.8 SDKs are cut from; the repository has no tag for 3.8.0.
            Ref         = 'release/3.8.x'
            Commit      = '6c1023a2bcb23c88005b86f4966d4a0c3d80e414'
            Sdk         = '3.8 (release/3.8.x, 2026-12-18)'
            License     = 'Apache-2.0'
            LicenseFile = 'LICENSE'
            # The standard library and its primitives, the Daml Script library and the code of
            # the documentation. The compiler's own tests are left out: many are meant not to parse.
            Paths       = @(
                'sdk/compiler/damlc/daml-stdlib-src'
                'sdk/compiler/damlc/daml-prim-src'
                'sdk/daml-script/daml'
                'sdk/docs'
            )
        }
        @{
            Name        = 'daml-finance'
            Repository  = 'https://github.com/digital-asset/daml-finance'
            Ref         = 'main'
            Commit      = '5ba1463ba09a9bdc9267a25ae135b25900351121'
            Sdk         = '2.10.0'
            License     = 'Apache-2.0'
            LicenseFile = 'LICENSE'
            Paths       = @(
                'src'
                'docs'
            )
        }
        @{
            Name        = 'splice'
            Repository  = 'https://github.com/hyperledger-labs/splice'
            Ref         = '0.11.0'
            Commit      = 'c73201833f52b48d72a4e5daa8250818755f6dea'
            Sdk         = '3.5.2'
            License     = 'Apache-2.0'
            LicenseFile = 'LICENSE'
            Paths       = @(
                'daml'
                'token-standard'
            )
        }
        @{
            # This repository's own samples, taken from the working tree (Local: no fetch).
            Name        = 'samples'
            Local       = $true
            Sdk         = '3.8.0'
            License     = 'Apache-2.0'
            LicenseFile = 'LICENSE'
            Paths       = @(
                'samples'
            )
        }
    )
}

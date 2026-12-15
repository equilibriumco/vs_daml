# External toolchain pins. The .NET SDK pin lives in global.json.
@{
    Dpm = @{
        # Digital Asset publishes no checksums for these archives. The hashes below were
        # taken when each version was adopted; a mismatch means the file changed upstream
        # and needs a human look before re-pinning.
        BaseUrl = 'https://get.digitalasset.com/install/dpm-sdk'
        # The C# generator component (dpm codegen-cs) is documented to need at least this dpm.
        MinimumVersion = '1.0.20'
        Sdks    = @(
            # First entry is the default SDK and the one dpm itself is bootstrapped from.
            @{ Version = '3.8.0'; Sha256 = '925332d6c516c1562c856141d91b03daadb955555d05f27d2d2ab444f078030c' }
            @{ Version = '3.7.6'; Sha256 = 'aa68b6a10de7a8b143be187d0f97be611fecde677b6c07759fe3a7f8b20647e8' }
        )
    }

    Java = @{ MinimumMajor = 17 }
}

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
            @{ Version = '3.8.1'; Sha256 = 'b60f94a6e981b459694b507fcada03c79dcf8c5fc8a33595bbab5315b914229f' }
            @{ Version = '3.7.7'; Sha256 = '221d31f3d43e844134f95bc77d5f95c9d9d18f901a9032f552ced4c346f9a368' }
        )
    }

    Java = @{ MinimumMajor = 17 }
}

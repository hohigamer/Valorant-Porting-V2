# Distribution variants for tools/build.ps1 -Variant <name>.
# Copy this file to release.local.psd1 at the repository root (ignored by Git) and adjust it.
#
# Allowed settings, all optional:
#   GameKeyFile       Game AES key compiled into the app. '' or missing: no built-in key, users enter it in setup.
#   SixLaborsLicense  Six Labors license key file, which selects the patched ImageSharp. '' or missing: ImageSharp 3.1.12.
#   OutDir            Output folder. Default: releases/<version>/<variant>.
# Paths are relative to the repository root. A file listed here must exist, or the build stops.
@{
    Variants = @{
        public = @{
            GameKeyFile      = 'valorant-aes.key'
            SixLaborsLicense = 'sixlabors.lic'
        }
        nokey = @{
            SixLaborsLicense = 'sixlabors.lic'
        }
    }
}

# Security policy

## Supported versions

Only the latest release receives fixes. Please check that a problem still happens with it before reporting.

## Reporting a vulnerability

Please do not open a public issue for a security problem. Report it privately with GitHub's **Report a vulnerability** button in the repository's **Security** tab. Include the version, the steps to reproduce and what an attacker could achieve.

You should get a first reply within a week. Once a fix is released, the report can be made public, with credit if you wish.

## Scope

Reports are especially welcome for:

- the in-app updater, which downloads and starts a release from GitHub;
- the runtime downloads of the mappings and the Oodle library;
- the Blender add-on installer and the files it writes to Blender's profile;
- the local UDP connection between the app and Blender (port 24283 by default);
- anything that could make the app or a release include game files or other content that must not be distributed.

Problems in Valorant itself, in Blender or in third-party libraries should be reported to their own maintainers. Bypassing the game's protection or accessing content that is not on your own installation is out of scope.

## Known advisories in dependencies

SixLabors.ImageSharp 3.1.12, pinned by CUE4Parse, is affected by GHSA-v76p-62qx-wwq2, GHSA-j9gm-c75j-xc9q, GHSA-jjfr-hcj7-qf5w, GHSA-j3p4-wp97-rph4, GHSA-wmxv-xphr-5c9g and GHSA-gwg2-r3hj-4w44. All are fixed in 3.2.0.

- **Exposure.** These issues need a crafted TIFF file, an ICC color profile or the histogram equalization filter. CUE4Parse only builds images from raw pixel data it has already decoded, encodes them as PNG, TGA, GIF or WebP, and resizes them. It never decodes an image file or calls those filters, and the app itself does not use ImageSharp. None of the affected code paths can be reached through Valorant Porting.
- **Fix.** Published releases are built with the project's Six Labors license key and use ImageSharp 3.2.1 (see [Building](docs/developer/building.md#cue4parse-build-settings)). A build without the key, such as the CI build or a build from source, stays on 3.1.12 and prints a warning; the advisories are not hidden.

## How the app protects you

- Updates come only from this repository's GitHub releases. The download must match the size and SHA-256 checksum that GitHub publishes for the file, and must be a Windows executable, before it is started.
- The Oodle library is only kept if its SHA-256 matches the build that CUE4Parse expects. Mappings must come from valorant-api.com and be a valid `.usmap` file.
- The add-on server only listens on `127.0.0.1`, verifies the SHA-256 checksum the app sends with each message, and refuses asset paths outside the export folder.
- Every release is checked by `tools/check_package.py`, which rejects game files, unreviewed images and unexpected files inside the app and the add-on archives.

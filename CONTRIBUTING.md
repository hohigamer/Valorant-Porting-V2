# Contributing

## Getting set up

See [Building](docs/developer/building.md) and [Architecture](docs/developer/architecture.md).

## Rules

- Never commit game files, extracted content, mappings, Oodle, or screenshots showing game artwork. See [What may be published](docs/developer/releasing.md#what-may-be-published). Run `python tools/check_package.py --repo` before committing.
- Keep private files in `local/` (ignored by Git).
- `main` holds the latest published version and `dev` the next one. Work on `dev`, or on a branch made from it (`feature/...`, `fix/...`), and open pull requests against `dev`. See [Versions and branches](docs/developer/versioning.md).
- When a change touches both the app and the add-on (protocol, JSON, exported file names), change both sides in the same commit and update [protocol.md](docs/developer/protocol.md).
- Keep the app layers apart ([Architecture](docs/developer/architecture.md#app)): export logic in `ValorantPorting.Core`, file, network and settings access in `ValorantPorting.Infrastructure`, and neither of them references WPF. A page goes in `app/ValorantPorting/Features/<Page>/` with the controls only it uses. Pass dependencies through constructors rather than statics.
- If you change a shipped `.blend`, audit it and update its hash ([Blender files](docs/developer/releasing.md#blender-files)).
- Run the relevant [tests](docs/developer/testing.md).

The CI workflow (`.github/workflows/build.yml`) runs the tests and leak checks, builds the app, packages the add-ons and runs the Blender tests on Blender 4.2, 4.5, 5.2 and 5.3 on every push to `main`, `dev` and `hotfix/**` and on every pull request. It does not publish releases; see [Releasing](docs/developer/releasing.md).

## License

Valorant Porting is licensed under [GPL-3.0-or-later](LICENSE). By contributing, you agree that your contribution is released under the same license. Only add third-party code whose license is compatible, and list it in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Issues and security

Bug reports and feature requests use the issue forms, and pull requests start from a short checklist. Please report vulnerabilities privately, as described in [SECURITY.md](SECURITY.md), rather than in a public issue.

## After a Valorant patch

- **Mappings**: downloaded automatically. At startup the app reads the installed game version (in On demand mode, the live release) and downloads the matching `.usmap` from valorant-api.com into `%APPDATA%\ValorantPorting\Mappings`. If that fails, place `<version>.usmap` there manually (for example `release-13.11.usmap`).
- **AES keys**: release builds compile the main key in ([Game AES key](docs/developer/building.md#game-aes-key)); builds without it ask for it during setup. A key entered in Settings is saved in `AesResponse.MainKey` and overrides the built-in one (`Services/GameKey.cs`), and `GameSession.InitializeKeys` stops with a message if no key opens the files. When the game changes its key, update `valorant-aes.key` and publish a new build. Never commit a key: the leak check rejects it.
- **Engine version**: `GameSession.Version` uses `EGame.GAME_Valorant`.

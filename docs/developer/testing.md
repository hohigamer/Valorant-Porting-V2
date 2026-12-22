# Testing

Run commands from the repository root. The checks below do not need game files unless stated.

## Python

```powershell
python -m compileall -q addon
python -m unittest discover -s tests/addon -p "test_*.py"   # add-on protocol and spray geometry
python -m unittest discover -s tests/tools -p "test_*.py"   # packaging, leak check and pinned downloads
python tools/check_package.py --repo                         # files Git would publish
```

## App

```powershell
dotnet run --project tests/WorkspaceChecks -c Release -r win-x64
```

This checks that every interface language translates every text with the same placeholders as English, and exercises WPF resources and page layouts, queue snapshots, cancellation, recipe serialization, pagination and synthetic mesh fixtures.

Options that read a local Valorant installation: `--skeletons`, `--sprays`, `--props`, `--animations`, `--flex`. Options that drive Blender: `--addon-install`, `--multi-blender`.

## Blender

Run each script with the Blender versions you want to cover:

```powershell
blender --background --factory-startup --python-exit-code 1 --python tests/blender/blender_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/rig_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/material_smoke.py
blender --background --factory-startup --python-exit-code 1 --python tests/blender/material_compat_smoke.py
python tests/blender/check_extension.py "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe"
```

- `blender_smoke.py` imports a synthetic PNG over UDP, refreshes a changed file, checks a deliberate missing-file failure and checks that asset paths leaving the assets folder are rejected.
- `material_smoke.py` covers the Blender 5 material groups and skips itself on Blender 4.x, where `material_compat_smoke.py` covers the fallback shader.
- `check_extension.py` installs the packaged zip from `dist/` as an extension, so it needs Blender 4.2 or newer (run `tools/build.ps1 -AddonOnly` first).
- `prop_smoke.py`, `animation_smoke.py` and `flex_smoke.py` run after `WorkspaceChecks --props`, `--animations` and `--flex`, so they need game files.

### Tested Blender versions

For 1.0.0, the four smoke scripts passed on the official Windows x64 builds of Blender 4.0.2, 4.1.0, 4.2.23, 4.5.18 (LTS), 5.0.1, 5.1.2, 5.2.6 (LTS) and 5.3.1 (latest stable), and `check_extension.py` passed on every version from 4.2.23. The shipped `.blend` files pass `audit_blend.py` on 5.3.1. These scripts use synthetic data: map import through USD and real game assets were not run on each version. Only list a version as supported in the user docs after it passes these tests.

## Continuous integration

`.github/workflows/build.yml` only verifies: it needs no secret and publishes nothing. It runs the Python tests, the leak check, the workspace checks and the build (without a built-in AES key) on every push to `main`, `dev` and `hotfix/**` and on every pull request. A second job then downloads Blender 4.2.23, 4.5.18 LTS, 5.2.6 LTS and 5.3.1 from download.blender.org, verifies them against pinned checksums, and runs the four smoke scripts and `check_extension.py` with the packaged add-on. On 5.3.1 it also audits the shipped `.blend` files. To move CI to a newer Blender, update the version and the SHA-256 from the matching `blender-<version>.sha256` file.

## UI captures

`tools/ui-capture/vp-ui.ps1` and `sheet.ps1` capture the running app for visual review (`vp-ui.ps1 shot <out.png>`). Write captures to an ignored folder such as `local/`, and do not commit screenshots that show game artwork.

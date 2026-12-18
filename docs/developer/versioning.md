# Versions and branches

How Valorant Porting moves from one version to the next: branches, version numbers, publishing, fixes to a published version and access to older ones. It is written for maintainers and for AI assistants working on the repository: read it before committing, tagging or publishing.

## At a glance

| What | Where |
| --- | --- |
| Latest published version | branch `main` |
| Next version, in progress | branch `dev`, whose `VERSION` is already the next number |
| Each published version | tag `vX.Y.Z` and a [GitHub release](https://github.com/hohigamer/Valorant-Porting-V2/releases) |
| Urgent fix to the published version | branch `hotfix/X.Y.Z`, made from `main` |
| Local builds of each version | `releases/X.Y.Z/<variant>/` (ignored by Git, keep them) |
| Release notes being written | `local/NOTES-X.Y.Z.md` (ignored by Git) |

Four rules:

1. **Day-to-day work goes to `dev`.** `main` only changes when a version is published, for a hotfix, or to maintain the release tooling itself (`tools/`, CI, these docs).
2. **A published release is never changed.** Its files, tag and number stay as they are. A mistake is fixed by publishing a new version.
3. **Every published version has a higher number than the one before.** The updater compares numbers only: a user who already has `1.0.5` never receives another build numbered `1.0.5`.
4. **Publish with `tools/publish.ps1`.** It refuses everything that breaks these rules.

## Version numbers

`VERSION` holds `MAJOR.MINOR.PATCH` and is shared by the app and the main add-on. Change it only with `./tools/set-version.ps1 X.Y.Z`, which also updates the add-on's `bl_info` and `blender_manifest.toml`; `tools/build.ps1` refuses to build when they disagree. The standalone rig add-on keeps its own version.

The maintainer picks each number; it only has to be higher than the last published one. Numbers do not need to be consecutive (1.0.0 was followed by work on 1.0.5).

`dev` carries the next number from the start of the cycle, not from the day it is published. A development build therefore never claims to be a published version, and the app installs its own add-on in Blender instead of trusting an older add-on with the same number.

## Branches

- **`main`**: the code of the latest published version, plus tooling maintenance. GitHub shows it by default and the README links to it.
- **`dev`**: the next version. Every push runs the CI.
- **`feature/...`**, **`fix/...`** (optional): a large or risky change, made from `dev` and merged back into `dev`. Pull requests target `dev`.
- **`hotfix/X.Y.Z`**: a fix to the published version, made from `main` (see [Fixing a published version](#fixing-a-published-version)).

The CI (`.github/workflows/build.yml`) runs on every push to `main`, `dev` and `hotfix/**`, and on every pull request. It verifies only and never publishes.

## Day to day

```powershell
git switch dev
git pull --ff-only
# change, test, then:
git commit
git push
```

- Before each commit, run `python tools/check_package.py --repo` and the relevant [tests](testing.md).
- List every user-facing change under `## [Unreleased]` in `CHANGELOG.md`, in the existing style: one line per change, in plain English.
- To merge a feature branch, use `git switch dev`, then `git merge --no-ff feature/name`.
- Commits are authored as `Hohigamer <104499574+hohigamer@users.noreply.github.com>`. This repository's local Git config already sets it.

## Publishing a version

Example for 1.0.5, with `dev` at `VERSION` 1.0.5.

1. **Finish the changelog on `dev`.** Rename `## [Unreleased]` to `## [1.0.5] - YYYY-MM-DD` with the publishing date, and add a new empty `## [Unreleased]` above it. Commit and push, then wait for the CI to pass on `dev`.
2. **Move `main` to `dev`.** A fast-forward only, so the two branches never diverge:
   ```powershell
   git switch main
   git pull --ff-only
   git merge --ff-only dev
   git push
   ```
   If `--ff-only` refuses, `main` has commits that `dev` lacks (a hotfix or tooling change). Merge `main` into `dev` first (`git switch dev`, `git merge main`), push, then start this step again.
3. **Run the tests and build the release** from `main`. The steps are in the [release checklist](releasing.md#release-checklist):
   ```powershell
   ./tools/build.ps1 -Variant public
   ```
   The files are written to `releases/1.0.5/public/`. Launch that `ValorantPorting.exe` once and check that it starts.
4. **Write the notes** in `local/NOTES-1.0.5.md`. Keep them short: the key changes, in a few lines. Do not mention licenses, launch instructions or game assets; the README covers them.
5. **Publish:**
   ```powershell
   ./tools/publish.ps1 -DryRun   # checks only
   ./tools/publish.ps1           # asks you to type the tag to confirm
   ```
   The script checks everything before publishing anything:
   - it runs on `main`, with a clean working tree that matches `origin/main`;
   - `VERSION`, the add-on and the `CHANGELOG.md` section agree;
   - the tag and release do not exist yet;
   - the executable was built from this exact commit (its product version is `X.Y.Z+<commit>`);
   - the files still match `SHA256SUMS.txt`.

   It then creates the annotated tag `v1.0.5`, pushes it, and creates the release with **only** `ValorantPorting.exe` and `ValorantPorting-Blender-1.0.5.zip`. Finally, it checks that the digests GitHub publishes match the local files, because the updater relies on those digests.
6. **Start the next version** right away, so `dev` never carries a published number:
   ```powershell
   git switch dev
   ./tools/set-version.ps1 1.0.6
   git commit -am "Start 1.0.6"
   git push
   ```

Pick the next number based on what you plan to do next. A higher number can still replace it before publishing.

If `publish.ps1` stops after pushing the tag (for example, a network error), run it again. It resumes from a tag that is already on `HEAD`.

## Fixing a published version

Example: `main` is at 1.0.5 (published), `dev` is at 1.1.0, and 1.0.5 has a bug that cannot wait.

1. Create the branch and set its number:
   ```powershell
   git switch -c hotfix/1.0.6 main
   ./tools/set-version.ps1 1.0.6
   ```
2. Fix the bug.
3. Add a `## [1.0.6] - YYYY-MM-DD` section to the changelog.
4. Commit and push, then wait for the CI.
5. Publish from `main`, as in [Publishing a version](#publishing-a-version) steps 2 to 5, replacing `dev` with `hotfix/1.0.6`.
6. Bring the fix into `dev` with `git switch dev`, then `git merge main`.
   - `VERSION`, `addon/valorant_porting/__init__.py` and `blender_manifest.toml` conflict: keep the `dev` number (1.1.0).
   - In `CHANGELOG.md`, keep both sections.
7. Run `./tools/set-version.ps1 -Check`, commit and push.
8. Delete the hotfix branch with `git branch -d hotfix/1.0.6` and `git push origin --delete hotfix/1.0.6`.

The hotfix number must stay below the one `dev` will publish.

## Test versions (pre-releases)

To have a build tested before publishing it, run the following on the branch to test, with the build done for its current commit:

```powershell
./tools/build.ps1 -Variant public
./tools/publish.ps1 -Beta 1      # notes in local/NOTES-1.0.5-beta.1.md
```

This publishes the GitHub pre-release `v1.0.5-beta.1`. The updater only reads the latest release, which never includes pre-releases, so normal users are not affected. A beta reports the same number as the final version: testers will not get the final version through the updater and have to download it.

## Older versions

- **Code:** each tag is a snapshot. To open one next to your work without leaving your branch:
  ```powershell
  git worktree add ../VP-1.0.0 v1.0.0   # read-only copy of 1.0.0
  git worktree remove ../VP-1.0.0       # when done
  ```
- **Builds:** `releases/X.Y.Z/<variant>/` keeps every local build; GitHub keeps every published file.
- **Changes:** `CHANGELOG.md`.

## When something goes wrong

- **A published release has a bug.** Publish a new patch version. Never replace its files: users who have it would never be offered the fix.
- **A tag was pushed by mistake and no release uses it yet.** Delete it with `git push origin --delete vX.Y.Z` and `git tag -d vX.Y.Z`. Once a release uses a tag, it stays.
- **`main` and `dev` diverged.** Merge `main` into `dev`. Never rewrite the history of `main` or `dev` (`git push --force`).
- **`set-version.ps1 -Check` fails after a merge.** Run `./tools/set-version.ps1 X.Y.Z` with the number the branch should have.

## Notes for AI assistants

- Run `git branch --show-current` and read `VERSION` first. Unless told otherwise, work on `dev`.
- Commit or push only when the user asks. Tag and publish only when the user explicitly asks for that version, and always use `tools/publish.ps1`. Run it with `-DryRun` first, and use `-Force` only after the user has confirmed.
- Never use `gh release upload --clobber`, `gh release delete`, `git push --force` or `git tag -f` on published versions.
- Change `VERSION` only when starting a version or creating a hotfix, as described above, and only with `tools/set-version.ps1`.
- Releases contain only `ValorantPorting.exe` and `ValorantPorting-Blender-X.Y.Z.zip`.
- Never print, commit or log the game AES key or `sixlabors.lic`. Never commit game files or extracted content ([What may be published](releasing.md#what-may-be-published)).
- After changes to the app, launch the build, check that its window responds and leave it open ([AGENTS.md](../../AGENTS.md)).

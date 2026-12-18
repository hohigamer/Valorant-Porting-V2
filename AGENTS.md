# Agent notes

## Testing the desktop app

After changes to this project, launch the current Valorant Porting desktop build, verify its window responds, and leave it open for testing unless the user asks otherwise. Preserve any existing session with unsaved work.

## Repository rules

- Never add game files, extracted content, mappings, Oodle, or screenshots showing game artwork. Run `python tools/check_package.py --repo` before committing.
- `local/` (private files and archives) and `Source/` (reference checkout of the original project) are local only and ignored by Git. Do not edit `Source/`.
- Build output goes to `dist/`. Do not change `VERSION` unless asked.
- See `docs/developer/` for building, testing and releasing.

"""Tiny shared runtime state (not saved with the .blend)."""


class State:
    busy = False
    progress = 0.0
    text = ""
    assets_root = ""
    last = None  # ImportResult of the most recent import


state = State()

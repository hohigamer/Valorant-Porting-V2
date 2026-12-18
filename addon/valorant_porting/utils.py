"""Small shared helpers: console + in-memory logging."""
import collections
import time


class Log:
    INFO = "\u001b[36m"
    WARNING = "\u001b[33m"
    ERROR = "\u001b[31m"
    RESET = "\u001b[0m"

    # (level, "HH:MM:SS message") – shown in the panel's log section
    lines = collections.deque(maxlen=200)

    @classmethod
    def _emit(cls, level, color, message):
        stamp = time.strftime("%H:%M:%S")
        cls.lines.append((level, f"{stamp} {message}"))
        try:
            print(f"{color}[{level}]{cls.RESET} {message}")
        except Exception:
            pass

    @classmethod
    def information(cls, message):
        cls._emit("INFO", cls.INFO, message)

    @classmethod
    def warning(cls, message):
        cls._emit("WARN", cls.WARNING, message)

    @classmethod
    def error(cls, message):
        cls._emit("ERROR", cls.ERROR, message)

    @classmethod
    def as_text(cls):
        return "\n".join(f"[{level}] {line}" for level, line in cls.lines)

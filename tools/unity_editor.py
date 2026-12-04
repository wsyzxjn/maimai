"""Locate the project editor from the environment or a standard Unity Hub installation."""
import os
from pathlib import Path
import sys


def default_editor() -> Path:
    if os.getenv("UNITY_EDITOR"):
        return Path(os.environ["UNITY_EDITOR"])
    if sys.platform == "darwin":
        return Path("/Applications/Unity/Hub/Editor/6000.6.0f1/Unity.app/Contents/MacOS/Unity")
    if os.name == "nt":
        return Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "Unity/Hub/Editor/6000.6.0f1/Editor/Unity.exe"
    return Path.home() / "Unity/Hub/Editor/6000.6.0f1/Editor/Unity"

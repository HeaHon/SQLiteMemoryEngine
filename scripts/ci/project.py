import json
import re
from pathlib import Path

version = Path("version.txt").read_text().strip()
assert re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version), "Invalid version"
assert json.loads(Path(".release-please-manifest.json").read_text())["."] == version
assert "m_EditorVersion:" in Path("ProjectSettings/ProjectVersion.txt").read_text()
json.loads(Path("Packages/manifest.json").read_text())
settings = Path("ProjectSettings/EditorBuildSettings.asset").read_text()
assert re.search(r"enabled: 1\s+path: .+\.unity", settings), "Enable a build scene"
print("Project inputs accepted:", version)

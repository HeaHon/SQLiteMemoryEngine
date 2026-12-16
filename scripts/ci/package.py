import argparse
import hashlib
import json
from pathlib import Path
import zipfile

parser = argparse.ArgumentParser()
parser.add_argument("--check", action="store_true")
args = parser.parse_args()
players = list(Path("build").rglob("SQLiteMemoryEngine.exe"))
if len(players) != 1:
    raise SystemExit("Expected exactly one Windows player")
root = players[0].parent
data = root / "SQLiteMemoryEngine_Data" / "StreamingAssets"
if not (root / "UnityPlayer.dll").is_file() or not data.is_dir():
    raise SystemExit("Incomplete player")
profile = json.loads((data / "generation.json").read_text())["profile"]
scales = ["S100"] if profile == "ci" else ["S100", "S1K", "S10K", "S100K"]
for fmt in ("SQLite", "LiteDB", "RocksDB"):
    for shape in ("Relational", "Document", "Sparse"):
        for scale in scales:
            for complexity in ("C1_Low", "C2_Mid", "C3_High"):
                base = data / fmt / shape / scale / f"GameData_{scale}_{complexity}_{shape}"
                target = base / "CURRENT" if fmt == "RocksDB" else base.with_suffix(".db")
                if not target.is_file() or not target.stat().st_size:
                    raise SystemExit(f"Missing dataset: {target}")
if not args.check:
    version = Path("version.txt").read_text().strip()
    out = Path("dist")
    out.mkdir(exist_ok=False)
    player = out / f"SQLiteMemoryEngine-v{version}-Windows-x64.zip"
    datasets = out / f"BenchmarkData-v{version}.zip"
    for archive, source, exclude in ((player, root, data), (datasets, data, None)):
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED) as z:
            for f in sorted(source.rglob("*")):
                if f.is_symlink():
                    raise ValueError(f"Unexpected symlink: {f}")
                if exclude and f.is_relative_to(exclude):
                    continue
                if f.is_file() and f.suffix != ".meta":
                    z.write(f, f.relative_to(root))
    with (out / "SHA256SUMS.txt").open("w") as sums:
        for archive in (player, datasets):
            with archive.open("rb") as f:
                sums.write(f"{hashlib.file_digest(f, 'sha256').hexdigest()}  {archive.name}\n")

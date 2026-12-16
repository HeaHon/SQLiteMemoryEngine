"""Run once from repository root after copying project-patch; do not run in CI."""
from pathlib import Path
import subprocess

old = Path("Assets/01.Scripts/Util/FlatBuffersCompiler.cs")
new = Path("Assets/01.Scripts/Builder/Editor/FlatBuffersCompiler.cs")
meta = Path("Assets/Packages/SQLite.3.54.0/runtimes/linux-x64/native/libe_sqlite3.so.meta")
s = meta.read_text()
before = "    Editor:\n      enabled: 0\n"
after = "    Editor:\n      enabled: 1\n"
if before not in s and after not in s:
    raise SystemExit("Unexpected SQLite importer; inspect manually")
if old.exists():
    if new.exists() or not Path(str(old)+".meta").exists():
        raise SystemExit("Cannot safely move compiler and meta")
    for suffix in ("", ".meta"):
        subprocess.run(["git", "mv", str(old)+suffix, str(new)+suffix], check=True)
elif not new.exists():
    raise SystemExit("Compiler not found")
meta.write_text(s.replace(before, after, 1).replace("Exclude Editor: 1", "Exclude Editor: 0"), encoding="utf-8")
for name, addition in {
    ".gitignore": "\n# CI output\n/dist/\n/test-results/\n",
    "AGENTS.md": "\n## Git 및 CI/CD\n\n- [버전 정책](docs/VERSIONING.md), [배포 정책](docs/DEPLOYMENT.md), [Unity CI/CD](docs/UNITY-CICD.md)를 따른다.\n- 생성 데이터는 Git에 포함하지 않는다. 사용자 승인 없이 커밋, 푸시, 병합, 릴리스하지 않는다.\n- 실행하지 않은 테스트를 성공으로 보고하지 않는다.\n",
    "CLAUDE.md": "\n@docs/VERSIONING.md\n@docs/DEPLOYMENT.md\n@docs/UNITY-CICD.md\n",
    "README.md": "\n## 개발 및 배포\n\n[Unity CI/CD 및 데이터 관리](docs/UNITY-CICD.md) · [버전 정책](docs/VERSIONING.md) · [배포 정책](docs/DEPLOYMENT.md)\n",
}.items():
    p = Path(name)
    current = p.read_text(encoding="utf-8-sig")
    if addition.strip() not in current:
        p.write_text(current.rstrip()+"\n"+addition, encoding="utf-8")

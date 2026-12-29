"""Check a local FBX body reduction in two fresh Unity processes. No source files are changed."""

import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile

from test_unity import prepare


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("editor", type=Path)
    parser.add_argument("source", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--body", default="Body", help="Exact, unique skinned renderer name")
    parser.add_argument("--face", default="Face")
    parser.add_argument("--channel", required=True, help="Exact Unity blend shape name")
    args = parser.parse_args()
    if not args.editor.is_file() or any(not p.is_file() or p.suffix.lower() != ".fbx"
                                        for p in (args.source, args.candidate)):
        parser.error("Supply a Unity executable and two local FBX files")
    with tempfile.TemporaryDirectory(prefix="sr-body-") as temp:
        project = Path(temp)
        prepare(project)
        assets = project / "Assets"
        (assets / "Editor").mkdir()
        shutil.copy2(Path(__file__).parent / "fixtures/BodyTransferTrial.cs", assets / "Editor")
        shutil.copy2(args.source, assets / "Original.fbx")
        shutil.copy2(args.candidate, assets / "Candidate.fbx")
        for phase in ("Save", "Restore"):
            log = project / f"{phase}.log"
            result = subprocess.run([
                str(args.editor.resolve()), "-batchmode", "-nographics", "-quit", "-projectPath", temp,
                "-executeMethod", "BodyTransferTrial." + phase, "-logFile", str(log),
                "-srBody", args.body, "-srFace", args.face, "-srChannel", args.channel,
            ], timeout=600, check=False)
            lines = log.read_text(encoding="utf-8", errors="replace").splitlines()
            marker = "BODY_PASS " + phase
            if result.returncode or marker not in lines:
                errors = [s for s in lines if "Exception:" in s or "error CS" in s or "BODY_" in s]
                raise SystemExit(f"{phase} failed ({result.returncode})\n" + "\n".join((errors or lines)[-15:]))
            for line in lines:
                if line.startswith("BODY_"):
                    print(line, flush=True)


if __name__ == "__main__":
    main()

"""Build a self-contained Windows x64 EXE on a host with Python and Go."""

import hashlib
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
VERSION = "3.12.10"
ORIGIN = f"https://api.nuget.org/v3-flatcontainer/python/{VERSION}/python.{VERSION}.nupkg"
SHA256 = "0eb85c2dfccccf1b17352de4c397f69194035b7d37149eacc16f1147d93de3b8"


def main():
    output = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else ROOT / "dist/TuichePacking.exe"
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as temporary:
        work = Path(temporary)
        runtime = work / "runtime"
        package = work / "python.nupkg"
        urllib.request.urlretrieve(ORIGIN, package)
        if hashlib.sha256(package.read_bytes()).hexdigest() != SHA256:
            raise SystemExit("Windows Python package checksum mismatch")
        with ZipFile(package) as archive:
            for entry in archive.infolist():
                path = entry.filename.removeprefix("tools/")
                if path == entry.filename or not path or entry.is_dir():
                    continue
                parts = Path(path).parts
                if parts[0] not in {"DLLs", "Lib"} and len(parts) != 1:
                    continue
                if parts[1:2] in [("ensurepip",), ("test",), ("site-packages",)]:
                    continue
                dest = runtime / path
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(archive.read(entry))
        (runtime / "python312._pth").write_text(
            ".\nDLLs\nLib\nLib/site-packages\n", encoding="ascii"
        )
        subprocess.run([
            sys.executable, "-m", "pip", "install", "--no-cache-dir", "--no-compile",
            "--only-binary=:all:", "--platform", "win_amd64", "--python-version", "3.12",
            "--implementation", "cp", "--abi", "cp312",
            "--target", str(runtime / "Lib/site-packages"),
            "-r", str(ROOT / "requirements.txt"),
        ], check=True)
        shutil.copy2(ROOT / "app.py", runtime)
        shutil.copy2(ROOT / "windows/desktop.py", runtime)
        shutil.copytree(ROOT / "static", runtime / "static")
        shutil.copy2(ROOT / "windows/launcher.go", work)
        with ZipFile(work / "runtime.zip", "w", ZIP_DEFLATED) as archive:
            for path in sorted(runtime.rglob("*")):
                if path.is_file():
                    archive.write(path, path.relative_to(runtime).as_posix())
        subprocess.run([
            os.environ.get("PACKING_GO", "go"), "build", "-trimpath", "-ldflags", "-s -w",
            "-o", str(output), "launcher.go",
        ], cwd=work, env=dict(os.environ, GOOS="windows", GOARCH="amd64", CGO_ENABLED="0"), check=True)
    print(output)


if __name__ == "__main__":
    main()

"""Build a private Windows x64 runtime. No virtualenv or package installation needed."""
from pathlib import Path
from zipfile import ZipFile
from urllib.request import urlopen
import hashlib
import shutil
import os
import subprocess


ROOT = Path(__file__).resolve().parent
DEST = ROOT / "dist" / "offline"
RUNTIME = DEST / "runtime"
LICENSES = DEST / "licenses"
os.chdir(ROOT)


def fetch(url, digest, name=None):
    path = Path(name or url.rsplit("/", 1)[-1])
    if not path.is_file():
        print("Fetching", path, flush=True)
        path.parent.mkdir(exist_ok=True)
        part = path.with_suffix(".part")
        with urlopen(url, timeout=120) as stream, part.open("wb") as out:
            shutil.copyfileobj(stream, out)
        part.replace(path)
    with path.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != digest:
            raise ValueError(f"SHA256 mismatch for {path}")
    return path


def build_runtime():
    RUNTIME.mkdir(exist_ok=True, parents=True)
    LICENSES.mkdir(exist_ok=True)
    py = fetch("https://www.python.org/ftp/python/3.12.10/python-3.12.10-embed-amd64.zip",
               "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3")
    ct = fetch("https://files.pythonhosted.org/packages/d4/2b/f2338098f354b32a9bca0992af32c6746975da2f7246b3bcb01fab3aa4f8/ctranslate2-4.9.4-cp312-cp312-win_amd64.whl",
               "df1bec3e2f3d675e1e3606bbc6be12f69bfb0c060a9c583227758ad2b364f8b0",
               "wheels/ctranslate2-4.9.4-cp312-cp312-win_amd64.whl")
    sp = fetch("https://files.pythonhosted.org/packages/2d/81/92df5673c067148c2545b1bfe49adfd775bcc3a169a047f5a0e6575ddaca/sentencepiece-0.2.1-cp312-cp312-win_amd64.whl",
               "4cdc7c36234fda305e85c32949c5211faaf8dd886096c7cea289ddc12a2d02de",
               "wheels/sentencepiece-0.2.1-cp312-cp312-win_amd64.whl")
    model = fetch("https://argos-net.com/v1/translate-en_zh-1_9.argosmodel",
                  "433e7c4f034d87fbe2353161e05f18646d7999452f801a4e1f0378522b9850ab")

    with ZipFile(py) as z:
        for name in ("python312.dll", "python3.dll", "python312.zip", "python312._pth",
                     "_bz2.pyd", "_lzma.pyd", "unicodedata.pyd"):
            z.extract(name, RUNTIME)
        (LICENSES / "LICENSE-Python.txt").write_bytes(z.read("LICENSE.txt"))
    with ZipFile(ct) as z:
        # CPU inference only. No optional cuDNN loader, PyTorch or converters.
        z.extract("ctranslate2/_ext.cp312-win_amd64.pyd", RUNTIME)
        for name in ("ctranslate2.dll", "libiomp5md.dll"):
            (RUNTIME / name).write_bytes(z.read("ctranslate2/" + name))
    with ZipFile(sp) as z:
        for name in z.namelist():
            if name.endswith(("/__init__.py", "/_version.py", ".pyd")):
                z.extract(name, RUNTIME)
    with ZipFile(model) as z:
        base = "translate-en_zh-1_9/"
        (RUNTIME / "model").mkdir(exist_ok=True)
        for name in ("model/config.json", "model/shared_vocabulary.json",
                     "model/model.bin", "sentencepiece.model", "metadata.json"):
            (RUNTIME / name).write_bytes(z.read(base + name))
        (LICENSES / "OPUS-MT-en-zh.md").write_bytes(z.read(base + "README.md"))
    shutil.copy2("worker.py", RUNTIME)
    for path in ROOT.glob("LICENSE-*.txt"):
        shutil.copy2(path, LICENSES)
    shutil.copy2("NOTICE.txt", DEST)


def build_launcher():
    pf = Path(os.environ["ProgramFiles(x86)"])
    sdk = pf / "Windows Kits/10"
    kits = max((sdk / "Include").glob("10.*"), key=lambda p: tuple(map(int, p.name.split("."))))
    vswhere = pf / "Microsoft Visual Studio/Installer/vswhere.exe"
    vc = subprocess.check_output([vswhere, "-latest", "-products", "*", "-requires",
        "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath",
        "-utf8"], encoding="utf-8").strip()
    if not vc:
        raise ValueError("Install Visual Studio C++ Build Tools with the Windows SDK first.")
    msvc = max((Path(vc) / "VC/Tools/MSVC").iterdir())
    redist = max((Path(vc) / "VC/Redist/MSVC").glob("*/x64/Microsoft.VC*.CRT"))
    for name in ("msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"):
        shutil.copy2(redist / name, RUNTIME)
    bins = msvc / "bin/Hostx64/x64"
    lib = sdk / "Lib" / kits.name
    subprocess.run([bins / "cl.exe", "/nologo", "/W3", "/O2", "/MT", "/utf-8",
        "/I", msvc / "include", "/I", kits / "shared", "/I", kits / "ucrt", "/I", kits / "um",
        "launcher.c", "/Fe:dist/offline/translate.exe", "/link",
        "/LIBPATH:" + str(msvc / "lib/x64"), "/LIBPATH:" + str(lib / "um/x64"),
        "/LIBPATH:" + str(lib / "ucrt/x64")], check=True)


if __name__ == "__main__":
    build_runtime()
    build_launcher()
    print(DEST, flush=True)

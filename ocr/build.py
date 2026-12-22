"""Prepare pinned RapidOCR assets with the Python standard library."""
import argparse
import hashlib
from pathlib import Path
from urllib.request import urlopen


ROOT = Path(__file__).resolve().parent
DEST = ROOT / "dist"
BASE = "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/"
# RapidAI/RapidOCR v3.10.0, python/rapidocr/default_models.yaml
DOWNLOADS = {
    "det.onnx": (BASE + "det/ch_PP-OCRv5_det_mobile.onnx",
                 "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae"),
    "ch.onnx": (BASE + "rec/ch_PP-OCRv5_rec_mobile.onnx",
                "5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5"),
    "ko.onnx": (BASE + "rec/korean_PP-OCRv5_rec_mobile.onnx",
                "cd6e2ea50f6943ca7271eb8c56a877a5a90720b7047fe9c41a2e541a25773c9b"),
    "LICENSE-Apache-2.0.txt": ("https://www.apache.org/licenses/LICENSE-2.0.txt",
                               "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
}
TABLES = {
    "ch": (18383, "d1979e9f794c464c0d2e0b70a7fe14dd978e9dc644c0e71f14158cdf8342af1b"),
    "ko": (11945, "a88071c68c01707489baa79ebe0405b7beb5cca229f4fc94cc3ef992328802d7"),
}


def fetch(name, url, digest, verify):
    path = DEST / name
    if path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == digest:
        return
    if verify:
        raise ValueError(f"Missing or incorrect file: {path}")
    print("Downloading", name, flush=True)
    with urlopen(url, timeout=120) as response:
        data = response.read(20 * 1024 * 1024)
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError(f"Unexpected SHA-256 for {url}")
    part = path.with_suffix(".part")
    part.write_bytes(data)
    part.replace(path)


def character_table(model, count, digest):
    # In these two SHA-verified models the last protobuf field is the
    # 'character' metadata entry. Read the length-prefixed UTF-8 value.
    marker = b"\x0a\x09character\x12"
    start = model.rindex(marker) + len(marker)
    length = 0
    for i in range(5):
        byte = model[start + i]
        length |= (byte & 0x7f) << (7 * i)
        if byte < 128:
            start += i + 1
            break
    if start + length != len(model):
        raise ValueError("Unexpected ONNX metadata layout")
    # Preserve the first ideographic space and all multi-codepoint tokens.
    table = model[start:].rstrip(b"\n") + b"\n"
    if table.count(b"\n") != count or hashlib.sha256(table).hexdigest() != digest:
        raise ValueError("Unexpected OCR character table")
    return table


def prepare(verify=False):
    if not verify:
        DEST.mkdir(exist_ok=True)
    for name, (url, digest) in DOWNLOADS.items():
        fetch(name, url, digest, verify)
    generated = {"NOTICE.txt": (ROOT / "NOTICE.txt").read_bytes()}
    for name, (count, digest) in TABLES.items():
        model = (DEST / (name + ".onnx")).read_bytes()
        generated[name + ".txt"] = character_table(model, count, digest)
    for name, content in generated.items():
        path = DEST / name
        if verify:
            if not path.is_file() or path.read_bytes() != content:
                raise ValueError(f"Missing or incorrect file: {path}")
        else:
            path.write_bytes(content)
    print("PP-OCRv5 mobile assets OK:", DEST)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", action="store_true", help="check existing files without downloads or writes")
    prepare(parser.parse_args().verify)

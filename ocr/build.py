"""Prepare pinned local OCR assets with the Python standard library."""
import argparse
import hashlib
from pathlib import Path
from urllib.request import urlopen


ROOT = Path(__file__).resolve().parent
DEST = ROOT / "dist"
BASE = "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/"
VI = ("https://huggingface.co/dekthedev/PP-OCRv5-mobile-rec-vi-synth-RK3588/"
      "resolve/6bf8e49a3e20eefc3b1f719b49038d22cba57706/")
HE = ("https://huggingface.co/Rivok/paddleocr-hebrew/"
      "resolve/2df59d5205b392e22a2862275d637e442a90dc7d/")
# RapidAI/RapidOCR v3.10.0, python/rapidocr/default_models.yaml
DOWNLOADS = {
    "det.onnx": (BASE + "det/ch_PP-OCRv5_det_mobile.onnx",
                 "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae"),
    "ch.onnx": (BASE + "rec/ch_PP-OCRv5_rec_mobile.onnx",
                "5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5"),
    "ko.onnx": (BASE + "rec/korean_PP-OCRv5_rec_mobile.onnx",
                "cd6e2ea50f6943ca7271eb8c56a877a5a90720b7047fe9c41a2e541a25773c9b"),
    "latin.onnx": (BASE + "rec/latin_PP-OCRv5_rec_mobile.onnx",
                   "b20bd37c168a570f583afbc8cd7925603890efbcdc000a59e22c269d160b5f5a"),
    "eslav.onnx": (BASE + "rec/eslav_PP-OCRv5_rec_mobile.onnx",
                   "08705d6721849b1347d26187f15a5e362c431963a2a62bfff4feac578c489aab"),
    "th.onnx": (BASE + "rec/th_PP-OCRv5_rec_mobile.onnx",
                "de541dd83161c241ff426f7ecfd602a0ba77d686cf3ab9a6c255ea82fd08006e"),
    "devanagari.onnx": (BASE + "rec/devanagari_PP-OCRv5_rec_mobile.onnx",
                        "d6f0a906580e3fa6b324a318718f1f31f268b6ea8ef985f91c2012a37f52c91e"),
    "arabic.onnx": (BASE + "rec/arabic_PP-OCRv5_rec_mobile.onnx",
                    "c1192e632d0baa9146ae5b756a0e635e3dc63c1733737ebfd1629e87144e9295"),
    # Vietnamese tones require a separate model and its matching vocabulary.
    "vi.onnx": (VI + "ppocrv5_vi_rec.onnx",
                "7b024adc9b764447ed81704bf845c84ceb493bdf69b2f0053af2d29c184b84a3"),
    "vi.txt": (VI + "vi_dict.txt",
               "0081e7f08724242c40ca7be750260c158c2431a120db5f7e1bdff8a5afaba76d"),
    "he.onnx": (HE + "server-svtrv2/ctc.int8.onnx",
                "c1121cc6470eefe091cfaa72cd72ee5d257f9adde57badb1bbf54297622830d7"),
    "he.txt": (HE + "charset_v2f.txt",
               "1bdb9e6baaf155ba0661c1a0687bd84ad2bb140a912e0a7c8e5c10eb496b4766"),
    "LICENSE-Rivok.txt": (HE + "LICENSE",
                          "da0d7089f8a95029e024c7f09e7172220b7525244d9076dfea0b309be661fb62"),
    "NOTICE-Rivok.txt": (HE + "NOTICE",
                         "92004ed532567128b5e574f2d032a2eb91a8c3b1df11b22661b1849d14491132"),
    "LICENSE-Apache-2.0.txt": ("https://www.apache.org/licenses/LICENSE-2.0.txt",
                               "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30"),
}
TABLES = {
    "ch": (18383, "d1979e9f794c464c0d2e0b70a7fe14dd978e9dc644c0e71f14158cdf8342af1b"),
    "ko": (11945, "a88071c68c01707489baa79ebe0405b7beb5cca229f4fc94cc3ef992328802d7"),
    "latin": (502, "3c0a8a79b612653c25f765271714f71281e4e955962c153e272b7b8c1d2b13ff"),
    "eslav": (517, "3e95f1581557162870cacdba5af91a4c6be2890710d395b0c3c7578e7ee5e6eb"),
    "th": (524, "57f5406f94bb6688fb7077f7be65f08bbd71cecf48c01ea26c522cb5c4836b7a"),
    "devanagari": (568, "09c7440bfc5477e5c41052304b6b185aff8c4a5e8b2b4c23c1c706f6fe1ee9fc"),
    "arabic": (747, "7f92f7dbb9b75a4787a83bfb4f6d14a8ab515525130c9d40a9036f61cf6999e9"),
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
    # In these SHA-verified RapidOCR models the last protobuf field is the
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
    print("Local OCR assets OK:", DEST)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify", action="store_true", help="check existing files without downloads or writes")
    prepare(parser.parse_args().verify)

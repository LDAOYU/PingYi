"""English -> Simplified Chinese inference. One JSON array per redirected line."""
import json
import os
import re
import sys

# Short, intermittent OCR jobs should release their CPU threads between frames.
os.environ["KMP_BLOCKTIME"] = "0"
os.environ["OMP_WAIT_POLICY"] = "PASSIVE"

CJK = re.compile(r"[\u3400-\u9fff]")
ENGLISH = re.compile("[A-Za-z]")
PUNCT = str.maketrans(",.!?:;", "，。！？：；")
BAD = re.compile(r"[\ue000-\uf8ff\ufffd]|<unk>|>>\w+<<|维基语录链接|维基百科中的相关条目")
ARTIFACT = re.compile(r"(?:\(\s*[A-Z]\s*\)|@\s*(?:info|action|title|option)\b.*|Name|Comment|[Cc]ontext|[Kk]eywords?)\s*$")
LANG_TAG = re.compile(r"\s*\((?:中文|英语)(?:\([^)]+\)\s*)?\)\s*[.。]?\s*$")
UPPER_BUTTON = re.compile(r"[A-Z][A-Z '\-!]+")
CORE_ENDINGS = re.compile(r"(?<=[\u3400-\u9fff}])\s*([,.!?:;])(?=\s|$|[\u3400-\u9fff])")
HOLD = re.compile(
    r"(?:https?://|www\.)[^\s<>]+(?<![.,!?)])|\b[\w.+-]+@[\w.-]+\.\w+\b|"
    r"[$€£¥￥]\s*\d+(?:[.,]\d+)*|\d+(?:[.,]\d+)*\s*%|\b[vV]?\d+(?:\.\d+)+\b|"
    r"\b(?:Ctrl|Alt|Shift|Win|Cmd)(?:\+\w+)+\b|\b(?:GitHub|Steam|Reddit|Chrome|Windows)\b",
    re.I,
)
MARKER = re.compile(r"\{(\d+)\}")


def prepare(text):
    """Normalize common UI wording and protect literals prone to corruption."""
    text = " ".join(text.split())
    if not ENGLISH.search(text) or CJK.search(text):
        return "", []
    # Sentence case works better than all caps for buttons.
    if UPPER_BUTTON.fullmatch(text) and any(len(x) >= 5 for x in text.split()):
        text = text.capitalize()
    text = re.sub(r"^tap\b(?= here| to| on)", "Click", text, flags=re.I)
    text = re.sub(r"\bsign in\b", "log in", text, flags=re.I)
    text = re.sub(r"^sign up with\b", "Register with", text, flags=re.I)
    text = re.sub(r"\bfree trial\b(?! period)", "free trial period", text, flags=re.I)

    saved = []

    def mask(m):
        saved.append(m[0])
        return "{" + str(len(saved)-1) + "}"

    if "{" not in text:
        text = HOLD.sub(mask, text)
    if not ENGLISH.search(text):
        return "", []
    return text, saved


def pick(source, saved, result):
    for hypothesis in result.hypotheses:
        s = "".join(hypothesis).replace("▁", " ").strip()
        if BAD.search(s) or not CJK.search(s) or len(s) > max(9, len(source) * 1.5):
            continue
        # OPUS sometimes adds notes about the language or KDE hotkey suffixes.
        s = LANG_TAG.sub("", s)
        marker = ARTIFACT.search(s)
        if marker and marker.group().strip().lower() not in source.lower():
            s = s[:marker.start()].strip()
        if not CJK.search(s):
            continue
        if re.search(r"\bcookies?\b", source, re.I) and re.search(
            r"\b(settings|preferences|website|sites?|browser|experience|accept|reject|allow)\b",
            source, re.I
        ):
            s = s.replace("饼干", " Cookie ").replace("经验", "体验").strip()
        if "free trial" in source.lower():
            s = re.sub(r"(?:免费|自由)(?:的)?(?:审判|试验|试用)期?", "免费试用", s)
        s = CORE_ENDINGS.sub(lambda m: m[1].translate(PUNCT), s)
        s = re.sub(r"\s+(?=[，。！？：；、])|(?<=[，。！？：；、])\s+", "", s)
        s = re.sub(r"(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])", "", s)
        if saved:
            if sorted(MARKER.findall(s)) != sorted(map(str, range(len(saved)))):
                continue
            s = MARKER.sub(lambda m: saved[int(m[1])], s)
        elif MARKER.findall(s) != MARKER.findall(source):
            continue
        return s
    # Never cover readable source text with corrupt output.
    return source


class Engine:
    def __init__(self):
        import sentencepiece
        from ctranslate2._ext import Translator, get_supported_compute_types
        self.tokenizer = sentencepiece.SentencePieceProcessor(model_file="sentencepiece.model")
        mode = "int8" if "int8" in get_supported_compute_types("cpu") else "float32"
        self.translator = Translator("model", device="cpu", compute_type=mode,
                                     intra_threads=min(os.cpu_count() or 2, 4), inter_threads=1)

    def translate(self, lines):
        translated = lines.copy()
        prepared = [prepare(line) for line in lines]
        indices = [i for i, (text, _) in enumerate(prepared) if text]
        if not indices:
            return translated
        tokens = self.tokenizer.encode([prepared[i][0] for i in indices], out_type=str)
        # Never silently truncate a long OCR line.
        work = [(i, ids) for i, ids in zip(indices, tokens) if 0 < len(ids) <= 400]
        if work:
            output = self.translator.translate_batch(
                [ids for i, ids in work], beam_size=4, num_hypotheses=2,
                disable_unk=True, no_repeat_ngram_size=4,
                max_batch_size=32, max_input_length=404,
                max_decoding_length=min(512, max(len(ids) for i, ids in work)*3 + 16),
            )
            for (i, _), result in zip(work, output):
                translated[i] = pick(lines[i], prepared[i][1], result)
        return translated


def main():
    engine = None
    sys.stdin.reconfigure(encoding="utf-8-sig")
    sys.stdout.reconfigure(encoding="utf-8", newline="\n", write_through=True)
    for row in sys.stdin:
        try:
            request = json.loads(row.lstrip("\ufeff"))
            if not isinstance(request, list) or not all(isinstance(x, str) for x in request):
                raise ValueError("需要 JSON 字符串数组")
            if engine is None:
                engine = Engine()
            response = engine.translate(request)
        except ValueError:
            response = {"error": "离线翻译输入格式无效"}
        except Exception as exc:
            # Do not include the original text or local file paths in diagnostics.
            response = {"error": "离线翻译失败，请检查模型和运行库是否齐全（" + type(exc).__name__ + "）"}
        try:
            print(json.dumps(response, ensure_ascii=False, separators=(",", ":")), flush=True)
        except BrokenPipeError:
            return


if __name__ == "__main__":
    main()

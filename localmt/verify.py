"""Smoke-test one persistent worker without the host's Python or a model download."""
from pathlib import Path
import json
import os
import re
import subprocess
import sys
import time

HERE = Path(__file__).resolve().parent
EXE = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else HERE / "dist/offline/translate.exe"
STARTUP = ["Open File", "Save changes?", "Settings", "Are you sure you want to delete this file?"]
LITERALS = ["Your balance is $12.50", "Version 2.0", "Press Ctrl+S to save the file",
            "Open https://example.org", "Welcome to Steam"]
UNCHANGED = ["", "123", "https://example.org", "无需翻译", "name@example.org",
             "v1.2.0", "🦊", "test " * 405]
BATCH = ["Download now", "Open menu", "Install the latest version of this software.",
         "This file does not exist.", "Please wait..."] * 8
REQUESTS = [STARTUP, LITERALS, UNCHANGED, [], {}, ["Open File", 1], BATCH, STARTUP]


def main():
    isolated = dict(os.environ, PATH=os.path.join(os.environ["SystemRoot"], "System32"),
                    PYTHONHOME="X:/unavailable", PYTHONPATH="X:/unavailable")
    data = "\ufeff" + "".join(json.dumps(row, ensure_ascii=False) + "\r\n" for row in REQUESTS)
    start = time.perf_counter()
    result = subprocess.run([EXE], input=data.encode("utf-8"), capture_output=True,
                            cwd=HERE, env=isolated, timeout=45, check=True)
    rows = [json.loads(line) for line in result.stdout.decode("utf-8").splitlines()]
    assert len(rows) == len(REQUESTS)
    assert rows[0] == rows[-1], "result changed after malformed input"
    assert "打开" in rows[0][0] and "文件" in rows[0][0]
    assert "保存" in rows[0][1] and "设置" in rows[0][2]
    assert "删除" in rows[0][3] and "文件" in rows[0][3]
    for literal, output in zip(["$12.50", "2.0", "Ctrl+S", "https://example.org", "Steam"], rows[1]):
        assert literal in output, output
    assert rows[2] == UNCHANGED
    assert rows[3] == []
    assert "error" in rows[4] and "error" in rows[5]
    assert len(rows[6]) == len(BATCH)
    assert all(re.search(r"[\u3400-\u9fff]", line) for line in rows[6])
    assert all("下载" in line for line in rows[6][::5])
    print("OK:", len(rows), "requests,", len(BATCH), "batch items,",
          round(time.perf_counter() - start, 2), "seconds including startup/shutdown")
    print(*rows[0], sep=" | ")


if __name__ == "__main__":
    main()

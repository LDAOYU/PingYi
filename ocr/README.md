# 自动识别模型

在仓库根目录运行以下命令。构建只需 Python 3.11 或更高版本的标准库，便携版运行时无需安装 Python。

```powershell
python -X utf8 .\ocr\build.py
python -X utf8 .\ocr\build.py --verify
```

首次构建从 ModelScope 下载 [RapidOCR v3.10.0 模型清单](https://github.com/RapidAI/RapidOCR/blob/v3.10.0/python/rapidocr/default_models.yaml)中的三个 PP-OCRv5 mobile ONNX 文件，从 Apache 下载许可文本。脚本按固定 SHA-256 校验下载内容，复用通过校验的文件。`--verify` 仅在本机检查已有文件，适合打包前使用。

`ocr/dist` 内的 `det.onnx` 用于定位文字，`ch.onnx` 识别中、日、英语，`ko.onnx` 识别韩语。两份 UTF-8 字符表从识别模型内的 `character` 元数据提取，每行一个词元。解码时类别 0 为 CTC 空白，类别 1 对应首行，末行之后的类别为空格。请保留首行全角空格和多码位的词元。

模型来源和许可见 [NOTICE.txt](NOTICE.txt) 与 [RapidOCR 模型许可说明](https://rapidai.github.io/RapidOCRDocs/main/en/model_licenses/)。发布时保留 `ocr/dist` 内的许可与来源说明。

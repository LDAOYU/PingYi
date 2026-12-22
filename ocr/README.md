# 本地文字识别模型

在仓库根目录运行以下命令。构建只需 Python 3.11 或更高版本的标准库，便携版运行时无需安装 Python。

```powershell
python -X utf8 .\ocr\build.py
python -X utf8 .\ocr\build.py --verify
```

首次构建从 ModelScope 下载 [RapidOCR v3.10.0 模型清单](https://github.com/RapidAI/RapidOCR/blob/v3.10.0/python/rapidocr/default_models.yaml)中的八个 PP-OCRv5 mobile ONNX 文件，从 Hugging Face 下载[越南语模型](https://huggingface.co/dekthedev/PP-OCRv5-mobile-rec-vi-synth-RK3588/tree/6bf8e49a3e20eefc3b1f719b49038d22cba57706)、[希伯来语模型](https://huggingface.co/Rivok/paddleocr-hebrew/tree/2df59d5205b392e22a2862275d637e442a90dc7d)和配套文件，从 Apache 下载许可文本。脚本按固定 SHA-256 校验下载内容，复用通过校验的文件。`--verify` 仅在本机检查已有文件，适合打包前使用。

`ocr/dist` 内的 `det.onnx` 用于定位文字。识别模型按文字类型选择。

| 模型 | 识别范围 |
| --- | --- |
| `ch.onnx` 和 `ko.onnx` | 自动识别中英日韩，也可分别使用 |
| `latin.onnx` | 法语、德语、西班牙语等拉丁字母语言 |
| `vi.onnx` | 越南语，含带声调的元音 |
| `eslav.onnx` | 俄语、乌克兰语 |
| `th.onnx` | 泰语 |
| `devanagari.onnx` | 印地语 |
| `arabic.onnx` | 阿拉伯语 |
| `he.onnx` | 希伯来语 |

每个识别模型配有同名 UTF-8 字符表，每行一个词元。越南语和希伯来语分别使用发布者提供的 926 行和 120 行字符表，其余表从 RapidOCR 模型的 `character` 元数据提取。解码时类别 0 为 CTC 空白，类别 1 对应首行，末行之后的类别为空格。请保留首行全角空格和多码位的词元。

模型来源和许可见 [NOTICE.txt](NOTICE.txt) 与 [RapidOCR 模型许可说明](https://rapidai.github.io/RapidOCRDocs/main/en/model_licenses/)。发布时保留 `ocr/dist` 内的许可与来源说明。

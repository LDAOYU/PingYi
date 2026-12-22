# 屏译离线引擎

`dist\offline` 是可移动的 Windows x64 自包含组件。将整个文件夹放到主程序旁边，保留 `runtime`、`licenses` 和 `NOTICE.txt`。无需在使用者电脑上安装 Python、下载模型、选择 GPU 或注册翻译账号。

## 验证

在本目录用 Python 3.11 或更高版本运行检查。测试会在子进程中清空外部工具路径、指定不存在的系统 Python 环境，并依次检查 UTF-8、中文、空行、金额、链接、超长输入、批量顺序、格式错误恢复和读完退出。

```powershell
python -X utf8 verify.py
python -X utf8 verify.py 'D:\待测目录\offline\translate.exe'
```

## 接口

以无参数、隐藏控制台、标准输入和输出重定向的方式启动 `offline\translate.exe`。每次向标准输入写入一行 UTF-8 JSON 字符串数组并刷新。进程按相同顺序返回等长数组，每个请求占一个物理行。建议每次只发一批，32 至 64 条文本即可。首个请求初始化模型，后续复用。关闭标准输入后引擎退出。

```json
["Open File","Save changes?","Settings"]
["打开文件","保存更改吗？","设置"]
```

输入类型错误、模型损坏等情况会返回含 `error` 字段的 JSON 对象。若运行库缺失导致启动失败，可能只有非零退出码。标准输出直接断开时由主程序提示用户检查完整性。

## 模型边界

仅支持英语到简体中文。模型逐行翻译，短词、多义词、专有名词可能误译，适合先用固定术语表覆盖常见按钮。程序跳过包含中文的文本、超过 400 个子词的长行和部分没有可靠结果的行。源文本和模型输出只在进程内使用，不写日志。

## 从源代码重建

使用 Windows x64、Python 3.11+、Visual Studio 2022 C++ Build Tools（含 x64 编译器和可再发行运行库）、Windows 10 或 11 SDK。在本目录执行以下命令。

```powershell
python -X utf8 build.py
python -X utf8 verify.py
```

构建脚本会在本目录下载缺失的固定版本档案，核对 SHA-256，提取推理所需文件，并用 MSVC 编译 `launcher.c`。无需向全局安装 Python 包。若已缓存全部档案可离线重建。复制前请退出正在使用本目录的测试进程。

- [Argos 英中 1.9](https://argos-net.com/v1/translate-en_zh-1_9.argosmodel) 来自 OPUS-MT，保留原始模型、词表和 SentencePiece 文件，未打包 Stanza。署名及许可见 [OPUS-MT 来源](https://community.libretranslate.com/t/model-licenses-for-argos-translate/2442)、`licenses/OPUS-MT-en-zh.md` 和 `licenses/LICENSE-CC-BY-4.0.txt`。
- [CPython 3.12.10](https://www.python.org/downloads/release/python-31210/)、[CTranslate2 4.9.4](https://pypi.org/project/ctranslate2/4.9.4/) 及 [SentencePiece 0.2.1](https://pypi.org/project/sentencepiece/0.2.1/) 采用官方 Windows 二进制文件，只提取运行时需要的部分。
- CPU 推理使用 CTranslate2 安装包附带的 Intel OpenMP，不打包可选的 cuDNN 加载库。Visual C++ CRT 来自生成环境的可再发行目录。详见 `NOTICE.txt`。

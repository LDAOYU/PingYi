# 屏译 PingYi

把屏幕上的外文翻译成简体中文，直接显示在原文位置。点击译文、拖动或滚动时，下方的软件照常接收鼠标操作。默认离线英译中。

PingYi is a Windows screen translator with a click-through overlay. It translates English into Simplified Chinese offline and lets you find controls by their original or translated text.

**[下载 Windows x64 便携版](https://github.com/LDAOYU/PingYi/releases/latest/download/PingYi-Windows-x64.zip)** · [版本记录](https://github.com/LDAOYU/PingYi/releases) · [使用说明](使用说明.txt) · [仅限非商业使用](LICENSE)

| 英文界面，含旋转侧栏和倒置文字 | 屏译原位覆盖，原按钮仍可点击 |
| --- | --- |
| ![英文界面](docs/original.png) | ![原位翻译](docs/translated.png) |

## 快速上手

1. 使用 Windows 10 2004 或更高版本的 x64 系统。完整解压下载的 ZIP，让 `屏译.exe` 和 `offline` 文件夹保持在同一目录。
2. 双击 `屏译.exe`。便携版自带离线模型和运行时，无需注册或填写密钥。若识别语言里没有英语，请在 Windows 语言设置中安装英语文字识别组件，再重启屏译。
3. 切到要翻译的软件，按 **Ctrl+Alt+Q**，在文字周围留一点空白，拖框后松手。按 **Ctrl+Alt+W** 对照原文，按 **Ctrl+Alt+E** 结束翻译。

## 1.7.0 新增动态识别

看一段对话时，如果只有字幕换了，菜单和按钮的译文会留在原处。框选与全屏默认开启动态识别，按 **Ctrl+Alt+D** 进入译文设置，按 **Ctrl+8** 切换开关，保存后从下次刷新生效。

- 首次识别整个范围。之后按所选刷新间隔在本机比较画面，静止时跳过 OCR。局部变化时只重读变动处和必要的上下文。大幅滚动、切换页面或修改识别设置时可能重新识别整个范围。
- 同一轮翻译中，词典和缓存已命中的原文不会再次发送给 API。同一句出现在多个位置时只翻译一次。切换窗口、动画或 OCR 误读产生的新文字仍可能触发请求。
- “仅翻译一次”可按 **Ctrl+Alt+R** 手动刷新。鼠标圈保持原来的停稳和按键触发方式。

## 屏上双语查找

想找“取消”，却不知道英文菜单里写的是哪个词？先翻译菜单，再按 **Ctrl+Alt+H**，输入“取消”或 `Cancel`。屏译会在当前译文和留驻内容中查找，标出匹配位置，并在小窗里显示完整原文和译文。

| 按原文或译文查找 | 点亮对应的原按钮 |
| --- | --- |
| ![双语查找](docs/find.png) | ![高亮取消按钮](docs/search-hit.png) |

按 **F3** 或 **Shift+F3** 跳到下一处或上一处。查找窗会尽量避开结果。查找在本机完成，期间暂停自动刷新，按 **Esc** 关闭查找窗。

## 翻译方式

- **框选与全屏**　可以仅翻译一次或定时刷新。多屏时可选择要翻译的显示器。
- **鼠标圈**　默认停稳 1.5 秒后翻译鼠标周围 480 × 320 像素。轻微手抖不会重置计时，翻译后可在框内自由移动。移出后停稳再翻译，新结果出现前保留旧译文。可预览框大小，调整停留时间、防抖半径，或改为手动移框。
- **小字和侧栏**　默认自动识别横排、左右旋转 90° 和倒置文字。小字增强在本机放大局部图像，自动模式结合 3× 和 4× 的识别结果，也可指定 2× 至 8×。倍率越高，识别通常越慢。译文按原屏幕位置和字号绘制，显示大小可单独调至 70%～160%。
- **译文留驻**　开启后，不同位置的译文可以同时保留，同一位置显示最新译文。留驻文字固定在屏幕坐标上，页面滚动后可手动清空。

<details>
<summary>查看主面板和译文设置</summary>

<img src="docs/home.png" width="48%" alt="屏译主面板"> <img src="docs/display.png" width="45%" alt="小字识别倍率与留驻设置">

</details>

## 常用快捷键

| 默认按键 | 操作 |
| --- | --- |
| Ctrl+Alt+Q / Ctrl+Alt+F | 框选 / 全屏翻译 |
| Ctrl+Alt+T / Ctrl+Alt+S | 开关鼠标圈 / 鼠标圈设置 |
| F8 | 点按在鼠标位置重新翻译，长按预览，松开翻译 |
| Ctrl+Alt+G | 开关译文留驻 |
| F9 | 清空译文并暂停，按 F8 重新定位或手动刷新继续 |
| Ctrl+Alt+H | 屏上查找 |
| Ctrl+Alt+W / Ctrl+Alt+R | 暂停并隐藏或恢复译文 / 立即刷新 |
| Ctrl+Alt+D | 打开译文设置 |
| Ctrl+5 / Ctrl+6 / Ctrl+7 | 在译文设置中切换原文方向、开关小字增强、切换识别倍率 |
| Ctrl+8 | 在译文设置中开关动态识别 |
| Ctrl+Alt+I / Ctrl+Alt+K | 接口设置 / 自定义快捷键 |
| Ctrl+Alt+E | 结束翻译，返回主面板 |

## 可选在线翻译与隐私

默认使用 Windows 本地 OCR、内置词典和 OPUS-MT 英中模型。其他原文语言需要相应的 Windows OCR 语言包和支持该语言的在线模型。

在“接口设置”选择 DeepSeek 或兼容 OpenAI Chat Completions 的服务，填写地址和密钥，点击“获取模型”后选择模型，也可以手填模型名。点击“测试翻译”会发送一句示例，点击“保存并使用”切换引擎。在线请求可能产生费用。

截图在本机处理。在线模式会将需要翻译且未命中词典或本轮缓存的文字发送到所选接口。请避开密码、私聊和机密文件。屏译不保存截图或翻译记录。设置位于 `%LOCALAPPDATA%\PingYi\settings.json`，选择记住密钥时使用当前 Windows 用户的 DPAPI 加密。

## 已知限制

- 极小字、复杂背景、艺术字、任意斜角或逐字堆叠的英文仍可能漏译。可以缩小选区、放大原界面，或在译文设置里指定原文方向。
- 动态画面存在延迟。框选区域固定在屏幕上，窗口移走后需重新框选。
- 独占全屏、受保护视频、部分游戏和系统安全桌面可能无法截图或显示覆盖层。建议使用普通窗口或无边框窗口。

## 从源码构建

在 Windows x64 上准备 PowerShell 7、.NET 8 SDK、Python 3.11 或更高版本、Visual Studio 2022 C++ Build Tools（含 x64 编译器与运行库）及 Windows 10 或 11 SDK。在仓库根目录运行以下命令。首次构建会下载模型和运行时。

```powershell
python -X utf8 .\localmt\build.py
python -X utf8 .\localmt\verify.py
.\build\publish.ps1 -Zip
& '.\便携版\屏译.exe'
```

在空闲的交互式桌面运行 `.\build\test.ps1` 可执行测试，期间会短暂显示测试窗口和覆盖层。另见 [开发说明](src/README.md) 和 [离线引擎构建说明](localmt/README.md)。

## 许可

屏译原创代码禁止商业使用，详见 [LICENSE](LICENSE)。第三方模型、运行时和依赖遵循各自的许可条款，随便携版提供的说明位于 `notices`、`offline\NOTICE.txt` 和 `offline\licenses`。

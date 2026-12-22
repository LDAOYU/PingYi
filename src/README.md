# 屏译 1.6.0 开发说明

主程序采用 .NET 8 WPF，进程使用 PerMonitorV2。Windows 本地 OCR 负责识别，独立的 CTranslate2 子进程在 CPU 上做离线英译中。运行时所有路径相对于主程序目录解析。

## 从源码打包

在安装了 .NET 8 SDK 的 Windows x64 电脑上，先按 [离线引擎说明](../localmt/README.md) 构建 localmt\dist\offline。再从项目根目录用 PowerShell 7 执行以下命令。

    .\build\publish.ps1 -Zip

输出为 便携版\屏译.exe 和 屏译-Windows-x64.zip。glossary.tsv 是编入主程序的制表符分隔词典，修改后需重新发布。

## 组件

* ScreenReader.cs 负责 BitBlt、灰度预处理、Windows OCR、分栏、背景色采样和静帧复用。它补偿 OCR 自动纠偏角，从原图估算笔画高度、字号和中心。识别缓存包含方向。
* OrientedOcr.cs 分别校正 0°、90°、270°、180° 的文字，将坐标和字形中心映射回物理屏幕。自动模式按位置、单词和字形比例合并重叠读数，合并后才交给翻译引擎。手动模式只识别指定方向。
* OrientedTiny.cs 在首轮结果和原图中查找小字，把需要重读的区域按方向拼到受限大小的位图上。默认用 4 倍放大保留 ClearType 子像素信息，用 3 倍双三次插值补充灰度文字。手动模式下两次都使用所选的 2～8 倍倍率，按 OCR 最大边长和像素预算分批。识别坐标换算回原尺寸，字号和底色从放大前的像素测量。增强开关、倍率、识别方向和原始屏幕区域都参与静帧缓存。
* CaptionPainter.cs 在物理像素坐标下排版，根据原文字形、相邻标签字号和间距以及用户设置的比例确定译文字号。左右侧栏按字素从上向下排列，倒置文字恢复正向。设置示例和屏幕译文共用绘制逻辑。
* Windows.cs 负责选区、跨屏坐标及透明置顶窗口。WS_EX_LAYERED 与 WS_EX_TRANSPARENT 让鼠标命中下层窗口。启用 WDA_EXCLUDEFROMCAPTURE 避免译文进入下一次识别，设置失败时在截图期间隐藏译文。
* Session.cs 按界面线程管理会话。翻译结果按原文匹配最近一次的 OCR 坐标。词典优先，批量翻译未命中的去重文本，结束会话时清除缓存。
* 开启译文留驻后，RetainedCaptions 按显示器管理旧译文，移除与新译文位置重合的条目。直接切换范围时交接留驻层。清除操作暂停定时器并使在途结果失效，防止迟到的译文重新出现。
* FindWindow 在查找期间暂停刷新。Session.Search 按原文和译文检索当前及留驻标签，按物理坐标排序。FindOverlay 复用译文层的鼠标穿透逻辑，按显示器标出匹配项。查找词仅留在本次查找窗口内。
* Translation.cs 处理词典、英文筛选、离线进程通信和 Chat Completions 请求。Settings.cs 通过当前 Windows 账户保护可选的本地密钥。
* PointerTracker.cs 以固定停留点和单调时钟判断移动与停稳。鼠标圈保留已显示的译文，用另一个透明窗口预览下一位置。Session 等待新文字全部就绪再替换，丢弃过期识别结果并取消未完成的在线请求。离线引擎按顺序读完旧结果，按当前文字更新。
* Hotkeys.cs 统一处理全局注册、冲突和持久化。HotkeyWindow 录入组合键，编辑期间临时解除注册。主窗口只在收到重新定位快捷键后检查该键是否松开，不安装全局键盘钩子。
* MainWindow 管理主面板和托盘，ApiWindow、PointerWindow 和 DisplayWindow 分别提供接口、鼠标圈和译文设置，Toolbar 提供选区外控制条。模型目录使用与 Chat Completions 相同的基址请求 GET /models，不需要预填模型名。

## 验证

OrientationTest 生成浅色、深色与紧凑侧栏的混排样例，并测试方向、坐标、比例及缓存。CaptionTest 验证实际字形、菜单和列布局，并使用这些样例生成 build 目录的 translated-compact 图片。AppTest 使用模拟界面实测点击穿透及方向切换。

TinyTest 生成不同字体、字号、配色和尺寸的面板，统计严格匹配的文字、坐标偏差、重复和漏识别。运行后，CaptionTest 和 AppTest 会使用其中的样例验证 8～12 像素的排版和鼠标命中位置。

在空闲的交互式桌面运行 .\build\test.ps1。测试会临时显示英文测试窗口、框选层及翻译层，并渲染测试图到 build。请避免在测试时让其他置顶窗口遮挡样例。接口测试只连接本机模拟服务。test\ReleaseTest 默认通过第二个进程覆盖专用的测试按钮，验证 Windows 命中目标并向该按钮发送点击消息。

可选的 --drag 参数会在发布版中额外模拟拖选并移动系统指针，只适合空闲测试桌面，默认测试不执行。AppTest 使用单独的设置目录和实例锁。PointerTest 和 PointerSessionTest 使用模拟时间和指针位置，可独立运行、无须操作鼠标。

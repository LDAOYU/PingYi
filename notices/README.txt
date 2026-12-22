屏译 Windows x64 主程序的第三方组件

本目录保存主程序所用组件的许可证和随附声明。各组件分别适用其原有许可。
离线翻译引擎及模型的来源和许可请见 offline/NOTICE.txt 与 offline/licenses/。
本地识别模型的来源和许可见 ocr/NOTICE.txt、ocr/LICENSE-Apache-2.0.txt、
ocr/LICENSE-Rivok.txt 和 ocr/NOTICE-Rivok.txt。

本地文字识别运行时

Microsoft.ML.OnnxRuntime 1.30.0 与 Microsoft.ML.OnnxRuntime.Managed 1.30.0
https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.30.0
https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime.Managed/1.30.0
两个包的 MIT 许可和第三方声明逐字节相同，共用以下原文件。
Microsoft.ML.OnnxRuntime-1.30.0-LICENSE.txt
Microsoft.ML.OnnxRuntime-1.30.0-ThirdPartyNotices.txt

System.Numerics.Tensors 9.0.0
https://www.nuget.org/packages/System.Numerics.Tensors/9.0.0
原包的 LICENSE.TXT 与 Microsoft.NETCore.App.Runtime.win-x64-8.0.29-LICENSE.txt 相同。
另附 System.Numerics.Tensors-9.0.0-THIRD-PARTY-NOTICES.txt。
托管接口间接引用 System.Memory 4.5.5，Windows x64 便携版使用 .NET 8 运行时提供的 System.Memory.dll。

.NET 运行时与桌面框架

Microsoft.NETCore.App.Runtime.win-x64 8.0.29
https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.win-x64/8.0.29
随附原包的 LICENSE.TXT 和 THIRD-PARTY-NOTICES.TXT。

Microsoft.WindowsDesktop.App.Runtime.win-x64 8.0.29
https://www.nuget.org/packages/Microsoft.WindowsDesktop.App.Runtime.win-x64/8.0.29
随附原包的 LICENSE。该运行时提供 WPF、Windows Forms 和
System.Security.Cryptography.ProtectedData.dll。

System.Security.Cryptography.ProtectedData 8.0.0
https://www.nuget.org/packages/System.Security.Cryptography.ProtectedData/8.0.0
项目直接引用此包，另附原包的 LICENSE.TXT 和 THIRD-PARTY-NOTICES.TXT。

Windows SDK 与 Windows Runtime

Microsoft.Windows.SDK.NET.Ref 10.0.19041.56
https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/10.0.19041.56
© Microsoft Corporation. All rights reserved.
主程序包含该包下 lib/net8.0 的 Microsoft.Windows.SDK.NET.dll 和
WinRT.Runtime.dll，用于调用 Windows 的本地文字识别等功能。
本目录的 Microsoft.Windows.SDK.NET.Ref-10.0.19041.56-LICENSE.rtf
取自该包清单指定的微软许可地址。
https://aka.ms/WinSDKLicenseURL
https://learn.microsoft.com/en-us/legal/windows-sdk/redist#microsoftwindowssdknetref

Microsoft.Windows.CsWinRT 2.2.0
https://www.nuget.org/packages/Microsoft.Windows.CsWinRT/2.2.0
上述 WinRT.Runtime.dll 与该包 lib/net8.0 下的同名文件一致。
另附该包的 LICENSE 和 NOTICE.txt。

本目录的许可及声明文件按组件名和版本号命名，保留原文。

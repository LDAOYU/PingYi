屏译 Windows x64 主程序的第三方组件

本目录保存主程序所用组件的许可证和随附声明。各组件分别适用其原有许可。
离线翻译引擎及模型的来源和许可请见 offline/NOTICE.txt 与 offline/licenses/。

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

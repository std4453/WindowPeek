# WindowPeek

把后台窗口放进一个可拖动、置顶的画中画。选好游戏或应用后，切走就能继续看画面，切回原窗口时小窗自动收起。拖动边缘可以等比例调整大小，WindowPeek 会按应用记住尺寸。

## 安装

面向 Windows 10 22H2 和 Windows 11 桌面，使用 .NET Framework 4.8 或更高版本。首发验证平台为 x64 Windows。订阅的窗口需要保持打开；最小化、独占全屏、受保护内容或游戏自身暂停后台渲染时，画面可能停止更新。游戏建议选择无边框窗口模式。

| 下载 | 适合 | 使用方法 |
| --- | --- | --- |
| [WindowPeek.msi](https://github.com/std4453/WindowPeek/releases/latest/download/WindowPeek.msi) | 日常安装 | 双击安装，在开始菜单打开 WindowPeek。安装到当前用户目录，可从 Windows 的「已安装的应用」卸载。 |
| [WindowPeek.exe](https://github.com/std4453/WindowPeek/releases/latest/download/WindowPeek.exe) | 免安装使用 | 保存到自己的工具目录后双击。更新时先从托盘退出，再替换文件。 |

两个版本使用同一个可执行文件。首发二进制未做 Authenticode 签名，下载后 Windows SmartScreen 可能提示未知发布者，受管理设备也可能限制运行。可以核对对应版本的 SHA-256，或按下文从源码构建；受管理设备请遵循组织的应用策略。[发布与校验文件](https://github.com/std4453/WindowPeek/releases) · [SmartScreen 说明](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)

```powershell
Get-FileHash .\WindowPeek.msi -Algorithm SHA256
# 下载便携版时，改为 .\WindowPeek.exe。将结果与同一 Release 的 SHA256SUMS.txt 对照。
```

## 使用

1. 启动 WindowPeek，选择窗口并开始预览。切到其他应用即可看到小窗。
2. 将指针移到小窗上，右上角会显示三个按钮。箭头进入单次操作，展开按钮切回目标窗口，关闭按钮停止追踪并返回选择器。
3. 单次操作时，可移动、点击或按住拖动。松开左键后结束操作。原神菜单中，移出小窗会暂停，直接移回可继续；在小窗外点击会结束操作。3D 视角使用 Esc 退出。操作期间键盘输入转发给目标，Esc 由 WindowPeek 用于退出。
4. 从系统托盘可以换窗口或退出程序。

画面使用 Windows DWM 缩略图。普通窗口使用窗口消息处理输入，原神的兼容模式还会临时将系统指针映射到游戏坐标。其他应用对后台输入的支持取决于自己的输入实现。原神兼容模式下，映射位置下方的桌面应用偶尔也会显示悬停效果。

## 什么时候需要管理员权限

只看画面通常可以直接用普通权限。要操作以管理员权限运行的游戏或应用，Windows 的完整性级别检查可能拒绝输入，典型现象是「错误 5」。WindowPeek 检测到权限差异时会提示；如果需要交互，在托盘选择「以管理员身份重新启动…」，确认 UAC 后重新选择目标。取消 UAC 可以继续用原实例预览。普通权限的目标通常无需这一步。[Windows 消息权限说明](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)

## 诊断与本地数据

详细日志默认关闭。需要排查时，在托盘勾选「详细诊断日志」，复现问题后点「查看诊断日志」，也可以用 `WindowPeek.exe --verbose` 启动。开关只影响当前进程。日志位于 `%TEMP%\WindowPeek\input.log`，约 1 MiB 后轮换到 `input.log.previous`。

日志可能包含时间、进程名或编号、窗口状态、鼠标坐标和移动量。日志保存在本机，提交 issue 时请只摘取需要的片段。每个应用的小窗尺寸保存在 `HKEY_CURRENT_USER\Software\WindowPeek\PreviewWidths`，卸载后保留；如需清除可自行删除该项和日志目录。

## 从源码构建

在 Windows 上下载 Release 对应的源码，或克隆仓库并检出对应标签。打开 PowerShell，在仓库根目录运行：

```powershell
git clone https://github.com/std4453/WindowPeek.git
cd WindowPeek
git checkout v0.18.0
.\build.cmd
.\dist\WindowPeek.exe
```

便携版构建使用系统 .NET Framework 目录内的 C# 编译器、仓库源码和图标。无需 Visual Studio、管理员权限或 NuGet 还原。若系统缺少编译器，请先安装或修复 .NET Framework 4.8。

要生成 MSI，另需 .NET 8 SDK 或更高版本。首次还原 WiX 工具需要联网。在同一目录运行：

```powershell
.\build.cmd
$env:DOTNET_ROLL_FORWARD = 'Major'
dotnet tool restore
dotnet tool run wix -- build packaging/WindowPeek.wxs -arch x86 -pdbtype none -out dist/WindowPeek.msi
```

WiX 版本固定在工具清单中。`-arch x86` 指 MSI 包的架构，打包进去的应用为 AnyCPU。每次推送和 pull request 都会在 Windows runner 上编译、安装 MSI、检查开始菜单入口、启动应用、验证日志开关并卸载。公开发行包提供 EXE、MSI 和两者的 SHA-256。[构建工作流](.github/workflows/build.yml)

## 许可证

WindowPeek 采用 MIT 许可证。[完整许可文本](LICENSE)

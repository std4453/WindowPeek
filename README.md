<img src="assets/logo.png" width="72" height="72" alt="WindowPeek 应用图标">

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
3. 单次操作时，可移动、点击或按住拖动。松开左键后结束操作。游戏兼容模式下，在使用菜单指针时，移出小窗会暂停，直接移回可继续；在小窗外点击会结束操作。3D 视角使用 Esc 退出。操作期间键盘输入进入目标窗口，Esc 由 WindowPeek 用于退出。
4. 从系统托盘可以换窗口或退出程序。

画面使用 Windows DWM 缩略图。普通模式通过窗口消息发送输入，应用对后台操作的支持取决于其输入实现。

## 什么时候需要管理员权限

只看画面通常可以直接用普通权限。要操作以管理员权限运行的游戏或应用，Windows 的完整性级别检查可能拒绝输入，典型现象是「错误 5」。点击小窗的鼠标操作按钮时，权限弹窗提供「以管理员身份重新启动…」和「继续预览」。托盘也提供提权入口。确认 UAC 后自动恢复同一个窗口，同时保留详细日志开关。取消 UAC 可继续预览。普通权限的目标通常无需这一步。[Windows 消息权限说明](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-postmessagew)

以管理员身份或通过 `--verbose` 启动时，WindowPeek 会尝试恢复最近选择的、仍在运行的同一窗口。窗口已关闭、进程已重启或无法确认身份时显示选择器。可使用 `--picker` 明确打开选择器。在运行中的实例开启托盘「详细诊断日志」会立即生效。托盘和选择器中的「关于」提供版本、项目主页和提交 Issue 的入口。

## 输入方式

窗口选择器会按客户端进程名预选输入方式。可以在「输入方式」下拉框中手动修改，设置按应用保存。普通窗口默认使用窗口消息。原神默认使用「后台游戏兼容」。绝区零默认使用「前台游戏输入」。旧版手动关闭游戏兼容的应用继续使用普通窗口模式。

前台游戏输入适用于主屏无边框全屏游戏，小窗也须位于主屏。点击小窗的箭头后，游戏临时取得真实前台。小窗外继续显示实时桌面，键盘输入直接进入游戏。完成点击、移出菜单画面或按 Esc 后恢复桌面。主动切换到其他应用会结束此次操作。任务栏在切换时可能短暂变色。

以下客户端按完整进程名预选游戏输入方式，匹配时忽略大小写。绝区零使用前台游戏输入，表内其他客户端使用后台游戏兼容。

| 客户端 | 游戏进程 |
| --- | --- |
| 原神 | `YuanShen.exe`、`GenshinImpact.exe` |
| 崩坏 3、崩坏：星穹铁道、绝区零 | `BH3.exe`、`StarRail.exe`、`ZenlessZoneZero.exe` |
| 崩坏：因缘精灵、星布谷地 | `NexusAnima.exe`、`PetitPlanet.exe` |
| 明日方舟、明日方舟：终末地、泡姆泡姆 | `Arknights.exe`、`Endfield.exe`、`Popucom.exe` |

原神和绝区零的无边框窗口已通过实际操作验证。其余条目按已知客户端进程名预设，游戏内输入效果尚待实测。进程名可对照 [HoYoPlay 国服配置](https://hyp-api.mihoyo.com/hyp/hyp-connect/api/getGameConfigs?launcher_id=jGHBHlcOq1)、[HoYoPlay 国际服配置](https://sg-hyp-api.hoyoverse.com/hyp/hyp-connect/api/getGameConfigs?launcher_id=VYTpXlbWo8)、[Xel Launcher 客户端说明](https://github.com/lTinchl/Xel-Launcher/blob/master/docs/wiki.zh-CN.md) 和 [POPUCOM 的 Steam 启动配置](https://api.steamcmd.net/v1/info/2543180)。

选择后台游戏兼容并进入单次操作后，WindowPeek 向游戏发送激活通知，按游戏客户区尺寸映射指针，在小窗内绘制对应的光标，并转发鼠标按下、松开及键盘消息。菜单使用可移动指针；检测到游戏锁定或反复将指针移回中心时，切换到 3D 视角处理，Esc 可以退出。结束后释放输入、恢复桌面指针，在实际切回游戏时按需补发焦点通知。操作期间，映射位置下方的桌面应用偶尔也会显示悬停效果。

## 诊断与本地数据

详细日志默认关闭。需要排查时，在托盘勾选「详细诊断日志」，复现问题后点「查看诊断日志」，也可以用 `WindowPeek.exe --verbose` 启动。开关只影响当前进程。日志位于 `%TEMP%\WindowPeek\input.log`，约 1 MiB 后轮换到 `input.log.previous`。

日志可能包含时间、进程名或编号、窗口状态、鼠标坐标和移动量。日志保存在本机，提交 issue 时请只摘取需要的片段。为恢复目标窗口，程序在当前用户注册表的 `Software\WindowPeek\LastWindow` 保存窗口句柄、进程编号和进程创建时间。停止追踪会清除这条记录。每个应用的小窗尺寸保存在 `HKEY_CURRENT_USER\Software\WindowPeek\PreviewWidths`，输入方式的手动设置保存在同级的 `GameCompatibility` 项。卸载后这两项保留。要恢复某个应用的默认模式，删除 `GameCompatibility` 下对应的进程名值即可。

## 从源码构建

应用的 C# 源码和 Windows 应用清单位于 `src/`，图标位于 `assets/`，MSI 安装包定义位于 `packaging/`。

在 Windows PowerShell 中运行以下命令即可构建当前主分支。要构建某个发行版，可在运行构建脚本前检出对应的版本标签。

```powershell
git clone https://github.com/std4453/WindowPeek.git
cd WindowPeek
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

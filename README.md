# SteadySave · Ctrl+S 保存助手

Windows 桌面自动保存工具。用悬浮球向工程软件发送 Ctrl+S，按主程序分别管理自动保存、受控关闭和关机拦截。

## 使用

1. 从 GitHub Release 下载并解压 Windows x64 ZIP，运行其中的 `CtrlS-Save-Assistant.exe`。如果旧版仍在运行，从托盘退出旧版后再启动。原有规则与间隔继续生效。
2. 鼠标移到左侧图标栏会展开导航。进入「进程与规则」，确认已识别的行业软件，按需启用三项规则。
3. 在「主页」开启自动保存并调整间隔，可选秒、分钟或小时，最短 3 秒。切换单位会按当前数值应用新单位，数值超出可选范围时自动调整。每个正在运行且允许自动保存的主程序单独计时。后台软件到期后会显示「待保存」，切回时再提示并发送 Ctrl+S。
4. 悬浮球显示当前焦点软件的图标和进度。点击可立即发送，拖到屏幕边缘后收纳为带图标的圆形标签，悬停后展开。直径、置顶、透明度、贴边收纳和可见性均可在主页调整。

定时保存首次运行默认关闭。间隔默认 10 分钟，倒计时默认提前 3 秒，最长 10 秒且至少比保存间隔短 1 秒。设为 0 可关闭倒计时。发送后会用勾选动画显示「已发送 Ctrl+S」。如果检测到程序随后弹出标准对话框，会提示返回软件处理。实际文件保存由目标软件确认。

## 行业软件扫描

扫描安装记录、应用注册、开始菜单快捷方式、部分已知安装目录及匹配的运行进程。内置主程序库覆盖工控、工程设计、仿真、电子与电气、GIS、图形影视、音频及数据分析，常见产品包括 TIA Portal、AutoCAD、SOLIDWORKS、QGIS、Blender 等。

同一 EXE 路径的多个实例合并为一行，运行状态附有 PID。未识别到的专业软件或便携程序，可通过「添加主程序」加入。设置和最近执行记录保存在 `%LOCALAPPDATA%\CtrlSSaveAssistant`。

悬浮球和保存按钮面向已识别或手动添加的行业软件。文件资源管理器及 Windows 外壳程序位于前台时，球体显示默认保存图标。

## 给脚本接入关闭确认

将脚本的关闭动作通过助手提交。助手和脚本应在同一用户、同一 Windows 会话下运行。

```powershell
$assistant = 'C:\Tools\CtrlS-Save-Assistant.exe'
$targetPid = 1234  # 使用本次要关闭的工程软件进程 ID
$request = Start-Process -FilePath $assistant -ArgumentList '--request-close', $targetPid -Wait -PassThru
$request.ExitCode
```

- `0` 已提交正常窗口关闭请求。脚本如需随后重启软件，应另行确认原进程确实退出。
- `2` 请求取消、超时或用户选择先返回软件保存。此时应结束该次关闭流程。
- `3` 助手未运行或连接失败。
- `4` 目标未配置、已经退出，或当前无法向其发送正常关闭请求。
- `64` 参数无效。

勾选「强制关闭拦截」后，此入口会等操作者确认。对外部脚本直接发起的强制终止，可选「关闭风险预警」读取现有 Sysmon 或 Windows 安全日志中可识别的本机 `taskkill /F`，日志可晚于退出，且覆盖取决于现有审计配置。要阻止外部脚本直接取得终止权限，须另行部署并验证 Windows 权限隔离。

## 关机处理

收到普通 Windows 关机或重启通知时，助手检查当前 Windows 会话中已开启「关机拦截」且仍在运行的进程，登记原因并尝试暂缓。Windows 可能先显示自己的关机界面。需要保存时点 Windows 的「取消」回到桌面，然后处理助手列出的进程。确认处理后可放行一次，90 秒内从 Windows 再次发起关机或重启。

也可以在托盘选「保存后关机」。列表支持逐项向工程窗口发送 `Ctrl+S`，确认后发起正常关机。保存是否完成由操作者在工程软件内确认。设备断电、会话强制结束和 Windows 的强制继续选项超出此保护范围。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK，然后在源码目录运行以下命令。

```powershell
dotnet publish .\CtrlSSaveAssistant.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
```

## 开源参考

本项目源码为独立实现，使用 [MIT 许可证](LICENSE)。以下仓库用于参考交互和设计。

- AutoSaver 的前台进程匹配、定时发送和屏幕提示。核对提交 `9479ac75560679aab5d3afb4de1452bf69e6f121`，GPL-3.0。 [GitHub](https://github.com/Andrew-Eathan/AutoSaver)
- Toolfish 的时间、进程触发与动作分离。核对提交 `444921dcd0375d1cf15df0d9e55e8d749da6516a`，Proton SDK License。 [GitHub](https://github.com/SethRobinson/Toolfish)
- AutoHotkey 的 Win32 输入和窗口事件处理。核对提交 `153ec9864fa923c5db0481872967c7abc1f290c1`，GPL-2.0。 [GitHub](https://github.com/AutoHotkey/AutoHotkey)

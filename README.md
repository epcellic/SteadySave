# SteadySave · Ctrl+S 保存助手

Windows 桌面自动保存工具。用悬浮球向工程软件发送 Ctrl+S，按主程序分别管理自动保存、受控关闭和关机拦截。

## 使用

1. 从 GitHub Release 下载并解压 Windows x64 ZIP，运行其中的 `CtrlS-Save-Assistant.exe`。如果旧版仍在运行，从托盘退出旧版后再启动。原有规则与间隔继续生效。
2. 点击左侧第二个图标进入「行业软件」。展开分类，按需开启卡片上的「自动保存」「强制关闭拦截」「关机拦截」。左侧的房子图标可返回单列设置主页。
3. 在「主页」开启自动保存，选择秒、分钟或小时，最短 3 秒。只有持续聚焦的工作窗口计时。切换窗口会取消原倒计时，回到该窗口后从完整间隔重新开始。
4. 悬浮球显示当前专业软件的图标和保存进度。点击可立即发送 Ctrl+S。拖到屏幕边缘后只露出窄边，悬停或进入保存倒计时时展开。直径、置顶、透明度、贴边收纳和可见性均可在主页调整。

定时保存首次运行默认关闭。间隔默认 10 分钟，倒计时默认提前 3 秒，最长 10 秒且至少比保存间隔短 1 秒。设为 0 可关闭倒计时。发送后会用勾选动画显示「已发送 Ctrl+S」。如果检测到程序随后弹出标准对话框，会提示返回软件处理。实际文件保存由目标软件确认。

## 行业软件扫描

目录内置 115 款软件，分为 Office 办公、Adobe、CAD 制图、三维建模、图像设计、建筑 BIM、视频音频、数据分析、机械工业、电子电路、工控自动化、仿真计算和地理信息。Office 分类首先展示 PowerPoint、Word、Excel、Visio 和 WPS Office。分类和单张卡片均可折叠，搜索会展开匹配的分类。

扫描会读取安装记录、应用注册、开始菜单快捷方式、常见安装目录及匹配的运行进程，已安装但未启动的软件也能被发现。卡片优先读取本机 EXE 的图标。未检测到的软件显示灰度目录图标，点击 Logo 即可指定本机主程序。部分目录图标使用厂商标志。使用「添加程序」可以添加便携软件或目录外的程序，并保留本机图标。图标可离线显示，来源见软件页下方的「图标来源」。

每款软件有三个独立开关。同一款软件的多个安装路径或编辑组件共用卡片。修改一个开关会应用到该软件的所有已知路径，新扫描出的路径也会继承。旧版各路径设置不一致时，开关先显示在中间，点击后统一。点击「打开」可启动软件，有多个路径时可点状态行选择启动路径。

部分专业工具与宿主软件共用主程序。AutoCAD 的 Architecture、Electrical、MEP、Map 3D、Mechanical、Plant 3D 及使用同一 `acad.exe` 的 Civil 3D、天正通过 AutoCAD 卡片设置。V-Ray for 3ds Max、Rhino 和 SketchUp 通过对应宿主管理。目录支持搜索这些别名。具体产品和图标来源见[目录资料](https://github.com/epcellic/SteadySave/blob/main/catalog/SOURCES.md)。

设置、最近执行记录和自定义图标缓存保存在 `%LOCALAPPDATA%\CtrlSSaveAssistant`。文件资源管理器等系统外壳位于前台时，自动保存计时停止。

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

开启「强制关闭拦截」后，此入口会等操作者确认。对外部脚本直接发起的强制终止，可选「关闭风险预警」读取现有 Sysmon 或 Windows 安全日志中可识别的本机 `taskkill /F`，日志可晚于退出，且覆盖取决于现有审计配置。要阻止外部脚本直接取得终止权限，须另行部署并验证 Windows 权限隔离。

## 关机处理

收到普通 Windows 关机或重启通知时，助手检查当前 Windows 会话中已开启「关机拦截」且仍在运行的进程，登记原因并尝试暂缓。Windows 可能先显示自己的关机界面。需要保存时点 Windows 的「取消」回到桌面，然后处理助手列出的进程。确认处理后可放行一次，90 秒内从 Windows 再次发起关机或重启。

也可以在托盘选「保存后关机」。列表支持逐项向工程窗口发送 `Ctrl+S`，确认后发起正常关机。保存是否完成由操作者在工程软件内确认。设备断电、会话强制结束和 Windows 的强制继续选项超出此保护范围。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK，然后在源码目录运行以下命令。

```powershell
dotnet publish .\CtrlSSaveAssistant.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o publish
```
<img width="538" height="358" alt="image" src="https://github.com/user-attachments/assets/56cc3ba9-02fe-4f44-9b0a-7535e9cbefd6" />
<img width="1271" height="761" alt="image" src="https://github.com/user-attachments/assets/0a4ce39e-110e-4af0-999f-2d3aaf02240a" />

## 开源参考

应用代码使用 [MIT 许可证](LICENSE)。目录图片的来源和许可随发行包存放在 `notices/SOURCES.md`。以下仓库用于参考交互和设计。

- AutoSaver 的前台进程匹配、定时发送和屏幕提示。核对提交 `9479ac75560679aab5d3afb4de1452bf69e6f121`，GPL-3.0。 [GitHub](https://github.com/Andrew-Eathan/AutoSaver)
- Toolfish 的时间、进程触发与动作分离。核对提交 `444921dcd0375d1cf15df0d9e55e8d749da6516a`，Proton SDK License。 [GitHub](https://github.com/SethRobinson/Toolfish)
- AutoHotkey 的 Win32 输入和窗口事件处理。核对提交 `153ec9864fa923c5db0481872967c7abc1f290c1`，GPL-2.0。 [GitHub](https://github.com/AutoHotkey/AutoHotkey)

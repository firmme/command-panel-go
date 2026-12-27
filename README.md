# Command Panel · 命令面板

Windows 命令与脚本管理器，使用 .NET 10 + WPF。后台托盘负责管理命令进程，界面按需打开、关闭即退出 UI 进程。

- CMD、PowerShell 5.1/7；命令增删改查、排序、归档、自启、日志轮转。
- 内置 CLI，与图形界面共享后台状态，适合自动化与 AI Agent。
- 本地数据兼容旧版本；DPAPI 存放机密变量。

## 构建

在 Windows 仓库根目录，用 PowerShell 7 和 .NET 10 SDK：

```powershell
.\native\build.ps1 -Version 2.0.1 -Output portable
```

默认精简版需安装一次 .NET 10 Desktop Runtime x64：

```powershell
winget install --id Microsoft.DotNet.DesktopRuntime.10 -e --architecture x64
```

也可双击发行包附带的 install-dotnet-runtime.cmd。独立版构建追加 -Deployment Standalone。

构建产物位于 `build/portable/CommandPanel.exe`，默认使用原有数据目录；如需独立试用，请使用 `--preview` 参数。

完整使用、CLI、迁移与回退说明：[native/README.md](native/README.md)
功能验收记录：[native/验收.md](native/验收.md)

旧 Go/Wails 源码已保存在 `legacy/go-wails` 分支及提交 `88b3274`，当前分支不再保留旧实现。性能对照脚本可从该提交恢复独立基线。

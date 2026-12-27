# 命令面板 · Windows 原生版

Windows x64，.NET 10 单文件；默认精简版共享系统 Desktop Runtime，独立版内置压缩运行时。托盘和窗口用同一个 EXE 的不同进程模式，WPF 按需加载。双击 EXE 使用当前用户正式配置，首次安装没有命令时显示空列表；使用 --preview 进入独立预览。关闭窗口只退出 WPF 进程。左击托盘图标、托盘菜单「打开面板」或再次运行 EXE 可重新打开。托盘「退出程序」会停止所有受管任务。

正式包为未签名 Windows x64 可执行文件。精简版只需一次安装 .NET 10 Desktop Runtime；独立版不需安装依赖，首次启动可能解压运行时。保留同目录的 AvalonEdit-LICENSE.txt。没有 WebView2 依赖。不要将测试程序覆盖到正式程序上。

## 安装运行时

推荐精简版。依赖只需安装一次：
```powershell
winget install --id Microsoft.DotNet.DesktopRuntime.10 -e --architecture x64
```
或双击发行包附带的 install-dotnet-runtime.cmd，无法使用 WinGet 时会打开微软官方下载页。无需 .NET SDK。安装后再打开精简版。

## 数据隔离

|入口|命令、日志及更新设置|启动脚本|
|---|---|---|
|--preview|%APPDATA%\CommandPanel.NativePreview|只在预览数据目录的 Startup 子目录演练|
|测试进程环境变量 CP_HOME 指定绝对目录|指定目录，必须是独立测试目录|同上|
|双击或直接运行 / --live|%APPDATA%\CommandPanel|Windows 用户启动目录|

预览不会自动导入正式命令。需要模拟数据时，在预览中手动新增无副作用的示例，例如选择 CMD 输入 `ping -t 127.0.0.1`。使用备份目录做测试前应禁用所有 autoStart，确认命令、脚本、SSH 目标均可安全执行。切勿把 CP_HOME 指向正在使用的数据。CP_OFFLINE=1 仅跳过启动时的更新检查。--background 仅启托盘。--ui、--resume、--replace 为内部进程参数。

## 使用

- 卡片的拖柄用于排序。更多菜单可编辑、打开目录、复制、归档和删除。归档和删除会先停止任务，删除还会清理日志。运行中编辑下次启动生效。
- 命令默认由系统里版本最高的 PowerShell 执行，另可选 Windows PowerShell 5.1 或 CMD。选择文件会按当前引擎填写带引号的调用和工作目录。工作目录为空时使用 EXE 所在目录。
- `${名称}` 只替换一遍。变量存放于当前 Windows 用户的 DPAPI 密文中。移除密码框可让占位符按原文交给 Shell。按 Shell 语法引用变量，避免在命令、名称、路径和备注里硬编码凭据。命令行仍可被本机进程检查工具读取。转码、分行、截断或变形后的值无法保证识别。
- 日志单文件上限 5 MiB，另留 .1 和 .2 两份备份。日志标题折叠或展开。「打开日志」可选当前、历史或目录。「清空」只清当前且须先停止。界面跟随尾部，展示最近约 256K 字符，慢读者跳到最近 256 KiB，复制全部指当前展示内容。访问完整历史请打开文件。点击 HTTP(S) 链接，Ctrl+点击绝对路径，右键复制或定位。仅打开可信的文件和链接。
- 设置可选主题、提示音和自启。自启命令延迟 5 秒启动，之后每条间隔 2 秒。窗口闲置 10 分钟会退出，编辑时保留。异常退出可通过系统提示音和托盘通知提醒。声音偏好首次使用默认开启，旧 WebView 本地存储中的开关需在新面板内重新设置。

## 迁移与回退

以下为人工迁移与回退步骤。旧版自动更新会停止正在运行的任务，原生版启动后根据自启设置运行任务；未启用自启的任务需手动重新启动。

1. 从旧托盘退出，确认其任务停止。备份旧 EXE、%APPDATA%\CommandPanel 整个目录和 %APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\CommandPanelStartup.vbs（如存在）。备份可能含敏感信息，应保存在同一用户的受保护目录。不要并行使用两个管理器操作同一组任务。
2. 在原程序旁放置不同文件名的 CommandPanel.exe 以保留空工作目录的含义。若配置含相对工作目录，保留原快捷方式的「起始位置」。在同一 Windows 用户下运行 `CommandPanel.exe`。如需独立试用，使用 --preview。
3. 已有目标配置优先。仅当目标不存在时，从 EXE 所在目录、启动工作目录依次查找旧配置和匹配日志。迁移时转换相对工作目录，保留来源。旧映射、明文变量转为标准数组和 DPAPI。发现损坏文件、重复 ID 或解密失败会阻止启动。旧版标准自启脚本会先备份为数据目录内的 startup.previous 然后转向原生程序。自定义脚本需自行核对。旧配置中的自动运行命令将在启动后执行。
4. 需要人工回退时，从原生托盘退出，另存当前目录以保留迁移后的新日志。恢复原备份和原 VBS（原先未启用自启则移除本次新建的原生 VBS）。只启动原版。不要把新旧目录直接叠加。跨账号或迁移机器时 DPAPI 密文可能无法解密。

## 构建及复测

在仓库根目录使用 PowerShell 7.4 或更高版本和 .NET 10 SDK。脚本优先使用 build\sdk10 下的本地 SDK，其次使用 PATH。首次还原访问 NuGet，日志视图使用原生 WPF 控件 [AvalonEdit](https://avalonedit.net/) 6.3.1.120。

```powershell
.\native\build.ps1 -Version 2.0.1 -Output portable
.\native\tools\verify.ps1 -App portable
```

输出位于 build\portable。复测时用 -Report 指定新的结果子目录。-CheckBackup 对正式配置只读，使用内存快照并读取匹配日志，不执行真实命令。-IncludeOnline 使用更新器对原仓库进行只读检查。其余测试只用随机测试目录及本地进程。正式发布版本为 2.0.1；隔离测试使用 CP_HOME 或 --preview。

Go 对照还需要 go.mod 对应工具链、Node 与 frontend 依赖。在根目录先构建基线，再运行下列命令。基准会打开临时窗口并终止自己的测试进程，请勿用于管理真实任务。选择未使用的 Set 名称。

```powershell
.\native\tools\baseline.ps1
.\native\tools\interop.ps1
.\native\tools\measure.ps1 -App go -Set retry -Cases idle,one,five,output,open -Samples 18
.\native\tools\measure.ps1 -App native -Set retry -Binary "$PWD\build\portable\CommandPanel.exe" -Cases idle,one,five,output,open -Samples 18
.\native\tools\report.ps1 -Set retry
.\native\tools\measure.ps1 -App native -Set longRun -Binary "$PWD\build\portable\CommandPanel.exe" -Cases soak -Samples 180 -Interval 10
```

## 更新

沿用 firmme/command-panel-go 的 GitHub Releases，使用 GH_TOKEN 或 GitHub CLI 已登录用户。启动检查失败保持静默，手动检查包含已忽略版本。只接受高于当前版本的稳定发布，优先选择 command-panel-windows-amd64-slim.exe（需已装运行时），缺少运行时则选择兼容独立版 command-panel-windows-amd64.exe。旧版客户端仍识别兼容独立版。下载大小不得超过 200 MiB，校验 Release 提供的 SHA-256、原生产品标识 CommandPanel.Native 和版本号。原 Go 二进制不具备原生恢复协议，不能作为本程序升级包。

升级需用户确认，安装目录须可写并容纳下载、临时助手和备份。更新前记录活动 ID，停止任务，更换文件并验证新后台可响应后恢复这些任务。升级不会再次执行其他自动运行项。启动失败时自动还原旧文件并重启，失败记录写入 rollback.txt。若系统断电中断替换，先确认后台已退出，保留现场文件，按人工回退步骤恢复。

## 内置 CLI（AI Agent）

本程序的 EXE 支持原生子命令，不需要 PowerShell 脚本，也不会启动第二个管理器。使用后台的同一用户命名管道；变更立即通知 UI。Windows GUI 子系统 EXE 在 PowerShell 中通过管道等待输出，例如：

```powershell
$cp = 'D:\Apps\command-panel\command-panel.exe'
& $cp list | ConvertFrom-Json
& $cp add --file ./command.json | ConvertFrom-Json
& $cp start ID | ConvertFrom-Json
& $cp help | Out-String
```

直接调用可用 stdin/stdout 和退出码；JSON 输出无需脚本。完整文档在设置 → CLI / Agent 文档，可一键复制。仅 host start 显式启动后台并执行配置中的自启任务；查询不自动启动。预览用 --preview 选择预览数据目录，正式运行默认使用当前用户数据目录。

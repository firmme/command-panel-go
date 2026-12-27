using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Panel;

static class AgentCli
{
    public static Entry Patch(Entry item, JsonElement? payload)
    {
        if (payload is not { ValueKind: JsonValueKind.Object } p) throw new IOException("需要 JSON 对象");
        foreach (var field in p.EnumerateObject())
        {
            string Text() => field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString()! : throw new IOException("字段必须为字符串: " + field.Name);
            item = field.Name switch
            {
                "name" => item with { Name = Text() },
                "command" => item with { Command = Text() },
                "cwd" => item with { Cwd = Text() },
                "note" => item with { Note = Text() },
                "engine" => item with { Engine = Text() switch { "auto" => "", "" => "", "cmd" => "cmd", "powershell5" => "powershell5", _ => throw new IOException("engine: auto/cmd/powershell5") } },
                "autoStart" => item with { AutoStart = field.Value.ValueKind is JsonValueKind.True or JsonValueKind.False ? field.Value.GetBoolean() : throw new IOException("autoStart 必须为布尔值") },
                _ => throw new IOException("不支持的字段: " + field.Name)
            };
        }
        return item;
    }

    public static string Guide()
    {
        string path = Environment.ProcessPath!;
        string mode = Link.Live ? "" : " --preview";
        return $$"""
        Command Panel · CLI / AI Agent
        同一 EXE 直接调用，无需脚本、API Key 或额外服务。请求发往现有后台管理器，结果返回 JSON；退出码 0 成功，1 失败，help 返回本文档。
        PowerShell 示例（通过管道等待 GUI 子系统 EXE 输出，一次只执行需要的命令）：
        $cp = '{{path.Replace("'", "''")}}'
        & $cp help | Out-String
        & $cp version | ConvertFrom-Json
        & $cp host status{{mode}} | ConvertFrom-Json
        & $cp list{{mode}} | ConvertFrom-Json
        & $cp get ID --details{{mode}} | ConvertFrom-Json
        & $cp status ID{{mode}} | ConvertFrom-Json
        & $cp add --file ./command.json{{mode}} | ConvertFrom-Json
        & $cp edit ID --file ./patch.json{{mode}} | ConvertFrom-Json
        & $cp start ID{{mode}} | ConvertFrom-Json
        & $cp stop ID{{mode}} | ConvertFrom-Json
        & $cp restart ID{{mode}} | ConvertFrom-Json
        & $cp logs ID{{mode}} | ConvertFrom-Json
        & $cp archive ID{{mode}} | ConvertFrom-Json
        & $cp restore ID{{mode}} | ConvertFrom-Json
        & $cp duplicate ID{{mode}} | ConvertFrom-Json
        & $cp sort --file ./ids.json{{mode}} | ConvertFrom-Json
        & $cp delete ID --confirm{{mode}} | ConvertFrom-Json
        & $cp host start{{mode}} | ConvertFrom-Json
        & $cp host show{{mode}} | ConvertFrom-Json
        & $cp host stop --confirm{{mode}} | ConvertFrom-Json

        command.json（UTF-8）示例：
        { "name": "示例", "command": "echo hello", "engine": "cmd", "cwd": "", "note": "", "autoStart": false }
        --file - 也支持从标准输入读取 JSON。ID 为 list 返回的 id，不是名称。
        engine: auto（自动选择 PowerShell 7 或 5.1）、cmd、powershell5。
        edit 只提交要修改的字段，保留变量、ID 和归档状态。sort 文件为 ID 字符串数组。
        add 仅保存；start/restart 执行命令；host start 按设置自动启动任务；host stop 会停止全部任务。
        查询不会自动启动后台。超时先查询状态再重试。delete 删除命令及日志，须用户确认。
        get --details 可读脚本、备注和路径，不返回变量明文/密文。logs 最多读取当前文件最后 256 KiB，谨慎处理可能包含敏感信息的内容。
        机密变量通过 GUI 设置，不要放进 CLI 参数、命令文本或 JSON 文件。
        """;
    }


    public static void Show(Window owner)
    {
        var win = new Window { Title = "CLI / Agent 文档", Owner = owner, Width = 720, Height = 530, MinWidth = 440, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = new FontFamily("Microsoft YaHei UI") };
        var box = new TextBox { Text = Guide(), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0,0,0,12), FontFamily = new FontFamily("Microsoft YaHei UI") };
        var button = new Button { Content = "复制完整文档", Padding = new Thickness(16,8,16,8), HorizontalAlignment = HorizontalAlignment.Right };
        button.Click += (_,_) => { Clipboard.SetText(box.Text); button.Content = "已复制"; };
        var panel = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(button, Dock.Bottom); panel.Children.Add(button); panel.Children.Add(box); win.Content = panel; win.ShowDialog();
    }
}

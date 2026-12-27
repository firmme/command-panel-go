using System.Windows;
using System.Windows.Controls;
namespace Panel;

public partial class MainWindow
{
    async void Manual(object s, RoutedEventArgs args) => await CheckUpdate(true);
    async Task CheckUpdate(bool manual)
    {
        if (!manual && Environment.GetEnvironmentVariable("CP_OFFLINE") == "1")
            return;
        Check.IsEnabled = false;
        try
        {
            var info = (await Link.Call(new("check", manual ? "manual" : ""))).Update;
            if (life.IsCancellationRequested)
                return;
            if (info == null)
            {
                if (manual)
                    Notice.Text = "当前已是最新版本 " + Updates.Current;
                return;
            }
            var win = new Window { Owner = this, Title = "发现新版本", Width = 540, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new DockPanel { Margin = new(20) };
            win.Content = panel;
            void AddTop(string text)
            {
                var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
                DockPanel.SetDock(t, Dock.Top);
                panel.Children.Add(t);
            }
            AddTop(Updates.Current + "  →  " + info.Version + (info.Ignored ? "   此版本之前已被忽略" : ""));
            AddTop((info.Slim ? "精简版" : "独立版") + $" · {info.Size / 1048576.0:0.0} MiB");
            AddTop("升级将停止运行中的命令，重启后恢复。");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(actions, Dock.Bottom);
            panel.Children.Add(actions);
            var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 6, 0, 6) };
            DockPanel.SetDock(status, Dock.Bottom);
            panel.Children.Add(status);
            foreach (var (op, text) in new[] { ("ignore", "忽略此版本"), ("later", "稍后提醒"), ("install", "升级并重启") })
            {
                var b = new Button { Content = text, Margin = new(5, 4, 0, 0) };
                b.Click += async (_, _) =>
                {
                    if (op == "later")
                    {
                        win.Close();
                        return;
                    }
                    actions.IsEnabled = false;
                    try
                    {
                        if (op == "install")
                            status.Text = "正在下载并校验更新…";
                        await Link.Call(new(op, info.Version));
                        if (win.IsVisible)
                            win.Close();
                    }
                    catch (Exception ex) { status.Text = ex.Message; actions.IsEnabled = true; }
                };
                actions.Children.Add(b);
            }
            panel.Children.Add(new TextBox { Text = info.Notes == "" ? "此版本没有发布说明。" : info.Notes, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            win.ShowDialog();
        }
        catch (Exception e) { if (manual) Notice.Text = e.Message; }
        finally { Check.IsEnabled = true; }
    }
}

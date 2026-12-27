using Panel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using App = System.Windows.Application;

static class View
{
    public static async Task Check(string binary, string output)
    {
        Environment.SetEnvironmentVariable("CP_OFFLINE", "1");
        var store = new Store();
        store.Load();
        foreach (var entry in new Entry[]{
            new(Name:"生成文档",Command:"python -m mkdocs serve --dev-addr 127.0.0.1:8000",Engine:"cmd",Note:"本地预览"),
            new(Name:"同步归档",Command:"pwsh -File .\\sync.ps1 -Verbose",Engine:"powershell5",Archived:true),
            new(Name:"SSH 隧道",Command:"ssh -N -L 5432:localhost:5432 dev@example.org",Engine:"cmd",Note:"开发数据库"),
            new(Name:"本地服务",Command:"ping.exe -t 127.0.0.1",Engine:"cmd",Note:"状态页 https://example.org/health")})
        {
            store.Change(new("add", Item: entry));
        }
        store.Change(new("archive", store.Items[2].Id));
        string id = store.Items[0].Id;
        using var host = Process.Start(new ProcessStartInfo(Path.GetFullPath(binary), "--background") { WindowStyle = ProcessWindowStyle.Hidden })!;
        try
        {
            await Link.Call(new("start", id));
            var tcs = new TaskCompletionSource<Exception?>();
            var thread = new Thread(() =>
            {
                var app = new App { ThemeMode = ThemeMode.System, ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var main = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -8000, Top = 0, ShowInTaskbar = false };
                main.Loaded += async (_, _) =>
                {
                    try
                    {
                        await Task.Delay(600);
                        if (main.Rows.Items.Count != 3)
                            throw new Exception("list count");
                        static void Press(System.Windows.Controls.Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        void Invoke(string name, params object[] a) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, a);
                        void Render(Window w, string name, int dpi = 96)
                        {
                            w.UpdateLayout();
                            var visual = (FrameworkElement)w;
                            var image = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * dpi / 96), (int)Math.Ceiling(visual.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
                            image.Render(visual);
                            var encoder = new PngBitmapEncoder();
                            encoder.Frames.Add(BitmapFrame.Create(image));
                            using var stream = File.Create(Path.Combine(output, name + ".png"));
                            encoder.Save(stream);
                        }
                        foreach (string theme in new[] { "Dark", "Light", "System" })
                        {
                            await Link.Call(new("theme", theme));
                            await Task.Delay(450);
                            if (app.ThemeMode.ToString() != theme)
                                throw new Exception("theme " + app.ThemeMode);
                            Invoke("ShowLog", id);
                            await Task.Delay(500);
                            if (main.Output.Text.Length == 0)
                                throw new Exception("empty logs");
                            Render(main, theme);
                            if (theme == "Light")
                                Render(main, "High", 192);
                            Console.WriteLine("PASS " + theme + " log view");
                        }
                        Invoke("Fold", main.LogName, null!);
                        if (main.Output.Visibility != Visibility.Collapsed)
                            throw new Exception("collapse");
                        Invoke("Fold", main.LogName, null!);
                        Invoke("HideLog");
                        Press(main.Archive);
                        if (main.Rows.Items.Count != 1)
                            throw new Exception("archive");
                        Render(main, "Archive");
                        Press(main.Archive);
                        var edit = new Editor(null) { Owner = main, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -8000 };
                        var trigger = main.Dispatcher.InvokeAsync(async () =>
                        {
                            edit.Script.Text = "echo $" + "{测试} $" + "{测试}";
                            if (edit.Vars.Children.Count != 1)
                                throw new Exception("token count");
                            edit.TitleBox.Text = "示例任务";
                            edit.Dir.Text = Environment.SystemDirectory;
                            await Task.Delay(300);
                            Render(edit, "Edit");
                            var variable = (DockPanel)edit.Vars.Children[0];
                            if (variable.Children[2] is not PasswordBox)
                                throw new Exception("password editor");
                            Press((System.Windows.Controls.Button)variable.Children[1]);
                            if (edit.Vars.Children.Count != 0 || !edit.Script.Text.Contains("{测试}"))
                                throw new Exception("remove");
                            Press(edit.SaveButton);
                        });
                        edit.ShowDialog();
                        await await trigger.Task;
                        await Task.Delay(600);
                        if (edit.IsVisible || main.Rows.Items.Count != 4)
                            throw new Exception("editor save");
                        Console.WriteLine("PASS archive, collapse, editor and refresh");
                        await Link.Call(new("add", Item: new(Name: "吞吐测试", Command: "1..30000 | % { [Console]::WriteLine(('item{0:D5} 输出记录' -f $_)) }", Engine: "powershell")));
                        var heavy = (await Link.Call(new("list"))).Rows!.First().Item.Id;
                        await Link.Call(new("start", heavy));
                        await Task.Delay(100);
                        Invoke("ShowLog", heavy);
                        Invoke("ShowLog", id);
                        await Task.Delay(400);
                        if (!main.Output.Text.Contains("ping.exe") || main.Output.Text.Contains("item00001"))
                            throw new Exception("stale log");
                        Invoke("ShowLog", heavy);
                        var clock = Stopwatch.StartNew();
                        var delays = new List<double>();
                        while (!main.Output.Text.Contains("item30000") && clock.Elapsed.TotalSeconds < 18)
                        {
                            double start = clock.Elapsed.TotalMilliseconds;
                            await Task.Delay(50);
                            delays.Add(clock.Elapsed.TotalMilliseconds - start - 50);
                        }
                        if (!main.Output.Text.Contains("item30000") || main.Output.Text.Length > 262144)
                            throw new Exception("heavy preview");
                        for (int i = 0; i < 100 && (await Link.Call(new("list"))).Rows!.Single(r => r.Item.Id == heavy).Running; i++)
                            await Task.Delay(50);
                        var lines = File.ReadLines(Disk.Log(heavy)).Count(l => l.StartsWith("item"));
                        if (lines != 30000)
                            throw new Exception("missing log");
                        main.Output.ScrollToHome();
                        await Task.Delay(150);
                        if (main.Output.VerticalOffset > 0)
                            throw new Exception("scroll home");
                        main.Output.ScrollToEnd();
                        await Task.Delay(150);
                        if (main.Output.VerticalOffset == 0)
                            throw new Exception("scroll end");
                        Console.WriteLine($"PASS stale response, scroll, {lines} rows, max dispatch lag {delays.DefaultIfEmpty().Max():F0} ms");
                        Invoke("Clear", main, null!);
                        await Task.Delay(500);
                        if (main.Output.Text != "")
                            throw new Exception("clear");
                        Invoke("HideLog");
                        Card Current() => main.Rows.Items.OfType<Card>().Single(c => c.Item.Id == id);
                        void Command()
                        {
                            var b = new System.Windows.Controls.Button { DataContext = Current(), Tag = Current().Op };
                            Invoke("Act", b, new RoutedEventArgs());
                        }
                        Command();
                        await Task.Delay(500);
                        if (Current().Op != "start" || !Current().State.Contains("停止"))
                            throw new Exception("stop action");
                        Command();
                        await Task.Delay(650);
                        if (Current().Op != "stop" || !main.LogPanel.IsVisible || !main.Output.Text.Contains("ping.exe"))
                            throw new Exception("start log");
                        Console.WriteLine("PASS start, automatic log, stop, password row and placeholder removal");
                        Invoke("HideLog");
                        await Link.Call(new("restore", store.Items[2].Id));
                        await Task.Delay(350);
                        Press(main.Archive);
                        if (main.Rows.Items.Count != 0 || !main.Empty.IsVisible)
                            throw new Exception("empty archive");
                        Press(main.Archive);
                        if (main.Rows.Items.Count != 6)
                            throw new Exception("restore card");
                        var timer = (System.Windows.Threading.DispatcherTimer)typeof(MainWindow).GetField("idle", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
                        if (timer.Interval != TimeSpan.FromMinutes(10))
                            throw new Exception("idle duration");
                        timer.Interval = TimeSpan.FromMilliseconds(200);
                        await Task.Delay(600);
                        if (main.IsVisible)
                            throw new Exception("idle did not close");
                        Console.WriteLine("PASS empty archive, restore, idle timeout (accelerated)");
                        tcs.SetResult(null);
                    }
                    catch (Exception e) { tcs.TrySetResult(e); }
                    finally { if (main.IsVisible) main.Close(); app.Shutdown(); }
                };
                app.Run(main);
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            var error = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(30));
            if (error != null)
                throw error;
        }
        finally
        {
            try
            {
                await Link.Call(new("quit"));
            }
            catch { }
            if (!host.WaitForExit(3500))
                host.Kill();
        }
    }
}

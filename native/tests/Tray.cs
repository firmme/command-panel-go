using System.Reflection;
using System.IO;
using System.Diagnostics;
using Panel;
using System.Windows.Forms;
static class Tray
{
    static T Field<T>(Host host, string name) => (T)typeof(Host).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
    static void Test(bool ok, string msg)
    {
        if (!ok)
            throw new Exception("FAIL " + msg);
        Console.WriteLine("PASS " + msg);
    }
    public static async Task Check()
    {
        Environment.SetEnvironmentVariable("CP_OFFLINE", "1");
        var cfg = new Store();
        cfg.Load();
        cfg.Preference(new("System", false));
        for (int i = 0; i < 18; i++)
        {
            cfg.Change(new("add", Item: new(Name: "task " + i, Command: i == 16 ? "exit /b 3" : "ping.exe -t 127.0.0.1", Engine: "cmd", AutoStart: i >= 15)));
            if (i == 15)
                cfg.Change(new("archive", cfg.Items[0].Id));
        }
        var started = new TaskCompletionSource<Host>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            using var instance = new Host();
            using var wake = new System.Windows.Forms.Timer { Interval = 100 };
            wake.Tick += (_, _) => { wake.Stop(); started.SetResult(instance); };
            wake.Start();
            instance.Run(["--background"]);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var host = await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var control = Field<Control>(host, "dispatch");
        var icon = Field<NotifyIcon>(host, "icon");
        var timer = Stopwatch.StartNew();
        try
        {
            var rows = (await Link.Call(new("list"))).Rows!;
            Test(rows.All(x => !x.Running) && icon.Visible, "tray visible, delayed auto-run");
            var click = typeof(NotifyIcon).GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            control.Invoke(() => { click.Invoke(icon, [new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)]); });
            await Task.Delay(2000);
            var ui = Field<Process>(host, "ui");
            Test(!ui.HasExited && ui.MainWindowHandle != 0, "tray left click launches WPF");
            control.Invoke(() => icon.ContextMenuStrip!.Items[0].PerformClick());
            Test(ui.Id == Field<Process>(host, "ui").Id, "tray menu reuses window");
            ui.CloseMainWindow();
            if (!ui.WaitForExit(5000))
                throw new Exception("ui did not exit");
            await Task.Delay(Math.Max(0, 8200 - (int)timer.ElapsedMilliseconds));
            rows = (await Link.Call(new("list"))).Rows!;
            Test(rows[0].Running && rows[1].Code == 3 && !rows[1].Running && rows[2].Start == null, "startup, failure exit and archive exclusion");
            Test(rows[1].Start - rows[0].Start >= TimeSpan.FromMilliseconds(1900), "startup stagger");
            control.Invoke(() =>
            {
                using var pixels = icon.Icon!.ToBitmap();
                Test(pixels.GetPixel(3, 3).G > pixels.GetPixel(3, 3).R && pixels.GetPixel(11, 3).R > pixels.GetPixel(11, 3).G &&
                    pixels.GetPixel(27, 27).B == System.Drawing.Color.Goldenrod.B, "tray green red overflow");
                Test(icon.Text.Contains("PID") && icon.Text.Contains("3") && icon.Text.Length <= 127, "tray tooltip");
            });
            await Link.Call(new("stop", rows[0].Item.Id));
            await Task.Delay(300);
            control.Invoke(() =>
            {
                using var pixels = icon.Icon!.ToBitmap();
                Test(pixels.GetPixel(3, 3).G == pixels.GetPixel(3, 3).R, "tray stopped");
                icon.ContextMenuStrip!.Items[2].PerformClick();
            });
            Test(thread.Join(5000), "tray exit");
        }
        finally
        {
            if (thread.IsAlive)
                try
                {
                    await Link.Call(new("quit"));
                }
                catch { }
        }
    }
}

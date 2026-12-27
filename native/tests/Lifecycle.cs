using Panel;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Globalization;

static class Lifecycle
{
    [DllImport("user32")] static extern bool ShowWindowAsync(nint h, int how);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, int flags);
    static async Task Until(Func<bool> test, int ms = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (!test())
        {
            if (sw.ElapsedMilliseconds > ms)
                throw new TimeoutException();
            await Task.Delay(50);
        }
    }
    public static async Task Check(string binary, string output)
    {
        string path = Path.GetFullPath(binary);
        Environment.SetEnvironmentVariable("CP_OFFLINE", "1");
        var store = new Store();
        store.Load();
        store.Change(new("add", Item: new(Name: "存活检查", Command: "ping.exe -t 127.0.0.1", Engine: "cmd")));
        string id = store.Items[0].Id;
        Process Launch(string args) => Process.Start(new ProcessStartInfo(path, args) { WindowStyle = ProcessWindowStyle.Hidden })!;
        using var manager = Launch("--background");
        Process? ui = null;
        Process? FindUi()
        {
            foreach (var win in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
            {
                if (win.Id != manager.Id && win.MainWindowHandle != 0 && win.MainModule?.FileName == path)
                    return win;
                win.Dispose();
            }
            return null;
        }
        using var csv = new StreamWriter(output, false, Encoding.UTF8) { AutoFlush = true };
        csv.WriteLine("utc,open,ui_id,dpi,task_id,private,ws,handles,cpu_ms");
        try
        {
            await Link.Call(new("start", id));
            int root = (await Link.Call(new("list"))).Rows!.Single().Pid;
            using var cmd = Process.GetProcessById(root);
            for (int i = 1; i <= 52; i++)
            {
                if (i == 1 || i == 52)
                {
                    using var duplicate = Launch("");
                    if (!duplicate.WaitForExit(5000))
                        throw new Exception("single instance");
                }
                else
                    await Link.Call(new("show"));
                await Until(() => (ui = FindUi()) != null);
                var win = ui!;
                _ = win.Handle;
                nint hwnd = win.MainWindowHandle;
                uint dpi = GetDpiForWindow(hwnd);
                if (i == 1)
                {
                    ShowWindowAsync(hwnd, 6);
                    await Until(() => IsIconic(hwnd));
                    await Link.Call(new("show"));
                    await Until(() => !IsIconic(hwnd));
                    Console.WriteLine("PASS wake minimized, DPI " + dpi);
                }
                if (!SetWindowPos(hwnd, 0, 0, 0, i % 2 == 0 ? 810 : 1210, i % 2 == 0 ? 620 : 810, 22))
                    throw new Exception("resize");
                await Task.Delay(325);
                if (i == 51)
                    win.Kill();
                else if (!win.CloseMainWindow())
                    throw new Exception("close rejected");
                if (!win.WaitForExit(6000))
                    throw new Exception("UI did not exit");
                if (i != 51 && win.ExitCode != 0)
                    throw new Exception("UI exit code " + win.ExitCode);
                var row = (await Link.Call(new("list"))).Rows!.Single();
                if (!row.Running || row.Pid != root || cmd.HasExited)
                    throw new Exception("task interrupted");
                manager.Refresh();
                csv.WriteLine(FormattableString.Invariant($"{DateTime.UtcNow:o},{i},{win.Id},{dpi},{root},{manager.PrivateMemorySize64},{manager.WorkingSet64},{manager.HandleCount},{manager.TotalProcessorTime.TotalMilliseconds}"));
                if (i % 10 == 0 || i > 50)
                    Console.WriteLine($"PASS UI {i}, PID unchanged, handles {manager.HandleCount}");
                win.Dispose();
                ui = null;
            }
            try
            {
                await Link.Call(new("quit"));
            }
            catch (IOException) { }
            if (!manager.WaitForExit(5000) || !cmd.WaitForExit(5000))
                throw new Exception("normal shutdown");
            Console.WriteLine("PASS shutdown");
            using var crash = Launch("--background");
            try
            {
                await Link.Call(new("start", id));
                int child = (await Link.Call(new("list"))).Rows!.Single().Pid;
                using var shell = Process.GetProcessById(child);
                await Task.Delay(1000);
                crash.Kill();
                crash.WaitForExit();
                if (!shell.WaitForExit(5000))
                    throw new Exception("orphan");
                Console.WriteLine("PASS manager crash");
            }
            finally { if (!crash.HasExited) crash.Kill(); }
        }
        finally
        {
            if (ui != null && !ui.HasExited)
                ui.CloseMainWindow();
            if (!manager.HasExited)
                manager.Kill();
        }
    }
}

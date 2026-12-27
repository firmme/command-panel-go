using System.Drawing;
namespace Panel;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (NativeCli.IsCommand(args))
        {
            Environment.ExitCode = NativeCli.Run(args);
            return;
        }
        try
        {
            if (args.Contains("--ui"))
            {
                using var uiMutex = new Mutex(true, Link.Key + ".window", out bool unique);
                if (unique)
                    MainWindow.Run();
                return;
            }
            if (args.Contains("--replace"))
            {
                Updates.Replace(args);
                return;
            }
            using var gate = new Mutex(true, Link.Key, out bool first);
            if (!first)
            {
                Link.Call(new("show")).GetAwaiter().GetResult();
                return;
            }
            if (Link.Live && Process.GetProcessesByName("command-panel").Any(p => { using (p) { if (p.Id == Environment.ProcessId) return false; try { return !string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase); } catch { return true; } } }))
                throw new IOException("请先退出旧版命令面板。");
            Environment.SetEnvironmentVariable("PYTHONUNBUFFERED", "1");
            using var host = new Host();
            host.Run(args);
        }
        catch (Exception e)
        {
            if (args.Contains("--resume"))
                Environment.ExitCode = 1;
            else
                Forms.MessageBox.Show(e is IOException ? e.Message : "请检查配置格式、DPAPI 用户和文件权限。已保留原配置。", "命令面板启动失败");
        }
    }
}
sealed class Host : IDisposable
{
    readonly Store store = new();
    readonly Forms.NotifyIcon icon = new() { Text = "命令面板" };
    readonly Forms.Control dispatch = new();
    readonly CancellationTokenSource life = new();
    readonly Dictionary<string, Execution> tasks = new();
    readonly SemaphoreSlim gate = new(1);
    readonly Updates updates = new();
    Task<Release?>? automatic;
    int delivered;
    readonly Forms.Timer tooltip = new() { Interval = 10000 };
    Process? ui;
    bool quitting;
    long version = 1;
    TaskCompletionSource signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Row[] latest = [];
    [DllImport("user32")] static extern bool DestroyIcon(nint h);
    [DllImport("user32")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32")] static extern bool IsIconic(nint h);
    [DllImport("user32")] static extern bool ShowWindowAsync(nint h, int cmd);
    void Post(Action a)
    {
        if (!life.IsCancellationRequested)
            try
            {
                dispatch.BeginInvoke(a);
            }
            catch (InvalidOperationException) { }
    }
    void Warn(string message) => Post(() => icon.ShowBalloonTip(4000, "命令面板", message, Forms.ToolTipIcon.Warning));
    public void Run(string[] args)
    {
        if (Link.Live)
        {
            store.Load(AppContext.BaseDirectory, Environment.CurrentDirectory);
            store.AdoptStartup();
        }
        else
            store.Load();
        dispatch.CreateControl();
        var menu = icon.ContextMenuStrip = new() { Font = new Font("Microsoft YaHei UI", 9F) };
        menu.Items.Add("打开面板", null, (_, _) => Show());
        menu.Items.Add("-");
        menu.Items.Add("退出程序", null, async (_, _) =>
        {
            try
            {
                await Task.Run(() => Handle(new("quit")));
            }
            catch (Exception e) { Forms.MessageBox.Show(e.Message, "退出失败"); }
        });
        icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) Show(); };
        tooltip.Tick += (_, _) => Tip();
        Render(Rows());
        icon.Visible = true;
        _ = Task.Run(Serve);
        if (Environment.GetEnvironmentVariable("CP_OFFLINE") != "1")
            automatic = Task.Run(async () =>
            {
                try
                {
                    return await updates.Check(false, life.Token);
                }
                catch { return null; }
            });
        if (File.Exists(Path.Combine(Link.Home, "rollback.txt")))
            Warn("上次更新失败，已恢复旧版本。");
        if (!args.Contains("--background"))
            Show();
        _ = Task.Run(() => Auto(args));
        Forms.Application.Run();
    }
    async Task Auto(string[] args)
    {
        var ct = life.Token;
        try
        {
            int index = Array.IndexOf(args, "--resume");
            string[]? resume = index < 0 ? null : Disk.Read<string[]>(args[index + 1], []);
            if (resume != null)
            {
                // The helper confirms the new instance is responsive before any task resumes.
                var path = args[index + 1];
                Disk.Atomic(path + ".ready", [1]);
                for (int i = 0; i < 300 && !File.Exists(path + ".go"); i++)
                    await Task.Delay(100, ct);
                if (!File.Exists(path + ".go"))
                {
                    Warn("未收到更新确认，已暂停恢复任务");
                    return;
                }
                _ = Updates.Cleanup(path, ct);
            }
            else
                await Task.Delay(5000, ct);
            foreach (var e in store.Items.Where(x => !x.Archived && (resume?.Contains(x.Id) ?? x.AutoStart)))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await Handle(new("auto", e.Id, Revision: resume == null ? 0 : 1));
                }
                catch (Exception ex) { Warn(ex.Message); }
                if (resume == null)
                    await Task.Delay(2000, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { Warn("无法恢复任务。请检查更新记录和配置。"); }
    }
    void Show()
    {
        try
        {
            ActivateUi();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Warn("无法打开界面，请稍后重试。后台任务仍在运行。");
        }
    }
    void ActivateUi()
    {
        if (quitting)
            return;
        if (ui is { HasExited: false })
        {
            ui.Refresh();
            if (ui.MainWindowHandle != 0)
            {
                if (IsIconic(ui.MainWindowHandle))
                    ShowWindowAsync(ui.MainWindowHandle, 9);
                SetForegroundWindow(ui.MainWindowHandle);
            }
            return;
        }
        ui?.Dispose();
        ui = Process.Start(Environment.ProcessPath!, "--ui --parent " + Environment.ProcessId + (Link.Live ? " --live" : ""));
    }
    void Tip()
    {
        string s = string.Join("\n", latest.Select(x => x.Item.Title() + "  " + x.Status()));
        icon.Text = s == "" ? "命令面板 · 暂无命令" : s[..Math.Min(127, s.Length)];
    }
    void Render(Row[] rows)
    {
        latest = rows.Where(r => !r.Item.Archived).ToArray();
        tooltip.Enabled = latest.Any(x => x.Running);
        Tip();
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(36, 40, 48));
        int n = Math.Clamp((int)Math.Ceiling(Math.Sqrt(latest.Length)), 1, 4);
        int size = 32 / n;
        for (int i = 0; i < Math.Min(16, latest.Length); i++)
        {
            var x = latest[i];
            var color = i == 15 && latest.Length > 16 ? Brushes.Goldenrod : x.Running ? Brushes.MediumSeaGreen :
                x.Stopped || x.Start == null ? Brushes.Gray : x.Code == 0 ? Brushes.White : Brushes.Tomato;
            g.FillRectangle(color, i % n * size + 1, i / n * size + 1, size - 2, size - 2);
        }
        var h = bitmap.GetHicon();
        using var borrowed = Icon.FromHandle(h);
        var old = icon.Icon;
        icon.Icon = (Icon)borrowed.Clone();
        DestroyIcon(h);
        old?.Dispose();
    }
    async Task Serve()
    {
        using var slots = new SemaphoreSlim(12);
        while (!life.IsCancellationRequested)
        {
            await slots.WaitAsync(life.Token);
            try
            {
                var p = new NamedPipeServerStream(Link.Key, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try
                {
                    await p.WaitForConnectionAsync(life.Token);
                }
                catch { p.Dispose(); throw; }
                _ = Task.Run(() => Client(p, slots));
            }
            catch (IOException) { slots.Release(); await Task.Delay(100, life.Token); }
        }
    }
    async Task Client(NamedPipeServerStream p, SemaphoreSlim slots)
    {
        using (p)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token))
        {
            try
            {
                timeout.CancelAfter(5000);
                var q = await Link.Receive<Request>(p, timeout.Token);
                timeout.CancelAfter(q.Op == "watch" ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(6));
                Reply result;
                try
                {
                    if (q.Op == "watch")
                    {
                        await gate.WaitAsync(timeout.Token);
                        var changed = q.Revision == version ? signal.Task : Task.CompletedTask;
                        gate.Release();
                        var closed = p.ReadAsync(new byte[1], timeout.Token).AsTask();
                        if (await Task.WhenAny(changed, closed) == closed)
                            return;
                        result = new();
                    }
                    else
                        result = await Handle(q);
                }
                catch (Exception e) { result = new(e is IOException or System.ComponentModel.Win32Exception ? e.Message : "操作失败，请检查参数、权限或配置。"); }
                await Link.Send(p, result, timeout.Token);
            }
            catch (Exception) when (!p.IsConnected || timeout.IsCancellationRequested) { }
            catch (Exception e) when (e is IOException or JsonException) { }
            finally { if (!life.IsCancellationRequested) slots.Release(); }
        }
    }
    Row[] Rows() => store.Items.Select(e => tasks.TryGetValue(e.Id, out var t) ? t.State with { Item = e } : new Row(e)).ToArray();
    void Changed()
    {
        version++;
        signal.TrySetResult();
        signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var rows = Rows();
        Post(() => Render(rows));
    }
    async Task Ended(Row row)
    {
        await gate.WaitAsync();
        try
        {
            Changed();
            if (!row.Stopped && row.Code != 0)
            {
                Warn(row.Item.Title() + " 退出码 " + row.Code);
                if (store.Pref.Sound)
                    System.Media.SystemSounds.Hand.Play();
            }
        }
        finally { gate.Release(); }
    }
    async Task StopAll(string? package = null)
    {
        quitting = true;
        var running = tasks.Where(x => x.Value.State.Running).Select(x => x.Key).ToArray();
        try
        {
            await Task.WhenAll(tasks.Values.Select(t => t.Stop()));
            if (package != null)
            {
                try
                {
                    updates.Launch(package, running, ui);
                }
                catch
                {
                    foreach (var id in running)
                    {
                        try
                        {
                            tasks[id] = new Execution(store.Find(id), r => _ = Ended(r));
                        }
                        catch { Warn("恢复命令失败，请手动重试"); }
                    }
                    Changed();
                    throw new IOException("更新助手启动失败，已尝试恢复运行中的命令");
                }
            }
            Post(() =>
            {
                if (ui is { HasExited: false })
                {
                    try
                    {
                        if (!ui.CloseMainWindow() || !ui.WaitForExit(2000))
                            ui.Kill();
                    }
                    catch (InvalidOperationException) { }
                }
                Forms.Application.ExitThread();
            });
        }
        catch { quitting = false; throw; }
    }
    public async Task<Reply> Handle(Request q)
    {
        if (q.Op == "check")
        {
            if (q.Id == "manual")
                return new(Update: await updates.Check(true, life.Token));
            var release = automatic == null ? null : await automatic;
            return new(Update: Interlocked.Exchange(ref delivered, 1) == 0 ? release : null);
        }
        if (q.Op == "ignore")
        {
            updates.Ignore(q.Id);
            return new();
        }
        string? package = q.Op == "install" ? await updates.Download(q.Id, life.Token) : null;
        await gate.WaitAsync(life.Token);
        try
        {
            if (quitting)
                throw new IOException("程序正在退出");
            tasks.TryGetValue(q.Id, out var run);
            switch (q.Op)
            {
                case "cli-add":
                case "cli-edit":
                    var existing = q.Op == "cli-add" ? new Entry() : store.Find(q.Id);
                    var patched = AgentCli.Patch(existing, q.Patch);
                    var changedId = store.Change(new(q.Op == "cli-add" ? "add" : "edit", q.Id, patched));
                    Changed();
                    return new(CommandId: changedId);
                case "cli-logs":
                    var entry = store.Find(q.Id);
                    var file = Disk.Log(entry.Id);
                    return new(LogText: File.Exists(file) ? new Mask(entry).Apply(Chunk.Read(file, -1, 0).Text, true) : "");
                case "show":
                    Post(Show);
                    return new();
                case "list":
                    return new(null, Rows(), version, store.Pref, File.Exists(store.Startup));
                case "quit":
                case "install":
                    await StopAll(package);
                    return new();
                case "auto":
                case "start":
                    var e = store.Find(q.Id);
                    if (q.Op == "auto" && (run != null || e.Archived || (!e.AutoStart && q.Revision == 0)))
                        return new();
                    if (run?.State.Running == true || e.Archived)
                        throw new IOException("命令已运行或已归档");
                    tasks[e.Id] = new Execution(e, r => _ = Ended(r), () => Warn(e.Title() + " 日志写入失败，请检查磁盘空间和文件占用"));
                    break;
                case "restart":
                    var restartEntry = store.Find(q.Id);
                    if (restartEntry.Archived) throw new IOException("命令已归档");
                    if (run != null) await run.Stop();
                    tasks[q.Id] = new Execution(restartEntry, r => _ = Ended(r), () => Warn(restartEntry.Title() + " 日志写入失败，请检查磁盘空间和文件占用"));
                    break;
                case "stop":
                    store.Find(q.Id);
                    if (run != null)
                        await run.Stop();
                    break;
                case "clear":
                    store.Find(q.Id);
                    if (run?.State.Running == true)
                        throw new IOException("运行期间不能清空日志");
                    Disk.Atomic(Disk.Log(q.Id), []);
                    break;
                case "startup":
                    store.SetStartup(!File.Exists(store.Startup));
                    break;
                case "sound":
                    store.Preference(store.Pref with
                    {
                        Sound = !store.Pref.Sound
                    });
                    if (store.Pref.Sound)
                        System.Media.SystemSounds.Asterisk.Play();
                    break;
                case "theme":
                    store.Preference(store.Pref with
                    {
                        Theme = q.Id
                    });
                    break;
                default:
                    if (q.Op is "archive" or "delete" && run != null)
                        await run.Stop();
                    var resultId = store.Change(q);
                    if (q.Op == "delete")
                    {
                        tasks.Remove(q.Id);
                        try
                        {
                            foreach (string suffix in new[] { "", ".1", ".2" })
                                File.Delete(Disk.Log(q.Id) + suffix);
                        }
                        catch { Changed(); throw new IOException("命令已删除，但日志清理失败"); }
                    }
                    Changed();
                    return new(CommandId: resultId);
            }
            Changed();
            return new();
        }
        finally { gate.Release(); }
    }
    public void Dispose()
    {
        life.Cancel();
        tooltip.Dispose();
        icon.Visible = false;
        icon.Icon?.Dispose();
        icon.ContextMenuStrip?.Dispose();
        icon.Dispose();
        dispatch.Dispose();
        ui?.Dispose();
    }
}

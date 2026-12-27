using Panel;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Reflection;
using System.Runtime.InteropServices;
static class Engine
{
    [DllImport("kernel32", SetLastError = true)] static extern bool DuplicateHandle(nint src, nint h, nint dest, out nint dup, int access, bool inheritable, int flags);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    static void Test(bool ok, string msg)
    {
        if (!ok)
            throw new Exception("FAIL " + msg);
        Console.WriteLine("PASS " + msg);
    }
    static async Task<bool> Try(Task task)
    {
        try
        {
            await task;
            return true;
        }
        catch { return false; }
    }
    static async Task WaitUntil(Func<Task<bool>> condition, int timeout = 8000)
    {
        var timer = Stopwatch.StartNew();
        while (!await condition())
        {
            if (timer.ElapsedMilliseconds > timeout)
                throw new TimeoutException();
            await Task.Delay(50);
        }
    }
    public static async Task Tree()
    {
        string script = Path.Combine(Link.Home, "inner.ps1");
        File.WriteAllText(script, @"$p=Start-Process ping.exe -WindowStyle Hidden -ArgumentList '-t 127.0.0.1' -PassThru
[IO.File]::WriteAllText((Join-Path $pwd 'child.pid'),$p.Id.ToString())
Start-Sleep -Seconds 60");
        foreach (string shell in new[] { "powershell", "powershell5", "cmd" })
        {
            string flag = Path.Combine(Link.Home, "child.pid");
            File.Delete(flag);
            var line = shell == "cmd" ? "start \"\" /b pwsh -NoProfile -File inner.ps1" :
                "Start-Process pwsh -WindowStyle Hidden -ArgumentList '-NoProfile -File inner.ps1'";
            var item = new Entry("tree", shell, line, shell, Link.Home);
            var run = new Execution(item, _ => { });
            using var parent = Process.GetProcessById(run.State.Pid);
            await WaitUntil(() => Task.FromResult(File.Exists(flag) && parent.HasExited));
            using var bottom = Process.GetProcessById(int.Parse(File.ReadAllText(flag)));
            Test(run.State.Running && !bottom.HasExited, shell + " shell exited and grandchild alive");
            await run.Stop();
            Test(!run.State.Running && run.State.Stopped && bottom.WaitForExit(3000), shell + " entire tree stopped");
        }
    }
    public static async Task Stress()
    {
        WindowsFormsSynchronizationContext.AutoInstall = false;
        using var host = new Host();
        var store = (Store)typeof(Host).GetField("store", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        store.Load();
        var dispatch = (Control)typeof(Host).GetField("dispatch", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;

        var items = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            store.Change(new("add", Item: new Entry(Command: "ping.exe -t 127.0.0.1", Engine: "cmd")));
            items.Add(store.Items[0].Id);
        }
        var id = items[0];
        var starts = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => Try(host.Handle(new("start", id))))));
        Test(starts.Count(x => x) == 1, "16 concurrent same-ID starts");
        Test(!await Try(host.Handle(new("clear", id))), "clear refused while running");
        var tasks = (Dictionary<string, Execution>)typeof(Host).GetField("tasks", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        var job = (Job)typeof(Execution).GetField("job", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(tasks[id])!;
        var field = typeof(Job).GetField("handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = (nint)field.GetValue(job)!;
        if (!DuplicateHandle(-1, original, -1, out var query, 4, false, 0))
            throw new Exception();
        try
        {
            field.SetValue(job, query);
            foreach (var op in new[] { "archive", "delete", "quit" })
                Test(!await Try(host.Handle(new(op, id))) && !store.Find(id).Archived && tasks[id].State.Running, "stop failure blocks " + op);
        }
        finally { field.SetValue(job, original); CloseHandle(query); }
        await host.Handle(new("stop", id));
        for (int i = 0; i < 25; i++)
        {
            await host.Handle(new("start", id));
            await host.Handle(new("stop", id));
        }
        Test(tasks[id].State.Stopped, "25 quick restarts");
        await host.Handle(new("clear", id));
        Test(new FileInfo(Disk.Log(id)).Length == 0, "clear after stop");
        await Task.WhenAll(items.Select(k => host.Handle(new("start", k))));
        Test(tasks.Values.Count(t => t.State.Running) == 5, "5 parallel commands");
        await host.Handle(new("archive", id));
        Test(!tasks[id].State.Running && store.Find(id).Archived && !await Try(host.Handle(new("start", id))), "archive stops and blocks start");
        await host.Handle(new("restore", id));
        await host.Handle(new("start", id));
        await host.Handle(new("delete", id));
        Test(!tasks.ContainsKey(id) && !File.Exists(Disk.Log(id)), "delete stops and removes log");
        await host.Handle(new("stop", items[1]));
        using (var lockLog = new FileStream(Disk.Log(items[1]), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Test(!await Try(host.Handle(new("delete", items[1]))) && store.Items.All(c => c.Id != items[1]), "committed deletion reports cleanup failure");
        }
        await host.Handle(new("quit"));
        Test(!tasks.Values.Any(t => t.State.Running) && !await Try(host.Handle(new("start", items[1]))), "shutdown rejects new starts");
    }
    sealed class Bytes(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => base.ReadAsync(buffer[..1], token);
    }
    public static async Task Log()
    {
        var one = Guid.NewGuid().ToString("N") + "中文";
        var two = one + Guid.NewGuid().ToString("N");
        var entry = new Entry("logcheck", "test", "echo ok", "cmd", Variables: [Secret.From("x", one), Secret.From("y", two)]);
        var mask = new Mask(entry);
        string line = string.Concat(two.Select(c => mask.Apply(c.ToString()))) + mask.Apply(one, true);
        Test(line == "[REDACTED][REDACTED]", "longest overlap and split masking");
        foreach (var enc in new[] { Encoding.UTF8, Decode.Oem })
        {
            string result = "";
            await foreach (string str in new Decode().Read(mask.Filter(new Bytes(enc.GetBytes("+" + two + "-" + one + "+")))))
                result += str;
            Test(result == "+[REDACTED]-[REDACTED]+", "one-byte secret splits " + enc.CodePage);
        }
        var file = Disk.Log(entry.Id);
        using (var writer = new Journal(entry, "cmd"))
        {
            var payload = new string('a', 65535) + "中";
            for (int i = 0; i < 280; i++)
            {
                await writer.Write(payload + two[..10]);
                await writer.Write(two[10..]);
            }
            await writer.Write("", true);
        }
        var files = Directory.GetFiles(Path.GetDirectoryName(file)!, "logcheck.log*");
        Test(files.Length == 3 && files.All(f => new FileInfo(f).Length <= Journal.Limit && !new UTF8Encoding(false, true).GetString(File.ReadAllBytes(f)).Contains(one)), "18 MiB rotation, UTF8 boundaries and no secret");
        var chunk = Chunk.Read(file, 0, 0);
        Test(chunk.Reset && chunk.Text.Length <= 262144, "tail bounded");
        Disk.Atomic(file, [0xe4, 0xb8]);
        var piece = Chunk.Read(file, chunk.Offset, chunk.Identity);
        Test(piece.Reset && piece.Offset == 0, "partial character after reset");
        using (var f = new FileStream(file, FileMode.Append))
            f.WriteByte(0xad);
        Test(Chunk.Read(file, 0, piece.Identity).Text == "中", "incremental UTF8");
        Test(MainWindow.Find("see https://example.com/a.", 6) == "https://example.com/a" &&
             MainWindow.Find(@"\\host\share\ok.txt!", 1) == @"\\host\share\ok.txt" && MainWindow.Find(@"C:\file.txt,", 4) == @"C:\file.txt" &&
             MainWindow.Find("a/b", 1) == null, "link matching");
        var run = new Execution(new("volume", "volume", "1..80000 | ForEach-Object { [Console]::WriteLine(('line{0:D6} 输出' -f $_)) }", "powershell"), _ => { });
        await run.Finished.WaitAsync(TimeSpan.FromSeconds(40));
        var lines = File.ReadLines(Disk.Log("volume")).Where(s => s.StartsWith("line")).ToArray();
        Test(run.State.Code == 0 && lines.Length == 80000 && lines.Select((s, i) => s == $"line{i + 1:D6} 输出").All(x => x), "80,000 lines in order");
    }
}

using System.IO;
using Panel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
if (args.Contains("--ui"))
{
    var uiThread = new Thread(MainWindow.Run);
    uiThread.SetApartmentState(ApartmentState.STA);
    uiThread.Start();
    uiThread.Join();
    return;
}
if (args.Length > 0 && args[0] == "interop")
{
    Environment.SetEnvironmentVariable("CP_HOME", Environment.GetEnvironmentVariable("CP_INTEROP"));
    var cfg = new Store();
    cfg.Load();
    var entry = cfg.Items.Single();
    var v = entry.Variables!.Single();
    if (!v.Reveal().EndsWith("跨语言"))
        throw new Exception("Go decrypt");
    cfg.Change(new("edit", entry.Id, entry with
    {
        Variables = [v, Secret.From("copy", v.Reveal())]
    }));
    cfg.Change(new("archive", entry.Id));
    return;
}
var root = Path.Combine(Path.GetTempPath(), "Panel tests 中文 & O'Neil " + Guid.NewGuid());
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("CP_HOME", root);
if (args.Length > 0 && args[0] == "cycle") { await Lifecycle.Check(args[1], args[2]); return; }
if (args.Length > 0 && args[0] == "view") { await View.Check(args[1], args[2]); return; }
if (args.Length > 0 && args[0] == "backup") { Storage.Backup(); return; }
if (args.Length > 0 && args[0] == "engine") { new Store().Load(); await Engine.Tree(); await Engine.Stress(); await Engine.Log(); return; }
if (args.Length > 0 && args[0] == "update-provider") { await Updating.Provider(); return; }
if (args.Length > 0 && args[0] == "update") { await Updating.Provider(); await Updating.Replace(args[1], args[2], args[3] == "fail"); return; }
if (args.Length > 0 && args[0] == "tray") { await Tray.Check(); return; }
if (args.Length > 0 && args[0] == "online")
{
    Environment.SetEnvironmentVariable("CP_OFFLINE", null);
    using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(args[1]), "--background") { WindowStyle = ProcessWindowStyle.Hidden })!;
    try
    {
        await Link.Call(new("check"));
        var release = (await Link.Call(new("check", "manual"))).Update;
        await Task.Delay(2000);
        process.Refresh();
        Console.WriteLine($"PASS authenticated read-only check, newer release available={release != null}, manager private bytes={process.PrivateMemorySize64}");
    }
    finally
    {
        try
        {
            await Link.Call(new("quit"));
        }
        catch { }
        if (!process.WaitForExit(3000))
            process.Kill();
    }
    return;
}
if (args.Length > 0 && args[0] == "startup")
{
    var env = Path.GetFullPath(root);
    var config = new Store();
    config.Load();
    var launcher = config.Startup;
    if (!launcher.StartsWith(env + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        throw new Exception("unsafe test location");
    Environment.SetEnvironmentVariable("CP_OFFLINE", "1");
    using var manager = Process.Start(new ProcessStartInfo(Path.GetFullPath(args[1]), "--background") { WindowStyle = ProcessWindowStyle.Hidden })!;
    await Link.Call(new("startup"));
    try
    {
        await Link.Call(new("quit"));
    }
    catch (IOException) { }
    if (!manager.WaitForExit(5000))
        throw new Exception("shutdown failed");
    var script = File.ReadAllText(launcher);
    if (script.Contains("--live") || !script.Contains(Path.GetFullPath(args[1])))
        throw new Exception("wrong profile");
    using var launch = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wscript.exe"))
    {
        ArgumentList = { "//B", "//NoLogo", launcher },
        WindowStyle = ProcessWindowStyle.Hidden
    })!;
    if (!launch.WaitForExit(5000) || launch.ExitCode != 0)
        throw new Exception("VBS launch failed");
    try
    {
        var check = await Link.Call(new("list"));
        if (!check.Startup || check.Rows!.Length != 0)
            throw new Exception("isolation failure");
        await Link.Call(new("startup"));
        if (File.Exists(launcher))
            throw new Exception("remove failed");
        Console.WriteLine("PASS isolated VBS launches background and uninstalls");
    }
    finally
    {
        try
        {
            await Link.Call(new("quit"));
        }
        catch (IOException) { }
    }
    return;
}
Storage.Run();
var store = new Store();
store.Load();
void Test(bool ok, string message)
{
    if (!ok)
        throw new Exception("FAIL " + message);
    Console.WriteLine("PASS " + message);
}
async Task<(Row, string)> Execute(Entry e)
{
    var run = new Execution(e, _ => { });
    await run.Finished.WaitAsync(TimeSpan.FromSeconds(12));
    return (run.State, File.ReadAllText(Disk.Log(e.Id)));
}
foreach (var engine in new[] { "cmd", "powershell5", "powershell", "" })
{
    var label = engine == "" ? "default" : engine;
    var name = Path.Combine(root, engine == "cmd" ? "测试.cmd" : "测试.ps1");
    File.WriteAllText(name, engine == "cmd" ? "@echo picked-ok\r\n" : "Write-Output 'picked-ok'", new UTF8Encoding(false));
    var script = engine == "cmd" ? "\"" + name + "\"" : "& '" + name.Replace("'", "''") + "'";
    var c = new Entry("check" + label, label, script, engine, root);
    var (s, t) = await Execute(c);
    Test(s.Code == 0 && t.Contains("picked-ok"), label + " quoted path");
    var v = Secret.From("key", Guid.NewGuid().ToString("N"));
    var token = "$" + "{key}";
    (s, t) = await Execute(c with
    {
        Command = engine == "cmd" ? "echo 中文输出 " + token + " & echo stderr-ok 1>&2 & exit /b 7" : "Write-Output \"中文输出 " + token + "\"; [Console]::Error.WriteLine('stderr-ok'); exit 7",
        Variables = [v]
    });
    Test(s.Code == 7 && t.Contains("中文输出 [REDACTED]") && !t.Contains(v.Reveal()) && t.Contains("stderr-ok"), label + " UTF8 stdout stderr redaction exit");
    var job = new Execution(c with
    {
        Command = "ping.exe -t 127.0.0.1"
    }, _ => { });
    await Task.Delay(1300);
    Test(job.State.Running, label + " long");
    await job.Stop();
    Test(job.State.Stopped && !job.State.Running, label + " stop");
}
Console.WriteLine("done");

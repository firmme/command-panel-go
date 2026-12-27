using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace Panel;

sealed class Updates
{
    static readonly string settings = Path.Combine(Link.Home, "update-settings.json");
    public static readonly string Current = typeof(Program).Assembly.GetName().Version!.ToString(3);
    const string Api = "https://api.github.com/repos/firmme/command-panel-go/releases";
    readonly HttpClient http;
    readonly SemaphoreSlim busy = new(1);
    Release? offered;
    public Updates(HttpMessageHandler? handler = null)
    {
        http = handler == null ? new() : new(handler);
        http.Timeout = TimeSpan.FromMinutes(5);
    }
    static async Task<string?> Token(CancellationToken ct)
    {
        var token = Environment.GetEnvironmentVariable("GH_TOKEN")?.Trim();
        if (!string.IsNullOrEmpty(token))
            return token;
        var gh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(Path.IsPathFullyQualified)
            .Select(d => Path.Combine(d, "gh.exe")).FirstOrDefault(File.Exists);
        if (gh == null)
            return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(3000);
        using var p = new Process { StartInfo = new(gh, "auth token --hostname github.com") { RedirectStandardOutput = true, CreateNoWindow = true } };
        try
        {
            p.Start();
            var s = await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0 ? s.Trim() : null;
        }
        catch { try { p.Kill(true); } catch { } return null; }
    }
    async Task<HttpResponseMessage> Get(string suffix, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Api + suffix);
        req.Headers.UserAgent.ParseAdd("command-panel-updater/" + Current);
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        req.Headers.Accept.Add(new(suffix[0] == '/' ? "application/octet-stream" : "application/vnd.github+json"));
        var token = await Token(ct);
        if (!string.IsNullOrEmpty(token))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var r = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)r.StatusCode == 200)
            return r;
        r.Dispose();
        throw new IOException($"GitHub HTTP {(int)r.StatusCode}，私有仓库需 gh auth login 或 GH_TOKEN");
    }
    static Version? Stable(string tag)
    {
        var s = tag.TrimStart('v').Split('+')[0];
        return Regex.IsMatch(s, @"^(0|[1-9]\d*)(\.(0|[1-9]\d*)){0,2}$") &&
            Version.TryParse(string.Join(".", s.Split('.').Concat(["0", "0"]).Take(3)), out var v) ? v : null;
    }
    public static bool HasDesktopRuntime()
    {
        // Apphost honors an explicit architecture-specific DOTNET_ROOT first.
        string? configured = Environment.GetEnvironmentVariable(
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "DOTNET_ROOT_ARM64" : "DOTNET_ROOT_X64");
        configured = string.IsNullOrWhiteSpace(configured) ? Environment.GetEnvironmentVariable("DOTNET_ROOT") : configured;
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(configured)) roots.Add(configured);
        else
        {
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"));
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\" + (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64"));
                if (key?.GetValue("InstallLocation") is string p) roots.Add(p);
            }
            catch (System.Security.SecurityException) { }
        }
        foreach (var root in roots)
        {
            try
            {
                var desktop = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
                var core = Path.Combine(root, "shared", "Microsoft.NETCore.App");
                var fxr = Path.Combine(root, "host", "fxr");
                if (!Directory.Exists(desktop) || !Directory.Exists(core) || !Directory.Exists(fxr)) continue;
                bool Stable10(string dir) => Version.TryParse(Path.GetFileName(dir), out var v) && v.Major == 10;
                if (Directory.EnumerateDirectories(desktop).Any(d => Stable10(d) && File.Exists(Path.Combine(d,"PresentationFramework.dll"))
                    && File.Exists(Path.Combine(core,Path.GetFileName(d),"coreclr.dll")))
                    && Directory.EnumerateDirectories(fxr).Any(d => Stable10(d) && File.Exists(Path.Combine(d,"hostfxr.dll")))) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return false;
    }
    public static Release? Select(JsonArray releases, string current, string ignored, bool manual, bool preferSlim = false)
    {
        var best = releases.Where(r => r != null && r["draft"]?.GetValue<bool>() != true && r["prerelease"]?.GetValue<bool>() != true)
            .Select(r => (r, tag: ((string?)r!["tag_name"] ?? "").TrimStart('v')))
            .Where(x => Stable(x.tag) > Stable(current)).OrderByDescending(x => Stable(x.tag)).FirstOrDefault();
        if (best.r == null)
            return null;
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "amd64",
            Architecture.Arm64 => "arm64",
            _ => "386"
        };
        var assets = best.r["assets"]?.AsArray();
        var slim = preferSlim ? assets?.FirstOrDefault(a => (string?)a?["name"] == $"command-panel-windows-{arch}-slim.exe") : null;
        var a = slim ?? assets?.FirstOrDefault(a => (string?)a?["name"] == $"command-panel-windows-{arch}.exe")
            ?? throw new IOException("发布中缺少当前架构的更新文件");
        string digest = (string?)a["digest"] ?? "";
        long size = (long?)a["size"] ?? 0, id = (long?)a["id"] ?? 0;
        if (id <= 0 || size is <= 0 or > 209715200 || !Regex.IsMatch(digest, @"^sha256:[a-fA-F0-9]{64}\z"))
            throw new IOException("更新大小或 SHA-256 无效");
        if (!manual && best.tag == ignored)
            return null;
        return new(best.tag, (string?)best.r["body"] ?? "", id, size, digest[7..], best.tag == ignored, slim != null);
    }
    public async Task<Release?> Check(bool manual, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(20000);
        await busy.WaitAsync(timeout.Token);
        try
        {
            using var r = await Get("?per_page=100", timeout.Token);
            await r.Content.LoadIntoBufferAsync(4 << 20, timeout.Token);
            var list = JsonNode.Parse(await r.Content.ReadAsByteArrayAsync(timeout.Token))!.AsArray();
            string ignored = (string?)Disk.Read(settings, new JsonObject())["ignoredVersion"] ?? "";
            var next = Select(list, Current, ignored, manual, HasDesktopRuntime());
            if (next != null)
                offered = next;
            return next;
        }
        catch (Exception e) when (e is not IOException) { throw new IOException("无法读取 GitHub 发布信息，请检查网络、认证和更新设置"); }
        finally { busy.Release(); }
    }
    public void Ignore(string version)
    {
        if (Stable(version) == null)
            throw new IOException("版本无效");
        var prefs = Disk.Read(settings, new JsonObject());
        prefs["ignoredVersion"] = version.TrimStart('v');
        Disk.Save(settings, prefs);
    }
    public static async Task Verify(Stream source, Stream dest, Release info, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long count = 0;
        int n;
        while ((n = await source.ReadAsync(buffer, ct)) > 0)
        {
            if ((count += n) > info.Size)
                throw new IOException("下载超出发布大小");
            hash.AppendData(buffer, 0, n);
            await dest.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        if (count != info.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(info.Hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("下载大小或 SHA-256 不匹配");
    }
    public async Task<string> Download(string version, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        if (!await busy.WaitAsync(0, ct))
            throw new IOException("正在更新");
        string path = Environment.ProcessPath + "." + Guid.NewGuid().ToString("N") + ".new.exe";
        try
        {
            var update = offered;
            if (update == null || update.Version != version)
                throw new IOException("请重新检查更新");
            if (update.Slim && !HasDesktopRuntime()) throw new IOException("缺少 .NET 10 Desktop Runtime，请安装依赖后重新检查更新");
            using var r = await Get("/assets/" + update.Id, timeout.Token);
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await Verify(await r.Content.ReadAsStreamAsync(timeout.Token), f, update, timeout.Token);
                f.Flush(true);
            }
            var meta = FileVersionInfo.GetVersionInfo(path);
            if (meta.ProductName != "CommandPanel.Native" || Stable(meta.ProductVersion ?? "") != Stable(version))
                throw new IOException("该发布不是匹配的原生版本，已保留当前程序");
            return path;
        }
        catch { File.Delete(path); throw; }
        finally { busy.Release(); }
    }
    // A separate copy of this single-file executable survives replacement of the main binary.
    public void Launch(string package, string[] ids, Process? ui)
    {
        using var locked = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (offered == null || !Convert.ToHexString(SHA256.HashData(locked)).Equals(offered.Hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException("更新文件已变化");
        string helper = package + ".helper.exe";
        File.Copy(Environment.ProcessPath!, helper);
        Disk.Save(package + ".resume", ids);
        using var proc = Process.Start(new ProcessStartInfo(helper)
        {
            ArgumentList = { "--replace", Environment.ProcessId.ToString(), (ui is { HasExited: false } ? ui.Id : 0).ToString(), Environment.ProcessPath!, package, Link.Live ? "--live" : "--preview", offered.Hash }
        });
    }
    public static async Task Cleanup(string resume, CancellationToken ct)
    {
        string prefix = Environment.ProcessPath + ".";
        if (!resume.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(resume) != Path.GetDirectoryName(Environment.ProcessPath) ||
            !Regex.IsMatch(resume[prefix.Length..], @"^[0-9a-f]{32}\.new\.exe\.resume$"))
            return;
        var package = resume[..^7];
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(2000, ct);
            try
            {
                foreach (string suffix in new[] { ".helper.exe", ".bak", ".resume.ready", ".resume.go", ".resume", "" })
                    File.Delete(package + suffix);
                return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { return; }
        }
    }
    static void WaitFor(string id)
    {
        if (id == "0")
            return;
        try
        {
            using var p = Process.GetProcessById(int.Parse(id));
            if (!p.WaitForExit(15000))
                throw new IOException("进程没有退出");
        }
        catch (ArgumentException) { }
    }
    public static void Replace(string[] args)
    {
        string target = args[3], package = args[4], resume = package + ".resume", backup = package + ".bak";
        if (!String.Equals(Environment.ProcessPath, package + ".helper.exe", StringComparison.OrdinalIgnoreCase) ||
            !package.StartsWith(target + ".", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(package) != Path.GetDirectoryName(target))
            throw new IOException("无效的更新路径");
        WaitFor(args[1]);
        Process Restart() => Process.Start(new ProcessStartInfo(target) { ArgumentList = { args[5], "--resume", resume } })!;
        Process? next = null;
        try
        {
            WaitFor(args[2]);
            using (var locked = File.Open(package, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (!Convert.ToHexString(SHA256.HashData(locked)).Equals(args[6], StringComparison.OrdinalIgnoreCase))
                    throw new IOException("更新文件校验失败");
            }
            File.Replace(package, target, backup);
            using (var verify = File.OpenRead(target))
            {
                if (!Convert.ToHexString(SHA256.HashData(verify)).Equals(args[6], StringComparison.OrdinalIgnoreCase))
                    throw new IOException("替换后摘要校验失败");
            }
            next = Restart();
            for (int i = 0; i < 200 && !next.HasExited; i++)
            {
                if (File.Exists(resume + ".ready"))
                {
                    using var limit = new CancellationTokenSource(4000);
                    Link.Call(new("list")).WaitAsync(limit.Token).GetAwaiter().GetResult();
                    Disk.Atomic(resume + ".go", [1]);
                    try
                    {
                        File.Delete(Path.Combine(Link.Home, "rollback.txt"));
                    }
                    catch (IOException) { }
                    return;
                }
                Thread.Sleep(100);
            }
            throw new IOException("新版未能启动");
        }
        catch (Exception error)
        {
            if (next is { HasExited: false })
            {
                next.Kill(true);
                next.WaitForExit();
            }
            if (File.Exists(backup))
                File.Replace(backup, target, null);
            File.Delete(resume + ".ready");
            Disk.Atomic(resume + ".go", [1]);
            Restart().Dispose();
            Disk.Atomic(Path.Combine(Link.Home, "rollback.txt"), Encoding.UTF8.GetBytes(Store.Now() + " 更新失败，已恢复原版本 " + error.GetType().Name + " " + error.HResult));
        }
        finally { next?.Dispose(); }
    }
}

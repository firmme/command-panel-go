global using System;
global using System.IO;
global using System.Linq;
global using System.Diagnostics;
global using System.Threading;
global using System.Threading.Tasks;
global using System.Collections.Generic;
global using System.Text;
global using System.Text.Json;
global using System.Security.Cryptography;
global using System.IO.Pipes;
global using System.Runtime.InteropServices;
global using Forms = System.Windows.Forms;

namespace Panel;

record Secret(string Name, string ProtectedValue = "")
{
    public static Secret From(string name, string value) => new(name, value == "" ? "" : Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)));
    public string Reveal() => ProtectedValue == "" ? "" : Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(ProtectedValue), null, DataProtectionScope.CurrentUser));
}
record Entry(string Id = "", string Name = "", string Command = "", string Engine = "", string Cwd = "", bool AutoStart = false,
    int Order = 0, string Note = "", Secret[]? Variables = null, bool Archived = false, string ArchivedAt = "",
    string CreatedAt = "0001-01-01T00:00:00Z", string UpdatedAt = "0001-01-01T00:00:00Z")
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra
    {
        get; init;
    }
    public string Title() => Name.Length > 0 ? Name : Command.Trim().Split(' ', '\t')[0];
    public string DirectoryPath() => Cwd == "" ? AppContext.BaseDirectory : Path.GetFullPath(Cwd);
    public static readonly System.Text.RegularExpressions.Regex Tokens = new(@"[$]\{([^}$\s{]+)\}");
    public string Expand() => Tokens.Replace(Command, m => (Variables ?? []).FirstOrDefault(v => v.Name == m.Groups[1].Value)?.Reveal() ?? m.Value);
}
record Catalog(Entry[] Commands)
{
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra
    {
        get; init;
    }
}
record Request(string Op, string Id = "", Entry? Item = null, string[]? Ids = null, long Revision = 0, JsonElement? Patch = null);
record Row(Entry Item, int Pid = 0, DateTimeOffset? Start = null, DateTimeOffset? End = null, int Code = 0, bool Stopped = false)
{
    public bool Running => Start != null && End == null;
    public string Status()
    {
        if (Start == null)
            return "未运行";
        var d = (End ?? DateTimeOffset.Now) - Start.Value;
        var age = d.TotalHours >= 1 ? $"{(int)d.TotalHours}h{d.Minutes}m" : d.TotalMinutes >= 1 ? $"{d.Minutes}m{d.Seconds}s" : $"{d.Seconds}s";
        return (Running ? $"PID {Pid}" : Stopped ? "已停止" : Code == 0 ? "已完成" : "退出码 " + Code) + "  " + age;
    }
}
record Preferences(string Theme = "System", bool Sound = true);
record Release(string Version, string Notes, long Id, long Size, string Hash, bool Ignored = false, bool Slim = false);
record Reply(string? Error = null, Row[]? Rows = null, long Revision = 0, Preferences? Settings = null, bool Startup = false, Release? Update = null, string? CommandId = null, string? LogText = null);
static class Link
{
    public static readonly bool Live = Environment.GetCommandLineArgs().Contains("--live") || (Environment.GetEnvironmentVariable("CP_HOME") is null && !Environment.GetCommandLineArgs().Contains("--preview"));
    public static readonly string Home = Live ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CommandPanel") : Path.GetFullPath(Environment.GetEnvironmentVariable("CP_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CommandPanel.NativePreview"));
    public static readonly string Key = "CommandPanel." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Home.ToUpperInvariant())))[..24];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { RespectNullableAnnotations = true, AllowDuplicateProperties = false };
    public static string LogSignal(string id) => Key + "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..24];
    public static async Task Send<T>(Stream s, T item, CancellationToken ct)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(item, Json);
        if (data.Length > 8 * 1024 * 1024)
            throw new IOException("数据过大");
        await s.WriteAsync(BitConverter.GetBytes(data.Length), ct);
        await s.WriteAsync(data, ct);
    }
    public static async Task<T> Receive<T>(Stream s, CancellationToken ct)
    {
        byte[] head = new byte[4];
        await s.ReadExactlyAsync(head, ct);
        int n = BitConverter.ToInt32(head);
        if (n is < 1 or > 8388608)
            throw new IOException("数据长度无效");
        byte[] data = new byte[n];
        await s.ReadExactlyAsync(data, ct);
        return JsonSerializer.Deserialize<T>(data, Json) ?? throw new IOException();
    }
    public static async Task<Reply> Call(Request q)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(q.Op == "watch" ? 1440 : q.Op == "install" ? 6 : 1));
        using var pipe = new NamedPipeClientStream(".", Key, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(3000, timeout.Token);
        await Send(pipe, q, timeout.Token);
        var r = await Receive<Reply>(pipe, timeout.Token);
        if (r.Error != null)
            throw new IOException(r.Error);
        return r;
    }
}

using System.Text.Json.Nodes;
namespace Panel;

static class Disk
{
    public static string Log(string id) => Path.Combine(Link.Home, "logs", id + ".log");
    public static void Atomic(string file, byte[] bytes, bool overwrite = true)
    {
        var temp = Path.Combine(Path.GetDirectoryName(file)!, Path.GetRandomFileName());
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                f.Write(bytes);
                f.Flush(true);
            }
            File.Move(temp, file, overwrite);
        }
        finally { File.Delete(temp); }
    }
    public static void Save<T>(string path, T value, bool overwrite = true) => Atomic(path, JsonSerializer.SerializeToUtf8Bytes(value, Link.Json), overwrite);
    public static T Read<T>(string path, T fallback)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path), Link.Json) ?? throw new InvalidDataException();
        }
        catch (FileNotFoundException) { return fallback; }
    }
}

sealed class Store
{
    readonly string file = Path.Combine(Link.Home, "commands.json");
    readonly string settings = Path.Combine(Link.Home, "native-settings.json");
    public readonly string Startup = Path.Combine(Link.Live
        ? Environment.GetFolderPath(Environment.SpecialFolder.Startup) : Path.Combine(Link.Home, "Startup"), "CommandPanelStartup.vbs");
    public Preferences Pref { get; private set; } = new();
    Catalog data = new([]);
    public Entry[] Items => data.Commands;
    public static string NewId() => "cmd-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
    public static string Now() => DateTimeOffset.Now.ToString("o");
    public static Catalog Parse(byte[] bytes, out bool rewrite)
    {
        var root = JsonNode.Parse(bytes)?.AsObject() ?? throw new InvalidDataException();
        rewrite = false;
        if (!root.TryGetPropertyValue("commands", out var list))
        {
            rewrite = true;
            return new(root.OrderBy(x => x.Key, StringComparer.Ordinal).Select((x, i) => new Entry(NewId(), x.Key,
                x.Value?.GetValue<string>() ?? throw new InvalidDataException(), Order: i, CreatedAt: Now(), UpdatedAt: Now())).ToArray());
        }
        foreach (var item in list?.AsArray() ?? throw new InvalidDataException())
        {
            if (item?["variables"] is JsonArray vars)
                foreach (var obj in vars)
                {
                    var v = obj!.AsObject();
                    if (v.Remove("value", out var plain))
                    {
                        rewrite = true;
                        if (string.IsNullOrEmpty((string?)v["protectedValue"]))
                            v["protectedValue"] = Secret.From("", (string?)plain ?? "").ProtectedValue;
                    }
                }
        }
        var cfg = root.Deserialize<Catalog>(Link.Json)!;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cfg.Commands)
        {
            if (string.IsNullOrWhiteSpace(c.Id) || c.Id is "." or ".." || c.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !seen.Add(c.Id)
                || !DateTimeOffset.TryParse(c.CreatedAt, out _) || !DateTimeOffset.TryParse(c.UpdatedAt, out _))
                throw new InvalidDataException("配置包含无效字段或重复 ID");
            foreach (var v in c.Variables ?? [])
                v.Reveal();
        }
        return cfg with
        {
            Commands = cfg.Commands.OrderBy(x => x.Order).Select((e, i) => e with { Order = i }).ToArray()
        };
    }
    public void Load(params string[] legacy)
    {
        Directory.CreateDirectory(Link.Home);
        Directory.CreateDirectory(Path.Combine(Link.Home, "logs"));
        Pref = Disk.Read(settings, new Preferences());
        try
        {
            data = Parse(File.ReadAllBytes(file), out bool migrate);
            if (migrate)
                Disk.Save(file, data);
            return;
        }
        catch (FileNotFoundException) { }
        foreach (string dir in legacy)
        {
            var source = Path.Combine(dir, "commands.json");
            if (!File.Exists(source))
                continue;
            data = Parse(File.ReadAllBytes(source), out _);
            data = data with
            {
                Commands = Items.Select(e => e with { Cwd = Path.GetFullPath(e.Cwd == "" ? "." : e.Cwd, dir) }).ToArray()
            };
            foreach (var e in Items)
                foreach (var suffix in new[] { "", ".1", ".2" })
                {
                    var from = Path.Combine(dir, "logs", e.Id + ".log" + suffix);
                    var dest = Disk.Log(e.Id) + suffix;
                    if (!File.Exists(from) || File.Exists(dest))
                        continue;
                    using var stream = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var mask = new Mask(e);
                    stream.Position = Math.Max(0, stream.Length - Journal.Limit - mask.Margin * 4L);
                    using var reader = new StreamReader(stream);
                    var b = Encoding.UTF8.GetBytes(mask.Apply(reader.ReadToEnd(), true));
                    int start = Math.Max(0, b.Length - Journal.Limit);
                    while (start < b.Length && (b[start] & 192) == 128)
                        start++;
                    Disk.Atomic(dest, b[start..], false);
                }
            var old = Path.Combine(dir, "update-settings.json");
            var next = Path.Combine(Link.Home, "update-settings.json");
            if (File.Exists(old) && !File.Exists(next))
                Disk.Save(next, Disk.Read(old, new JsonObject()), false);
            break;
        }
        Disk.Save(file, data, false);
    }
    public void Preference(Preferences p)
    {
        Disk.Save(settings, p);
        Pref = p;
    }
    // Keep the previous launcher outside the Startup folder so rollback cannot
    // accidentally run both binaries on the same sign-in.
    public void AdoptStartup()
    {
        if (!File.Exists(Startup))
            return;
        var text = File.ReadAllText(Startup);
        if (!text.StartsWith("Set WshShell = CreateObject(\"WScript.Shell\")", StringComparison.Ordinal)
            || !text.Contains("WshShell.Run Chr(34) & ", StringComparison.Ordinal)
            || text.Contains(" --live --background", StringComparison.Ordinal))
            return;
        string previous = Path.Combine(Link.Home, "startup.previous");
        if (!File.Exists(previous))
            Disk.Atomic(previous, File.ReadAllBytes(Startup), false);
        SetStartup(true);
    }
    public void SetStartup(bool install)
    {
        var dir = Path.GetDirectoryName(Startup)!;
        Directory.CreateDirectory(dir);
        if (!install)
        {
            File.Delete(Startup);
            return;
        }
        var args = Link.Live ? " --live --background" : " --background";
        string script = $"Set WshShell = CreateObject(\"WScript.Shell\")\r\nWshShell.Run Chr(34) & \"{Environment.ProcessPath}\" & Chr(34) & \"{args}\", 0, False\r\n";
        Disk.Atomic(Startup, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(script)).ToArray());
    }
    public Entry Find(string id) => Items.FirstOrDefault(x => x.Id == id) ?? throw new IOException("命令不存在");
    public string? Change(Request q)
    {
        var list = Items.ToList();
        var now = Now();
        int i = list.FindIndex(x => x.Id == q.Id); string? changedId = null;
        if (i < 0 && q.Op is not ("add" or "sort"))
            throw new IOException("命令不存在");
        switch (q.Op)
        {
            case "add":
            case "edit":
                var e = q.Item!;
                if (string.IsNullOrWhiteSpace(e.Command))
                    throw new IOException("命令不能为空");
                if (!Directory.Exists(e.DirectoryPath()))
                    throw new IOException("工作目录不存在或不是文件夹");
                foreach (var v in e.Variables ?? [])
                    v.Reveal();
                var before = q.Op == "add" ? new Entry(NewId(), CreatedAt: now) : list[i];
                var updated = before with
                {
                    Name = e.Title(),
                    Cwd = e.Cwd,
                    Command = e.Command,
                    Note = e.Note,
                    Engine = e.Engine,
                    Variables = e.Variables,
                    AutoStart = e.AutoStart,
                    UpdatedAt = now
                };
                changedId = updated.Id;
                if (q.Op == "add")
                    list.Insert(0, updated);
                else
                    list[i] = updated;
                break;
            case "duplicate":
                changedId = NewId();
                list.Insert(i + 1, list[i] with
                {
                    Id = changedId,
                    Name = list[i].Title() + " 副本",
                    Archived = false,
                    ArchivedAt = "",
                    CreatedAt = now,
                    UpdatedAt = now
                });
                break;
            case "delete":
                list.RemoveAt(i);
                break;
            case "archive":
            case "restore":
                list[i] = list[i] with
                {
                    Archived = q.Op == "archive",
                    ArchivedAt = q.Op == "archive" ? now : "",
                    UpdatedAt = now
                };
                break;
            case "sort":
                var byId = list.ToDictionary(x => x.Id);
                list = q.Ids!.Concat(list.Select(x => x.Id)).Distinct().Where(byId.ContainsKey).Select(id => byId[id]).ToList();
                break;
            default:
                throw new IOException("未知操作");
        }
        var next = data with
        {
            Commands = list.Select((e, k) => e with { Order = k }).ToArray()
        };
        Disk.Save(file, next);
        data = next;
        return changedId;
    }
}

using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Panel;
static class Storage
{
    static string Config => Path.Combine(Link.Home, "commands.json");
    static void Test(bool ok, string name)
    {
        if (!ok)
            throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    static bool Fails(Action fn)
    {
        try
        {
            fn();
            return false;
        }
        catch { return true; }
    }
    public static void Backup()
    {
        // Snapshot only in memory. Do not invoke any source commands or emit their contents.
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CommandPanel");
        var path = Path.Combine(data, "commands.json");
        byte[] bytes = File.ReadAllBytes(path);
        var protectedBackup = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        var original = Store.Parse(ProtectedData.Unprotect(protectedBackup, null, DataProtectionScope.CurrentUser), out _);
        var encoded = JsonSerializer.SerializeToUtf8Bytes(original, Link.Json);
        var roundTrip = Store.Parse(encoded, out bool rewrite);
        Test(!rewrite && encoded.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(roundTrip, Link.Json)), "backup round trip");
        int logs = 0, vars = 0;
        foreach (var e in original.Commands)
        {
            foreach (var secret in e.Variables ?? [])
            {
                var other = roundTrip.Commands.Single(x => x.Id == e.Id).Variables!.First(v => v.Name == secret.Name);
                if (other.Reveal() != secret.Reveal())
                    throw new Exception("variable mismatch");
                vars++;
            }
            foreach (string suffix in new[] { "", ".1", ".2" })
            {
                var file = Path.Combine(data, "logs", e.Id + ".log" + suffix);
                if (!File.Exists(file))
                    continue;
                var mask = new Mask(e);
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Position = Math.Max(0, stream.Length - Journal.Limit);
                using var reader = new StreamReader(stream);
                _ = mask.Apply(reader.ReadToEnd(), true);
                logs++;
            }
        }
        Test(File.ReadAllBytes(path).SequenceEqual(bytes), $"source unchanged ({original.Commands.Length} entries, {vars} encrypted variables, {logs} logs read only)");
    }
    public static void Run()
    {
        var path = Config;
        foreach (var bad in new[]{"null","[]","{","{\"commands\":null}","{\"commands\":[{\"id\":\"../invalid\"}]}",
            "{\"commands\":[{\"id\":\"a\"},{\"id\":\"A\"}]}","{\"commands\":[{\"id\":\"a\",\"variables\":[{\"name\":\"x\",\"protectedValue\":\"bad\"}]}]}"})
        {
            File.WriteAllText(path, bad);
            var cfg = new Store();
            Test(Fails(() => cfg.Load()) && File.ReadAllText(path) == bad, "reject corrupt config");
        }
        File.Delete(path);
        var old = Path.Combine(Link.Home, "legacy");
        Directory.CreateDirectory(Path.Combine(old, "logs"));
        var secret = Secret.From("s", Guid.NewGuid().ToString("N") + "中文");
        var item = new Entry("safe", "old", "echo $" + "{s}", Cwd: "relative", Variables: [secret], Archived: true, ArchivedAt: Store.Now());
        Disk.Save(Path.Combine(old, "commands.json"), new Catalog([item]));
        File.WriteAllText(Path.Combine(old, "update-settings.json"), "{\"ignoredVersion\":\"1.2.3\"}");
        foreach (var suffix in new[] { "", ".1", ".2" })
            File.WriteAllText(Path.Combine(old, "logs", "safe.log" + suffix), new string('a', Journal.Limit + 20));
        var store = new Store();
        store.Load(old);
        Test(store.Items.Single().Cwd == Path.Combine(old, "relative") && store.Items.Single().Archived, "migration cwd and archive");
        Test(Directory.GetFiles(Path.GetDirectoryName(Disk.Log("safe"))!).Count(x => new FileInfo(x).Length == Journal.Limit) == 3, "migration bounded backups");
        Test(File.ReadAllText(Path.Combine(Link.Home, "update-settings.json")).Contains("1.2.3"), "settings migration");
        var before = File.ReadAllBytes(path);
        var restored = new Store();
        restored.Load(old);
        Test(File.ReadAllBytes(path).SequenceEqual(before) && restored.Items[0].Variables![0].Reveal() == secret.Reveal()
            && !Encoding.UTF8.GetString(before).Contains(secret.Reveal()[..16]), "DPAPI round trip, target priority");
        byte[] legacy = JsonSerializer.SerializeToUtf8Bytes(new
        {
            commands = new[] { new { id = "old", variables = new[] { new { name = "s", value = secret.Reveal() } } } }
        });
        Test(Store.Parse(legacy, out var rewrite).Commands.Single().Variables!.Single().Reveal() == secret.Reveal() && rewrite, "legacy plaintext converted in memory");
        Test(Store.Parse("{\"b\":\"dir\",\"a\":\"cd\"}"u8.ToArray(), out _).Commands[0].Name == "a", "legacy map");
        var token = "$" + "{z}";
        Test((item with
        {
            Variables = [Secret.From("s", token), Secret.From("z", "nested")]
        }).Expand() == "echo " + token, "single substitution");
        var e = new Entry(Command: "echo test", Note: "note", AutoStart: true);
        store.Change(new("edit", "safe", e));
        Test(store.Find("safe").ArchivedAt == item.ArchivedAt && store.Find("safe").Archived, "edit preserves archive");
        store.Change(new("restore", "safe"));
        store.Change(new("add", Item: e));
        string first = store.Items[0].Id;
        store.Change(new("duplicate", first));
        Test(store.Items.Length == 3 && store.Items[1].Name == "echo 副本" && store.Items[1].Id != first, "infer name, insert and duplicate");
        store.Change(new("sort", Ids: ["safe", "safe", "missing", first]));
        Test(store.Items.Length == 3 && store.Items[0].Id == "safe" && store.Items[1].Id == first, "stable sort dedup");
        Test(Fails(() => store.Change(new("edit", first, e with { Cwd = path }))), "reject file as cwd");
        using (var blocked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var snapshot = store.Items;
            foreach (var op in new[] { "add", "edit", "duplicate", "archive", "restore", "delete", "sort" })
                Test(Fails(() => store.Change(new(op, first, e, [first]))) && ReferenceEquals(store.Items, snapshot), "atomic rollback " + op);
        }
        store.Change(new("delete", first));
        restored.Load();
        Test(restored.Items.Length == 2 && restored.Items[0].Id == "safe" && restored.Items[0].AutoStart, "reload order and metadata");
        Directory.CreateDirectory(Path.GetDirectoryName(store.Startup)!);
        File.WriteAllText(store.Startup, "Set WshShell = CreateObject(\"WScript.Shell\")\r\nWshShell.Run Chr(34) & \"C:\\Path A\\old.exe\" & Chr(34), 0, False\r\n");
        store.AdoptStartup();
        Test(File.ReadAllText(Path.Combine(Link.Home, "startup.previous")).Contains("old.exe") && File.ReadAllText(store.Startup).Contains("--background"), "migrate old startup script");
        store.SetStartup(true);
        Test(File.ReadAllText(store.Startup).Contains("Chr(34)") && !File.ReadAllText(store.Startup).Contains("cmd /c"), "startup quoted VBS sandbox");
        store.SetStartup(false);
        Test(!File.Exists(store.Startup), "startup remove sandbox");
        store.Preference(new("Dark", false));
        restored.Load();
        Test(restored.Pref == new Preferences("Dark", false), "settings persistence");
    }
}

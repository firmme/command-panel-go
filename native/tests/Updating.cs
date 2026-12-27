using Panel;
using System.Net.Http;
using System.Net;
using System.IO;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Text;
static class Updating
{
    static void Test(bool ok, string name)
    {
        if (!ok)
            throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }
    sealed class Fixture(string data, string password) : HttpMessageHandler
    {
        public bool Auth;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Auth = req.Headers.Authorization?.Parameter == password;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(data) });
        }
    }
    public static async Task Provider()
    {
        new Store().Load();
        var bytes = RandomNumberGenerator.GetBytes(100);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        var feed = new JsonArray();
        foreach (var tag in new[] { "v1.2.0", "v1.10.0", "v4.0.0-rc.1", "v5.0.0", "v6.0.0" })
        {
            feed.Add(new JsonObject
            {
                ["tag_name"] = tag,
                ["draft"] = tag == "v5.0.0",
                ["prerelease"] = tag == "v6.0.0",
                ["assets"] = new JsonArray(new JsonObject
                {
                    ["name"] = "command-panel-windows-amd64.exe",
                    ["size"] = bytes.LongLength,
                    ["id"] = 1L,
                    ["digest"] = "sha256:" + digest
                })
            });
        }
        string token = Guid.NewGuid().ToString("N");
        var fixture = new Fixture(feed.ToJsonString(), token);
        var updates = new Updates(fixture);
        var old = Environment.GetEnvironmentVariable("GH_TOKEN");
        Environment.SetEnvironmentVariable("GH_TOKEN", token);
        try
        {
            var release = (await updates.Check(false, default))!;
            Test(fixture.Auth && release.Version == "1.10.0", "authenticated stable release selection");
            updates.Ignore("v1.10.0");
            Test(await updates.Check(false, default) == null && (await updates.Check(true, default))!.Ignored, "ignore and manual override");
            Test(Updates.Select(feed, "1.10.0", "", true) == null, "current release");
            using var output = new MemoryStream();
            await Updates.Verify(new MemoryStream(bytes), output, release, default);
            Test(output.ToArray().SequenceEqual(bytes), "SHA-256 and size");
            foreach (var bad in new[] { new byte[99], new byte[101], new byte[100] })
            {
                bool rejected = false;
                try
                {
                    await Updates.Verify(new MemoryStream(bad), Stream.Null, release, default);
                }
                catch (IOException) { rejected = true; }
                Test(rejected, "reject invalid update");
            }
            var asset = feed[1]!["assets"]![0]!;
            foreach (var key in new[] { "digest", "name" })
            {
                var backup = asset[key]!.DeepClone();
                asset[key] = "invalid";
                bool rejected = false;
                try
                {
                    Updates.Select(feed, "1.1.0", "", true);
                }
                catch (IOException) { rejected = true; }
                Test(rejected, "reject " + key);
                asset[key] = backup;
            }
        }
        finally { Environment.SetEnvironmentVariable("GH_TOKEN", old); }
    }
    static string Hash(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    public static async Task Replace(string binary, string original, bool rollback)
    {
        Environment.SetEnvironmentVariable("CP_OFFLINE", "1");
        var root = Link.Home;
        string target = Path.Combine(root, "CommandPanel.exe");
        string file = target + "." + Guid.NewGuid().ToString("N") + ".new.exe";
        string helper = file + ".helper.exe";
        var store = new Store();
        store.Load();
        store.Change(new("add", Item: new(Name: "held", Command: "echo not-started", Engine: "cmd", AutoStart: true)));
        store.Change(new("add", Item: new(Name: "resume", Command: "ping.exe -t 127.0.0.1", Engine: "cmd", AutoStart: true)));
        var id = store.Items[0].Id;
        File.WriteAllText(Disk.Log(id), "previous-log\n");
        File.Copy(original, target);
        File.Copy(binary, helper);
        if (rollback)
            File.WriteAllBytes(file, [1, 2, 3]);
        else
            File.Copy(binary, file);
        string before = Hash(Path.Combine(root, "commands.json"));
        string expected = Hash(rollback ? target : file);
        Disk.Save(file + ".resume", new[] { id });
        using var updater = Process.Start(new ProcessStartInfo(helper)
        {
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--replace", "0", "0", target, file, "--preview", Hash(file) }
        })!;
        try
        {
            if (!updater.WaitForExit(30000))
                throw new Exception("helper timeout");
            await Task.Delay(6800);
            var rows = (await Link.Call(new("list"))).Rows!;
            string prefix = rollback ? "rollback" : "upgrade";
            Test(Hash(target) == expected && File.Exists(Path.Combine(root, "rollback.txt")) == rollback, prefix + " binary");
            Test(rows.Single(x => x.Item.Id == id).Running && rows.Count(r => r.Start != null) == 1, prefix + " restore only active tasks");
            var log = Chunk.Read(Disk.Log(id), 0, 0).Text;
            Test(log.Split("START -").Length == 2 && log.StartsWith("previous-log")
                && Hash(Path.Combine(root, "commands.json")) == before, prefix + " exactly once and preserve data");
            Test(!File.Exists(helper) && !File.Exists(file + ".bak"), prefix + " cleanup");
        }
        finally
        {
            try
            {
                await Link.Call(new("quit"));
            }
            catch { }
            await Task.Delay(1000);
            foreach (var name in new[] { file, helper, target, file + ".bak" })
                try
                {
                    File.Delete(name);
                }
                catch (IOException) { }
        }
    }
}

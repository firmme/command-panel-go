namespace Panel;

static class NativeCli
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AttachConsole(uint processId);
    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern uint GetFileType(nint handle);

    public static bool IsCommand(string[] args) => args.Length > 0 &&
        args[0] is not ("--background" or "--live" or "--preview" or "--resume" or "--ui" or "--replace");

    public static int Run(string[] args)
    {
        // A WinExe has no console on double-click. Use inherited pipes for agents
        // and attach only for interactive invocation without redirected stdout.
        var stdout = GetStdHandle(-11);
        if (stdout == 0 || stdout == -1 || GetFileType(stdout) == 0)
            AttachConsole(unchecked((uint)-1));
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            if (args[0] == "--cli") args = args[1..]; // compatibility alias only
            if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
            {
                output.WriteLine(AgentCli.Guide());
                return 0;
            }
            var result = Execute(args).GetAwaiter().GetResult();
            output.WriteLine(JsonSerializer.Serialize(result, Link.Json));
            return 0;
        }
        catch (Exception e)
        {
            string message = e is IOException or ArgumentException or JsonException or TimeoutException
                ? e.Message : "操作失败，请检查参数或后台进程状态。";
            output.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }, Link.Json));
            return 1;
        }
    }

    static async Task<object> Execute(string[] args)
    {
        string action = args[0].ToLowerInvariant();
        string? id = null, file = null;
        bool details = false, confirm = false;
        for (int i = 1; i < args.Length; ++i)
        {
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException("缺少参数值");
            switch (args[i])
            {
                case "--id": if (id != null) throw new ArgumentException("重复 ID"); id = Value(); break;
                case "--file": if (file != null) throw new ArgumentException("重复文件参数"); file = Value(); break;
                case "--details": details = true; break;
                case "--confirm": confirm = true; break;
                case "--preview": case "--live": break;
                default:
                    if (id != null || args[i].StartsWith("-")) throw new ArgumentException("无法识别的参数");
                    id = args[i]; break;
            }
        }
        string RequireId() => !string.IsNullOrWhiteSpace(id) ? id : throw new ArgumentException("需要命令 ID");
        JsonElement Payload()
        {
            if (string.IsNullOrWhiteSpace(file)) throw new ArgumentException("需要 --file <JSON 路径>，或 --file - 从标准输入读取");
            string text;
            if (file == "-")
            {
                using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                var chars = new char[1048577]; int count = reader.ReadBlock(chars,0,chars.Length);
                if (count == chars.Length) throw new ArgumentException("JSON 不得超过 1 MiB");
                text = new string(chars,0,count);
            }
            else
            {
                using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (f.Length > 1048576) throw new ArgumentException("JSON 不得超过 1 MiB");
                using var reader = new StreamReader(f, Encoding.UTF8); text = reader.ReadToEnd();
            }
            if (Encoding.UTF8.GetByteCount(text) > 1048576) throw new ArgumentException("JSON 不得超过 1 MiB");
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        async Task<Reply> Send(Request req)
        {
            try { return await Link.Call(req); }
            catch (TimeoutException) { throw new IOException("命令面板未运行或响应超时。请先打开应用，或执行 host start；超时后先 list 确认状态。"); }
        }
        static object Describe(Row row, bool detail)
        {
            var e = row.Item;
            var d = new Dictionary<string, object?> {
                ["id"] = e.Id, ["name"] = e.Name, ["engine"] = e.Engine == "" ? "auto" : e.Engine,
                ["autoStart"] = e.AutoStart, ["archived"] = e.Archived, ["order"] = e.Order,
                ["running"] = row.Running, ["pid"] = row.Pid, ["startedAt"] = row.Start, ["endedAt"] = row.End,
                ["exitCode"] = row.End != null ? row.Code : null,
                ["variableNames"] = (e.Variables ?? []).Select(x => x.Name).ToArray()
            };
            if (detail) { d["command"] = e.Command; d["cwd"] = e.Cwd; d["note"] = e.Note; }
            return d;
        }
        if (action is "version" or "--version")
            return new { ok = true, version = typeof(NativeCli).Assembly.GetName().Version!.ToString(3), cli = 1 };
        if (action == "host")
        {
            string mode = RequireId();
            if (mode == "status")
            {
                try { var reply = await Link.Call(new("list")); return new { ok = true, running = true, count = reply.Rows!.Length, active = reply.Rows.Count(r=>r.Running) }; }
                catch (TimeoutException) { return new { ok = true, running = false, count = 0, active = 0 }; }
            }
            if (mode == "show") { await Send(new("show")); return new { ok = true }; }
            if (mode == "stop")
            {
                if (!confirm) throw new ArgumentException("停止后台会停止全部任务，需要 --confirm");
                await Send(new("quit")); return new { ok = true };
            }
            if (mode == "start")
            {
                try { await Link.Call(new("list")); return new { ok = true, alreadyRunning = true }; }
                catch (TimeoutException) { }
                using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, Link.Live ? "--live --background" : "--preview --background") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = AppContext.BaseDirectory });
                for (int i = 0; i < 3; i++)
                {
                    try { await Link.Call(new("list")); return new { ok = true, alreadyRunning = false }; }
                    catch (TimeoutException) { }
                }
                throw new IOException("后台启动未就绪");
            }
            throw new ArgumentException("host status/start/show/stop");
        }
        if (action is "list" or "status" or "get")
        {
            var rows = (await Send(new("list"))).Rows!;
            if (action == "list" || (action == "status" && id == null))
                return new { ok = true, commands = rows.Select(x => Describe(x, false)).ToArray() };
            var row = rows.FirstOrDefault(x => x.Item.Id == RequireId()) ?? throw new IOException("命令不存在");
            return new { ok = true, command = Describe(row, action == "get" && details) };
        }
        if (action is "add" or "edit")
        {
            var patch = Payload();
            var r = await Send(new("cli-" + action, action == "edit" ? RequireId() : "", Patch: patch));
            return new { ok = true, id = r.CommandId };
        }
        if (action == "sort")
        {
            var payload = Payload();
            if (payload.ValueKind != JsonValueKind.Array) throw new ArgumentException("sort 需要 ID 数组");
            string[] ids = payload.EnumerateArray().Select(x=> x.ValueKind == JsonValueKind.String ? x.GetString()! : throw new ArgumentException("ID 必须是字符串")).ToArray();
            await Send(new("sort", Ids: ids)); return new { ok = true };
        }
        if (action == "logs")
        {
            var r = await Send(new("cli-logs", RequireId())); return new { ok = true, id, text = r.LogText };
        }
        if (action == "delete" && !confirm) throw new ArgumentException("删除会清理命令和日志，需要 --confirm");
        if (action is "start" or "stop" or "restart" or "archive" or "restore" or "duplicate" or "delete")
        {
            var r = await Send(new(action, RequireId())); return new { ok = true, id = r.CommandId ?? id };
        }
        throw new ArgumentException("未知命令，请执行 help");
    }
}

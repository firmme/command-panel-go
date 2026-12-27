using System.ComponentModel;
using System.Text.RegularExpressions;
namespace Panel;

static class Shell
{
    static string WinPS => Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    static readonly Lazy<string> Latest = new(() =>
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell");
        static Version Parse(string file)
        {
            string[] v = Path.GetFileName(Path.GetDirectoryName(file))!.Split('-')[0].Split('.');
            return new Version(string.Join(".", v.Concat(["0", "0"]).Take(3).Select(x => int.TryParse(x, out int i) && i >= 0 ? i : 0)));
        }
        return (Directory.Exists(dir) ? Directory.GetDirectories(dir) : []).Select(d => Path.Combine(d, "pwsh.exe"))
            .Where(File.Exists).OrderByDescending(Parse).ThenBy(p => p.Contains("preview"))
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(Path.IsPathFullyQualified)
                .Select(d => Path.Combine(d, "pwsh.exe"))).FirstOrDefault(File.Exists) ?? WinPS;
    });
    public static string PathFor(string engine) => engine switch
    {
        "cmd" => Path.Combine(Environment.SystemDirectory, "cmd.exe"),
        "powershell5" => WinPS,
        "" or "powershell" => Latest.Value,
        _ => throw new IOException("不支持的执行引擎")
    };
    public static string Line(Entry c, string exe)
    {
        string value = c.Expand();
        if (value.Contains('\0'))
            throw new IOException("启动参数含空字符");
        if (c.Engine == "cmd")
            return "cmd.exe /d /s /c \"" + value + "\"";
        // Escape quotation marks and terminal backslashes using the Windows argv rules.
        value = Regex.Replace(value, @"\\*(?=""|$)", m => new string('\\', m.Length * 2)).Replace("\"", "\\\"");
        return $"\"{exe}\" -NoProfile -NonInteractive -Command \"{value}\"";
    }
}

// Each completion key belongs to a single execution, never a reusable PID.
sealed unsafe class Job : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Startup
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, W, H, CX, CY, Fill, Flags;
        public short Show, Reserved2;
        public nint Reserved3, Input, Output, Error, Attributes;
    }
    struct ProcessInfo
    {
        public nint Process, Thread; public int Pid, Tid;
    }
    [DllImport("kernel32", SetLastError = true)] static extern nint CreateJobObjectW(nint a, nint b);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(nint h, int type, void* p, int len);
    [DllImport("kernel32", SetLastError = true)] static extern bool QueryInformationJobObject(nint h, int type, void* p, int len, nint ignored);
    [DllImport("kernel32", SetLastError = true)] static extern bool TerminateJobObject(nint h, int code);
    [DllImport("kernel32", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint bytes);
    [DllImport("kernel32", SetLastError = true)] static extern bool UpdateProcThreadAttribute(nint list, int flags, nuint attr, void* value, nuint len, nint prev, nint ret);
    [DllImport("kernel32")] static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string exe, StringBuilder cmd, nint pa, nint ta, bool inherit, int flags, nint env, string cwd, ref Startup si, out ProcessInfo pi);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetHandleInformation(nint h, int mask, int flags);
    [DllImport("kernel32", SetLastError = true)] static extern uint ResumeThread(nint t);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetExitCodeProcess(nint p, out int code);
    [DllImport("kernel32")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32", SetLastError = true)] static extern nint CreateIoCompletionPort(nint f, nint port, nint key, int threads);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetQueuedCompletionStatus(nint port, out int code, out nint key, out nint ptr, int ms);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<nint, Job> Active = new();
    static readonly Lazy<nint> Port = new(() =>
    {
        var port = CreateIoCompletionPort(-1, 0, 0, 1);
        Check(port != 0);
        new Thread(() =>
        {
            while (true)
            {
                if (GetQueuedCompletionStatus(port, out int code, out nint key, out _, 30000))
                {
                    if (code == 4 && Active.TryGetValue(key, out var job))
                        job.Confirm();
                }
                else
                    foreach (var job in Active.Values)
                        job.Confirm();
            }
        })
        {
            IsBackground = true,
            Name = "Job completions"
        }.Start();
        return port;
    });
    static int nextKey;
    readonly nint key = Interlocked.Increment(ref nextKey);
    readonly TaskCompletionSource<int> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    nint handle, process;
    public int Pid
    {
        get; private set;
    }
    public Task<int> Done => done.Task;
    public NamedPipeServerStream Output
    {
        get;
    }
    static void Check(bool success)
    {
        if (!success)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public Job(Entry c, string exe)
    {
        string name = Guid.NewGuid().ToString("N");
        Output = new(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 65536, 0);
        try
        {
            using var sink = new NamedPipeClientStream(".", name, PipeDirection.Out);
            var connected = Output.WaitForConnectionAsync();
            sink.Connect(3000);
            connected.GetAwaiter().GetResult();
            using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            nint* handles = stackalloc nint[] { input.ClientSafePipeHandle.DangerousGetHandle(), sink.SafePipeHandle.DangerousGetHandle() };
            Check(SetHandleInformation(handles[1], 1, 1));
            handle = CreateJobObjectW(0, 0);
            Check(handle != 0);
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION, BasicLimitInformation.LimitFlags
            byte* limits = stackalloc byte[144];
            new Span<byte>(limits, 144).Clear();
            *(int*)(limits + 16) = 0x2000; // KILL_ON_JOB_CLOSE
            Check(SetInformationJobObject(handle, 9, limits, IntPtr.Size == 8 ? 144 : 112));
            nint* assoc = stackalloc nint[] { key, Port.Value };
            Check(SetInformationJobObject(handle, 7, assoc, 2 * IntPtr.Size));
            nuint bytes = 0;
            InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
            byte* buffer = stackalloc byte[checked((int)bytes)];
            var attr = (nint)buffer;
            Check(InitializeProcThreadAttributeList(attr, 2, 0, ref bytes));
            try
            {
                // Restrict inheritance to stdin and the merged stream. JOB_LIST attaches
                // during creation, even a manager crash before ResumeThread is safe.
                nint job = handle;
                Check(UpdateProcThreadAttribute(attr, 0, 0x20002, handles, (nuint)IntPtr.Size * 2, 0, 0));
                Check(UpdateProcThreadAttribute(attr, 0, 0x2000D, &job, (nuint)IntPtr.Size, 0, 0));
                Startup si = new()
                {
                    Size = sizeof(Startup),
                    Flags = 0x101,
                    Input = handles[0],
                    Output = handles[1],
                    Error = handles[1],
                    Attributes = attr
                };
                var line = new StringBuilder(Shell.Line(c, exe));
                Check(CreateProcessW(exe, line, 0, 0, true, 0x08080204, 0, c.DirectoryPath(), ref si, out var pi));
                process = pi.Process;
                Pid = pi.Pid;
                try
                {
                    Active[key] = this;
                    Check(ResumeThread(pi.Thread) != uint.MaxValue);
                }
                finally { CloseHandle(pi.Thread); }
            }
            finally { DeleteProcThreadAttributeList(attr); }
        }
        catch { Dispose(); throw; }
    }
    void Confirm()
    {
        lock (done)
        {
            if (handle == 0)
                return;
            uint* stats = stackalloc uint[12];
            if (QueryInformationJobObject(handle, 1, stats, 48, 0) && stats[10] == 0)
                done.TrySetResult(GetExitCodeProcess(process, out int code) ? code : -1);
        }
    }
    public void Stop()
    {
        lock (done)
        {
            if (!Done.IsCompleted && handle != 0)
                Check(TerminateJobObject(handle, 1));
        }
        Confirm();
    }
    public void Dispose()
    {
        Active.TryRemove(key, out _);
        lock (done)
        {
            if (handle != 0)
                CloseHandle(handle);
            if (process != 0)
                CloseHandle(process);
            handle = process = 0;
            Output.Dispose();
        }
    }
}

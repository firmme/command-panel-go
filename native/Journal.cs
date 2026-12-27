using System.Threading.Channels;
namespace Panel;

sealed class Mask(Entry c)
{
    readonly string[] values = (c.Variables ?? []).Select(v => v.Reveal()).Where(s => s.Length > 0).Distinct().OrderByDescending(s => s.Length).ToArray();
    string tail = "";
    // Match both encodings on the byte stream, before any ambiguous character
    // sequences can be interpreted as a different code page.
    public Stream Filter(Stream input) => values.Length == 0 ? input : new ProtectedOutput(input, values);
    public int Margin => values.FirstOrDefault()?.Length ?? 0;
    public string Apply(string part, bool final = false)
    {
        string data = tail + part;
        if (values.Length == 0)
        {
            if (!final && data.Length != 0 && char.IsHighSurrogate(data[^1]))
            {
                tail = data[^1..];
                return data[..^1];
            }
            tail = "";
            return data;
        }
        var b = new StringBuilder(data.Length);
        int i = 0;
        while (i < data.Length)
        {
            var rest = data.AsSpan(i);
            if (!final && rest.Length == 1 && char.IsHighSurrogate(data[i]))
                break;
            int length = 0;
            foreach (var v in values)
            {
                if (!final && rest.Length < v.Length && v.AsSpan().StartsWith(rest, StringComparison.Ordinal))
                {
                    length = -1;
                    break;
                }
                if (rest.StartsWith(v, StringComparison.Ordinal))
                {
                    length = v.Length;
                    break;
                }
            }
            if (length < 0)
                break;
            if (length > 0)
            {
                b.Append("[REDACTED]");
                i += length;
            }
            else
                b.Append(data[i++]);
        }
        tail = data[i..];
        return b.ToString();
    }
}
sealed class Journal : IDisposable
{
    public const int Limit = 5 * 1024 * 1024;
    readonly Mask mask;
    readonly string path;
    readonly EventWaitHandle pulse;
    FileStream file;
    FileStream Open() => new(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete, 1, FileOptions.Asynchronous);
    public Journal(Entry c, string shell)
    {
        mask = new(c);
        path = Disk.Log(c.Id);
        file = Open();
        pulse = new(false, EventResetMode.AutoReset, Link.LogSignal(c.Id));
        try
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            Write($"{now}  START - name={c.Title()}\n{now}  CWD - {c.DirectoryPath()}\n{now}  ENGINE - {shell}\n{now}  COMMAND - {c.Command}\n").GetAwaiter().GetResult();
        }
        catch { Dispose(); throw; }
    }
    public async Task Write(string text, bool final = false)
    {
        byte[] data = Encoding.UTF8.GetBytes(mask.Apply(text, final));
        for (int i = 0; i < data.Length;)
        {
            int n = (int)Math.Min(data.Length - i, Limit - file.Position);
            while (n > 0 && i + n < data.Length && (data[i + n] & 192) == 128)
                n--;
            if (n <= 0)
            {
                await file.DisposeAsync().ConfigureAwait(false);
                if (File.Exists(path + ".1"))
                    File.Move(path + ".1", path + ".2", true);
                File.Move(path, path + ".1", true);
                file = Open();
                continue;
            }
            await file.WriteAsync(data.AsMemory(i, n)).ConfigureAwait(false);
            i += n;
        }
        if (data.Length != 0)
            pulse.Set();
    }
    public async Task Pump(Stream stream, Action? report = null)
    {
        var queue = Channel.CreateBounded<string>(new BoundedChannelOptions(16) { SingleReader = true, SingleWriter = true });
        async Task Read()
        {
            try
            {
                await foreach (var text in new Decode().Read(mask.Filter(stream)))
                    await queue.Writer.WriteAsync(text);
                queue.Writer.Complete();
            }
            catch (Exception e) { queue.Writer.TryComplete(e); }
        }
        var reading = Read();
        Exception? fault = null;
        await foreach (var part in queue.Reader.ReadAllAsync())
        {
            // Keep draining the pipe after a disk failure so tasks cannot deadlock.
            if (fault == null)
                try
                {
                    await Write(part);
                }
                catch (Exception e) { fault = e; report?.Invoke(); }
        }
        await reading;
        if (fault != null)
            throw fault;
    }
    public void Dispose()
    {
        pulse.Dispose();
        file.Dispose();
    }
}

sealed class Execution
{
    readonly Job job;

    public volatile Row State;
    public Task Finished
    {
        get;
    }
    volatile bool stopped;
    public Execution(Entry item, Action<Row> notify, Action? report = null)
    {
        var exe = Shell.PathFor(item.Engine);
        var journal = new Journal(item, exe);
        try
        {
            job = new Job(item, exe);
        }
        catch { journal.Dispose(); throw; }
        State = new(item, job.Pid, DateTimeOffset.Now);
        Finished = Task.Run(async () =>
        {
            var pump = journal.Pump(job.Output, report);
            int code = await job.Done;
            try
            {
                await pump;
                await journal.Write($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  EXIT code={code} - pid={job.Pid}\n", true);
            }
            catch { code = -1; }
            finally { job.Dispose(); journal.Dispose(); }
            State = State with
            {
                End = DateTimeOffset.Now,
                Code = code,
                Stopped = stopped
            };
            notify(State);
        });
    }
    public async Task Stop()
    {
        if (!State.Running)
            return;
        stopped = true;
        try
        {
            job.Stop();
            await Finished.WaitAsync(TimeSpan.FromSeconds(7));
        }
        catch { stopped = false; throw new IOException("停止失败，尚未确认整个进程树退出"); }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
namespace Panel;

record Chunk(string Text, long Offset, ulong Identity, bool Reset)
{
    const int Max = 262144;
    [DllImport("kernel32")] static extern unsafe bool GetFileInformationByHandle(SafeFileHandle handle, uint* info);
    static unsafe ulong FileId(FileStream file)
    {
        uint* data = stackalloc uint[13];
        if (!GetFileInformationByHandle(file.SafeFileHandle, data))
            throw new IOException("无法读取日志文件信息");
        return ((ulong)data[11] << 32) | data[12];
    }
    public static Chunk Read(string path, long offset, ulong identity)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var id = FileId(f);
        long length = f.Length;
        bool reset = id != identity || offset < 0 || offset > length || length - offset > Max;
        if (reset)
            offset = Math.Max(0, length - Max);
        byte[] data = new byte[length - offset];
        f.Position = offset;
        int n = f.ReadAtLeast(data, data.Length, false);
        int i = 0;
        if (reset)
            while (i < n && (data[i] & 192) == 128)
                i++;
        if (n > i)
        {
            int j = n - 1;
            while (j > i && j > n - 4 && (data[j] & 192) == 128)
                j--;
            if (Rune.DecodeFromUtf8(data.AsSpan(j, n - j), out _, out _) == System.Buffers.OperationStatus.NeedMoreData)
                n = j;
        }
        return new(Encoding.UTF8.GetString(data, i, n - i), offset + n, id, reset);
    }
}
sealed class LinkColors(ICSharpCode.AvalonEdit.TextEditor editor) : ICSharpCode.AvalonEdit.Rendering.DocumentColorizingTransformer
{
    protected override void ColorizeLine(ICSharpCode.AvalonEdit.Document.DocumentLine line)
    {
        if (line.Length < 3 || line.Length > 8192)
            return;
        string text = CurrentContext.Document.GetText(line);
        foreach (Match m in MainWindow.Links.Matches(text))
        {
            var value = MainWindow.Find(text, m.Index);
            if (value == null)
                continue;
            ChangeLinePart(line.Offset + m.Index, line.Offset + m.Index + value.Length, element =>
            {
                if (editor.TryFindResource("AccentTextFillColorPrimaryBrush") is System.Windows.Media.Brush brush)
                    element.TextRunProperties.SetForegroundBrush(brush);
                element.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
            });
        }
    }
}
public partial class MainWindow
{
    EventWaitHandle? logSignal;
    RegisteredWaitHandle? subscription;
    bool repeat;
    void Unsubscribe()
    {
        subscription?.Unregister(null);
        subscription = null;
        logSignal?.Dispose();
        logSignal = null;
    }
    void Arm()
    {
        if (logSignal == null || life.IsCancellationRequested)
            return;
        var signal = logSignal;
        subscription = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) =>
        {
            if (!life.IsCancellationRequested)
                Dispatcher.BeginInvoke(async () =>
                {
                    await Task.Delay(175);
                    if (signal != logSignal || life.IsCancellationRequested)
                        return;
                    await RefreshLog();
                    if (signal == logSignal)
                        Arm();
                });
        }, null, Timeout.Infinite, true);
    }
    string? logId;
    long offset;
    ulong fileId;
    int generation;
    bool reading;
    void LogTitle()
    {
        var card = cards.FirstOrDefault(x => x.Item.Id == logId);
        LogName.Text = (Output.Visibility == Visibility.Visible ? "⌄   " : "›   ") + card?.Name + "     " + card?.State;
        if (card != null)
        {
            Rows.SelectedItem = card;
            Rows.ScrollIntoView(card);
        }
        Unsubscribe();
        if (Output.Visibility == Visibility.Visible && WindowState != WindowState.Minimized && card?.Op == "stop"
            && EventWaitHandle.TryOpenExisting(Link.LogSignal(card.Item.Id), out logSignal))
            Arm();
        _ = RefreshLog();
    }
    void ResetLog()
    {
        generation++;
        offset = 0;
        fileId = 0;
        Output.Clear();
    }
    void ShowLog(string id)
    {
        if (logId != id)
            ResetLog();
        logId = id;
        LogPanel.Visibility = Output.Visibility = Visibility.Visible;
        LogTitle();
    }
    void HideLog()
    {
        Unsubscribe();
        LogPanel.Visibility = Visibility.Collapsed;
        logId = null;
        ResetLog();
    }
    void CloseLog(object s, RoutedEventArgs e) => HideLog();
    void Fold(object s, MouseButtonEventArgs e)
    {
        Output.Visibility = Output.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        generation++;
        LogTitle();
    }
    async Task RefreshLog()
    {
        if (reading)
        {
            repeat = true;
            return;
        }
        if (life.IsCancellationRequested || logId == null || WindowState == WindowState.Minimized || Output.Visibility != Visibility.Visible)
            return;
        reading = true;
        repeat = false;
        int ticket = generation;
        string path = Disk.Log(logId);
        var pos = offset;
        var identity = fileId;
        try
        {
            var chunk = await Task.Run(() => Chunk.Read(path, pos, identity));
            if (ticket != generation || life.IsCancellationRequested)
                return;
            bool follow = Output.ExtentHeight - Output.VerticalOffset - Output.ViewportHeight < 40;
            offset = chunk.Offset;
            fileId = chunk.Identity;
            if (chunk.Reset)
                Output.Clear();
            if (chunk.Text.Length > 0)
            {
                Output.AppendText(chunk.Text);
                if (Output.Document.TextLength > 262144)
                {
                    int trim = Output.Document.TextLength - 262144;
                    if (char.IsLowSurrogate(Output.Document.GetCharAt(trim)))
                        trim++;
                    Output.Document.Remove(0, trim);
                }
                if (follow)
                    Output.ScrollToEnd();
            }
        }
        catch (FileNotFoundException) { }
        catch (Exception e) { if (ticket == generation) Notice.Text = e.Message; }
        finally { reading = false; if (ticket != generation || repeat) _ = RefreshLog(); }
    }
    async void Clear(object s, RoutedEventArgs e)
    {
        var id = logId;
        if (id != null && await Do(new("clear", id)) && id == logId)
        {
            ResetLog();
            await RefreshLog();
        }
    }
    void OpenLog(object s, RoutedEventArgs e)
    {
        if (logId == null)
            return;
        string f = Disk.Log(logId);
        var m = new ContextMenu { PlacementTarget = (Button)s };
        foreach (string suffix in new[] { "", ".1", ".2" })
        {
            string path = f + suffix;
            if (File.Exists(path))
                Choice(m, suffix == "" ? "当前日志" : "历史日志 " + suffix[1..], () => Open(path));
        }
        Choice(m, "打开日志目录", () => Open(Path.GetDirectoryName(f)!));
        m.IsOpen = true;
    }
    static bool IsWeb(string text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
    void Open(string target, bool reveal = false)
    {
        try
        {
            if (!IsWeb(target))
            {
                if (!Path.IsPathFullyQualified(target))
                    throw new IOException("路径无效");
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    if (reveal && Directory.Exists(Path.GetDirectoryName(target)))
                        target = Path.GetDirectoryName(target)!;
                    else
                        throw new IOException("路径不存在");
                }
                if (reveal && File.Exists(target))
                {
                    Process.Start("explorer.exe", "/select,\"" + target + "\"")?.Dispose();
                    return;
                }
            }
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) { Notice.Text = e.Message; }
    }
    internal static readonly Regex Links = new(@"https?://[^\s<>""']+|""(?:[a-zA-Z]:[\\/]|\\\\)[^""\r\n]+""|(?:[a-zA-Z]:[\\/]|\\\\)[^\s<>""|?*]+");
    internal static string? Find(string line, int index)
    {
        foreach (Match m in Links.Matches(line))
        {
            var value = m.Value.Trim('"').TrimEnd('.', ',', ';', ':', '!', ')', ']', '}', '\'', '。', '，');
            if (m.Index <= index && index < m.Index + value.Length && (IsWeb(value) || Path.IsPathFullyQualified(value)))
                return value;
        }
        return null;
    }
    string? Hit(MouseEventArgs e)
    {
        var pos = Output.GetPositionFromPoint(e.GetPosition(Output));
        if (pos == null)
            return null;
        var line = Output.Document.GetLineByNumber(pos.Value.Line);
        return Find(Output.Document.GetText(line), pos.Value.Column - 1);
    }
    void LogHover(object s, MouseEventArgs e) => Output.Cursor = Hit(e) == null ? Cursors.IBeam : Cursors.Hand;
    void LogClick(object s, MouseButtonEventArgs e)
    {
        if (Output.SelectionLength == 0 && Hit(e) is string value && (IsWeb(value) || Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
            Open(value);
    }
    void Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            Notice.Text = "已复制";
        }
        catch { Notice.Text = "剪贴板忙，请重试"; }
    }
    void LogMenu(object s, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var menu = new ContextMenu();
        if (Output.SelectionLength > 0)
            Choice(menu, "复制选中文本", () => Copy(Output.SelectedText));
        else if (Hit(e) is string path)
        {
            Choice(menu, IsWeb(path) ? "复制链接" : "复制路径", () => Copy(path));
            if (IsWeb(path) || File.Exists(path) || Directory.Exists(path))
                Choice(menu, "打开", () => Open(path));
            if (!IsWeb(path))
                Choice(menu, "在文件资源管理器中显示", () => Open(path, true));
        }
        Choice(menu, "复制全部日志", () => Copy(Output.Text));
        menu.IsOpen = true;
    }
}

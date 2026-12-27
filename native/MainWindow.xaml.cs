using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Documents;
using System.Windows.Threading;
using System.Windows.Media;
using System.Text.RegularExpressions;
using System.ComponentModel;
namespace Panel;

sealed class Card(Row row) : INotifyPropertyChanged
{
    public Entry Item => row.Item;
    public string Name => Item.Title();
    public string Action => Item.Archived ? "恢复" : row.Running ? "■  停止" : "▷  启动";
    public string Op => Item.Archived ? "restore" : row.Running ? "stop" : "start";
    public Visibility Active => Item.Archived ? Visibility.Collapsed : Visibility.Visible;
    public Visibility HasNote => Item.Note == "" ? Visibility.Collapsed : Visibility.Visible;
    public Brush Dot => row.Running ? Brushes.MediumSeaGreen : row.Stopped || row.Start == null ? Brushes.Gray : row.Code != 0 ? Brushes.Tomato : Brushes.CadetBlue;
    public string State => row.Status();
    public string Details => string.Join("    ·    ", new[]{Item.Engine switch{"cmd"=>"CMD","powershell5"=>"PS 5.1",_=>"PowerShell"},
        Item.AutoStart?"自动运行":"",string.Join(" ",(Item.Variables??[]).Select(v=>"$"+"{"+v.Name+"}")),Item.Cwd}.Where(x => x != ""));
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Tick()
    {
        if (row.Running)
            PropertyChanged?.Invoke(this, new(nameof(State)));
    }
}

public partial class MainWindow : Window
{
    readonly DispatcherTimer tick = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromMinutes(10) };
    readonly CancellationTokenSource life = new();
    bool archived;
    Reply current = new();
    Card[] cards = [];
    public static void Run()
    {
        var app = new Application { ThemeMode = ThemeMode.System, ShutdownMode = ShutdownMode.OnMainWindowClose };
        app.Run(new MainWindow());
    }
    public MainWindow()
    {
        InitializeComponent();
        Output.Document.UndoStack.SizeLimit = 0;
        Output.Options.EnableHyperlinks = Output.Options.EnableEmailHyperlinks = false;
        Output.TextArea.TextView.LineTransformers.Add(new LinkColors(Output));
        if (!Link.Live)
            Title += " · 预览";
        string[] args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--parent");
        if (index >= 0)
            _ = WatchHost(int.Parse(args[index + 1]));
        Loaded += (_, _) => { _ = Watch(); _ = CheckUpdate(false); };
        Closed += (_, _) => { life.Cancel(); tick.Stop(); idle.Stop(); Unsubscribe(); };
        tick.Tick += (_, _) => { if (WindowState != WindowState.Minimized) foreach (var card in cards) { card.Tick(); if (card.Item.Id == logId) LogName.Text = (Output.IsVisible ? "⌄   " : "›   ") + card.Name + "     " + card.State; } };
        idle.Tick += (_, _) => { if (IsEnabled) Close(); };
        void Active()
        {
            idle.Stop();
            idle.Start();
        }
        PreviewMouseMove += (_, _) => Active();
        PreviewMouseDown += (_, _) => Active();
        PreviewKeyDown += (_, _) => Active();
        PreviewMouseWheel += (_, _) => Active();
        Activated += (_, _) => Active();
        Active();
        SizeChanged += (_, _) => Output.Height = Math.Clamp(ActualHeight * .32, 116, 410);
        StateChanged += (_, _) => { if (logId != null) LogTitle(); };
        if (Environment.GetEnvironmentVariable("CP_OFFLINE") == "1")
            ShowActivated = false;
    }
    async Task WatchHost(int id)
    {
        try
        {
            using var host = Process.GetProcessById(id);
            await host.WaitForExitAsync(life.Token);
        }
        catch (ArgumentException) { }
        catch (OperationCanceledException) { return; }
        if (!life.IsCancellationRequested)
            Application.Current.Shutdown();
    }
    async Task Watch()
    {
        while (!life.IsCancellationRequested)
        {
            try
            {
                var reply = await Link.Call(new("list"));
                if (life.IsCancellationRequested)
                    return;
                current = reply;
                Application.Current.ThemeMode = reply.Settings!.Theme switch
                {
                    "Dark" => ThemeMode.Dark,
                    "Light" => ThemeMode.Light,
                    _ => ThemeMode.System
                };
                Render();
                await Link.Call(new("watch", Revision: reply.Revision));
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!life.IsCancellationRequested)
                {
                    Notice.Text = "后台连接中断，正在重新连接";
                    await Task.Delay(2000);
                }
            }
        }
    }
    void Render()
    {
        var all = current.Rows ?? [];
        cards = all.Where(r => r.Item.Archived == archived).Select(r => new Card(r)).ToArray();
        Rows.ItemsSource = cards;
        Heading.Text = archived ? "归档命令" : "我的命令";
        Archive.Content = archived ? "返回命令" : "归档";
        Summary.Text = archived ? $"{cards.Length} 条" : $"{all.Count(r => r.Running)} 运行中  /  {cards.Length} 条";
        Hint.Text = archived ? "没有归档命令" : "点击「新增命令」添加第一条命令";
        Empty.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        tick.IsEnabled = all.Any(r => r.Running);
        if (logId != null)
        {
            if (cards.All(x => x.Item.Id != logId))
                HideLog();
            else
                LogTitle();
        }
    }
    void ArchiveClick(object s, RoutedEventArgs e)
    {
        archived = !archived;
        Render();
    }
    void Add(object s, RoutedEventArgs e) => Edit(null);
    void Edit(Entry? item)
    {
        try
        {
            if (new Editor(item) { Owner = this }.ShowDialog() == true)
            {
                if (item == null && archived)
                {
                    archived = false;
                    Render();
                }
                Notice.Text = item == null ? "已添加命令" : "已保存命令";
            }
        }
        catch (Exception ex) { Notice.Text = ex.Message; }
    }
    async Task<bool> Do(Request request, string success = "")
    {
        try
        {
            await Link.Call(request);
            Notice.Text = success;
            return true;
        }
        catch (Exception e) { Notice.Text = e.Message; return false; }
    }
    async void Act(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        var card = (Card)b.DataContext;
        var id = card.Item.Id;
        var op = card.Op;
        if ((string)b.Tag == "log")
        {
            if (logId == id)
                HideLog();
            else
                ShowLog(id);
            return;
        }
        b.IsEnabled = false;
        try
        {
            if (await Do(new(op, id)) && op == "start")
                ShowLog(id);
        }
        finally { b.IsEnabled = true; }
    }
    static void Choice(ContextMenu menu, string text, Action action, bool? check = null)
    {
        var item = new MenuItem { Header = new TextBlock { Text = text, FontFamily = new FontFamily("Microsoft YaHei UI") }, FontFamily = new FontFamily("Microsoft YaHei UI"), IsChecked = check ?? false, IsCheckable = check != null };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
    void More(object sender, RoutedEventArgs e)
    {
        var b = (Button)sender;
        var item = ((Card)b.DataContext).Item;
        var menu = new ContextMenu { PlacementTarget = b };
        Choice(menu, "编辑", () => Edit(item));
        if (!item.Archived)
        {
            Choice(menu, "打开工作目录", () => Open(item.DirectoryPath()));
            Choice(menu, "复制命令", async () => await Do(new("duplicate", item.Id), "已复制命令"));
            Choice(menu, "归档", async () => await Do(new("archive", item.Id)));
        }
        menu.Items.Add(new Separator());
        Choice(menu, "删除", async () =>
        {
            if (MessageBox.Show(this, "确定删除此命令及其日志？", "删除命令", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                await Do(new("delete", item.Id), "命令已删除");
        });
        menu.IsOpen = true;
    }
    void Settings(object s, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = (Button)s };
        Choice(m, Link.Live ? "开机自启" : "自启脚本（仅预览目录）", async () => await Do(new("startup"), "自启设置已更新"), current.Startup);
        Choice(m, "异常退出提示音", async () => await Do(new("sound")), current.Settings?.Sound);
        Choice(m, "CLI / Agent 文档", () => AgentCli.Show(this));
        m.Items.Add(new Separator());
        foreach (var (key, name) in new[] { ("System", "跟随系统"), ("Light", "浅色"), ("Dark", "深色") })
            Choice(m, name, async () => await Do(new("theme", key)), current.Settings?.Theme == key);
        m.IsOpen = true;
    }
    void Drag(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && sender is TextBlock { DataContext: Card c } t)
            DragDrop.DoDragDrop(t, new DataObject("panel-entry", c.Item.Id), DragDropEffects.Move);
    }
    async void Dropped(object sender, DragEventArgs e)
    {
        if (archived || e.Data.GetData("panel-entry") is not string id)
            return;
        var dest = ((Card)((Grid)sender).DataContext).Item.Id;
        var ids = cards.Select(x => x.Item.Id).ToList();
        int pos = ids.IndexOf(dest);
        if (pos < 0 || !ids.Remove(id))
            return;
        ids.Insert(pos, id);
        await Do(new("sort", Ids: ids.ToArray()));
    }
    void Rebind(object s, DependencyPropertyChangedEventArgs e) => Highlight(s, new());
    void Highlight(object s, RoutedEventArgs e)
    {
        if (s is not TextBlock { DataContext: Card c } t)
            return;
        t.Inlines.Clear();
        bool first = true;
        foreach (Match m in Regex.Matches(c.Item.Command, @"'[^']*'|""[^""]*""|\s+|&&|\|\||[|;<>]|[^\s|;<>&]+|."))
        {
            var run = new Run(m.Value);
            char ch = m.Value[0];
            if (first || ch is '-' or '$' or '%' or '"' or '\'' or '|' or '>' or '<' or ';' or '&')
                run.SetResourceReference(TextElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            if (!char.IsWhiteSpace(ch))
                first = m.Value is "&&" or "||" or "|" or ";";
            t.Inlines.Add(run);
        }
    }
    void NewNote(object s, DependencyPropertyChangedEventArgs e) => Note(s, new());
    void Note(object s, RoutedEventArgs e)
    {
        if (s is not TextBlock { DataContext: Card c } t)
            return;
        t.Inlines.Clear();
        foreach (string part in Regex.Split(c.Item.Note, @"(https?://[^\s<>""')\]]+)"))
        {
            if (IsWeb(part))
            {
                var link = new Hyperlink(new Run(part));
                link.Click += (_, _) => Open(part);
                t.Inlines.Add(link);
            }
            else
                t.Inlines.Add(new Run(part));
        }
    }
}

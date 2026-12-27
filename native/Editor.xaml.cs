using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
namespace Panel;

public partial class Editor : Window
{
    readonly Entry? original;
    readonly Dictionary<string, PasswordBox> fields = new();
    readonly HashSet<string> removed = new();
    static readonly string[] engines = ["", "powershell5", "cmd"];
    internal Editor(Entry? item)
    {
        InitializeComponent();
        original = item;
        if (item != null)
        {
            Title = "编辑命令";
            TitleBox.Text = item.Name;
            Dir.Text = item.Cwd;
            Note.Text = item.Note;
            Auto.IsChecked = item.AutoStart;
            Engine.SelectedIndex = Math.Max(0, Array.IndexOf(engines, item.Engine));
            foreach (var v in item.Variables ?? [])
                fields[v.Name] = new()
                {
                    Password = v.Reveal()
                };
            Script.Text = item.Command;
        }
        Loaded += (_, _) => Script.Focus();
        // A modal owner receives WM_SETCURSOR instead of mouse input when disabled.
        System.Windows.Interop.HwndSource? source = null;
        nint OnOwner(nint h, int message, nint w, nint l, ref bool handled)
        {
            if (message == 0x20 && ((long)l >> 16 & 0xffff) == 0x201 && IsActive && SaveButton.IsEnabled)
                Dispatcher.BeginInvoke(Close);
            return 0;
        }
        SourceInitialized += (_, _) =>
        {
            if (Owner == null)
                return;
            source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(Owner).Handle);
            source?.AddHook(OnOwner);
        };
        Closed += (_, _) => source?.RemoveHook(OnOwner);
    }
    void PickDir(object s, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择工作目录" };
        if (picker.ShowDialog(this) == true)
            Dir.Text = picker.FolderName;
    }
    void PickFile(object s, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "可执行程序|*.exe;*.bat;*.cmd;*.ps1|所有文件|*.*" };
        if (file.ShowDialog(this) != true)
            return;
        Dir.Text = System.IO.Path.GetDirectoryName(file.FileName);
        Script.Text = Engine.SelectedIndex == 2 ? "\"" + file.FileName + "\"" : "& '" + file.FileName.Replace("'", "''") + "'";
    }
    IEnumerable<string> Names() => Entry.Tokens.Matches(Script.Text).Select(m => m.Groups[1].Value).Distinct().Except(removed);
    void Scan(object s, TextChangedEventArgs? e)
    {
        if (Vars == null)
            return;
        foreach (DockPanel old in Vars.Children)
            old.Children.Clear();
        Vars.Children.Clear();
        foreach (var name in Names())
        {
            var row = new DockPanel { Margin = new(0, 4, 0, 0) };
            var label = new Label { Content = "$" + "{" + name + "}", MaxWidth = 185 };
            row.Children.Add(label);
            var remove = new Button { Content = "移除", ToolTip = "保留占位符原文", Margin = new(8, 0, 0, 0) };
            DockPanel.SetDock(remove, Dock.Right);
            remove.Click += (_, _) => { removed.Add(name); fields.Remove(name); Scan(this, null); };
            row.Children.Add(remove);
            if (!fields.TryGetValue(name, out var box))
                fields[name] = box = new();
            row.Children.Add(box);
            Vars.Children.Add(row);
        }
    }
    async void Save(object s, RoutedEventArgs args)
    {
        if (!SaveButton.IsEnabled)
            return;
        SaveButton.IsEnabled = false;
        try
        {
            var item = new Entry(original?.Id ?? "", TitleBox.Text.Trim(), Script.Text.Trim(), engines[Engine.SelectedIndex],
                Dir.Text.Trim(), Auto.IsChecked == true, Note: Note.Text.Trim(), Variables: Names().Select(n => Secret.From(n, fields[n].Password)).ToArray());
            await Link.Call(new(original == null ? "add" : "edit", item.Id, item));
            if (IsVisible)
                DialogResult = true;
        }
        catch (Exception e) { Error.Text = e.Message; }
        finally { SaveButton.IsEnabled = true; }
    }
}

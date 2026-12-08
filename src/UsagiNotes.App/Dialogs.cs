using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using UsagiNotes.Core;

namespace UsagiNotes.App;

internal sealed class PaperDialog : Window
{
    internal StackPanel Body { get; } = new() { Margin = new Thickness(20,15,20,16) };
    internal StackPanel Footer { get; } = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12,6,14,12) };

    internal PaperDialog(Window? owner, string title, double width)
    {
        Title = title;
        if (owner != null) Owner = owner;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        ShowInTaskbar = owner == null;
        Width = width; SizeToContent = SizeToContent.Height;
        MaxHeight = Math.Max(240, owner != null ? Math.Min(SystemParameters.WorkArea.Height - 16, Math.Max(owner.ActualHeight, 420)) : SystemParameters.WorkArea.Height - 16);
        MaxWidth = Math.Max(240, SystemParameters.WorkArea.Width - 12);
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN");
        var outer = new Border { Background = Dialogs.BrushFor("Paper"), BorderBrush = Dialogs.BrushFor("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12) };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new Border { Background = Dialogs.BrushFor("Cream"), Padding = new Thickness(16,9,9,9), CornerRadius = new CornerRadius(12,12,0,0), BorderBrush = Dialogs.BrushFor("Line"), BorderThickness = new Thickness(0,0,0,1) };
        var row = new DockPanel();
        var close = Dialogs.Button("×", Close); close.Style = (Style)FindResource("FlatButton"); close.ToolTip = "关闭";
        AutomationProperties.SetName(close, "关闭");
        DockPanel.SetDock(close,Dock.Right); row.Children.Add(close);
        row.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
        header.Child = row;
        header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        layout.Children.Add(header);
        var scroll = new ScrollViewer { Content = Body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll,1); layout.Children.Add(scroll); Grid.SetRow(Footer,2); layout.Children.Add(Footer);
        outer.Child = layout; Content = outer;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }
}

internal static class Dialogs
{
    internal static Brush BrushFor(string key) => (Brush)Application.Current.FindResource(key);
    internal static Button Button(string label, Action action, bool primary = false)
    {
        var b = new Button { Content = label, MinHeight = 30, Margin = new Thickness(3,0,0,0) };
        if (primary) b.Style = (Style)Application.Current.FindResource("Primary");
        b.Click += (_, _) => action();
        return b;
    }
    private static TextBlock Label(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,8,0,7) };
    private static TextBlock Hint(string text) => new() { Text = text, Foreground = BrushFor("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0,4,0,8) };

    internal static DateOnly? Date(Window owner, string title, DateOnly value)
    {
        var d = new PaperDialog(owner, title, 310);
        var calendar = new System.Windows.Controls.Calendar { SelectedDate = value.ToDateTime(TimeOnly.MinValue), DisplayDate = value.ToDateTime(TimeOnly.MinValue), HorizontalAlignment = HorizontalAlignment.Center };
        d.Body.Children.Add(calendar);
        d.Footer.Children.Add(Button("确定", () => { d.DialogResult = true; }, true));
        return d.ShowDialog() == true && calendar.SelectedDate is { } day ? DateOnly.FromDateTime(day) : null;
    }

    internal sealed record ReminderChoice(DateTimeOffset? When, RepeatRule Repeat);
    internal static ReminderChoice? Reminder(Window owner, Note note)
    {
        var d = new PaperDialog(owner, "便签提醒", 360);
        var initial = note.ReminderAt?.ToLocalTime().LocalDateTime ?? DateTime.Now.AddMinutes(10);
        var date = new DatePicker { SelectedDate = initial.Date, SelectedDateFormat = DatePickerFormat.Short };
        var time = new TextBox { Text = initial.ToString("HH:mm"), MinHeight = 32 };
        var repeat = new ComboBox { ItemsSource = Enum.GetValues<RepeatRule>().Select(MainWindow.RepeatLabel), SelectedIndex = (int)note.Repeat, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        d.Body.Children.Add(Label("日期")); d.Body.Children.Add(date);
        d.Body.Children.Add(Label("本地时间（24 小时制）")); d.Body.Children.Add(time);
        d.Body.Children.Add(Label("重复")); d.Body.Children.Add(repeat);
        var error = Hint(""); error.Foreground = Brushes.Firebrick; d.Body.Children.Add(error);
        ReminderChoice? result = null;
        if (note.ReminderAt != null) d.Footer.Children.Add(Button("取消提醒", () => { result = new(null, RepeatRule.None); d.DialogResult = true; }));
        d.Footer.Children.Add(Button("保存提醒", () => {
            if (date.SelectedDate is not { } day || !TimeOnly.TryParseExact(time.Text.Trim(), new[] {"H:mm","HH:mm"}, CultureInfo.InvariantCulture, DateTimeStyles.None, out var hm))
            { error.Text = "请选择日期，并输入如 09:30 的时间。"; return; }
            var local = DateTime.SpecifyKind(day.Date + hm.ToTimeSpan(), DateTimeKind.Unspecified);
            if (TimeZoneInfo.Local.IsInvalidTime(local)) { error.Text = "当地夏令时跳过了这一时刻，请更换时间。"; return; }
            var at = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            if (at <= DateTimeOffset.Now) { error.Text = "提醒时间须晚于现在。"; return; }
            result = new(at, (RepeatRule)repeat.SelectedIndex); d.DialogResult = true;
        }, true));
        d.ShowDialog();
        return result;
    }

    internal static Note? History(Window owner, List<NoteRevision> revisions)
    {
        var d = new PaperDialog(owner, "版本历史", 500);
        Note? result = null;
        if (revisions.Count == 0) d.Body.Children.Add(Hint("这张便签暂时没有历史版本。"));
        else
        {
            var selection = new ComboBox { ItemsSource = revisions.Select((r,i) => $"{r.SavedAt.ToLocalTime():yyyy-MM-dd  HH:mm:ss}    ·    版本 {revisions.Count-i}"), MinHeight = 33, VerticalContentAlignment = VerticalAlignment.Center };
            var preview = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 210, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var metadata = Hint("");
            void PreviewVersion()
            {
                var n = revisions[selection.SelectedIndex].Snapshot;
                metadata.Text = n.Date.ToString("yyyy.MM.dd") + "   ·   " + (n.Priority == NotePriority.High ? "高优先级" : n.Priority == NotePriority.Low ? "低优先级" : "普通优先级") +
                    (n.ReminderAt is { } scheduled ? $"   ·   提醒 {scheduled.ToLocalTime():MM-dd HH:mm}（{MainWindow.RepeatLabel(n.Repeat)}）" : "");
                preview.Text = (string.IsNullOrEmpty(n.Title) ? "未命名便签" : n.Title) + "\n\n" + n.Body +
                    (n.Todos.Count == 0 ? "" : "\n\n" + string.Join("\n", n.Todos.Select(t => (t.Done ? "☑ " : "☐ ") + t.Text)));
                preview.ScrollToHome();
            }
            selection.SelectionChanged += (_, _) => { if (selection.SelectedIndex >= 0) PreviewVersion(); };
            d.Body.Children.Add(Label("选择版本")); d.Body.Children.Add(selection); d.Body.Children.Add(metadata); d.Body.Children.Add(preview);
            selection.SelectedIndex = 0;
            d.Footer.Children.Add(Button("恢复此版本", () => { result = revisions[selection.SelectedIndex].Snapshot; d.DialogResult = true; }, true));
        }
        d.ShowDialog(); return result;
    }

    internal static void Settings(Window owner, string preferencesFile, Action<Window> backup, Action<Window> restore, Action<double> opacity, Action savePreferences)
    {
        var d = new PaperDialog(owner, "设置与备份", 440);
        var opacityLabel = Label($"窗口不透明度   {owner.Opacity:P0}");
        var slider = new Slider { Minimum = .45, Maximum = 1, Value = owner.Opacity, TickFrequency = .05, IsSnapToTickEnabled = true, Margin = new Thickness(0,6,0,9) };
        AutomationProperties.SetName(slider, "窗口不透明度");
        slider.ValueChanged += (_, _) => { opacity(slider.Value); opacityLabel.Text = $"窗口不透明度   {slider.Value:P0}"; };
        d.Body.Children.Add(opacityLabel); d.Body.Children.Add(slider);
        var start = new CheckBox { Content = "登录 Windows 时启动并收至托盘", Margin = new Thickness(0,8,0,10) };
        try { start.IsChecked = Preferences.StartsWithWindows(); }
        catch (Exception ex) { start.IsEnabled = false; start.ToolTip = ex.Message; }
        var correcting = false;
        void ApplyStartup(object sender, RoutedEventArgs e)
        {
            if (correcting) return;
            try { Preferences.ChangeStartup(start.IsChecked == true); }
            catch (Exception ex)
            {
                correcting = true; start.IsChecked = !start.IsChecked; correcting = false;
                MessageBox.Show(d, ex.Message, "无法更改启动设置");
            }
        }
        start.Checked += ApplyStartup;
        start.Unchecked += ApplyStartup;
        d.Body.Children.Add(start);
        d.Body.Children.Add(new Separator { Margin = new Thickness(0,7,0,5) });
        d.Body.Children.Add(Label("本地数据"));
        var path = new TextBox { Text = Path.GetDirectoryName(preferencesFile), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        d.Body.Children.Add(path);
        d.Body.Children.Add(Hint("便签、待办和历史版本使用 Windows 帐户加密。恢复备份需要原 Windows 用户的加密凭据。"));
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(Button("创建备份…", () => backup(d)));
        actions.Children.Add(Button("从备份恢复…", () => restore(d)));
        d.Body.Children.Add(actions);
        d.Footer.Children.Add(Button("完成", d.Close, true));
        d.Closed += (_, _) => savePreferences();
        d.ShowDialog();
    }
}

internal sealed class ReminderAlert : Window
{
    internal event Action? Confirm;
    internal ReminderAlert(Note note)
    {
        Title = "Usagi Notes · 便签提醒";
        AutomationProperties.SetAutomationId(this, "ReminderWindow");
        Topmost = true;
        Width = 350; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        var border = new Border { Background = Dialogs.BrushFor("Cream"), BorderThickness = new Thickness(1), BorderBrush = Dialogs.BrushFor("Line"), CornerRadius = new CornerRadius(12), Padding = new Thickness(20) };
        var stack = new StackPanel();
        var top = new DockPanel();
        var rabbit = new Image { Source = (ImageSource)FindResource("Rabbit"), Width = 48, Height = 46, Margin = new Thickness(0,0,12,0) };
        DockPanel.SetDock(rabbit, Dock.Left); top.Children.Add(rabbit);
        top.Children.Add(new TextBlock { Text = "便签提醒", FontSize = 14, Foreground = Dialogs.BrushFor("Muted"), VerticalAlignment = VerticalAlignment.Center });
        top.MouseLeftButtonDown += (_,e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        stack.Children.Add(top);
        var title = new TextBlock { Text = string.IsNullOrWhiteSpace(note.Title) ? "未命名便签" : note.Title, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 80, FontWeight = FontWeights.Bold, FontSize = 22, Margin = new Thickness(0,12,0,6) };
        AutomationProperties.SetAutomationId(title,"ReminderTitle"); stack.Children.Add(title);
        stack.Children.Add(new TextBlock { Text = note.ReminderAt!.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + "   ·   " + MainWindow.RepeatLabel(note.Repeat), Foreground = Dialogs.BrushFor("Muted"), FontSize = 12 });
        var confirm = Dialogs.Button("知道了", () => Confirm?.Invoke(), true);
        confirm.Margin = new Thickness(0,18,0,0); AutomationProperties.SetAutomationId(confirm, "AcknowledgeReminder");
        stack.Children.Add(confirm);
        border.Child = stack; Content = border;
    }
}

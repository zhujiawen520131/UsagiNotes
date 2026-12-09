using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using UsagiNotes.Core;
using Forms = System.Windows.Forms;

namespace UsagiNotes.App;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
    private readonly NoteStore store;
    private readonly string preferencesFile;
    private readonly Preferences preferences;
    private readonly List<NoteCard> cards;
    private readonly Forms.NotifyIcon tray;
    private readonly System.Drawing.Icon trayIcon;
    private readonly DispatcherTimer clock;
    private NoteCard? current;
    private DateOnly? dateFilter;
    private bool filterToday;
    private bool changing;
    private bool dirty;
    private bool exiting;
    private DateOnly lastDay;
    private ReminderAlert? alert;
    private bool folded;
    private bool browsing;
    private readonly WindowChrome editorChrome;
    private bool Narrow => ActualWidth > 0 && ActualWidth < 620;

    public MainWindow(NoteStore store, string home)
    {
        this.store = store;
        preferencesFile = Path.Combine(home, "settings.json");
        preferences = Preferences.Load(preferencesFile);
        cards = store.List().Select(n => new NoteCard(n)).ToList();
        if (cards.Count == 0) { var note = new Note(); store.Save(note); cards.Add(new NoteCard(note)); }
        changing = true;
        InitializeComponent();
        editorChrome = WindowChrome.GetWindowChrome(this);
        changing = false;
        RefreshList();
        UpdateToday();
        Topmost = preferences.Pinned;
        Opacity = Math.Clamp(preferences.Opacity, .45, 1);
        RefreshPin();

        trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开便签", null, (_, _) => ShowEditor());
        menu.Items.Add("新建便签", null, (_, _) => { ShowEditor(); CreateNote(); });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => RequestExit());
        tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "Usagi Notes · 乌萨奇便签", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowEditor(); };
        SourceInitialized += (_, _) => WindowPlacement.Restore(this, preferences);
        SizeChanged += (_, _) => UpdateLayoutMode();
        PreviewKeyDown += Shortcut;
        Closing += OnWindowClosing;
        Closed += (_, _) => ReleaseDesktopResources();
        clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        clock.Tick += (_, _) => { UpdateToday(); CheckReminders(); };
        clock.Start();
        SystemEvents.PowerModeChanged += PowerChanged;
        SystemEvents.DisplaySettingsChanged += DisplayChanged;
        ContentRendered += FirstRender;
    }

    private void FirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= FirstRender;
        // On a mixed-DPI desktop WPF can resize once when the initial HWND changes
        // monitors. Reapply the saved DIP size after WPF adopts the destination DPI.
        if (!folded) WindowPlacement.Restore(this, preferences);
        CheckReminders();
    }

    private sealed class NoteCard : INotifyPropertyChanged
    {
        public NoteCard(Note note) => Note = note;
        public Note Note { get; set; }
        public string Title => string.IsNullOrWhiteSpace(Note.Title) ? "未命名便签" : Note.Title;
        public string Preview
        {
            get
            {
                var text = Note.Body.Trim();
                if (text.Length == 0) text = Note.Todos.FirstOrDefault()?.Text ?? "";
                if (text.Length > 160) text = text[..160];
                return text.Length == 0 ? "空白便签" : text.Replace('\r', ' ').Replace('\n', ' ');
            }
        }
        public string Badge => Note.Priority switch { NotePriority.High => "高优先", NotePriority.Low => "低优先", _ => "" };
        public string DateLabel => Note.Date.ToString("yyyy.MM.dd") + (Note.Todos.Count == 0 ? "" : $"    ·    {Note.Todos.Count(t => t.Done)}/{Note.Todos.Count} 项");
        public bool Matches(string query) => new[] { Note.Title, Note.Body }.Concat(Note.Todos.Select(t => t.Text))
                .Any(t => t.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    private void RefreshList(NoteCard? prefer = null)
    {
        if (changing) return;
        var search = SearchNotes.Text.Trim();
        var shown = cards.Where(c => (!dateFilter.HasValue || c.Note.Date == dateFilter.Value) && c.Matches(search))
                         .OrderByDescending(c => c.Note.UpdatedAt).ToList();
        var target = prefer ?? current;
        if (target == null || !shown.Contains(target)) target = shown.FirstOrDefault();
        changing = true;
        NoteList.ItemsSource = shown;
        NoteList.SelectedItem = target;
        CountLabel.Text = $"{shown.Count} 张";
        NoMatches.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterButton.Content = filterToday ? "今天  ▾" : dateFilter?.ToString("MM月dd日") + (dateFilter.HasValue ? "  ▾" : "全部日期  ▾");
        changing = false;
        if (target != current || target == null) OpenCard(target);
    }

    private void OpenCard(NoteCard? card)
    {
        changing = true;
        current = card;
        dirty = false;
        UpdateLayoutMode();
        if (card != null)
        {
            NoteTitle.Text = card.Note.Title;
            NoteBody.Text = card.Note.Body;
            UpdateDetails();
            BuildTodos();
            Saved();
        }
        changing = false;
    }

    private bool Persist()
    {
        if (!dirty || current == null) return true;
        try
        {
            store.Save(current.Note);
            dirty = false;
            current.Refresh();
            Saved();
            return true;
        }
        catch (Exception ex)
        {
            SaveStatus.Text = "保存失败 · Ctrl+S 重试";
            SaveStatus.ToolTip = ex.Message;
            SaveStatus.Foreground = Brushes.Firebrick;
            return false;
        }
    }

    private void Saved()
    {
        SaveStatus.Text = "已保存  " + current!.Note.UpdatedAt.ToLocalTime().ToString("HH:mm");
        SaveStatus.ToolTip = "已加密保存至本机";
        SaveStatus.Foreground = (Brush)FindResource("Muted");
    }

    private bool CanLeave()
    {
        if (Persist()) return true;
        MessageBox.Show(this, "当前更改尚未保存。请检查磁盘空间和数据目录权限，然后重试。\n\n" + SaveStatus.ToolTip,
            "保存失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void Changed()
    {
        if (changing || current == null) return;
        dirty = true;
        Persist();
    }

    private void EditorTextChanged(object sender, TextChangedEventArgs e)
    {
        if (changing || current == null) return;
        current.Note.Title = NoteTitle.Text;
        current.Note.Body = NoteBody.Text;
        Changed();
    }

    private void SelectedNoteChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changing || NoteList.SelectedItem is not NoteCard selected || current == selected) return;
        if (CanLeave()) { browsing = false; OpenCard(selected); }
        else { changing = true; NoteList.SelectedItem = current; changing = false; }
    }

    private void FilterChanged(object sender, TextChangedEventArgs e)
    {
        if (!changing && CanLeave()) RefreshList();
    }

    private void AddNote(object sender, RoutedEventArgs e) => CreateNote();
    private void CreateNote()
    {
        if (!CanLeave()) return;
        RunUi(() => {
            var note = new Note { Date = dateFilter ?? DateOnly.FromDateTime(DateTime.Today) };
            store.Save(note);
            var card = new NoteCard(note);
            cards.Add(card);
            browsing = false;
            changing = true; SearchNotes.Clear(); changing = false;
            RefreshList(card);
            NoteTitle.Focus();
        });
    }

    private void UpdateToday()
    {
        var day = DateOnly.FromDateTime(DateTime.Today);
        if (lastDay == day) return;
        lastDay = day;
        TodayLabel.Text = DateTime.Today.ToString("M月d日  dddd", Chinese);
        if (filterToday && CanLeave()) { dateFilter = day; RefreshList(); }
    }

    private static string PriorityLabel(NotePriority p) => p switch { NotePriority.High => "高优先级", NotePriority.Low => "低优先级", _ => "普通优先级" };
    internal static string RepeatLabel(RepeatRule r) => r switch { RepeatRule.Daily => "每天", RepeatRule.Weekly => "每周", RepeatRule.Monthly => "每月", _ => "仅一次" };

    private void UpdateDetails()
    {
        var n = current!.Note;
        DateButton.Content = n.Date.ToString("yyyy年M月d日") + "  ▾";
        PriorityButton.Content = PriorityLabel(n.Priority) + "  ▾";
        PriorityButton.Background = n.Priority == NotePriority.High ? Brushes.Moccasin : (Brush)FindResource("Cream");
        ReminderButton.Content = n.ReminderAt == null ? "设置提醒" : "提醒已开启";
        ReminderButton.ToolTip = n.ReminderAt == null ? "定时与重复提醒" :
            n.ReminderAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm") + " · " + RepeatLabel(n.Repeat);
        TodoCount.Text = n.Todos.Count == 0 ? "" : $"{n.Todos.Count(t => t.Done)} / {n.Todos.Count}";
    }

    private static void PopMenu(Button source, params (string Title, Action Action)[] choices)
    {
        var menu = new ContextMenu { PlacementTarget = source, Placement = PlacementMode.Bottom };
        foreach (var choice in choices)
        {
            var item = new MenuItem { Header = choice.Title };
            item.Click += (_, _) => choice.Action();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void FilterMenu(object sender, RoutedEventArgs e)
    {
        void Apply(DateOnly? date, bool today) { if (CanLeave()) { dateFilter = date; filterToday = today; RefreshList(); } }
        PopMenu((Button)sender, ("全部日期", () => Apply(null, false)), ("今天", () => Apply(DateOnly.FromDateTime(DateTime.Today), true)),
            ("选择日期…", () => { if (Dialogs.Date(this, "按日期查看", dateFilter ?? lastDay) is { } date) Apply(date, false); }));
    }

    private void PickDate(object sender, RoutedEventArgs e)
    {
        if (current == null || Dialogs.Date(this, "归档日期", current.Note.Date) is not { } date) return;
        current.Note.Date = date; Changed(); UpdateDetails();
        if (!dirty) RefreshList();
    }

    private void PriorityMenu(object sender, RoutedEventArgs e)
    {
        void Set(NotePriority p) { if (current != null) { current.Note.Priority = p; Changed(); UpdateDetails(); } }
        PopMenu((Button)sender, ("高优先级", () => Set(NotePriority.High)), ("普通优先级", () => Set(NotePriority.Normal)), ("低优先级", () => Set(NotePriority.Low)));
    }

    private void BuildTodos()
    {
        Todos.Children.Clear();
        if (current != null) foreach (var item in current.Note.Todos) AddTodoRow(item);
    }

    private TextBox AddTodoRow(TodoItem item)
    {
        var grid = new Grid { Margin = new Thickness(0,1,0,1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var check = new CheckBox { IsChecked = item.Done, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2,0,8,0) };
        AutomationProperties.SetName(check, "完成待办");
        var edit = new TextBox { Text = item.Text, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            Padding = new Thickness(3,4,3,4), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(edit, "待办内容");
        void Decoration() { edit.TextDecorations = item.Done ? TextDecorations.Strikethrough : null; edit.Foreground = (Brush)FindResource(item.Done ? "Muted" : "Ink"); }
        Decoration();
        var remove = new Button { Content = "×", Style = (Style)FindResource("FlatButton"), ToolTip = "删除这项待办", Padding = new Thickness(7,2,7,2) };
        AutomationProperties.SetName(remove, "删除待办");
        edit.TextChanged += (_, _) => { item.Text = edit.Text; Changed(); };
        void UpdateCheck(object sender, RoutedEventArgs e) { item.Done = check.IsChecked == true; Decoration(); Changed(); UpdateDetails(); }
        check.Checked += UpdateCheck;
        check.Unchecked += UpdateCheck;
        remove.Click += (_, _) => { if (current != null) { current.Note.Todos.Remove(item); Todos.Children.Remove(grid); Changed(); UpdateDetails(); } };
        grid.Children.Add(check); Grid.SetColumn(edit,1); grid.Children.Add(edit); Grid.SetColumn(remove,2); grid.Children.Add(remove);
        Todos.Children.Add(grid);
        return edit;
    }

    private void AddTodo(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var item = new TodoItem(); current.Note.Todos.Add(item);
        var edit = AddTodoRow(item);
        Changed(); UpdateDetails(); edit.Focus(); edit.BringIntoView();
    }

    private void NoteMenu(object sender, RoutedEventArgs e) => PopMenu((Button)sender, ("删除便签…", () => {
        if (current == null || !CanLeave()) return;
        if (MessageBox.Show(this, "删除这张便签及其历史版本？", "删除便签", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RunUi(() => { store.Delete(current.Note.Id); cards.Remove(current); RefreshList(); InvalidateAlert(); });
    }));

    private void EditReminder(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        if (Dialogs.Reminder(this, current.Note) is not { } result) return;
        current.Note.ReminderAt = result.When; current.Note.Repeat = result.Repeat;
        Changed(); UpdateDetails(); InvalidateAlert();
    }

    private void OpenHistory(object sender, RoutedEventArgs e)
    {
        if (current == null || !CanLeave()) return;
        RunUi(() => {
            if (Dialogs.History(this, store.History(current.Note.Id)) is not { } snapshot) return;
            store.Save(snapshot);
            current.Note = snapshot; current.Refresh(); OpenCard(current);
            RefreshList(); InvalidateAlert();
        });
    }

    private void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (!CanLeave()) return;
        RunUi(() => Dialogs.Settings(this, preferencesFile, Backup, Restore, alpha => {
            Opacity = alpha; preferences.Opacity = alpha;
        }, SavePreferences));
    }

    private void Backup(Window owner)
    {
        var dlg = new SaveFileDialog { InitialDirectory = Path.GetDirectoryName(preferencesFile), Title = "备份便签和历史记录", Filter = "加密便签备份 (*.usagi)|*.usagi", FileName = $"UsagiNotes-{DateTime.Now:yyyyMMdd-HHmm}.usagi" };
        if (dlg.ShowDialog(owner) != true) return;
        RunUi(() => {
            if (!string.Equals(Path.GetExtension(dlg.FileName), ".usagi", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请使用 .usagi 扩展名保存备份。");
            store.Backup(dlg.FileName);
            MessageBox.Show(owner, "已创建加密备份。", "备份完成");
        }, owner);
    }

    private void Restore(Window owner)
    {
        var dlg = new OpenFileDialog { InitialDirectory = Path.GetDirectoryName(preferencesFile), Title = "从备份恢复", Filter = "加密便签备份 (*.usagi)|*.usagi|所有文件 (*.*)|*.*" };
        if (dlg.ShowDialog(owner) != true) return;
        if (MessageBox.Show(owner, "恢复将替换当前全部便签和历史记录。继续恢复？", "恢复备份", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        RunUi(() => {
            store.Restore(dlg.FileName);
            cards.Clear(); cards.AddRange(store.List().Select(n => new NoteCard(n)));
            changing = true; SearchNotes.Clear(); changing = false;
            dateFilter = null; filterToday = false;
            RefreshList(); InvalidateAlert();
            MessageBox.Show(owner, $"已恢复 {cards.Count} 张便签。", "恢复完成");
        }, owner);
    }

    private void RunUi(Action action, Window? owner = null)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(owner ?? this, ex.Message, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost; preferences.Pinned = Topmost; RefreshPin(); SavePreferences();
    }
    private void RefreshPin() { PinLabel.Text = Topmost ? "已置顶" : "置顶"; PinButton.Background = Topmost ? (Brush)FindResource("Honey") : Brushes.Transparent; }
    private void SavePreferences() => RunUi(() => { if (!folded) WindowPlacement.Remember(this, preferences); preferences.Save(preferencesFile); });

    private void UpdateLayoutMode()
    {
        if (folded) return;
        bool single = Narrow;
        bool showList = single && (browsing || current == null);
        bool shortList = ActualHeight > 0 && ActualHeight < 380;
        ListMasthead.Visibility = shortList ? Visibility.Collapsed : Visibility.Visible;
        SidebarLayout.Margin = shortList ? new Thickness(12, 6, 12, 5) : new Thickness(16, 18, 16, 12);
        CompactList.Visibility = single ? Visibility.Visible : Visibility.Collapsed;
        CompactList.Content = showList ? (current == null ? "便签列表" : "返回编辑") : "便签列表";
        Brand.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
        PinLabel.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
        Sidebar.Visibility = !single || showList ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = showList ? new GridLength(1, GridUnitType.Star) :
            new GridLength(single ? 0 : ActualWidth < 760 ? 190 : 245);
        Grid.SetColumnSpan(Sidebar, showList ? 2 : 1);
        EditorRegion.Visibility = current != null && !showList ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = current == null && !single ? Visibility.Visible : Visibility.Collapsed;
        Sheet.Margin = ActualWidth < 760 ? new Thickness(14, 15, 14, 10) : new Thickness(30, 26, 30, 20);
    }

    private void ToggleList(object sender, RoutedEventArgs e)
    {
        if (!CanLeave()) return;
        browsing = !browsing; UpdateLayoutMode();
    }

    private void ChooseListItem(object sender, MouseButtonEventArgs e)
    {
        if (Narrow && current != null && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(NoteList, source) is ListBoxItem { IsSelected: true })
        { browsing = false; UpdateLayoutMode(); }
    }

    private void ChooseListKey(object sender, KeyEventArgs e)
    {
        if (Narrow && e.Key == Key.Enter && current != null)
        { browsing = false; UpdateLayoutMode(); NoteTitle.Focus(); e.Handled = true; }
    }

    private void CollapseWindow(object sender, RoutedEventArgs e)
    {
        if (folded || !CanLeave()) return;
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        SavePreferences();
        folded = true;
        Header.Visibility = Workspace.Visibility = Visibility.Collapsed;
        FoldBar.Visibility = Visibility.Visible;
        FoldTitle.Text = current?.Title ?? "Usagi Notes";
        ResizeMode = ResizeMode.NoResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = WindowPlacement.FoldedSize.Height,
            ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false });
        WindowPlacement.ResizeAtCurrentPosition(this, WindowPlacement.FoldedSize, WindowPlacement.FoldedSize);
    }

    private void ExpandWindow(object sender, RoutedEventArgs e) => Expand();

    private void Expand()
    {
        if (!folded) return;
        folded = false;
        FoldBar.Visibility = Visibility.Collapsed;
        Header.Visibility = Workspace.Visibility = Visibility.Visible;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, editorChrome);
        WindowPlacement.ResizeAtCurrentPosition(this, new Size(preferences.Width, preferences.Height), WindowPlacement.EditorMinimum);
        UpdateLayoutMode();
    }
    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is Grid && e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void HideWindow(object sender, RoutedEventArgs e) { if (CanLeave()) { SavePreferences(); Hide(); } }
    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (exiting) return;
        e.Cancel = true;
        if (CanLeave()) { SavePreferences(); Hide(); }
    }
    internal void ShowEditor() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Expand(); Activate(); }
    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        if (e.Key == Key.N) { e.Handled = true; Expand(); CreateNote(); }
        if (e.Key == Key.F) { e.Handled = true; Expand(); browsing = Narrow; UpdateLayoutMode(); SearchNotes.Focus(); SearchNotes.SelectAll(); }
        if (e.Key == Key.S) { e.Handled = true; CanLeave(); }
    }
    private void RequestExit() { if (!CanLeave()) return; PrepareExit(); Application.Current.Shutdown(); }
    internal void PrepareExit() { exiting = true; Persist(); SavePreferences(); }

    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(new Action(() => { UpdateToday(); CheckReminders(); }));
    }
    private void DisplayChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() => {
        if (folded) WindowPlacement.ResizeAtCurrentPosition(this, WindowPlacement.FoldedSize, WindowPlacement.FoldedSize);
        else WindowPlacement.RecoverAfterDisplayChange(this, preferences);
    }));
    private void InvalidateAlert()
    {
        alert?.Close();
        Dispatcher.BeginInvoke(new Action(CheckReminders));
    }
    private void CheckReminders()
    {
        if (exiting || alert != null) return;
        try
        {
            var note = store.Due(DateTimeOffset.Now).FirstOrDefault();
            if (note?.ReminderAt is not { } scheduled) return;
            var popup = new ReminderAlert(note);
            alert = popup;
            popup.Confirm += () => RunUi(() => {
                if (!CanLeave()) return;
                store.Acknowledge(note.Id, scheduled, DateTimeOffset.Now);
                var card = cards.FirstOrDefault(c => c.Note.Id == note.Id);
                if (card != null && store.List().FirstOrDefault(n => n.Id == note.Id) is { } updated)
                {
                    card.Note.ReminderAt = updated.ReminderAt;
                    card.Note.Repeat = updated.Repeat;
                    if (card == current) UpdateDetails();
                }
                popup.Close();
                Dispatcher.BeginInvoke(new Action(CheckReminders));
            }, popup);
            popup.Closed += (_, _) => { if (alert == popup) alert = null; };
            popup.Show();
        }
        catch (Exception ex) { alert = null; SaveStatus.Text = "提醒读取失败"; SaveStatus.ToolTip = ex.Message; }
    }
    private void ReleaseDesktopResources()
    {
        exiting = true; clock.Stop(); alert?.Close();
        SystemEvents.PowerModeChanged -= PowerChanged;
        SystemEvents.DisplaySettingsChanged -= DisplayChanged;
        tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); trayIcon.Dispose();
    }
}

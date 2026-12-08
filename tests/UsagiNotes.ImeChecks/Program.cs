using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using UsagiNotes.Core;
using UsagiNotes.App;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Key { public ushort Vk, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit, Size=40)]
    private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public Key Key; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] events, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.SequenceEqual(["--geometry"])) return CheckGeometry();
        string profile = Path.Combine(Path.GetTempPath(), "UsagiIME-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        Environment.SetEnvironmentVariable("USAGI_NOTES_HOME", profile);
        var app = new UsagiNotes.App.App();
        app.InitializeComponent();
        bool passed = false;
        app.Startup += (_, _) => app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            var originalLanguage = InputLanguageManager.Current.CurrentInputLanguage;
            var originalIme = InputMethod.Current.ImeState;
            var originalMode = InputMethod.Current.ImeConversionMode;
            try
            {
                var window = app.MainWindow;
                var editor = (TextBox)window.FindName("NoteBody");
                window.Activate();
                Keyboard.Focus(editor);
                InputLanguageManager.Current.CurrentInputLanguage = CultureInfo.GetCultureInfo("zh-CN");
                InputMethod.Current.ImeState = InputMethodState.On;
                InputMethod.Current.ImeConversionMode = ImeConversionModeValues.Native;
                await Task.Delay(400);
                var imeState = InputMethod.Current.ImeState;
                Console.WriteLine($"语言={InputLanguageManager.Current.CurrentInputLanguage.Name} HKL={GetKeyboardLayout(0):x} 输入法={imeState} 焦点={editor.IsKeyboardFocused}");
                if (!editor.IsKeyboardFocused || imeState != InputMethodState.On) throw new InvalidOperationException("当前桌面无法激活测试窗口输入法。");
                int starts = 0, updates = 0, commits = 0;
                editor.AddHandler(TextCompositionManager.PreviewTextInputStartEvent, new TextCompositionEventHandler((_, _) => starts++), true);
                editor.AddHandler(TextCompositionManager.PreviewTextInputUpdateEvent, new TextCompositionEventHandler((_, _) => updates++), true);
                editor.AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler((_, _) => commits++), true);
                var handle = new WindowInteropHelper(window).Handle;
                // Abort immediately if the isolated test window loses foreground or editor focus.
                foreach (char c in "NIHAO ")
                {
                    if (GetForegroundWindow() != handle || !editor.IsKeyboardFocused) throw new InvalidOperationException("测试窗口已失去焦点，终止输入。");
                    var down = new Input { Type = 1, Key = new Key { Vk = c } };
                    var up = down;
                    up.Key.Flags = 2;
                    if (SendInput(2, [down, up], Marshal.SizeOf<Input>()) != 2) throw new InvalidOperationException("无法在测试窗口输入。");
                    await Task.Delay(160);
                }
                await Task.Delay(900);
                Console.WriteLine($"组合开始={starts} 更新={updates} 提交={commits} 测试编辑框内容={editor.Text}");
                if (starts == 0 || !editor.Text.Contains("你好", StringComparison.Ordinal)) throw new InvalidOperationException("没有观察到从拼音组合提交“你好”。");
                using var store = new NoteStore(Path.Combine(profile, "notes.db"));
                if (store.List().Single().Body != editor.Text) throw new InvalidOperationException("拼音上屏与持久化正文不同。");
                passed = true;
                Console.WriteLine("PASS 拼音逐键组合、候选确认、中文上屏与自动保存");
            }
            catch (Exception ex) { Console.WriteLine(ex.Message); }
            finally
            {
                InputLanguageManager.Current.CurrentInputLanguage = originalLanguage;
                if (originalIme != InputMethodState.DoNotCare) InputMethod.Current.ImeState = originalIme;
                if (originalMode != ImeConversionModeValues.DoNotCare) InputMethod.Current.ImeConversionMode = originalMode;
                app.Shutdown();
            }
        }));
        app.Run();
        Directory.Delete(profile, true);
        return passed ? 0 : 1;
    }

    private static int CheckGeometry()
    {
        var minimum = new Size(620, 410);
        var preferences = new Preferences { Width = 920, Height = 620, X = .5, Y = .5 };
        var left = WindowPlacement.CalculateBounds(new(-2560, 0, 2560, 1400), 1.25, preferences, minimum);
        if (left != new System.Drawing.Rectangle(-1855, 312, 1150, 775)) throw new InvalidOperationException("125% 左侧屏幕坐标错误：" + left);
        preferences.X = .75;
        preferences.Y = .25;
        var right = WindowPlacement.CalculateBounds(new(2560, 0, 3840, 2060), 2, preferences, minimum);
        if (right != new System.Drawing.Rectangle(4060, 205, 1840, 1240)) throw new InvalidOperationException("200% 右侧屏幕坐标错误：" + right);
        var top = new System.Drawing.Rectangle(-1024, -768, 1024, 728);
        preferences.Width = 11000;
        preferences.Height = 11000;
        preferences.X = -10;
        preferences.Y = 20;
        if (WindowPlacement.CalculateBounds(top, 2, preferences, minimum) != top) throw new InvalidOperationException("上方小屏没有夹到工作区");
        Console.WriteLine("PASS 125% 左屏负坐标、200% 右屏比例定位、200% 上方小屏尺寸和位置限制");
        return 0;
    }
}

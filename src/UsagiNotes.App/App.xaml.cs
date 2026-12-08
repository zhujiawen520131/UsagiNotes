using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows;
using UsagiNotes.Core;

namespace UsagiNotes.App;

public partial class App : Application
{
    private Mutex? instance;
    private bool ownsInstance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? activationListener;
    private NoteStore? store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var home = Environment.GetEnvironmentVariable("USAGI_NOTES_HOME");
            if (string.IsNullOrWhiteSpace(home))
                home = File.Exists(LocalFiles.RequireLocalPath(Path.Combine(AppContext.BaseDirectory, "portable.flag")))
                    ? Path.Combine(AppContext.BaseDirectory, "Data")
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UsagiNotes");
            home = Path.TrimEndingDirectorySeparator(LocalFiles.RequireLocalPath(home));
            var sid = WindowsIdentity.GetCurrent().User?.Value;
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sid + "|" + home.ToUpperInvariant())));
            var instanceName = @"Local\UsagiNotes-" + hash;
            instance = new Mutex(false, instanceName);
            try { ownsInstance = instance.WaitOne(0); }
            catch (AbandonedMutexException) { ownsInstance = true; }
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + "-show");
            if (!ownsInstance) { activate.Set(); Shutdown(); return; }

            Directory.CreateDirectory(home);
            store = new NoteStore(Path.Combine(home, "notes.db"));
            var window = new MainWindow(store, home);
            MainWindow = window;
            activationListener = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) =>
                Dispatcher.BeginInvoke(new Action(window.ShowEditor)), null, -1, false);
            window.Show();
            if (e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase)) window.Hide();
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开便签。请检查数据目录是否可写，以及当前 Windows 帐户是否有权读取已有数据。\n\n" + ex.Message,
                "Usagi Notes", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        if (MainWindow is MainWindow editor) editor.PrepareExit();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationListener?.Unregister(null);
        activate?.Dispose();
        store?.Dispose();
        if (ownsInstance) instance?.ReleaseMutex();
        instance?.Dispose();
        base.OnExit(e);
    }
}

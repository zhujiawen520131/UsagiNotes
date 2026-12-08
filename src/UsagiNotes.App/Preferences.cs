using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using UsagiNotes.Core;

namespace UsagiNotes.App;

internal sealed class Preferences
{
    public double Opacity { get; set; } = 1;
    public bool Pinned { get; set; }
    public string Monitor { get; set; } = "";
    public double Width { get; set; } = 920;
    public double Height { get; set; } = 620;
    public double X { get; set; } = .5;
    public double Y { get; set; } = .45;

    internal static Preferences Load(string file)
    {
        LocalFiles.RequireLocalPath(file);
        if (!File.Exists(file)) return new();
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file)) ?? new(); }
        catch (JsonException) { return new(); }
    }

    internal void Save(string file)
    {
        LocalFiles.RequireLocalPath(file);
        var staging = Path.Combine(Path.GetDirectoryName(file)!, $".preferences-{Guid.NewGuid():N}.tmp");
        using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                JsonSerializer.Serialize(output, this, new JsonSerializerOptions { WriteIndented = true });
                output.Flush(true);
            }
            catch
            {
                output.Dispose();
                File.Delete(staging);
                throw;
            }
        }
        try { File.Move(staging, file, true); }
        finally { File.Delete(staging); }
    }

    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string StartupCommand => "\"" + Environment.ProcessPath + "\" --tray";
    internal static bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupKey);
        return string.Equals(key?.GetValue("UsagiNotes") as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
    }
    internal static void ChangeStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (enabled) key.SetValue("UsagiNotes", StartupCommand);
        else if (StartsWithWindows()) key.DeleteValue("UsagiNotes", false);
    }
}

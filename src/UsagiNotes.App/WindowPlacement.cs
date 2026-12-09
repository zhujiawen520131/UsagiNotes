using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

[assembly: InternalsVisibleTo("UsagiNotes.ImeChecks")]

namespace UsagiNotes.App;

internal static class WindowPlacement
{
    internal static readonly Size EditorMinimum = new(300, 260);
    internal static readonly Size FoldedSize = new(220, 44);
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { internal int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);

    internal static void Restore(Window window, Preferences prefs)
    {
        var screen = Forms.Screen.AllScreens.FirstOrDefault(s => s.DeviceName == prefs.Monitor) ?? Forms.Screen.PrimaryScreen!;
        var area = screen.WorkingArea;
        var monitor = MonitorFromPoint(new NativePoint { X = area.Left + area.Width/2, Y = area.Top + area.Height/2 }, 2);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        var bounds = CalculateBounds(area, scale, prefs, EditorMinimum);
        window.MinWidth = Math.Min(EditorMinimum.Width, area.Width / scale);
        window.MinHeight = Math.Min(EditorMinimum.Height, area.Height / scale);
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);
    }

    // Anchor the resized window to the current bar/editor rather than its previous monitor.
    internal static void ResizeAtCurrentPosition(Window window, Size size, Size minimum)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var old)) return;
        var area = Forms.Screen.FromHandle(hwnd).WorkingArea;
        var monitor = MonitorFromPoint(new NativePoint { X = area.Left + area.Width / 2, Y = area.Top + area.Height / 2 }, 2);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
        window.MinWidth = Math.Min(minimum.Width, area.Width / scale);
        window.MinHeight = Math.Min(minimum.Height, area.Height / scale);
        var width = Math.Min(area.Width, (int)Math.Round(Math.Max(window.MinWidth, size.Width) * scale));
        var height = Math.Min(area.Height, (int)Math.Round(Math.Max(window.MinHeight, size.Height) * scale));
        var x = Math.Clamp(old.Left, area.Left, area.Right - width);
        var y = Math.Clamp(old.Top, area.Top, area.Bottom - height);
        SetWindowPos(hwnd, IntPtr.Zero, x, y, width, height, 0x14);
    }

    internal static System.Drawing.Rectangle CalculateBounds(System.Drawing.Rectangle workArea, double scale, Preferences prefs, Size minimum)
    {
        var width = Math.Min(workArea.Width, (int)Math.Round(Math.Clamp(prefs.Width, minimum.Width, 9000) * scale));
        var height = Math.Min(workArea.Height, (int)Math.Round(Math.Clamp(prefs.Height, minimum.Height, 9000) * scale));
        var x = workArea.Left + (int)Math.Round((workArea.Width - width) * Math.Clamp(prefs.X, 0, 1));
        var y = workArea.Top + (int)Math.Round((workArea.Height - height) * Math.Clamp(prefs.Y, 0, 1));
        return new System.Drawing.Rectangle(x, y, width, height);
    }
    internal static void Remember(Window window, Preferences prefs)
    {
        if (window.WindowState != WindowState.Normal || !window.IsVisible) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var rect)) return;
        var screen = Forms.Screen.FromHandle(hwnd);
        var area = screen.WorkingArea;
        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        var scale = GetDpiForWindow(hwnd) / 96d;
        if (width <= 0 || height <= 0 || scale <= 0) return;
        prefs.Width = width / scale; prefs.Height = height / scale;
        prefs.Monitor = screen.DeviceName;
        prefs.X = Math.Clamp((rect.Left - area.Left) / (double)Math.Max(1, area.Width - width), 0, 1);
        prefs.Y = Math.Clamp((rect.Top - area.Top) / (double)Math.Max(1, area.Height - height), 0, 1);
    }

    internal static void RecoverAfterDisplayChange(Window window, Preferences prefs)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var r)) return;
        var bounds = Forms.Screen.FromHandle(hwnd).WorkingArea;
        if (r.Left < bounds.Left || r.Top < bounds.Top || r.Right > bounds.Right || r.Bottom > bounds.Bottom)
            Restore(window, prefs);
    }
}

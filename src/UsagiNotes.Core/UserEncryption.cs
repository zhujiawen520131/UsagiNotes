using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace UsagiNotes.Core;

internal static class UserEncryption
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob { public int Size; public IntPtr Pointer; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description, IntPtr entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    internal static byte[] Seal(Note note)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(note);
        try { return Transform(plaintext, true); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal static Note Open(byte[] ciphertext, Guid expectedId)
    {
        var plaintext = Transform(ciphertext, false);
        try
        {
            var note = JsonSerializer.Deserialize<Note>(plaintext)
                ?? throw new InvalidDataException("便签数据为空。");
            Validate(note);
            if (note.Id != expectedId) throw new InvalidDataException("便签索引与内容不一致。");
            if (note.ReminderAt.HasValue && (note.AnchorDay < 1 || note.AnchorDay > 31 ||
                note.AnchorTime < TimeSpan.Zero || note.AnchorTime >= TimeSpan.FromDays(1)))
                throw new InvalidDataException("提醒日历数据损坏。");
            return note;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    internal static void Validate(Note note)
    {
        if (note.Id == Guid.Empty || note.Title == null || note.Body == null || note.Todos == null ||
            !Enum.IsDefined(note.Priority) || !Enum.IsDefined(note.Repeat) ||
            note.Todos.Any(x => x == null || x.Text == null || x.Id == Guid.Empty) ||
            note.Todos.Select(x => x.Id).Distinct().Count() != note.Todos.Count)
            throw new InvalidDataException("便签或待办数据格式有误。");
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var input = new DataBlob { Pointer = pin.AddrOfPinnedObject(), Size = data.Length };
            const int forbidUI = 1;
            DataBlob output;
            bool ok = protect
                ? CryptProtectData(ref input, "Usagi Notes", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUI, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUI, out output);
            if (!ok) throw new CryptographicException(protect ? "Windows 无法加密便签。" :
                "Windows 无法解密便签。请确认使用原 Windows 用户配置文件，且数据完整。",
                new Win32Exception(Marshal.GetLastWin32Error()));
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Pointer, result, 0, result.Length);
                if (!protect) Marshal.Copy(new byte[result.Length], 0, output.Pointer, result.Length);
                return result;
            }
            finally { LocalFree(output.Pointer); }
        }
        finally { pin.Free(); }
    }
}

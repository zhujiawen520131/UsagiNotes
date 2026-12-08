namespace UsagiNotes.Core;

public static class LocalFiles
{
    public static string RequireLocalPath(string path) => Resolve(path, 0);

    private static string Resolve(string path, int links)
    {
        if (links > 32) throw new IOException("数据路径包含过多链接。");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length >= 7 &&
            char.IsAsciiLetter(path[4]) && path[5] == ':' && path[6] == '\\')
            path = path[4..];
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) throw RemotePath();
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (root is not { Length: 3 } || !char.IsAsciiLetter(root[0]) || root[1] != ':' ||
            new DriveInfo(root).DriveType == DriveType.Network) throw RemotePath();

        // Check each local reparse point before accessing a child beneath it.
        // A local-looking directory junction or symbolic link may lead to a UNC share.
        string current = root;
        foreach (var piece in full[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            string child = Path.Combine(current, piece);
            string? target = new FileInfo(child).LinkTarget;
            current = target == null ? child : Resolve(Path.Combine(current, target), links + 1);
        }
        return current;
    }

    private static IOException RemotePath() =>
        new("数据需保存在本机或可移动磁盘。请选择本地路径。");
}

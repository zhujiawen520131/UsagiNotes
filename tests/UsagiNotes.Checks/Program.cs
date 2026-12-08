using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using UsagiNotes.Core;

internal static class Program
{
    private const string Marker = "USAGI-QA-SECRETMARKER-4cba569e7";
    private const string Secret = "仅保存在本机的春日胡萝卜_" + Marker;
    private static readonly Guid CrashId = new("73d38944-a97c-4d57-a107-6623c0dc698b");
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "UsagiQA-" + Guid.NewGuid().ToString("N"));

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length == 2 && args[0] == "--writer")
        {
            CrashWriter(args[1]);
            return 0;
        }
        if (args.Length == 2 && args[0] == "--seed-reminder")
        {
            using var store = new NoteStore(args[1]);
            var due = DateTimeOffset.UtcNow.AddSeconds(12);
            store.Save(new Note { Title = "QA 跨时刻提醒", ReminderAt = due, Repeat = RepeatRule.Daily });
            Console.WriteLine(due.ToUnixTimeMilliseconds());
            return 0;
        }
        if (args.Length == 2 && args[0] == "--check-acknowledged")
        {
            using var store = new NoteStore(args[1]);
            var next = store.List().Single(n => n.Title == "QA 跨时刻提醒").ReminderAt;
            return next?.LocalDateTime.Date == DateTime.Today.AddDays(1) ? 0 : 1;
        }

        Directory.CreateDirectory(Root);
        var failed = 0;
        try
        {
            foreach (var (name, run) in new (string, Action<string>)[]
            {
                ("中文、多段文字与勾选状态持久化", RoundTrip),
                ("历史快照、幂等保存与删除", History),
                ("备份、覆盖恢复与磁盘明文扫描", Backup),
                ("损坏备份回滚", InvalidBackup),
                ("本地存储路径、拒绝 UNC", LocalStorage),
                ("休眠跨过单次提醒、过期确认与重复确认", Wake),
                ("日、周、月重复与月末锚点", Recurrence)
            })
            {
                var dir = Path.Combine(Root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try { run(dir); Console.WriteLine("PASS " + name); }
                catch (Exception e) { failed++; Console.WriteLine($"FAIL {name}\n{e}"); }
            }
            try { await CrashRecovery(); Console.WriteLine("PASS 写入中强杀子进程、完整性检查和恢复后续写"); }
            catch (Exception e) { failed++; Console.WriteLine($"FAIL 异常退出\n{e}"); }
        }
        finally
        {
            if (failed == 0) Directory.Delete(Root, true);
            else Console.WriteLine("本次失败的临时数据保存在 " + Root);
        }
        return failed == 0 ? 0 : 1;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string Database(string dir) => Path.Combine(dir, "便签.sqlite");
    private static Note Example() => new()
    {
        Title = Secret,
        Body = "第一行\r\n第二行：１２３，兔子🐇\n组合字符 e\u0301，扩展汉字𠮷。",
        Date = new DateOnly(2028, 2, 29),
        Priority = NotePriority.High,
        Todos = [new TodoItem { Text = "阅读电子书", Done = true }, new TodoItem { Text = "买牛奶", Done = false }]
    };

    private static void RoundTrip(string dir)
    {
        var note = Example();
        using (var store = new NoteStore(Database(dir))) store.Save(note);
        using var reopened = new NoteStore(Database(dir));
        var item = reopened.List().Single();
        Check(item.Id == note.Id && item.Title == note.Title && item.Body == note.Body, "文字或主键发生变化");
        Check(item.Date == note.Date && item.Priority == note.Priority, "日期或优先级丢失");
        Check(item.Todos.Select(t => (t.Id, t.Text, t.Done)).SequenceEqual(note.Todos.Select(t => (t.Id, t.Text, t.Done))), "待办状态不同");
    }

    private static void History(string dir)
    {
        using var store = new NoteStore(Database(dir));
        var note = Example();
        store.Save(note);
        store.Save(note);
        Check(store.History(note.Id).Count == 0, "重复保存产生冗余版本");
        var original = note.Body;
        note.Body = "修改的段落";
        note.Todos[0].Done = false;
        store.Save(note);
        var snapshot = store.History(note.Id).Single().Snapshot;
        Check(snapshot.Body == original && snapshot.Todos[0].Done, "历史快照内容错误");
        store.Save(snapshot);
        Check(store.List().Single().Body == original, "历史回写失败");
        Check(store.History(note.Id).First().Snapshot.Body == "修改的段落", "恢复操作覆盖了可撤回的版本");
        for (int i = 0; i <= 125; i++)
        {
            note.Body = "版本 " + i;
            store.Save(note);
        }
        var retained = store.History(note.Id);
        Check(retained.Count == 120 && retained[0].Snapshot.Body == "版本 124" && retained[^1].Snapshot.Body == "版本 5", "历史保留顺序或上限错误");
        store.Delete(note.Id);
        Check(!store.List().Any() && !store.History(note.Id).Any(), "删除残留便签或历史");
    }

    private static void Backup(string dir)
    {
        var db = Database(dir);
        var dst = Path.Combine(dir, "完好备份.usagi");
        using var store = new NoteStore(db);
        var note = Example();
        store.Save(note);
        note.Body += Secret;
        store.Save(note);
        store.Backup(dst);
        foreach (var file in Directory.GetFiles(dir).Where(path => !path.EndsWith("-shm")))
        {
            using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new byte[reader.Length];
            reader.ReadExactly(bytes);
            foreach (var encoding in new[] {Encoding.UTF8, Encoding.Unicode})
                Check(bytes.AsSpan().IndexOf(encoding.GetBytes(Marker)) < 0, "磁盘包含便签明文：" + Path.GetFileName(file));
        }
        store.Delete(note.Id);
        store.Save(new Note { Title = "稍后新增" });
        store.Restore(dst);
        var restored = store.List().Single();
        Check(restored.Id == note.Id && restored.Body == note.Body, "恢复的数据库内容错误");
        Check(store.History(note.Id).Single().Snapshot.Body == Example().Body, "备份缺少历史");
    }

    private static void InvalidBackup(string dir)
    {
        using var store = new NoteStore(Database(dir));
        var a = Example();
        store.Save(a);
        var dst = Path.Combine(dir, "破损.usagi");
        store.Backup(dst);
        using (var file = new FileStream(dst, FileMode.Open, FileAccess.Write)) file.SetLength(103);
        var b = new Note { Title = "仍应保留" };
        store.Save(b);
        bool refused = false;
        try { store.Restore(dst); } catch { refused = true; }
        Check(refused && store.List().Count == 2 && store.List().Any(n => n.Id == b.Id), "损坏备份使原数据改变");
        store.Backup(dst);
        Check(sqlite3_open16(dst, out var handle) == 0, "无法准备篡改测试备份");
        try
        {
            Result noop = (_, _, _, _) => 0;
            var rc = sqlite3_exec(handle, "UPDATE notes SET payload=zeroblob(length(payload)) WHERE id=(SELECT id FROM notes LIMIT 1)",
                noop, IntPtr.Zero, out var error);
            if (error != IntPtr.Zero) sqlite3_free(error);
            Check(rc == 0, "无法准备内容损坏样本");
        }
        finally { sqlite3_close(handle); }
        CheckIntegrity(dst);
        var c = new Note { Title = "应保留当前数据库" };
        store.Save(c);
        refused = false;
        try { store.Restore(dst); } catch { refused = true; }
        Check(refused && store.List().Count == 3 && store.List().Any(n => n.Id == c.Id), "校验失败后的覆盖没有完整回滚");
    }

    private static DateTimeOffset Local(int year, int month, int day) =>
        new(new DateTime(year, month, day, 9, 15, 0, DateTimeKind.Local));

    private static void LocalStorage(string dir)
    {
        string path = Path.Combine(dir, "本地数据", "notes.db");
        Check(LocalFiles.RequireLocalPath(path) == path, "本地中文目录解析错误");
        foreach (string remote in new[] { @"\\usagi-qa.invalid\share\notes.db", @"\\?\UNC\usagi-qa.invalid\share\notes.db", "//usagi-qa.invalid/share/notes.db" })
        {
            bool rejected = false;
            try { LocalFiles.RequireLocalPath(remote); } catch (IOException) { rejected = true; }
            Check(rejected, "错误接受了 UNC 路径");
        }
    }

    private static void Wake(string dir)
    {
        var due = Local(2028, 2, 23);
        var note = new Note { Title = "唤醒时补发", ReminderAt = due };
        using (var asleep = new NoteStore(Database(dir))) asleep.Save(note);
        using var awake = new NoteStore(Database(dir));
        Check(awake.Due(due.AddSeconds(-1)).Count == 0, "提醒过早");
        var wakeTime = due.AddHours(3);
        Check(awake.Due(wakeTime).Single().Id == note.Id, "逾期提醒遗漏");
        awake.Acknowledge(note.Id, due.AddMinutes(-1), wakeTime);
        Check(awake.Due(wakeTime).Count == 1, "陈旧确认清除了新提醒");
        awake.Acknowledge(note.Id, due, wakeTime);
        awake.Acknowledge(note.Id, due, wakeTime);
        Check(awake.List().Single().ReminderAt is null && awake.Due(wakeTime).Count == 0, "已确认单次提醒重复出现");
    }

    private static void Recurrence(string dir)
    {
        using var store = new NoteStore(Database(dir));
        foreach (var (rule, start, wake, expected) in new[]
        {
            (RepeatRule.Daily, Local(2028, 2, 26), Local(2028, 3, 3), Local(2028, 3, 4)),
            (RepeatRule.Weekly, Local(2028, 2, 1), Local(2028, 2, 28), Local(2028, 2, 29)),
            (RepeatRule.Monthly, Local(2028, 1, 31), Local(2028, 2, 2), Local(2028, 2, 29))
        })
        {
            var note = new Note { ReminderAt = start, Repeat = rule };
            store.Save(note);
            Check(store.Due(wake).Any(n => n.Id == note.Id), "错过的周期未补发");
            store.Acknowledge(note.Id, start, wake);
            var next = store.List().Single(n => n.Id == note.Id).ReminderAt;
            Check(next == expected, $"{rule}: {next:o} != {expected:o}");
            if (rule == RepeatRule.Monthly)
            {
                store.Acknowledge(note.Id, expected, expected);
                Check(store.List().Single(n => n.Id == note.Id).ReminderAt == Local(2028, 3, 31), "月末锚点漂移");
            }
            store.Delete(note.Id);
        }
    }

    private static void CrashWriter(string db)
    {
        using var store = new NoteStore(db);
        var note = new Note { Id = CrashId };
        var payload = new string('兔', 16000);
        for (int i = 1; ; i++)
        {
            note.Title = i.ToString();
            note.Body = $"{i}|{payload}|{i}";
            store.Save(note);
            Console.WriteLine(i);
        }
    }

    private static async Task CrashRecovery()
    {
        var db = Database(Root);
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("无法定位测试进程");
        var start = new ProcessStartInfo(host) { UseShellExecute = false, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--writer");
        start.ArgumentList.Add(db);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动写入进程");
        var last = 0;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (last < 12)
            {
                var line = await process.StandardOutput.ReadLineAsync(deadline.Token);
                Check(int.TryParse(line, out last), "写入子进程提前退出");
            }
            await Task.Delay(3, deadline.Token);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
        }
        CheckIntegrity(db);
        using var store = new NoteStore(db);
        var recovered = store.List().Single();
        Check(recovered.Id == CrashId && int.Parse(recovered.Title) >= last, "上次确认的提交丢失");
        Check(recovered.Body == $"{recovered.Title}|{new string('兔', 16000)}|{recovered.Title}", "出现部分写入");
        Check(store.History(CrashId).Count >= last-1, "已提交的历史丢失");
        recovered.Body = "恢复后继续编辑";
        store.Save(recovered);
        Check(store.List().Single().Body == recovered.Body, "崩溃恢复后无法继续写入");
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Result(IntPtr data, int columns, IntPtr values, IntPtr names);
    [DllImport("winsqlite3", CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string path, out IntPtr db);
    [DllImport("winsqlite3", CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
        Result callback, IntPtr data, out IntPtr error);
    [DllImport("winsqlite3", CallingConvention=CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3", CallingConvention=CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr ptr);

    private static void CheckIntegrity(string path)
    {
        Check(sqlite3_open16(path, out var handle) == 0, "无法检查 SQLite 完整性");
        try
        {
            var results = new List<string?>();
            Result callback = (_, _, values, _) =>
            {
                results.Add(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values)));
                return 0;
            };
            var rc = sqlite3_exec(handle, "PRAGMA integrity_check", callback, IntPtr.Zero, out var error);
            if (error != IntPtr.Zero) sqlite3_free(error);
            Check(rc == 0 && results.SequenceEqual(["ok"]), "SQLite 页面损坏");
        }
        finally { sqlite3_close(handle); }
    }
}

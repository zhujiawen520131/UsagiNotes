namespace UsagiNotes.Core;

public sealed class NoteStore : IDisposable
{
    private const int AppId = 0x5553474E;
    private const int SchemaVersion = 1;
    private const int HistoryLimit = 120;
    private const string NotesTable = "CREATE TABLE notes(id BLOB PRIMARY KEY NOT NULL CHECK(length(id)=16), alarm INTEGER NOT NULL CHECK(alarm IN (0,1)), payload BLOB NOT NULL)";
    private const string HistoryTable = "CREATE TABLE revisions(seq INTEGER PRIMARY KEY, id BLOB NOT NULL REFERENCES notes(id) ON DELETE CASCADE, payload BLOB NOT NULL)";
    private readonly object gate = new();
    private readonly SqliteConnection db;
    private readonly string path;

    public NoteStore(string databasePath)
    {
        path = LocalFiles.RequireLocalPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        db = new SqliteConnection(path);
        try
        {
            db.InTransaction(() =>
            {
                if (db.Number("SELECT count(*) FROM sqlite_master") == 0 &&
                    db.Number("PRAGMA application_id") == 0 && db.Number("PRAGMA user_version") == 0)
                    CreateSchema(db);
                else VerifySchema(db);
            });
            db.Run("PRAGMA journal_mode=WAL");
            db.Run("PRAGMA synchronous=FULL");
        }
        catch { db.Dispose(); throw; }
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        connection.Run(NotesTable);
        connection.Run(HistoryTable);
        connection.Run("CREATE INDEX revision_note ON revisions(id,seq DESC)");
        connection.Run($"PRAGMA application_id={AppId}");
        connection.Run($"PRAGMA user_version={SchemaVersion}");
    }

    private static void VerifySchema(SqliteConnection connection)
    {
        if (connection.Number("PRAGMA application_id") != AppId ||
            connection.Number("PRAGMA user_version") != SchemaVersion)
            throw new InvalidDataException("文件不是受支持的 Usagi Notes 数据库。");
        using var tables = connection.Prepare("SELECT sql FROM sqlite_master WHERE type IN ('table','trigger','view') ORDER BY name");
        if (!tables.Read() || tables.Text(0) != NotesTable ||
            !tables.Read() || tables.Text(0) != HistoryTable || tables.Read())
            throw new InvalidDataException("便签数据库的结构异常。");
    }

    public List<Note> List()
    {
        lock (gate)
        {
            using var rows = db.Prepare("SELECT id,payload FROM notes");
            var notes = new List<Note>();
            while (rows.Read()) notes.Add(UserEncryption.Open(rows.Bytes(1), new Guid(rows.Bytes(0))));
            return notes.OrderByDescending(x => x.UpdatedAt).ToList();
        }
    }

    private (Note? Note, byte[]? Payload) ReadNote(Guid id)
    {
        using var row = db.Prepare("SELECT payload FROM notes WHERE id=?", id);
        if (!row.Read()) return (null, null);
        var content = row.Bytes(0);
        return (UserEncryption.Open(content, id), content);
    }

    public void Save(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        UserEncryption.Validate(note);
        lock (gate)
        {
            db.InTransaction(() =>
            {
                var (old, payload) = ReadNote(note.Id);
                if (old != null && SameContent(old, note))
                {
                    note.UpdatedAt = old.UpdatedAt;
                    return;
                }
                if (old != null)
                {
                    db.Run("INSERT INTO revisions(id,payload) VALUES(?,?)", note.Id, payload!);
                    db.Run("DELETE FROM revisions WHERE id=? AND seq IN (SELECT seq FROM revisions WHERE id=? ORDER BY seq DESC LIMIT -1 OFFSET ?)",
                        note.Id, note.Id, HistoryLimit);
                }
                if (note.ReminderAt is { } scheduled)
                {
                    if (old != null && old.ReminderAt == scheduled && note.Repeat == old.Repeat)
                    {
                        note.AnchorDay = old.AnchorDay;
                        note.AnchorTime = old.AnchorTime;
                    }
                    else
                    {
                        var local = TimeZoneInfo.ConvertTime(scheduled, TimeZoneInfo.Local);
                        note.AnchorDay = local.Day;
                        note.AnchorTime = local.TimeOfDay;
                    }
                }
                else
                {
                    note.AnchorDay = 0;
                    note.AnchorTime = TimeSpan.Zero;
                    note.Repeat = RepeatRule.None;
                }
                note.UpdatedAt = DateTimeOffset.UtcNow;
                if (old == null)
                    db.Run("INSERT INTO notes(id,alarm,payload) VALUES(?,?,?)", note.Id,
                        note.ReminderAt.HasValue ? 1 : 0, UserEncryption.Seal(note));
                else UpdateNote(note);
            });
        }
    }

    private static bool SameContent(Note a, Note b) =>
        a.Title == b.Title && a.Body == b.Body && a.Date == b.Date && a.Priority == b.Priority &&
        a.ReminderAt == b.ReminderAt && a.Repeat == b.Repeat && a.Todos.Count == b.Todos.Count &&
        a.Todos.Zip(b.Todos).All(pair => pair.First.Id == pair.Second.Id &&
            pair.First.Text == pair.Second.Text && pair.First.Done == pair.Second.Done);

    private void UpdateNote(Note note) =>
        db.Run("UPDATE notes SET alarm=?,payload=? WHERE id=?", note.ReminderAt.HasValue ? 1 : 0,
            UserEncryption.Seal(note), note.Id);

    public void Delete(Guid id)
    {
        // The foreign key removes revisions in the same SQLite statement.
        lock (gate) db.Run("DELETE FROM notes WHERE id=?", id);
    }

    public List<NoteRevision> History(Guid id)
    {
        lock (gate)
        {
            using var rows = db.Prepare("SELECT payload FROM revisions WHERE id=? ORDER BY seq DESC", id);
            var revisions = new List<NoteRevision>();
            while (rows.Read())
            {
                var note = UserEncryption.Open(rows.Bytes(0), id);
                revisions.Add(new NoteRevision(note.UpdatedAt, note));
            }
            return revisions;
        }
    }

    public List<Note> Due(DateTimeOffset now)
    {
        lock (gate)
        {
            var due = new List<Note>();
            using var rows = db.Prepare("SELECT id,payload FROM notes WHERE alarm=1");
            while (rows.Read())
            {
                var note = UserEncryption.Open(rows.Bytes(1), new Guid(rows.Bytes(0)));
                if (note.ReminderAt <= now) due.Add(note);
            }
            return due.OrderBy(x => x.ReminderAt).ToList();
        }
    }

    public void Acknowledge(Guid id, DateTimeOffset scheduled, DateTimeOffset now)
    {
        lock (gate)
        {
            db.InTransaction(() =>
            {
                var note = ReadNote(id).Note;
                if (note == null || scheduled > now || note.ReminderAt != scheduled) return;
                note.ReminderAt = ReminderCalendar.Next(note, now);
                if (note.ReminderAt == null) note.Repeat = RepeatRule.None;
                UpdateNote(note);
            });
        }
    }

    public void Backup(string destination)
    {
        string target = CheckArchivePath(destination);
        string parent = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(parent);
        string temporary = Path.Combine(parent, $".usagi-{Guid.NewGuid():N}.tmp");
        lock (gate)
        {
            try
            {
                using (var output = new SqliteConnection(temporary))
                {
                    output.Run("PRAGMA synchronous=FULL");
                    db.InTransaction(() => output.InTransaction(() =>
                    {
                        CreateSchema(output);
                        CopyValidated(db, output);
                    }), readOnly: true);
                }
                // The temp file and destination share a volume. A failed copy preserves the old backup.
                File.Move(temporary, target, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
    }

    public void Restore(string source)
    {
        string archive = CheckArchivePath(source);
        lock (gate)
        {
            using var input = new SqliteConnection(archive, readOnly: true);
            input.InTransaction(() =>
            {
                VerifySchema(input);
                db.InTransaction(() =>
                {
                    db.Run("DELETE FROM notes");
                    CopyValidated(input, db);
                });
            }, readOnly: true);
        }
    }

    private string CheckArchivePath(string value)
    {
        string full = LocalFiles.RequireLocalPath(value);
        string[] reserved = [path, path + "-wal", path + "-shm", path + "-journal"];
        if (reserved.Contains(full, StringComparer.OrdinalIgnoreCase))
            throw new IOException("备份与活动数据库需要使用不同文件。");
        if (FileIdentity.Read(full) is { } archive && reserved.Any(name => FileIdentity.Read(name) == archive))
            throw new IOException("备份路径指向活动数据库或其日志。");
        return full;
    }

    private static void CopyValidated(SqliteConnection from, SqliteConnection to)
    {
        using (var check = from.Prepare("PRAGMA integrity_check"))
            if (!check.Read() || check.Text(0) != "ok" || check.Read())
                throw new InvalidDataException("SQLite 完整性校验失败。");
        using (var foreignKeys = from.Prepare("PRAGMA foreign_key_check"))
            if (foreignKeys.Read()) throw new InvalidDataException("历史记录关联异常。");
        using (var notes = from.Prepare("SELECT id,alarm,payload FROM notes"))
        {
            while (notes.Read())
            {
                var id = new Guid(notes.Bytes(0));
                var content = notes.Bytes(2);
                var note = UserEncryption.Open(content, id);
                int alarm = note.ReminderAt.HasValue ? 1 : 0;
                if (alarm != notes.Number(1)) throw new InvalidDataException("提醒索引异常。");
                to.Run("INSERT INTO notes(id,alarm,payload) VALUES(?,?,?)", id, alarm, content);
            }
        }
        using var revisions = from.Prepare("SELECT seq,id,payload FROM revisions ORDER BY seq");
        while (revisions.Read())
        {
            var id = new Guid(revisions.Bytes(1));
            var content = revisions.Bytes(2);
            UserEncryption.Open(content, id);
            to.Run("INSERT INTO revisions(seq,id,payload) VALUES(?,?,?)", revisions.Number(0), id, content);
        }
    }

    public void Dispose() { lock (gate) db.Dispose(); }
}

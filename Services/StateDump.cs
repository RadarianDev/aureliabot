using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;

public sealed record StateDumpFile(MemoryStream Stream, string FileName, int Snapshots, bool Zipped);

public static class StateDump
{
    public const long UploadLimit = 9 * 1024 * 1024;

    private static readonly HashSet<string> HistoryTables = ["log_entries", "ledger", "stance_log", "stat_history"];

    public static StateDumpFile Build(string liveConnectionString, GameState current, IReadOnlyList<SnapshotInfo> snapshots, DateTimeOffset now)
    {
        var text = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var snapshot in snapshots.OrderBy(s => s.TakenAt))
        {
            text.WriteLine(Texts.Get("gm.dump.snapshot",
                ("label", GameCalendar.Label(snapshot.Season, snapshot.Year)), ("taken", snapshot.TakenAt.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture))));
            WriteTables(text, ReadOnly(snapshot.Path), withHistory: false);
        }
        text.WriteLine(Texts.Get("gm.dump.current", ("label", current.Label)));
        WriteTables(text, liveConnectionString, withHistory: true);

        var name = $"aurelia-state-{now:yyyy-MM-dd-HHmmss}";
        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        if (bytes.Length <= UploadLimit)
            return new StateDumpFile(new MemoryStream(bytes), $"{name}.txt", snapshots.Count, false);

        var zipped = new MemoryStream();
        using (var archive = new ZipArchive(zipped, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = archive.CreateEntry($"{name}.txt", CompressionLevel.SmallestSize).Open())
            entry.Write(bytes);
        zipped.Position = 0;
        return new StateDumpFile(zipped, $"{name}.zip", snapshots.Count, true);
    }

    private static string ReadOnly(string path) =>
        new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();

    private static void WriteTables(TextWriter writer, string connectionString, bool withHistory)
    {
        using var conn = new SqliteConnection(connectionString);
        conn.Open();
        var tables = new List<string>();
        using (var list = conn.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var reader = list.ExecuteReader();
            while (reader.Read()) tables.Add(reader.GetString(0));
        }

        foreach (var table in tables.Where(t => withHistory || !HistoryTables.Contains(t)))
        {
            using var select = conn.CreateCommand();
            select.CommandText = $"SELECT * FROM \"{table}\";";
            using var reader = select.ExecuteReader();
            var rows = new List<string>();
            while (reader.Read())
                rows.Add(string.Join('\t', Enumerable.Range(0, reader.FieldCount).Select(i => Cell(reader.GetValue(i)))));

            writer.WriteLine(Texts.Get("gm.dump.table", ("table", table), ("count", rows.Count)));
            writer.WriteLine(string.Join('\t', Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)));
            foreach (var row in rows) writer.WriteLine(row);
            writer.WriteLine();
        }
        writer.WriteLine();
    }

    private static string Cell(object value) => value switch
    {
        DBNull => "NULL",
        byte[] blob => $"<{blob.Length} bytes>",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => (value.ToString() ?? "").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\t", " "),
    };
}

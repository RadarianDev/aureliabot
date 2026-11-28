public enum ReminderKind { Turn, VotesClosing }

public partial class DatabaseService
{
    public bool TryMarkReminderSent(ulong factionId, ReminderKind kind, long resolutionNumber, DateTimeOffset now, DateTimeOffset staleBefore)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO reminder_marks (faction_id, kind, resolution_number, sent_at) VALUES ($faction, $kind, $resolution, $now)
            ON CONFLICT(faction_id, kind, resolution_number) DO UPDATE SET sent_at = excluded.sent_at
            WHERE reminder_marks.sent_at < $stale;";
        cmd.Parameters.AddWithValue("$faction", factionId.ToString());
        cmd.Parameters.AddWithValue("$kind", kind.ToString());
        cmd.Parameters.AddWithValue("$resolution", resolutionNumber);
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("$stale", staleBefore.ToUnixTimeSeconds());
        return cmd.ExecuteNonQuery() > 0;
    }

    public Dictionary<ulong, int> GetReminderLeads()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT faction_id, lead_hours FROM reminder_preferences;";
        using var reader = cmd.ExecuteReader();
        var leads = new Dictionary<ulong, int>();
        while (reader.Read()) leads[ulong.Parse(reader.GetString(0))] = reader.GetInt32(1);
        return leads;
    }

    public int? GetReminderLead(ulong factionId) =>
        GetReminderLeads().TryGetValue(factionId, out var hours) ? hours : null;

    public void SetReminderLead(ulong factionId, int? hours)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = hours is null
            ? "DELETE FROM reminder_preferences WHERE faction_id = $faction;"
            : @"INSERT INTO reminder_preferences (faction_id, lead_hours) VALUES ($faction, $hours)
                ON CONFLICT(faction_id) DO UPDATE SET lead_hours = excluded.lead_hours;";
        cmd.Parameters.AddWithValue("$faction", factionId.ToString());
        cmd.Parameters.AddWithValue("$hours", (object?)hours ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }
}

using HyprNetShell.Core.Logging;
using Microsoft.Data.Sqlite;

namespace HyprNetShell.Core.Features.System;

internal sealed partial class HistoryStore
{
    private const string PRIVATE_TAG = "Private";
    private const string MCP_READ_KEY = "mcp_read_enabled";
    private const string MCP_WRITE_KEY = "mcp_write_enabled";

    private long _notesVersion;

    public long NotesVersion => Interlocked.Read(ref _notesVersion);
    public bool McpReadEnabled => RunNotes(connection => ReadMcpFlag(connection, MCP_READ_KEY), false, "read the MCP notes read setting");
    public bool McpWriteEnabled => RunNotes(connection => ReadMcpFlag(connection, MCP_WRITE_KEY), false, "read the MCP notes write setting");
    public event Action? NoteAdded;

    public Note[] ReadNotes(bool mcp = false, bool includePrivate = false)
    {
        return RunNotes<Note[]>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT n.id, n.text, t.tag_name, pin.note_id IS NOT NULL AS pinned
                FROM notes n LEFT JOIN note_tag_links t ON t.note_id = n.id
                LEFT JOIN note_pins pin ON pin.note_id = n.id
                WHERE ($mcp = 0 OR EXISTS (SELECT 1 FROM settings WHERE key = $readKey AND value = '1'))
                AND ($includePrivate OR NOT EXISTS (
                        SELECT 1 FROM note_tag_links p WHERE p.note_id = n.id AND p.tag_name = $private
                    )
                )
                ORDER BY pinned DESC, n.id DESC, t.tag_name
                """;
            command.Parameters.AddWithValue("$mcp", mcp);
            command.Parameters.AddWithValue("$includePrivate", includePrivate);
            command.Parameters.AddWithValue("$readKey", MCP_READ_KEY);
            command.Parameters.AddWithValue("$private", PRIVATE_TAG);
            using var reader = command.ExecuteReader();
            var notes = new Dictionary<long, (string Text, List<string> Tags, bool Pinned)>();
            var order = new List<long>();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!notes.TryGetValue(id, out var item))
                {
                    item = (reader.GetString(1), [], reader.GetBoolean(3));
                    notes.Add(id, item);
                    order.Add(id);
                }

                if (!reader.IsDBNull(2))
                {
                    item.Tags.Add(reader.GetString(2));
                }
            }

            return order.Select(id => new Note(id, notes[id].Text, [.. notes[id].Tags], notes[id].Pinned)).ToArray();
        }, [], "read notes");
    }

    public NoteTag[] ReadTags()
    {
        return RunNotes<NoteTag[]>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT name, color FROM note_tags ORDER BY name";
            using var reader = command.ExecuteReader();
            var tags = new List<NoteTag>();
            while (reader.Read())
            {
                tags.Add(new NoteTag(reader.GetString(0), reader.GetString(1)));
            }

            return [.. tags];
        }, [], "read note tags");
    }

    public long? SaveNote(long? id, string? text, string[]? tags, bool mcp = false)
    {
        var result = RunNotes<long?>(connection =>
        {
            // Take the write lock before checking permissions or tags so they cannot change before commit.
            using var transaction = connection.BeginTransaction(deferred: false);
            if (mcp && !ReadMcpFlag(connection, MCP_WRITE_KEY, transaction))
            {
                return null;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            long savedId;
            if (id is long existingId)
            {
                savedId = existingId;
                command.CommandText = """
                    UPDATE notes SET text = COALESCE($text, text) WHERE id = $id AND ($mcp = 0 OR NOT EXISTS (
                        SELECT 1 FROM note_tag_links WHERE note_id = $id AND tag_name = $private
                    ))
                    """;
                command.Parameters.AddWithValue("$text", (object?)text ?? DBNull.Value);
                command.Parameters.AddWithValue("$id", existingId);
                command.Parameters.AddWithValue("$mcp", mcp);
                command.Parameters.AddWithValue("$private", PRIVATE_TAG);
                if (command.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }
            else if (text is not null)
            {
                command.CommandText = "INSERT INTO notes (text) VALUES ($text) RETURNING id";
                command.Parameters.AddWithValue("$text", text);
                savedId = (long)command.ExecuteScalar()!;
            }
            else
            {
                return null;
            }

            if (tags is not null)
            {
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$id", savedId);
                // A tag-only update appends without replacing the existing links.
                if (text is not null)
                {
                    command.CommandText = "DELETE FROM note_tag_links WHERE note_id = $id";
                    command.ExecuteNonQuery();
                }

                command.CommandText = """
                    INSERT INTO note_tag_links (note_id, tag_name)
                    SELECT $id, name FROM note_tags WHERE name = $tag AND ($mcp = 0 OR name <> $private)
                    ON CONFLICT(note_id, tag_name) DO UPDATE SET tag_name = excluded.tag_name
                    """;
                command.Parameters.AddWithValue("$mcp", mcp);
                command.Parameters.AddWithValue("$private", PRIVATE_TAG);
                var tagParameter = command.Parameters.Add("$tag", SqliteType.Text);
                foreach (var tag in tags)
                {
                    tagParameter.Value = (object?)tag ?? DBNull.Value;
                    if (command.ExecuteNonQuery() != 1)
                    {
                        return null;
                    }
                }
            }

            transaction.Commit();
            Interlocked.Increment(ref _notesVersion);
            return savedId;
        }, null, "save a note");
        if (id is null && result is not null)
        {
            NoteAdded?.Invoke();
        }

        return result;
    }

    public bool SetNotePinned(long id, bool pinned) => ExecuteNotesChange(
        pinned ? "INSERT OR IGNORE INTO note_pins (note_id) SELECT id FROM notes WHERE id = $id"
            : "DELETE FROM note_pins WHERE note_id = $id",
        command => command.Parameters.AddWithValue("$id", id), "change note pin");

    public bool DeleteNote(long id)
    {
        return ExecuteNotesChange("DELETE FROM notes WHERE id = $id", command =>
        {
            command.Parameters.AddWithValue("$id", id);
        }, "delete a note");
    }

    public bool SaveTag(string name, string color, string? originalName = null)
    {
        if (string.IsNullOrWhiteSpace(name) || color is not { Length: 7 } || color[0] != '#'
            || !color.Skip(1).All(char.IsAsciiHexDigit))
        {
            return false;
        }

        if (originalName is not null && originalName != name)
        {
            if (IsBuiltInTag(originalName) || IsBuiltInTag(name))
            {
                return false;
            }

            return RunNotes(connection =>
            {
                using var transaction = connection.BeginTransaction();
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                // Existing databases reference tag names without ON UPDATE CASCADE.
                command.CommandText = "PRAGMA defer_foreign_keys = ON";
                command.ExecuteNonQuery();
                command.CommandText = "UPDATE OR IGNORE note_tags SET name = $name, color = $color WHERE name = $original";
                command.Parameters.AddWithValue("$name", name);
                command.Parameters.AddWithValue("$original", originalName);
                command.Parameters.AddWithValue("$color", color);
                if (command.ExecuteNonQuery() != 1)
                {
                    return false;
                }

                command.CommandText = "UPDATE note_tag_links SET tag_name = $name WHERE tag_name = $original";
                command.ExecuteNonQuery();
                transaction.Commit();
                Interlocked.Increment(ref _notesVersion);
                return true;
            }, false, "rename a note tag");
        }

        return ExecuteNotesChange(originalName is null
            ? "INSERT OR IGNORE INTO note_tags (name, color) VALUES ($name, $color)"
            : "UPDATE note_tags SET color = $color WHERE name = $name", command =>
        {
            command.Parameters.AddWithValue("$name", name);
            command.Parameters.AddWithValue("$color", color);
        }, "save a note tag");
    }

    public bool SetMcpTools(bool read, bool write)
    {
        return ExecuteNotesChange("""
            INSERT INTO settings (key, value) VALUES ($readKey, $read), ($writeKey, $write)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """, command =>
        {
            command.Parameters.AddWithValue("$readKey", MCP_READ_KEY);
            command.Parameters.AddWithValue("$writeKey", MCP_WRITE_KEY);
            command.Parameters.AddWithValue("$read", read ? "1" : "0");
            command.Parameters.AddWithValue("$write", write ? "1" : "0");
        }, "save the MCP notes settings");
    }

    private static bool IsBuiltInTag(string name) =>
        name.Equals(PRIVATE_TAG, StringComparison.OrdinalIgnoreCase) || name.Equals("Archived", StringComparison.OrdinalIgnoreCase);

    private static void InitializeNotesSchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS notes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                text TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS note_pins (
                note_id INTEGER PRIMARY KEY REFERENCES notes(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS note_tags (
                name TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                color TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS note_tag_links (
                note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
                tag_name TEXT NOT NULL COLLATE NOCASE REFERENCES note_tags(name),
                PRIMARY KEY (note_id, tag_name)
            );
            INSERT INTO note_tags (name, color) VALUES ($private, '#C06060'), ('Archived', '#808080')
            ON CONFLICT(name) DO NOTHING;
            """;
        command.Parameters.AddWithValue("$private", PRIVATE_TAG);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static bool ReadMcpFlag(SqliteConnection connection, string key, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() is "1";
    }

    private bool ExecuteNotesChange(string sql, Action<SqliteCommand> configure, string operation)
    {
        return RunNotes(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            configure(command);
            if (command.ExecuteNonQuery() == 0)
            {
                return false;
            }

            Interlocked.Increment(ref _notesVersion);
            return true;
        }, false, operation);
    }

    private T RunNotes<T>(Func<SqliteConnection, T> action, T fallback, string operation)
    {
        try
        {
            lock (_gate)
            {
                if (!_available || _disposed)
                {
                    return fallback;
                }

                using var connection = OpenConnection();
                return action(connection);
            }
        }
        catch (Exception exception)
        {
            AppLogger.Warning("History", $"Could not {operation}", exception);
            return fallback;
        }
    }
}

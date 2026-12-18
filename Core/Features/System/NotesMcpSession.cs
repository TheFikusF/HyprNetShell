using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HyprNetShell.Core.Features.System;

internal static class NotesMcpSession
{
    private const string READ_NOTES = "read_notes";
    private const string WRITE_NOTE = "write_note";
    private const string ARCHIVED_TAG = "Archived";

    private static readonly Tool _readTool = new() {
        Name = READ_NOTES,
        Description = "Read notes visible to MCP, optionally filtering by tag. Archived notes are excluded by default.",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "tag": { "type": "string" },
                "includeArchived": { "type": "boolean", "default": false }
              },
              "additionalProperties": false
            }
            """).RootElement
    };

    private static readonly Tool _writeTool = new() {
        Name = WRITE_NOTE,
        Description = "Create a note or replace the text of an existing note by ID. Supply existing tag names to replace tags, or omit tags to preserve them on updates.",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "id": { "type": "integer", "minimum": 1 },
                "text": { "type": "string" },
                "tags": { "type": "array", "items": { "type": "string" } }
              },
              "required": ["text"],
              "additionalProperties": false
            }
            """).RootElement
    };

    public static async Task RunAsync(Stream stream, HistoryStore history, CancellationToken cancellationToken)
    {
        var options = new McpServerOptions {
            ServerInfo = new Implementation { Name = "HyprNetShell Notes", Version = "1.0.0" },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers {
                ListToolsHandler = (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var tools = new List<Tool>(2);
                    if (history.McpReadEnabled)
                    {
                        tools.Add(_readTool);
                    }

                    if (history.McpWriteEnabled)
                    {
                        tools.Add(_writeTool);
                    }

                    return ValueTask.FromResult(new ListToolsResult { Tools = tools });
                },
                CallToolHandler = (request, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return ValueTask.FromResult(request.Params switch {
                        { Name: READ_NOTES } read when history.McpReadEnabled => ReadNotes(history, read.Arguments, token),
                        { Name: WRITE_NOTE } write when history.McpWriteEnabled => WriteNote(history, write.Arguments),
                        _ => Error("Tool unavailable.")
                    });
                }
            }
        };

        await using var server = McpServer.Create(new StreamServerTransport(stream, stream), options);
        await server.RunAsync(cancellationToken);
    }

    private static CallToolResult ReadNotes(HistoryStore history, IDictionary<string, JsonElement>? arguments, CancellationToken cancellationToken)
    {
        string? tag = null;
        bool includeArchived = false;
        if (arguments is not null)
        {
            foreach (var (name, value) in arguments)
            {
                switch (name)
                {
                    case "tag" when value.ValueKind == JsonValueKind.String:
                        tag = value.GetString();
                        break;
                    case "includeArchived" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        includeArchived = value.GetBoolean();
                        break;
                    default:
                        return Error("Expected an optional string tag and boolean includeArchived.");
                }
            }
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var note in history.ReadNotes(mcp: true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((!includeArchived && HasTag(note, ARCHIVED_TAG)) || (tag is not null && !HasTag(note, tag)))
                {
                    continue;
                }

                writer.WriteStartObject();
                writer.WriteNumber("id", note.Id);
                writer.WriteString("text", note.Text);
                writer.WriteStartArray("tags");
                foreach (string noteTag in note.Tags)
                {
                    writer.WriteStringValue(noteTag);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Result(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private static CallToolResult WriteNote(HistoryStore history, IDictionary<string, JsonElement>? arguments)
    {
        if (arguments is null)
        {
            return Error("A string text argument is required.");
        }

        long? id = null;
        string? text = null;
        string[]? tags = null;
        foreach (var (name, value) in arguments)
        {
            switch (name)
            {
                case "id" when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long noteId) && noteId > 0:
                    id = noteId;
                    break;
                case "text" when value.ValueKind == JsonValueKind.String:
                    text = value.GetString();
                    break;
                case "tags" when value.ValueKind == JsonValueKind.Array:
                    tags = new string[value.GetArrayLength()];
                    int index = 0;
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String)
                        {
                            return Error("Tags must be an array of strings.");
                        }

                        tags[index++] = item.GetString()!;
                    }

                    break;
                default:
                    return Error("Expected string text, an optional positive integer ID, and optional string tags.");
            }
        }

        if (text is null)
        {
            return Error("A string text argument is required.");
        }

        return history.SaveNote(id, text, tags, mcp: true) is long savedId
            ? Result(FormattableString.Invariant($$"""{"id":{{savedId}}}"""))
            : Error("Note could not be saved.");
    }

    private static bool HasTag(Note note, string tag) => note.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    private static CallToolResult Result(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    private static CallToolResult Error(string message) => new() {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };
}

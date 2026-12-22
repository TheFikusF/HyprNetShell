using System.Text;
using System.Text.Json;
using HyprNetShell.Native.Interop.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HyprNetShell.Core.Features.System;

internal static class NotesMcpSession
{
    private const string READ_NOTES = "read_notes";
    private const string LIST_TAGS = "list_tags";
    private const string ADD_NOTE_TAGS = "add_note_tags";
    private const string WRITE_NOTE = "write_note";
    private const string ARCHIVED_TAG = "Archived";

    private static readonly Tool _listTagsTool = new() {
        Name = LIST_TAGS,
        Description = "List existing tag names available for MCP writes.",
        InputSchema = JsonDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""").RootElement
    };

    private static readonly Tool _addTagsTool = new() {
        Name = ADD_NOTE_TAGS,
        Description = "Append existing tags to a non-private note by ID, preserving its text and other tags.",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "id": { "type": "integer", "minimum": 1 },
                "tags": { "type": "array", "minItems": 1, "items": { "type": "string" } }
              },
              "required": ["id", "tags"],
              "additionalProperties": false
            }
            """).RootElement
    };

    private static readonly Tool _readTool = new() {
        Name = READ_NOTES,
        Description = "Read notes, optionally filtering by tag. Archived and private notes are excluded by default. includePrivate or tag Private prompts for desktop authentication per request.",
        InputSchema = JsonDocument.Parse("""
            {
              "type": "object",
              "properties": {
                "tag": { "type": "string" },
                "includePrivate": { "type": "boolean", "default": false },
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

    public static async Task RunAsync(Stream stream, HistoryStore history, DesktopAuthorization? authorization, CancellationToken cancellationToken)
    {
        var options = new McpServerOptions {
            ServerInfo = new Implementation { Name = "HyprNetShell Notes", Version = "1.0.0" },
            Capabilities = new ServerCapabilities { Tools = new ToolsCapability() },
            Handlers = new McpServerHandlers {
                ListToolsHandler = (_, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var tools = new List<Tool>(4);
                    if (history.McpReadEnabled)
                    {
                        tools.Add(_readTool);
                        tools.Add(_listTagsTool);
                    }

                    if (history.McpWriteEnabled)
                    {
                        tools.Add(_writeTool);
                        tools.Add(_addTagsTool);
                    }

                    return ValueTask.FromResult(new ListToolsResult { Tools = tools });
                },
                CallToolHandler = async (request, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    return request.Params switch {
                        { Name: READ_NOTES } read when history.McpReadEnabled => await ReadNotesAsync(history, authorization, read.Arguments, token),
                        { Name: LIST_TAGS } list when history.McpReadEnabled => list.Arguments is { Count: > 0 }
                            ? Error("No arguments expected.") : ListTags(history),
                        { Name: ADD_NOTE_TAGS } add when history.McpWriteEnabled => WriteNote(history, add.Arguments, append: true),
                        { Name: WRITE_NOTE } write when history.McpWriteEnabled => WriteNote(history, write.Arguments),
                        _ => Error("Tool unavailable.")
                    };
                }
            }
        };

        await using var server = McpServer.Create(new StreamServerTransport(stream, stream), options);
        await server.RunAsync(cancellationToken);
    }

    private static CallToolResult ListTags(HistoryStore history)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var tag in history.ReadTags())
            {
                if (!tag.Name.Equals("Private", StringComparison.OrdinalIgnoreCase))
                {
                    writer.WriteStringValue(tag.Name);
                }
            }

            writer.WriteEndArray();
        }

        return Result(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
    }

    private static async Task<CallToolResult> ReadNotesAsync(HistoryStore history, DesktopAuthorization? authorization,
        IDictionary<string, JsonElement>? arguments, CancellationToken cancellationToken)
    {
        string? tag = null;
        bool includeArchived = false;
        bool includePrivate = false;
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
                    case "includePrivate" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        includePrivate = value.GetBoolean();
                        break;
                    default:
                        return Error("Expected optional string tag and boolean includeArchived and includePrivate.");
                }
            }
        }

        includePrivate |= string.Equals(tag, "Private", StringComparison.OrdinalIgnoreCase);
        if (includePrivate && (authorization is null || !await authorization.VerifySessionAsync(
            "Allow a local MCP client to read private notes once?", cancellationToken)))
        {
            return Error("Private note access denied or authentication unavailable.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var note in history.ReadNotes(mcp: true, includePrivate: includePrivate))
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

    private static CallToolResult WriteNote(HistoryStore history, IDictionary<string, JsonElement>? arguments, bool append = false)
    {
        if (arguments is null)
        {
            return Error("Missing note arguments.");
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
                case "text" when !append && value.ValueKind == JsonValueKind.String:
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
                    return Error("Invalid note arguments. Check the tool schema.");
            }
        }

        if (append && (id is null || tags is not { Length: > 0 }))
        {
            return Error("Provide a positive note ID and at least one existing tag.");
        }

        if (!append && text is null)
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

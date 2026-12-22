using System.Text.Json.Serialization;

namespace HyprNetShell.Core.Features.Hyprland;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(HyprClient))]
[JsonSerializable(typeof(HyprClient[]))]
[JsonSerializable(typeof(HyprWorkspace[]))]
[JsonSerializable(typeof(HyprMonitor[]))]
[JsonSerializable(typeof(HyprDevices))]
[JsonSerializable(typeof(HyprIntegerOption))]
internal sealed partial class HyprlandJsonContext : JsonSerializerContext
{
}

internal sealed record HyprIntegerOption([property: JsonPropertyName("int")] int? Value);

internal sealed record HyprWorkspace(int Id, string? Monitor);

internal sealed record HyprMonitor(string Name, bool Focused, HyprActiveWorkspace? ActiveWorkspace,
    HyprActiveWorkspace? SpecialWorkspace);

internal sealed record HyprActiveWorkspace(int Id);

internal sealed record HyprClient(
    string Address,
    [property: JsonPropertyName("class")] string ClassName,
    [property: JsonPropertyName("initialClass")] string InitialClassName,
    string Title,
    HyprClientWorkspace? Workspace,
    string? Identifier = null,
    int[]? Size = null,
    int Fullscreen = 0,
    int Pid = 0);

internal sealed record HyprClientWorkspace(int Id);

internal sealed record HyprDevices(IReadOnlyList<HyprKeyboard>? Keyboards);

internal sealed record HyprKeyboard(
    string Name,
    [property: JsonPropertyName("active_keymap")]
    string ActiveKeymap,
    bool Main);

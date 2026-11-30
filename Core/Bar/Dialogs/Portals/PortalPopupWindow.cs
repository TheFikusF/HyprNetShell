using System.Globalization;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

internal abstract class PortalPopupWindow : ITransientDialogWindow
{
    private const int WIDTH = 560;
    private const int TEXT_WIDTH = WIDTH - 64;
    protected const int VISIBLE_ROWS = 7;

    protected readonly PortalRequest _request;
    private readonly TaskCompletionSource<PortalResponse> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<string, ActionButton> _buttons = new(StringComparer.Ordinal);

    public PortalPopupWindow(PortalRequest request)
    {
        _request = request;
    }

    public bool IsCompleted => _completion.Task.IsCompleted;
    internal PortalResponse Response => _completion.Task.GetAwaiter().GetResult();

    internal async Task<PortalResponse> PresentAsync(DialogService dialogs, CancellationToken cancellationToken)
    {
        using var cancellation = cancellationToken.Register(OnClosed);
        if (!IsCompleted)
        {
            try
            {
                dialogs.RequestTransient(this);
            }
            catch (ObjectDisposedException)
            {
                OnClosed();
            }
        }

        return await _completion.Task.ConfigureAwait(false);
    }

    public virtual void OnOpened() { }

    public virtual void OnClosed() => Complete(PortalResponse.Cancelled);

    public virtual DialogInputResult HandleInput(DialogInput input) =>
        IsCompleted || input.Key == DialogKey.Escape ? DialogInputResult.Close : DialogInputResult.None;

    public abstract Node Draw();

    protected void Complete(PortalResponse response) => _completion.TrySetResult(response);

    protected void Approve() => Complete(new PortalResponse(0, []));

    protected List<Node> Header(string defaultTitle) =>
    [
        Label(string.IsNullOrWhiteSpace(_request.Title) ? defaultTitle : _request.Title, 18),
        Label($"Requested by: {(_request.AppId.Length == 0 ? "Unknown application" : _request.AppId)}"),
    ];

    protected Node Actions(string defaultAccept, Action accept, bool enabled = true) =>
        Row(Button("cancel", "Cancel", OnClosed),
            Button("accept", string.IsNullOrWhiteSpace(_request.AcceptLabel) ? defaultAccept : _request.AcceptLabel, accept, enabled));

    protected Node Button(string key, string text, Action action, bool enabled = true, int row = -1) =>
        ActionButton.Build(_buttons, row < 0 ? key : $"{key}:{row % VISIBLE_ROWS}", null, () =>
        {
            if (!IsCompleted)
            {
                action();
            }
        }, isEnabled: enabled, content: [Label(text, maxWidth: row >= 0 ? TEXT_WIDTH - 96 : TEXT_WIDTH - 72)]);

    protected static string SafeText(string text) => string.Concat(text.Take(240).Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == UnicodeCategory.Format ? ' ' : character));

    protected static Node Label(string text, int? size = null, int maxWidth = TEXT_WIDTH) =>
        new TextNode(SafeText(text), size, maxWidth: maxWidth, wrapping: TextWrapping.Wrap);

    protected static Node Row(params Node[] children) => new BoxNode
    {
        Style = Style.Spacer,
        VerticalAlignment = ItemsAlignment.Center,
        Children = children,
    };

    protected static Node Panel(ICollection<Node> children) => new BoxNode(WIDTH)
    {
        Direction = Direction.Vertical,
        HorizontalAlignment = ItemsAlignment.Center,
        VerticalAlignment = ItemsAlignment.Center,
        Style = ModulesCommon.PopupStyle() with { Padding = 20, Spacing = 8 },
        Children = children,
    };
}

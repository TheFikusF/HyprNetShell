using HyprNetShell.Core.Features.Portals;
using HyprNetShell.GUI.Layout;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

public sealed class ScreenshotPopup(DialogService dialogs)
{
    private sealed class Window : PortalPopupWindow
    {
        public Window(PortalRequest request) : base(request) { }

        public override Node Draw()
        {
            if (IsCompleted)
            {
                return new SpacerNode();
            }

            var children = Header("Screenshot");
            children.Add(Label(_request.Interactive
                ? "Allow this application to start an interactive screenshot?"
                : "Allow this application to take a screenshot?"));
            children.Add(Actions("Allow", Approve));
            return Panel(children);
        }
    }

    public Task<PortalResponse> ShowAsync(PortalRequest request, CancellationToken cancellationToken) =>
        new Window(request).PresentAsync(dialogs, cancellationToken);
}

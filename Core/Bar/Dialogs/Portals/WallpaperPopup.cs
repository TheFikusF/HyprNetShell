using HyprNetShell.Core.Features.Portals;
using HyprNetShell.GUI.Layout;

namespace HyprNetShell.Core.Bar.Dialogs.Portals;

public sealed class WallpaperPopup(DialogService dialogs)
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

            var children = Header("Set wallpaper");
            children.Add(Label("Allow this application to change your wallpaper?"));
            children.Add(Label(_request.Uri));
            if (_request.SetOn.Length > 0)
            {
                children.Add(Label($"Apply to: {_request.SetOn}"));
            }

            if (_request.Preview)
            {
                children.Add(Label("The application requested a preview."));
            }

            children.Add(Actions("Allow", Approve));
            return Panel(children);
        }
    }

    public Task<PortalResponse> ShowAsync(PortalRequest request, CancellationToken cancellationToken) =>
        new Window(request).PresentAsync(dialogs, cancellationToken);
}

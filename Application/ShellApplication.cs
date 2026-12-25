using System.Diagnostics;
using HyprNetShell.Application.Diagnostics;
using HyprNetShell.Application.LockScreen;
using HyprNetShell.Application.Screenshots;
using HyprNetShell.Core.Bar;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Bar.Dialogs.Portals;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Logging;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Layout;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Renderers;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Native.Managed;
using HyprNetShell.Native.Interop.Authorization;

namespace HyprNetShell.Application;

internal static class ShellApplication
{
    private const int BAR_HEIGHT = 52;

    internal static int Run()
    {
        AppLogger.Initialize();
        try
        {
            return RunShell();
        }
        catch (Exception exception)
        {
            AppLogger.Error("Application", "Fatal error", exception);
            return 1;
        }
        finally
        {
            AppLogger.Shutdown();
        }
    }

    private static int RunShell()
    {
        using var layer = new HyprLayer(BAR_HEIGHT);
        using var renderer = new Renderer((int)HyprLayer.TARGET_FRAMERATE, layer.RendererHandle);
#if HYPRNETSHELL_PERFORMANCE_PROFILING
        using var performanceProfiler = PerformanceProfiler.TryCreate();
        renderer.SetDiagnosticsEnabled(performanceProfiler is not null);
        if (performanceProfiler is not null)
        {
            AppLogger.Info("Performance", $"Performance profiling enabled; writing {performanceProfiler.OutputPath}");
        }
#else
        PerformanceProfiler? performanceProfiler = null;
#endif

        var loop = new ShellLoop(layer, renderer, performanceProfiler, BAR_HEIGHT);
        try
        {
            return loop.Run();
        }
        finally
        {
            loop.Dispose();
        }
    }
}

internal sealed class ShellLoop : IDisposable
{
    private sealed class SubmittedInputRegions
    {
        public readonly List<Rect> Regions = [];
        public int Width;
        public int Height;
    }

    private readonly HyprLayer _layer;
    private readonly Renderer _renderer;
    private readonly PerformanceProfiler? _performanceProfiler;
    private readonly int _barHeight;
    private readonly StatusBarServices _services;
    private readonly DesktopAuthorization _authorization;
    private readonly AuthorizationDialogController _authorizationDialog;
    private readonly ScreenshotController _screenshots = new();
    private readonly Dictionary<ulong, StatusBar> _views = [];
    private readonly Dictionary<ulong, SubmittedInputRegions> _submittedInputRegions = [];

    private readonly Dictionary<ulong, LayoutInput> _barHoverInputs = [];
    private readonly Dictionary<ulong, PipesScreensaver> _pipes = [];
    private volatile bool _saving;
    private ulong? _focusedOutputId;
    private ulong? _dialogOwnerId;
    private ulong? _authorizationOwnerId;
    private Process? _lockProcess;

    internal ShellLoop(
        HyprLayer layer,
        Renderer renderer,
        PerformanceProfiler? performanceProfiler,
        int barHeight)
    {
        _layer = layer;
        _authorization = new DesktopAuthorization(message => AppLogger.Warning("Authorization", message));
        try
        {
            _services = new StatusBarServices(
                new WindowThumbnailBackend(layer), layer.SetSensitiveClipboardAsync, authorization: _authorization);
            try
            {
                _authorizationDialog = new AuthorizationDialogController(_services.Dialogs, _authorization);
            }
            catch
            {
                _services.Dispose();
                throw;
            }
        }
        catch
        {
            _authorization.Dispose();
            throw;
        }

        _renderer = renderer;
        _performanceProfiler = performanceProfiler;
        _barHeight = barHeight;
    }

    internal int Run()
    {
        using var portal = StartPortalIpc();
        while (RunFrame())
        {
        }

        return _layer.ReturnCode;
    }

    private PortalIpc? StartPortalIpc()
    {
        try
        {
            return new PortalIpc(HandlePortalRequestAsync);
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Portal", "Could not start shell portal IPC", exception);
            return null;
        }
    }

    private async Task<PortalResponse> HandlePortalRequestAsync(PortalRequest request, CancellationToken cancellationToken)
    {
        var dialogs = _services.Dialogs;
        switch (request.Operation)
        {
            case "Inhibit":
                _services.RefreshInhibitors(request.InhibitFlags);
                return new PortalResponse(0, [_saving || _lockProcess is not null ? "active" : "inactive"]);
            case "OpenFile" or "SaveFile" or "SaveFiles":
                return await _services.FileChooser.ShowAsync(request, cancellationToken);
            case "ChooseApplication":
                return await _services.AppChooser.ShowAsync(request, cancellationToken);
            case "PickColor":
                return await _screenshots.PickColorForPortalAsync(cancellationToken);
            case "Screenshot":
                var capture = await new ScreenshotPopup(dialogs).ShowAsync(request, cancellationToken);
                return capture.Code == 0
                    ? await _screenshots.CaptureForPortalAsync(request.Interactive, cancellationToken)
                    : capture;
            case "SetWallpaperURI":
                if (request.SetOn is not ("" or "background") ||
                    !Uri.TryCreate(request.Uri, UriKind.Absolute, out var uri) || !uri.IsFile || uri.Host.Length != 0)
                {
                    AppLogger.Warning("Portal", "Wallpaper requests require a local file URI and the desktop background target");
                    return PortalResponse.Failed;
                }

                var approval = await new WallpaperPopup(dialogs).ShowAsync(request, cancellationToken);
                if (approval.Code != 0)
                {
                    return approval;
                }

                return await _services.SetPortalWallpaperAsync(uri.LocalPath, cancellationToken)
                    ? new PortalResponse(0, [])
                    : PortalResponse.Failed;
            default:
                return PortalResponse.Failed;
        }
    }

    public void Dispose()
    {
        try
        {
            _layer.SetKeyboardInteractiveBar(0);
            _authorizationDialog.RevokeAll();
            _services.Overview.Close();
            _layer.SetOverviewOverlay(0);
            foreach (var view in _views.Values)
            {
                DisposeIfNeeded(view);
            }

            foreach (var outputId in _views.Keys)
            {
                Layout.RemoveOutput(outputId);
            }

            _views.Clear();
            _submittedInputRegions.Clear();
            _barHoverInputs.Clear();
        }
        finally
        {
            try
            {
                _services.Dispose();
            }
            finally
            {
                _lockProcess?.Dispose();
                _authorization.Dispose();
            }
        }
    }

    private bool RunFrame()
    {
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.Frame);
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.ActiveFrame);
        if (!UpdateAndProcessInput())
        {
            PerformanceProfiler.End(_performanceProfiler, PerformancePhase.ActiveFrame);
            PerformanceProfiler.End(_performanceProfiler, PerformancePhase.Frame);
            return false;
        }

        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.PollThumbnails);
        _services.WindowThumbnails.Update();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.PollThumbnails);

        RenderOutputs();
        _renderer.EndApplicationFrame();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.ActiveFrame);
        CompleteFrame();
        return true;
    }

    private bool UpdateAndProcessInput()
    {
        // Classify input using the owner from before polling, even if this frame revokes the prompt.
        var sensitiveOwnerId = _authorizationOwnerId;
        var previousPromptId = _authorizationDialog.PromptId;
        try
        {
            PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.Update);
            var shouldContinue = _layer.Update(sensitiveOwnerId);
            PerformanceProfiler.End(_performanceProfiler, PerformancePhase.Update);
            if (!shouldContinue)
            {
                return false;
            }

            ReconcileViews();
            if (_lockProcess is { HasExited: true })
            {
                _lockProcess.Dispose();
                _lockProcess = null;
            }

            if (_lockProcess is null)
            {
                _authorizationDialog.Update();
            }

            var wasSaving = _saving;
            _saving = _layer.UpdateScreensaver(_services.ScreensaverTimeoutMs, _services.TakeScreensaverRequest(),
                _lockProcess is not null || _authorizationDialog.IsOpen || _screenshots.SelectingOutputId is not null);
            if (_saving || wasSaving)
            {
                if (!_saving)
                {
                    _pipes.Clear();
                    foreach (var output in _layer.Outputs)
                    {
                        output.Input = LayoutInput.None;
                    }
                }

                UpdateKeyboardOwner();
                return true;
            }

            var inputOwnerId = ResolveInputOwner();
            ProcessInput(inputOwnerId, sensitiveOwnerId, previousPromptId);
            return true;
        }
        finally
        {
            _layer.ClearSensitiveTextInput();
        }
    }

    private void ReconcileViews()
    {
        if (!_layer.TopologyChanged)
        {
            return;
        }

        var currentOutputIds = _layer.Outputs.Select(output => output.Id).ToHashSet();
        foreach (var removedId in _views.Keys.Where(id => !currentOutputIds.Contains(id)).ToArray())
        {
            if (_services.Overview.OwnerOutputId == removedId)
            {
                _services.Overview.Close();
            }

            DisposeIfNeeded(_views[removedId]);
            _views.Remove(removedId);
            _pipes.Remove(removedId);
            _submittedInputRegions.Remove(removedId);
            _barHoverInputs.Remove(removedId);
            Layout.RemoveOutput(removedId);
        }

        foreach (var output in _layer.Outputs.Where(x => _views.ContainsKey(x.Id) == false))
        {
            _views.Add(output.Id, new StatusBar(_services, _renderer, _barHeight, () => output.Name));
        }

        if (_focusedOutputId is ulong focusedId && !currentOutputIds.Contains(focusedId))
        {
            _focusedOutputId = null;
        }

        if (_dialogOwnerId is ulong ownerId && !currentOutputIds.Contains(ownerId))
        {
            _dialogOwnerId = null;
        }

        if (_authorizationOwnerId is ulong authorizationOwner && !currentOutputIds.Contains(authorizationOwner))
        {
            _authorizationDialog.Cancel();
            _authorizationOwnerId = null;
        }
    }

    private ulong? ResolveInputOwner()
    {
        ulong? pointerOutputId = null;
        foreach (var output in _layer.Outputs.Where(x => x.Input.HasPointer))
        {
            pointerOutputId = output.Id;
            _focusedOutputId = output.Id;
        }

        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.RefreshState);
        _services.RefreshState();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.RefreshState);

        var focusedMonitorName = _services.FocusedMonitorName;
        var compositorFocusedOutputId = _layer.Outputs.FirstOrDefault(output =>
            string.Equals(output.Name, focusedMonitorName, StringComparison.Ordinal))?.Id;
        var fallbackOutputId = _layer.Outputs.Count > 0 ? _layer.Outputs[0].Id : (ulong?)null;
        return compositorFocusedOutputId ?? pointerOutputId ?? _focusedOutputId ?? fallbackOutputId;
    }

    private void ProcessInput(ulong? inputOwnerId, ulong? sensitiveOwnerId, ulong? previousPromptId)
    {
        var dialogs = _services.Dialogs;
        var overview = _services.Overview;
        if (_authorizationDialog.IsOpen)
        {
            _authorizationOwnerId ??= inputOwnerId;
            overview.Close();
            _layer.SetScreenshotOverlay(0);
            // Do not apply keystrokes collected before this prompt owned the keyboard.
            if (previousPromptId == _authorizationDialog.PromptId &&
                sensitiveOwnerId is ulong authorizationOwner && _authorizationOwnerId == authorizationOwner)
            {
                var ownerOutput = _layer.Outputs.FirstOrDefault(output => output.Id == authorizationOwner);
                if (ownerOutput is not null)
                {
                    _authorizationDialog.HandleSensitiveInput(
                        ownerOutput.PressedKey, _layer.SensitiveTextInput, ownerOutput.ControlPressed);
                }
            }

            UpdateKeyboardOwner();
            return;
        }

        _authorizationOwnerId = null;
        if (sensitiveOwnerId is not null)
        {
            // Input was collected before releasing the authorization surface's keyboard focus.
            UpdateKeyboardOwner();
            return;
        }

        if (_screenshots.SelectingOutputId is ulong selectionOutput && !_views.ContainsKey(selectionOutput))
        {
            _screenshots.CancelPortalCapture();
        }

        _screenshots.TakeRequests(_services, inputOwnerId);
        foreach (var output in _layer.Outputs)
        {
            _screenshots.HandleInput(output);
        }

        _layer.SetScreenshotOverlay(_screenshots.SelectingOutputId ?? 0);

        var ownerOutputName = _layer.Outputs.FirstOrDefault(output => output.Id == inputOwnerId)?.Name;
        overview.ProcessPendingRequests(inputOwnerId, ownerOutputName);
        dialogs.ProcessPendingRequests();
        if (_screenshots.SelectingOutputId is not null || dialogs.IsVisible)
        {
            overview.Close();
        }

        if (overview.OwnerOutputId is ulong overviewOwner)
        {
            var output = _layer.Outputs.FirstOrDefault(output => output.Id == overviewOwner);
            if (output is not null)
            {
                overview.HandleInput(output.PressedKey, output.TextInput, output.ControlPressed);
            }
        }

        if (dialogs.IsVisible && _dialogOwnerId is null)
        {
            _dialogOwnerId = inputOwnerId;
        }

        if (!overview.IsVisible && _screenshots.SelectingOutputId is null && dialogs.IsOpen && _dialogOwnerId is ulong ownerId)
        {
            var ownerOutput = _layer.Outputs.FirstOrDefault(output => output.Id == ownerId);
            if (ownerOutput is not null)
            {
                dialogs.HandleInput(
                    ownerOutput.PressedKey,
                    ownerOutput.TextInput,
                    ownerOutput.Input.ScrollDelta,
                    ownerOutput.ControlPressed,
                    ownerOutput.ShiftPressed);
            }
        }

        UpdateKeyboardOwner();
    }

    private void UpdateKeyboardOwner()
    {
        var owner = _saving ? _layer.Outputs.FirstOrDefault()?.Id
            : _authorizationDialog.IsOpen ? _authorizationOwnerId
            : _screenshots.SelectingOutputId is not null ? null
            : _services.Overview.IsVisible ? _services.Overview.OwnerOutputId
            : _services.Dialogs.IsOpen ? _dialogOwnerId : null;
        _layer.SetKeyboardInteractiveBar(owner ?? 0);
    }

    private void RenderOutputs()
    {
        _layer.SetOverviewOverlay(_authorizationDialog.IsOpen ? 0 : _services.Overview.RenderOutputId ?? 0);
        foreach (var output in _layer.Outputs)
        {
            if (_layer.SelectOutput(output.Id))
            {
                RenderOutput(output);
            }

            if (!_authorizationDialog.IsOpen)
            {
                RenderScreenshotOverlay(output);
            }
        }
    }

    private void RenderOutput(HyprLayer.Output output)
    {
        Layout.BeginDiagnosticsFrame(_performanceProfiler is not null);
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.BeginRender);
        _renderer.BeginFrame(output.Width, output.Height);
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.BeginRender);

        if (_saving)
        {
            if (!_pipes.TryGetValue(output.Id, out var pipes))
            {
                pipes = new PipesScreensaver();
                _pipes.Add(output.Id, pipes);
            }

            pipes.Draw(_renderer);
            PresentOutput(output, [new Rect(0, 0, output.Width, output.Height)]);
            return;
        }

        var authorizationOpen = _authorizationDialog.IsOpen;
        var barInput = _services.Overview.IsVisible || _screenshots.SelectingOutputId is not null
            ? LayoutInput.None : output.Input;
        if (authorizationOpen)
        {
            // Hold bar hover in place while the real pointer is routed to the dialog.
            barInput = _barHoverInputs.GetValueOrDefault(output.Id, LayoutInput.None);
        }
        else
        {
            _barHoverInputs[output.Id] = barInput with { PointerDown = false, PointerPressed = false, ScrollDelta = 0 };
        }

        Layout.Input = barInput;
        Layout.BeginInputRegionFrame(output.Id);
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.DrawBar);
        _views[output.Id].Draw();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.DrawBar);

        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.DrawDialog);
        var dialogOwnerId = authorizationOpen ? _authorizationOwnerId : _dialogOwnerId;
        if (dialogOwnerId == output.Id && _services.Dialogs.IsVisible)
        {
            if (authorizationOpen)
            {
                Layout.DrawOnLayer(RenderLayer.Dialog, _ => Layout.Input = output.Input);
            }

            using var dialogLayout = new Layout(
                _renderer,
                _renderer.Width,
                _renderer.Height,
                layer: RenderLayer.Dialog);
            dialogLayout.AddNode(_services.Dialogs.Draw(_services.CornerRadius));
        }

        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.DrawDialog);

        if (!authorizationOpen && _services.Overview.RenderOutputId == output.Id)
        {
            Layout.DrawOnLayer(RenderLayer.Dialog, _ => Layout.Input = _services.Overview.IsVisible ? output.Input : LayoutInput.None);
            Layout.DrawOnLayer(RenderLayer.Dialog, renderer =>
            {
                PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.DrawOverview);
                _services.Overview.Draw(renderer, output.Width, output.Height);
                PerformanceProfiler.End(_performanceProfiler, PerformancePhase.DrawOverview);
            });
            Layout.DrawOnLayer(RenderLayer.Dialog, _ => Layout.Input = LayoutInput.None);
        }

        Layout.DrawLayers();
        Layout.Input = LayoutInput.None;
        var cornerRadius = _services.GetScreenCornerRadius(output.Name);
        if (cornerRadius > 0)
        {
            DrawScreenCorners(output.Width, output.Height, cornerRadius, _views[output.Id].ScreenCornerOutset);
        }

        PresentOutput(output, Layout.GetInputRegions());
    }

    private void PresentOutput(HyprLayer.Output output, IReadOnlyList<Rect> regions)
    {
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.SetInputRegions);
        SubmitInputRegionsIfChanged(output, regions);
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.SetInputRegions);

        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.EndRender);
        _renderer.EndFrame();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.EndRender);

        PerformanceProfiler.AddFrameMetrics(
            _performanceProfiler,
            Layout.GetFrameMetrics(),
            _renderer.GetFrameMetrics());
        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.Present);
        _ = _layer.Present(output.Id);
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.Present);
    }

    private void DrawScreenCorners(int width, int height, int windowRadius, int outset)
    {
        var radius = (int)Math.Min((long)windowRadius + outset, Math.Min(width, height) / 2);
        for (var row = 0; row < radius; row++)
        {
            var dy = radius - row - 0.5f;
            var edge = radius - MathF.Sqrt((float)radius * radius - dy * dy);
            var solid = (int)edge;
            var alpha = edge - solid;
            var bottom = height - 1 - row;
            if (solid > 0)
            {
                _renderer.FillRect(new Rect(0, row, solid, 1), Color.Black);
                _renderer.FillRect(new Rect(width - solid, row, solid, 1), Color.Black);
                _renderer.FillRect(new Rect(0, bottom, solid, 1), Color.Black);
                _renderer.FillRect(new Rect(width - solid, bottom, solid, 1), Color.Black);
            }

            var feather = Color.Black with { A = alpha };
            _renderer.FillRect(new Rect(solid, row, 1, 1), feather);
            _renderer.FillRect(new Rect(width - solid - 1, row, 1, 1), feather);
            _renderer.FillRect(new Rect(solid, bottom, 1, 1), feather);
            _renderer.FillRect(new Rect(width - solid - 1, bottom, 1, 1), feather);
        }
    }

    private void SubmitInputRegionsIfChanged(HyprLayer.Output output, IReadOnlyList<Rect> regions)
    {
        if (_submittedInputRegions.TryGetValue(output.Id, out var submitted) &&
            submitted.Width == output.Width && submitted.Height == output.Height &&
            submitted.Regions.SequenceEqual(regions))
        {
            return;
        }

        _layer.SetInputRegions(output.Id, regions);
        if (submitted is null)
        {
            submitted = new SubmittedInputRegions();
            _submittedInputRegions.Add(output.Id, submitted);
        }

        submitted.Width = output.Width;
        submitted.Height = output.Height;
        submitted.Regions.Clear();
        submitted.Regions.AddRange(regions);
    }

    private void RenderScreenshotOverlay(HyprLayer.Output output)
    {
        if (!_screenshots.IsSelecting(output.Id) || !_layer.SelectScreenshot(output.Id))
        {
            return;
        }

        _renderer.BeginFrame(output.Width, output.Height);
        _screenshots.DrawOverlay(_renderer, output.Id);
        _renderer.EndFrame();
        _ = _layer.PresentScreenshot(output.Id);
    }

    private void ShowScreenshotResult(
        string title,
        string body,
        string iconName,
        IReadOnlyList<ShellNotificationAction> actions)
    {
        _services.ShowShellNotification(title, body, iconName, actions: actions);
    }

    private void CompleteFrame()
    {
        _screenshots.ProcessPendingCapture(_layer, _services, ShowScreenshotResult);
        if (_services.TryTakeLockScreenRequest())
        {
            _screenshots.CancelPortalCapture();
            _authorizationDialog.RevokeAll();
            _services.Overview.Close();
            _layer.SetKeyboardInteractiveBar(0);
            if (_lockProcess is null)
            {
                _lockProcess = LockScreenApplication.Start(_layer, _services);
            }
        }
        else
        {
            if (!_authorizationDialog.IsOpen && !_services.Dialogs.IsVisible)
            {
                _dialogOwnerId = null;
            }

            UpdateKeyboardOwner();
        }

        PerformanceProfiler.Begin(_performanceProfiler, PerformancePhase.PaceFrame);
        _layer.PaceFrame();
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.PaceFrame);
        PerformanceProfiler.End(_performanceProfiler, PerformancePhase.Frame);
        PerformanceProfiler.CompleteFrame(_performanceProfiler);
    }

    private static void DisposeIfNeeded<T>(T instance)
    {
        if (instance is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }
}

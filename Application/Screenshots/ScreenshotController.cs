using System.Collections.Concurrent;
using System.Text;
using HyprNetShell.Core.Features.Portals;
using HyprNetShell.Core.Logging;
using HyprNetShell.Core.Bar;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Native.Managed;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using System.Runtime.Versioning;

namespace HyprNetShell.Application.Screenshots;

internal sealed class ScreenshotController
{
    private sealed class Selection(ulong outputId, ScreenshotMode mode)
    {
        internal ulong OutputId { get; } = outputId;
        internal ScreenshotMode Mode { get; } = mode;
        internal bool HasStart { get; set; }
        internal bool WasPointerDown { get; set; }
        internal float StartX { get; set; }
        internal float StartY { get; set; }
        internal float EndX { get; set; }
        internal float EndY { get; set; }
    }

    private readonly record struct FullOutput;
    private readonly record struct SelectedArea(SelectionRect Rect);
    private readonly record struct SelectedAreaOcr(SelectionRect Rect);
    private union CompletedCapture(FullOutput, SelectedArea, SelectedAreaOcr);
    private readonly record struct CaptureRequest(ulong OutputId, CompletedCapture Capture);
    private readonly record struct SelectionRect(float X, float Y, float Width, float Height, int SurfaceWidth, int SurfaceHeight);

    private sealed record PortalCapture(bool Interactive, CancellationToken Token, TaskCompletionSource<PortalResponse> Completion);

    private readonly ConcurrentQueue<PortalCapture> _portalRequests = new();
    private PortalCapture? _portalCapture;
    private Selection? _selection;
    private CaptureRequest? _pendingCapture;

    private float _pointerX;
    private float _pointerY;

    internal ulong? SelectingOutputId => _selection?.OutputId;

    internal bool IsSelecting(ulong outputId) => _selection?.OutputId == outputId;

    internal async Task<PortalResponse> CaptureForPortalAsync(bool interactive, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<PortalResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _portalRequests.Enqueue(new PortalCapture(interactive, cancellationToken, completion));
        return await completion.Task.WaitAsync(cancellationToken);
    }

    internal void TakeRequests(StatusBarServices services, ulong? outputId)
    {
        if (_portalCapture is { Token.IsCancellationRequested: true })
        {
            FinishPortal(PortalResponse.Cancelled);
        }

        if (_portalCapture is not null)
        {
            return;
        }

        if (_selection is null && _pendingCapture is null && !services.Dialogs.IsVisible)
        {
            while (_portalRequests.TryDequeue(out var request))
            {
                if (request.Token.IsCancellationRequested)
                {
                    continue;
                }

                if (outputId is not ulong target)
                {
                    AppLogger.Warning("Portal", "No output is available for screenshot capture");
                    request.Completion.TrySetResult(PortalResponse.Failed);
                    continue;
                }

                services.Overview.Close();
                _portalCapture = request;
                if (request.Interactive)
                {
                    _selection = new Selection(target, ScreenshotMode.Full);
                }
                else
                {
                    _pendingCapture = new CaptureRequest(target, new FullOutput());
                }

                return;
            }
        }
        while (services.TryTakeScreenshotRequest(out var mode))
        {
            services.Overview.Close();
            if (outputId is not ulong target)
            {
                services.ShowShellNotification("Screenshot failed", "No output is available.", "camera");
                continue;
            }

            if (mode == ScreenshotMode.Full)
            {
                _selection = null;
                _pendingCapture = new CaptureRequest(target, new FullOutput());
            }
            else
            {
                _selection = new Selection(target, mode);
                _pendingCapture = null;
            }
        }
    }

    internal void HandleInput(HyprLayer.Output output)
    {
        if (_selection is not { } selection || selection.OutputId != output.Id)
        {
            return;
        }

        if (output.PressedKey == 1)
        {
            _selection = null;
            FinishPortal(PortalResponse.Cancelled);
            return;
        }

        var input = output.Input;
        _pointerX = input.PointerX;
        _pointerY = input.PointerY;
        if (input.HasPointer && input.PointerPressed)
        {
            selection.StartX = input.PointerX;
            selection.StartY = input.PointerY;
            selection.EndX = input.PointerX;
            selection.EndY = input.PointerY;
            selection.HasStart = true;
        }

        if (selection.HasStart && input.HasPointer && input.PointerDown)
        {
            selection.EndX = input.PointerX;
            selection.EndY = input.PointerY;
        }

        if (selection.HasStart && selection.WasPointerDown && !input.PointerDown)
        {
            var x = MathF.Min(selection.StartX, selection.EndX);
            var y = MathF.Min(selection.StartY, selection.EndY);
            var width = MathF.Abs(selection.EndX - selection.StartX);
            var height = MathF.Abs(selection.EndY - selection.StartY);
            if (width >= 2 && height >= 2)
            {
                var rect = new SelectionRect(x, y, width, height, output.Width, output.Height);
                CompletedCapture capture = selection.Mode == ScreenshotMode.Ocr
                    ? new SelectedAreaOcr(rect)
                    : new SelectedArea(rect);
                _pendingCapture = new CaptureRequest(selection.OutputId, capture);
            }
            else
            {
                FinishPortal(PortalResponse.Cancelled);
            }

            _selection = null;
            return;
        }

        selection.WasPointerDown = input.PointerDown;
    }

    internal void DrawOverlay(IRenderApi renderer, ulong outputId)
    {
        if (_selection is not { } selection || selection.OutputId != outputId)
        {
            return;
        }

        if (!selection.HasStart)
        {
            renderer.FillRect(new Rect(0, 0, renderer.Width, renderer.Height), new Color(0, 0, 0, 0.48f));
            return;
        }

        var x = MathF.Min(selection.StartX, selection.EndX) - 1;
        var y = MathF.Min(selection.StartY, selection.EndY) - 1;
        var width = MathF.Abs(selection.EndX - selection.StartX) + 2;
        var height = MathF.Abs(selection.EndY - selection.StartY) + 2;

        renderer.FillRect(new Rect(0, 0, x, renderer.Height), new Color(0, 0, 0, 0.48f));
        renderer.FillRect(new Rect(x + width, 0, renderer.Width - (x + width), renderer.Height), new Color(0, 0, 0, 0.48f));
        renderer.FillRect(new Rect(x, 0, width, y), new Color(0, 0, 0, 0.48f));
        renderer.FillRect(new Rect(x, y + height, width, renderer.Height - (y + height)), new Color(0, 0, 0, 0.48f));
        renderer.StrokeRect(new Rect(x - 2, y - 2, width + 4, height + 4), 2, Color.White);

        renderer.FillRect(new Rect(_pointerX, _pointerY, 2, 2), Color.White);
    }

    internal void ProcessPendingCapture(HyprLayer layer, StatusBarServices services)
    {
        if (_pendingCapture is not { } request)
        {
            return;
        }

        _pendingCapture = null;

        try
        {
            var image = layer.CaptureOutput(request.OutputId)
                ?? throw new InvalidOperationException("The compositor did not provide a screenshot frame.");
            var (x, y, width, height) = request.Capture switch {
                FullOutput => (0, 0, image.Width, image.Height),
                SelectedArea area => ResolveCrop(image, area.Rect),
                SelectedAreaOcr area => ResolveCrop(image, area.Rect),
            };
            if (request.Capture is SelectedAreaOcr)
            {
                var qrText = QrCodeService.TryRecognize(image, x, y, width, height);
                var text = qrText ?? OcrService.TryRecognize(image, x, y, width, height);
                if (string.IsNullOrWhiteSpace(text))
                {
                    services.ShowShellNotification(
                        "Nothing recognized",
                        "No QR code or text was recognized. QR scanning requires libzbar; OCR requires libtesseract and English language data.",
                        "camera");
                    return;
                }

                var bytes = Encoding.UTF8.GetBytes(text);
                if (!services.CopyWithoutClipboardNotification(bytes,
                        () => layer.SetClipboard(bytes, "text/plain;charset=utf-8")))
                {
                    throw new InvalidOperationException("The compositor does not provide native clipboard control.");
                }

                services.ShowShellNotification(
                    qrText is null ? "Text copied" : "QR code copied",
                    qrText is null ? "Recognized text was copied to the clipboard." : "Decoded QR content was copied to the clipboard.",
                    "copy");
                return;
            }

            var png = PngEncoder.EncodeBgra(image, x, y, width, height);
            if (_portalCapture is { } portal)
            {
                portal.Token.ThrowIfCancellationRequested();
                var directoryPath = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!, "hyprnetshell");
                var portalPath = Path.Combine(directoryPath, $"screenshot-{Guid.NewGuid():N}.png");
                using (var file = new FileStream(portalPath, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }))
                {
                    file.Write(png);
                }

                FinishPortal(new PortalResponse(0, [new Uri(portalPath).AbsoluteUri]));
                return;
            }

            var directory = GetScreenshotDirectory();
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"Screenshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}.png");
            File.WriteAllBytes(path, png);
            var copied = services.CopyWithoutClipboardNotification(png, () => layer.SetClipboard(png, "image/png"));
            services.ShowShellNotification(
                "Screenshot saved",
                copied ? $"Saved to {path} and copied to the clipboard." : $"Saved to {path}; clipboard control is unavailable.",
                "camera",
                image: new EncodedImageData("image/png", png),
                showImageAsPreview: true);
        }
        catch (OperationCanceledException) when (_portalCapture is { Token.IsCancellationRequested: true })
        {
            FinishPortal(PortalResponse.Cancelled);
        }
        catch (Exception exception)
        {
            if (_portalCapture is not null)
            {
                AppLogger.Warning("Portal", "Screenshot capture failed", exception);
                FinishPortal(PortalResponse.Failed);
                return;
            }

            services.ShowShellNotification("Screenshot failed", exception.Message, "camera");
        }
    }

    internal void CancelPortalCapture()
    {
        FinishPortal(PortalResponse.Cancelled);
        while (_portalRequests.TryDequeue(out var request))
        {
            request.Completion.TrySetResult(PortalResponse.Cancelled);
        }
    }

    private void FinishPortal(PortalResponse response)
    {
        if (_portalCapture is not { } portal)
        {
            return;
        }

        _portalCapture = null;
        _pendingCapture = null;
        _selection = null;
        portal.Completion.TrySetResult(response);
    }

    private static (int X, int Y, int Width, int Height) ResolveCrop(
        HyprLayer.CapturedImage image,
        SelectionRect area)
    {
        var scaleX = image.Width / (float)Math.Max(1, area.SurfaceWidth);
        var scaleY = image.Height / (float)Math.Max(1, area.SurfaceHeight);
        var x = Math.Clamp((int)MathF.Floor(area.X * scaleX), 0, image.Width - 1);
        var y = Math.Clamp((int)MathF.Floor(area.Y * scaleY), 0, image.Height - 1);
        var right = Math.Clamp((int)MathF.Ceiling((area.X + area.Width) * scaleX), x + 1, image.Width);
        var bottom = Math.Clamp((int)MathF.Ceiling((area.Y + area.Height) * scaleY), y + 1, image.Height);
        return (x, y, right - x, bottom - y);
    }

    private static string GetScreenshotDirectory()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(configHome))
        {
            configHome = Path.Combine(home, ".config");
        }

        try
        {
            var userDirs = Path.Combine(configHome, "user-dirs.dirs");
            var line = File.ReadLines(userDirs).FirstOrDefault(value => value.StartsWith("XDG_PICTURES_DIR=", StringComparison.Ordinal));
            if (line is not null)
            {
                var value = line[(line.IndexOf('=') + 1)..].Trim().Trim('"');
                value = value.Replace("$HOME", home, StringComparison.Ordinal);
                if (Path.IsPathFullyQualified(value))
                {
                    return Path.Combine(value, "Screenshots");
                }
            }
        }
        catch
        {
        }

        return Path.Combine(home, "Pictures", "Screenshots");
    }
}

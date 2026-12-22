using System.Collections.Concurrent;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.GUI.Layout;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Renderers;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Dialogs;

internal enum DialogKey
{
    None,
    Escape,
    Backspace,
    Tab,
    Enter,
    Up,
    Left,
    Right,
    Down,
    PhysicalQ,
    PhysicalW,
    PhysicalR,
    PhysicalP,
    PhysicalA,
    PhysicalS,
    PhysicalD,
    PhysicalV,
    Shift,
    Space,
}

internal readonly record struct DialogInput(DialogKey Key, string Text, float ScrollDelta, bool ControlPressed,
    bool ShiftPressed = false, int? ShortcutNumber = null);

internal enum DialogInputResult
{
    None,
    Close,
}

internal interface IDialogWindow : IDrawableModule
{
    void OnOpened();
    void OnClosed();
    DialogInputResult HandleInput(DialogInput input);
}

internal interface ITransientDialogWindow : IDialogWindow
{
    bool IsCompleted { get; }
}

public sealed class DialogService : IDisposable
{
    private sealed class WindowState(IDialogWindow window)
    {
        internal IDialogWindow Window { get; } = window;
        internal bool IsOpen
        {
            get; set;
        }
        internal float Opacity
        {
            get; set;
        }
    }

    private sealed record ChildWindow(WindowState State, Action Completed);
    private sealed record OpenWindowRequest(Type WindowType);
    private sealed record OpenCompositeRequest(IReadOnlyList<IMainDialogTab> Tabs);
    private sealed record CloseWindowRequest;
    private union PendingDialogRequest(OpenWindowRequest, OpenCompositeRequest, CloseWindowRequest);

    private readonly Dictionary<Type, WindowState> _windows = [];
    private readonly ConcurrentQueue<PendingDialogRequest> _pendingRequests = new();
    private readonly Queue<ITransientDialogWindow> _transientRequests = new();
    private readonly object _transientGate = new();
    private WindowState? _activeWindow;
    private WindowState? _priorityWindow;
    private ChildWindow? _childWindow;
    private bool _disposed;

    private WindowState? DisplayedWindow => _priorityWindow ?? _childWindow?.State ?? _activeWindow;
    public bool IsOpen => DisplayedWindow?.IsOpen == true;
    public bool IsVisible => DisplayedWindow is { } state && (state.IsOpen || state.Opacity > 0.1f);

    internal void Register<T>(T window) where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _windows.Add(typeof(T), new WindowState(window));
    }

    internal void SetPriorityWindow<T>(bool isOpen) where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var state = GetState<T>();
        if (isOpen && _priorityWindow is null)
        {
            _priorityWindow = state;
            state.IsOpen = true;
            state.Opacity = 1;
            state.Window.OnOpened();
        }
        else if (!isOpen && ReferenceEquals(_priorityWindow, state))
        {
            _priorityWindow = null;
            state.IsOpen = false;
            state.Opacity = 0;
            state.Window.OnClosed();
        }
    }

    internal void Open<T>() where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var state = GetState<T>();
        if (state.Window is CompositeWindow)
        {
            throw new InvalidOperationException(
                $"{nameof(CompositeWindow)} must be opened with a non-empty tab collection.");
        }

        OpenState(state);
    }

    internal void Open<T>(IReadOnlyList<IMainDialogTab> tabs) where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var state = GetState<T>();
        if (state.Window is not CompositeWindow compositeWindow)
        {
            throw new InvalidOperationException(
                $"Tabs can only be supplied when opening {nameof(CompositeWindow)}.");
        }

        compositeWindow.SetTabs(tabs);
        OpenState(state, restart: true);
    }

    internal void Toggle<T>() where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var state = GetState<T>();
        if (state.Window is CompositeWindow)
        {
            throw new InvalidOperationException(
                $"{nameof(CompositeWindow)} must be opened with a non-empty tab collection.");
        }

        ToggleState(state);
    }

    internal void RequestOpen<T>() where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (typeof(T) == typeof(CompositeWindow))
        {
            throw new InvalidOperationException(
                $"{nameof(CompositeWindow)} must be opened with a non-empty tab collection.");
        }

        _pendingRequests.Enqueue(new OpenWindowRequest(typeof(T)));
    }

    internal void RequestOpen<T>(IReadOnlyList<IMainDialogTab> tabs) where T : class, IDialogWindow
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (typeof(T) != typeof(CompositeWindow))
        {
            throw new InvalidOperationException(
                $"Queued tab-based opening is only supported for {nameof(CompositeWindow)}.");
        }

        ArgumentOutOfRangeException.ThrowIfZero(tabs.Count);
        _pendingRequests.Enqueue(new OpenCompositeRequest(tabs));
    }

    internal void RequestClose()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pendingRequests.Enqueue(new CloseWindowRequest());
    }

    internal void RequestTransient(ITransientDialogWindow window)
    {
        lock (_transientGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _transientRequests.Enqueue(window);
        }
    }

    internal void OpenChild(ITransientDialogWindow window, Action completed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_priorityWindow is not null || _childWindow is not null ||
            _activeWindow is not { IsOpen: true, Window: not ITransientDialogWindow })
        {
            return;
        }

        _childWindow = new ChildWindow(new WindowState(window) { IsOpen = true }, completed);
        window.OnOpened();
    }

    public void ProcessPendingRequests()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_priorityWindow is null && DisplayedWindow is { IsOpen: true, Window: ITransientDialogWindow { IsCompleted: true } })
        {
            Close();
        }

        while (_priorityWindow is null && _pendingRequests.TryDequeue(out var request))
        {
            switch (request)
            {
                case OpenWindowRequest open:
                    OpenState(GetState(open.WindowType), restart: true);
                    break;
                case OpenCompositeRequest composite:
                    var state = GetState(typeof(CompositeWindow));
                    ((CompositeWindow)state.Window).SetTabs(composite.Tabs);
                    OpenState(state, restart: true);
                    break;
                case CloseWindowRequest:
                    Close();
                    break;
            }
        }

        if (_priorityWindow is not null || _childWindow is not null ||
            _activeWindow is { IsOpen: true, Window: ITransientDialogWindow })
        {
            return;
        }

        lock (_transientGate)
        {
            while (_transientRequests.TryDequeue(out var window))
            {
                if (!window.IsCompleted)
                {
                    OpenState(new WindowState(window));
                    break;
                }
            }
        }
    }

    public void Close()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_childWindow is { } child)
        {
            DismissChild();
            child.Completed();
            return;
        }
        if (_activeWindow is not { IsOpen: true } state)
        {
            return;
        }

        state.IsOpen = false;
        state.Window.OnClosed();
    }

    public void HandleInput(int pressedKey, string textInput, float scrollDelta, bool controlPressed,
            bool shiftPressed = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (DisplayedWindow is not { IsOpen: true } state)
        {
            return;
        }

        var shortcutNumber = controlPressed && pressedKey is >= 2 and <= 11 ? pressedKey - 1 : (int?)null;
        var input = new DialogInput(ToDialogKey(pressedKey, textInput), textInput, scrollDelta, controlPressed,
            shiftPressed, shortcutNumber);
        if (state.Window.HandleInput(input) == DialogInputResult.Close && _priorityWindow is null)
        {
            Close();
        }
    }

    public Node Draw(int? cornerRadius = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (DisplayedWindow is not { } state)
        {
            return new SpacerNode();
        }

        state.Opacity = PrimitivesMath.LerpSmooth(state.Opacity, state.IsOpen ? 1 : 0, 24, Renderer.DeltaTime);
        if (state.Opacity <= 0.1f)
        {
            return new SpacerNode();
        }

        var content = state.Window.Draw();
        if (cornerRadius is { } radius)
        {
            content.Style = content.Style with { BorderRadius = radius };
        }

        content.Opacity *= state.Opacity;
        return OverlayAnimation.Scale(content, state.Opacity, 0.5f);
    }

    private void DismissChild()
    {
        if (_childWindow is { } child)
        {
            _childWindow = null;
            child.State.Window.OnClosed();
        }
    }

    private void OpenState(WindowState next, bool restart = false)
    {
        DismissChild();
        if (ReferenceEquals(_activeWindow, next) && next.IsOpen)
        {
            if (restart)
            {
                next.Window.OnOpened();
            }

            return;
        }

        if (_activeWindow is { } current)
        {
            if (current.IsOpen)
            {
                current.IsOpen = false;
                current.Window.OnClosed();
            }

            current.Opacity = 0;
        }

        _activeWindow = next;
        next.IsOpen = true;
        next.Window.OnOpened();
    }

    private void ToggleState(WindowState state)
    {
        if (ReferenceEquals(_activeWindow, state) && state.IsOpen)
        {
            Close();
        }
        else
        {
            OpenState(state);
        }
    }

    private WindowState GetState<T>() where T : class, IDialogWindow => GetState(typeof(T));

    private WindowState GetState(Type type) => _windows.TryGetValue(type, out var state)
        ? state
        : throw new InvalidOperationException($"Dialog window {type.Name} is not registered");

    internal static DialogKey ToDialogKey(int key, ReadOnlySpan<char> textInput) => key switch {
        1 => DialogKey.Escape,
        14 => DialogKey.Backspace,
        15 => DialogKey.Tab,
        16 => DialogKey.PhysicalQ,
        17 => DialogKey.PhysicalW,
        19 => DialogKey.PhysicalR,
        25 => DialogKey.PhysicalP,
        28 or 96 => DialogKey.Enter,
        30 => DialogKey.PhysicalA,
        31 => DialogKey.PhysicalS,
        32 => DialogKey.PhysicalD,
        47 when textInput.Length == 0 => DialogKey.PhysicalV,
        42 or 54 => DialogKey.Shift,
        57 => DialogKey.Space,
        103 => DialogKey.Up,
        105 => DialogKey.Left,
        106 => DialogKey.Right,
        108 => DialogKey.Down,
        _ => DialogKey.None,
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_transientGate)
        {
            _disposed = true;
            while (_transientRequests.TryDequeue(out var window))
            {
                window.OnClosed();
            }
        }

        DismissChild();
        if (_activeWindow is { IsOpen: true, Window: ITransientDialogWindow transient })
        {
            transient.OnClosed();
        }

        foreach (var state in _windows.Values)
        {
            if (state.Window is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        _windows.Clear();
        _activeWindow = null;
        _priorityWindow = null;
    }
}

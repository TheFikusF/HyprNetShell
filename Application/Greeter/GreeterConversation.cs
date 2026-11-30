using System.Runtime.InteropServices;
using System.Security.Cryptography;
using HyprNetShell.Core.LockScreen;
using HyprNetShell.Core.Bar.Common;

namespace HyprNetShell.Application.Greeter;

internal sealed class GreeterConversation(GreetdClient client, string[] accounts, string? lastAccount, CancellationToken shutdown) : IDisposable
{
    private enum Stage { Account, Secret, Visible, Notice, Authenticate, Start, Cancel }


    private readonly char[] _input = new char[256];
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
    private Task<GreetdClient.Reply>? _pending;
    private Stage _stage;
    private int _length;
    private int _selectedIndex = Math.Max(0, Array.IndexOf(accounts, lastAccount));
    private string _message = "";
    private bool _denied;

    internal bool SessionScheduled { get; private set; }
    internal string? SelectedAccount => accounts.Length == 0 ? null : accounts[_selectedIndex];
    internal bool PickingAccount => _stage == Stage.Account;
    internal int SelectedIndex => _selectedIndex;
    internal string Account => PickingAccount ? "Sign in" : SelectedAccount ?? "Sign in";
    internal int SecretLength => _stage == Stage.Secret ? _length : 0;
    internal bool ShowField => _stage is Stage.Secret or Stage.Visible;
    internal string? VisibleInput => _stage == Stage.Visible ? new string(_input, 0, _length) : null;
    internal LockScreenStatus Status => _stage is Stage.Authenticate or Stage.Start or Stage.Cancel
        ? LockScreenStatus.Authenticating
        : _denied ? LockScreenStatus.Denied : LockScreenStatus.Ready;
    internal string Prompt => _stage switch {
        Stage.Account when accounts.Length == 0 => "No login accounts found",
        Stage.Account when _denied => "Authentication failed. Press Enter to retry or choose another account.",
        Stage.Account when accounts.Length == 1 => "Press Enter to sign in",
        Stage.Account => "↑ / ↓ to select an account, Enter to sign in",
        Stage.Secret or Stage.Visible => _message,
        Stage.Notice => $"{_message} (Enter to continue)",
        Stage.Start => "Starting Hyprland…",
        Stage.Cancel => "Resetting sign-in…",
        _ => "Checking…",
    };

    internal void Update()
    {
        if (_pending is not { IsCompleted: true } pending)
        {
            return;
        }

        _pending = null;
        GreetdClient.Reply reply;
        try
        {
            reply = pending.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
        {
            throw new TimeoutException($"greetd timed out during {_stage}.");
        }

        if (_stage == Stage.Cancel && (reply.Type == "success" || (_denied && reply.Type == "error")))
        {
            _stage = Stage.Account;
            return;
        }

        if (reply.Type == "error" && reply.Detail == "auth_error" && _stage is Stage.Authenticate or Stage.Start)
        {
            _denied = true;
            Send(Stage.Cancel, client.Cancel(_lifetime.Token));
            return;
        }

        if (reply.Type == "success" && _stage == Stage.Start)
        {
            SessionScheduled = true;
            return;
        }

        if (reply.Type == "success" && _stage == Stage.Authenticate)
        {
            Send(Stage.Start, client.StartSession(_lifetime.Token));
            return;
        }

        if (reply.Type != "auth_message" || _stage != Stage.Authenticate)
        {
            throw new InvalidOperationException($"greetd could not complete {_stage}; check the greetd service logs.");
        }

        _stage = reply.Detail switch {
            "secret" => Stage.Secret,
            "visible" => Stage.Visible,
            "info" or "error" => Stage.Notice,
            _ => throw new InvalidDataException("greetd sent an unknown PAM message type."),
        };
        _message = string.IsNullOrWhiteSpace(reply.Message) ? "Continue sign-in" : reply.Message[..Math.Min(reply.Message.Length, 256)];
    }

    internal void HandleInput(int key, bool control, ReadOnlySpan<char> text)
    {
        if (_pending is not null || SessionScheduled || (key < 0 && text.IsEmpty))
        {
            return;
        }

        AuthenticationInput.Handle(key, text, control, AppendText, Backspace, Submit, Cancel, MoveSelection);
    }

    internal void SelectAccount(int index)
    {
        if (PickingAccount && (uint)index < (uint)accounts.Length && _selectedIndex != index)
        {
            _selectedIndex = index;
            _denied = false;
        }
    }

    public void Dispose()
    {
        ClearInput();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void MoveSelection(int delta) => SelectAccount(_selectedIndex + delta);

    private void AppendText(ReadOnlySpan<char> text)
    {
        if (!ShowField || _length + text.Length > _input.Length)
        {
            return;
        }

        foreach (var character in text)
        {
            if (!char.IsControl(character))
            {
                _input[_length++] = character;
            }
        }
    }

    private void Backspace()
    {
        if (_length == 0)
        {
            return;
        }

        _input[--_length] = '\0';
        if (_length > 0 && char.IsHighSurrogate(_input[_length - 1]))
        {
            _input[--_length] = '\0';
        }
    }

    private void Cancel()
    {
        ClearInput();
        if (!PickingAccount)
        {
            Send(Stage.Cancel, client.Cancel(_lifetime.Token));
        }
    }

    private void Submit()
    {
        switch (_stage)
        {
            case Stage.Account:
                if (SelectedAccount is not { } username)
                {
                    return;
                }


                _denied = false;
                Send(Stage.Authenticate, client.CreateSession(username, _lifetime.Token));
                break;
            case Stage.Secret or Stage.Visible:
                Send(Stage.Authenticate, client.Answer(_input, _length, _lifetime.Token));
                break;
            case Stage.Notice:
                Send(Stage.Authenticate, client.Acknowledge(_lifetime.Token));
                break;
        }

        ClearInput();
    }

    private void Send(Stage stage, Task<GreetdClient.Reply> request)
    {
        _stage = stage;
        _pending = request;
    }

    private void ClearInput()
    {
        CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(_input.AsSpan()));
        _length = 0;
    }
}

using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Logging;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Primitives;
using HyprNetShell.Native.Interop.Authorization;
using System.Security.Cryptography;
using System.Text;

namespace HyprNetShell.Core.Bar.MainDialogTabs;

internal sealed class AuthenticatorTab(ClipboardHistoryService clipboard, TextInputCoordinator inputs, Action closeDialog) : IMainDialogTab, ILockable, IDisposable
{
    private const int MAX_URI_LENGTH = 8192;
    private readonly AuthenticatorService _service = new();
    private readonly RowActions _rows = new();
    private readonly Dictionary<string, ActionButton> _buttons = [];

    private readonly TextInputCoordinator.Input _searchInput = inputs.Create(
        "", "", "Search authenticator accounts...", 512, alwaysActive: true);
    private readonly TextInputCoordinator.Input _importInput = inputs.Create(
        "", "", "Paste an otpauth:// or otpauth-migration:// URI...", MAX_URI_LENGTH,
        clearOnEscape: true, pasteReplacesValue: true);
    private readonly char[] _password = new char[512];
    private readonly ScrollbarNode.DragState _scrollbarDrag = new();
    private AuthenticatorCodeCopy? _codeCopy;
    private Task<int>? _authentication;
    private int _passwordLength;
    private bool _acceptAuthentication;
    private bool _unlocked;
    private string _passwordStatus = "";
    private string _copyStatus = "";
    private int _selectedIndex;
    private int _firstIndex;
    private bool _importMode;
    private AuthenticatorAccountSnapshot? _exportAccount;
    private RawImageData? _exportQr;
    private bool _disposed;

    public string Id => "authenticator";
    public string Title => "Authenticator";
    public SvgAsset Icon => Icons.Lock;
    public bool HandleScroll => false;
    private AuthenticatorCodeCopy CodeCopy => _codeCopy ??= new(_service.GenerateHotpAsync,
        code => clipboard.CopySensitiveTextAsync(code));

    public void Activate() => Lock();

    public void Lock()
    {
        _unlocked = false;
        _acceptAuthentication = false;
        _passwordStatus = "";
        _copyStatus = "";
        _importMode = false;
        ClearExport();
        _rows.Reset();
        _selectedIndex = 0;
        _firstIndex = 0;
        ClearPassword();
        inputs.SetValue(_searchInput, "");
        inputs.SetValue(_importInput, "");
        if (inputs.IsActive(_searchInput) || inputs.IsActive(_importInput))
        {
            inputs.Deactivate();
        }
    }

    private void Unlock()
    {
        _unlocked = true;
        SetImportMode(false);
        inputs.Configure(_searchInput, _ =>
        {
            _rows.Reset();
            _selectedIndex = 0;
            _firstIndex = 0;
        });
        inputs.Configure(_importInput, submit: _ =>
        {
            SubmitImport();
            return false;
        });
        if (!_service.IsBusy)
        {
            StartOperation(_service.LoadAsync);
        }
    }

    public void MoveSelection(SelectionDirection direction)
    {
        if (_unlocked && !_importMode && _exportAccount is null)
        {
            var accounts = FilterAccounts();
            _rows.Move(direction, ref _selectedIndex, ref _firstIndex, accounts.Count, index => AccountActions(accounts[index]));
        }
    }

    public void ActivateSelection()
    {
        if (!_unlocked)
        {
            SubmitPassword();
            return;
        }

        if (_exportAccount is not null)
        {
            ConfirmExport();
            return;
        }

        if (_importMode)
        {
            SubmitImport();
            return;
        }

        var accounts = FilterAccounts();
        BoundedListUi.Normalize(ref _selectedIndex, ref _firstIndex, accounts.Count);
        if (accounts.Count == 0)
        {
            return;
        }

        var account = accounts[_selectedIndex];
        if (_rows.TryActivate(_selectedIndex, AccountActions(account)) || CodeCopy.IsBusy(account.Id))
        {
            return;
        }

        _ = CopyAccountAsync(account, retry: CodeCopy.CanRetry(account.Id));
        inputs.SetValue(_searchInput, "");
        closeDialog();
    }

    public bool HandleEscape()
    {
        if (_exportAccount is not null)
        {
            CancelExport();
            return true;
        }

        if (!_importMode)
        {
            return false;
        }

        SetImportMode(false);
        return true;
    }

    public void HandleTextInput(string text)
    {
        if (!_unlocked && _authentication is null && !text.Any(char.IsControl) &&
            text.Length <= _password.Length - _passwordLength)
        {
            text.AsSpan().CopyTo(_password.AsSpan(_passwordLength));
            _passwordLength += text.Length;
        }
    }

    public void HandleBackspace()
    {
        if (!_unlocked && _passwordLength > 0)
        {
            var length = _passwordLength > 1 && char.IsSurrogatePair(_password[_passwordLength - 2], _password[_passwordLength - 1]) ? 2 : 1;
            _passwordLength -= length;
            Array.Clear(_password, _passwordLength, length);
        }
    }

    public Node Draw()
    {
        if (_authentication is { IsCompleted: true } attempt)
        {
            _authentication = null;
            if (_acceptAuthentication)
            {
                var result = attempt.GetAwaiter().GetResult();
                if (result == 1)
                {
                    Unlock();
                }
                else
                {
                    _passwordStatus = result == 0 ? "Password verification failed." : "Authentication unavailable. Check the HyprNetShell PAM configuration.";
                }
            }

            _acceptAuthentication = false;
        }

        if (!_unlocked)
        {
            return new BoxNode {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Center,
                Style = new Style { Spacing = 12 },
                Children =
                [
                    MainDialogTabUi.BuildSectionHeader("Unlock Authenticator", "Enter your session password"),
                    PasswordFieldView.Build(_passwordLength, _passwordStatus.Length > 0),
                    new TextNode(_authentication is not null ? "Verifying…" : _passwordStatus),
                    ActionButton.Build(_buttons, "unlock", "Unlock", SubmitPassword, Icons.Lock,
                        _authentication is null && _passwordLength > 0),
                ],
            };
        }

        if (_exportAccount is { } export)
        {
            var label = string.IsNullOrEmpty(export.Issuer) ? export.Account : $"{export.Issuer} · {export.Account}";
            return new BoxNode(new Style { Spacing = 14 }) {
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Center,
                Children =
                [
                    ModulesCommon.BuildTextWithIcon(Icons.QrCode, $"Export {label}", maxTextWidth: 480),
                    _exportQr is null
                        ? MainDialogTabUi.BuildMessage("QR unavailable. Copy the setup URI instead.")
                        : QrCodeView.Build(_exportQr),
                    new TextNode("Anyone with this QR code or setup URI can generate your codes. Only scan with a trusted authenticator. Clipboard managers may retain copied secrets.", color: ThemeManager.Current.Text.MutedColor, maxWidth: 520, wrapping: TextWrapping.Wrap),
                    new BoxNode(Style.Spacer) {
                        Children =
                        [
                            ActionButton.Build(_buttons, "export-cancel", "Back · Esc", CancelExport, style: MainDialogTabUi.ButtonStyle),
                            ActionButton.Build(_buttons, "export-confirm", "Copy setup URI · Enter", ConfirmExport, Icons.Copy, !_service.IsBusy, MainDialogTabUi.ButtonStyle),
                        ],
                    },
                ],
            };
        }

        var accounts = FilterAccounts();
        BoundedListUi.Normalize(ref _selectedIndex, ref _firstIndex, accounts.Count);
        var children = new List<Node>
        {
            new BoxNode(Style.Spacer, ItemsAlignment.Spread, ItemsAlignment.Center)
            {
                OptionalChildren =
                [
                    MainDialogTabUi.BuildSectionHeader(
                        Title,
                        _service.IsBusy ? "Working…" : _service.Status),
                    !_service.IsBusy && _service.Status != "Ready." && _service.Status != "Not loaded."
                        ? ActionButton.Build(_buttons, "retry", "Retry", () => StartOperation(_service.LoadAsync), Icons.Reboot)
                        : null,
                    !_importMode ? ActionButton.Build(_buttons, "import-toggle", "Import account", () => SetImportMode(true), Icons.Add) : null,
                ],
            },
        };
        if (_importMode)
        {
            children.Add(new TextNode(
                "Google Authenticator: Transfer accounts → Export accounts. Decode a QR offline and paste its migration URI directly here. Import each page separately. Standard TOTP and HOTP otpauth URIs are also supported. Never upload QR codes or secrets to a website.",
                maxWidth: 800, wrapping: TextWrapping.Wrap));
            children.Add(new BoxNode(Style.Spacer) {
                HorizontalAlignment = ItemsAlignment.Stretch,
                VerticalAlignment = ItemsAlignment.Center,
                Children =
                [
                    new BoxNode
                    {
                        Flex = 1,
                        HorizontalAlignment = ItemsAlignment.Stretch,
                        Children = [inputs.Build(_importInput, masked: true)],
                    },
                    ActionButton.Build(_buttons, "import-submit", "Add",
                        SubmitImport, Icons.Add, !_service.IsBusy && !string.IsNullOrWhiteSpace(_importInput.Value)),
                    ActionButton.Build(_buttons, "import-cancel", "Cancel", () => SetImportMode(false), Icons.Delete),
                ],
            });
        }
        else
        {
            children.Add(inputs.Build(_searchInput));
            children.Add(BoundedListUi.BuildList(accounts, BuildAccount, _firstIndex,
                BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT,
                SetFirstAccount, _scrollbarDrag, delta =>
                {
                    BoundedListUi.MoveViewport(ref _firstIndex, delta > 0 ? 1 : -1, accounts.Count);
                    SetFirstAccount(_firstIndex);
                }));
            if (accounts.Count == 0)
            {
                children.Add(new TextNode("No matching accounts. Import an account or unlock the desktop keyring and retry."));
            }
        }

        if (_copyStatus.Length > 0)
        {
            children.Add(new TextNode(_copyStatus));
        }

        return new BoxNode(Style.Spacer) {
            Direction = Direction.Vertical,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Children = children,
        };
    }

    private void SetFirstAccount(int first)
    {
        _firstIndex = first;
        _selectedIndex = Math.Clamp(_selectedIndex, first,
            first + BoundedListUi.DEFAULT_VISIBLE_ITEM_COUNT - 1);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Lock();
        inputs.SetValue(_importInput, "");
        if (inputs.IsActive(_importInput) || inputs.IsActive(_searchInput))
        {
            inputs.Deactivate();
        }

        _codeCopy?.Dispose();
        _service.Dispose();
    }

    private IReadOnlyList<AuthenticatorAccountSnapshot> FilterAccounts() => _service.Accounts
        .Where(account => string.IsNullOrWhiteSpace(_searchInput.Value) ||
            $"{account.Issuer} {account.Account}".Contains(_searchInput.Value, StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private void BeginExport(AuthenticatorAccountSnapshot account)
    {
        var uri = _service.ExportUri(account.Id);
        if (uri is null)
        {
            _copyStatus = "Account unavailable. Refresh and retry.";
            return;
        }

        inputs.Deactivate();
        _exportAccount = account;
        try
        {
            _exportQr = QrCodeView.Create(uri, "authenticator-export");
        }
        catch (Exception exception)
        {
            AppLogger.Warning("Authenticator", $"Could not generate the setup QR code ({exception.GetType().Name}). Use the setup URI instead.");
        }
    }

    private void ClearExport()
    {
        if (_exportQr is { } image && System.Runtime.InteropServices.MemoryMarshal.TryGetArray(image.RgbaPixels, out var pixels))
        {
            CryptographicOperations.ZeroMemory(pixels.AsSpan());
        }

        _exportQr = null;
        _exportAccount = null;
    }

    private void CancelExport()
    {
        ClearExport();
        _rows.Reset();
        inputs.Activate(_searchInput);
    }

    private void ConfirmExport()
    {
        if (!_unlocked || _exportAccount is not { } account || _service.IsBusy)
        {
            return;
        }

        CancelExport();
        var uri = _service.ExportUri(account.Id);
        if (uri is null)
        {
            _copyStatus = "Account unavailable. Refresh and retry.";
            return;
        }

        StartOperation(async () =>
        {
            _copyStatus = await clipboard.CopySensitiveTextAsync(uri)
                ? "Setup URI copied. Clear your clipboard after importing."
                : "Could not copy the setup URI. Check Wayland data-control support.";
        });
    }

    private RowAction[] AccountActions(AuthenticatorAccountSnapshot account) =>
    [
        new RowAction(Icons.Export, () => BeginExport(account), !_service.IsBusy && !CodeCopy.IsBusy(account.Id)),
        new RowAction(Icons.Delete, () =>
        {
            _rows.Reset();
            StartOperation(() => _service.RemoveAsync(account.Id));
        }, !_service.IsBusy),
    ];

    private Node BuildAccount(AuthenticatorAccountSnapshot account, int index) =>
        _rows.Build(index, index == _selectedIndex, AccountActions(account), null,
            new BoxNode(Style.Spacer) {
                Flex = 1,
                Direction = Direction.Vertical,
                HorizontalAlignment = ItemsAlignment.Stretch,
                Children =
                [
                    new TextNode(account.Issuer, maxWidth: 360),
                    new TextNode(account.Account, maxWidth: 360),
                ],
            },
            ActionButton.Build(_buttons, $"copy-{account.Id}", account.Type == "hotp" ? "Generate & copy" : account.Code, () =>
            {
                _rows.Reset();
                _selectedIndex = index;
                _ = CopyAccountAsync(account);
            }, Icons.Clipboard, !CodeCopy.IsBusy(account.Id) && !CodeCopy.CanRetry(account.Id)),
            account.Type == "hotp" && CodeCopy.CanRetry(account.Id)
                ? ActionButton.Build(_buttons, $"retry-copy-{account.Id}", "Retry copy",
                    () => _ = CopyAccountAsync(account, retry: true), Icons.Clipboard, !CodeCopy.IsBusy(account.Id))
                : null,
            account.Type == "totp" ? BuildCountdown(account) : null);

    private static Node BuildCountdown(AuthenticatorAccountSnapshot account)
    {
        var theme = ThemeManager.Current;
        var label = account.Seconds switch {
            >= 3600 => $"{Math.Ceiling(account.Seconds / 3600d)}h",
            >= 60 => $"{Math.Ceiling(account.Seconds / 60d)}m",
            _ => $"{account.Seconds}s",
        };
        return new CircularProgressNode(40, account.RemainingFraction, label,
            account.Seconds <= 5 ? theme.Critical : theme.Border);
    }

    private void ClearPassword()
    {
        Array.Clear(_password);
        _passwordLength = 0;
    }

    private void SubmitPassword()
    {
        if (_unlocked || _authentication is not null || _passwordLength == 0)
        {
            return;
        }

        var password = _password.AsSpan(0, _passwordLength);
        var bytes = new byte[Encoding.UTF8.GetByteCount(password) + 1];
        Encoding.UTF8.GetBytes(password, bytes);
        ClearPassword();
        _passwordStatus = "";
        _acceptAuthentication = true;
        _authentication = Task.Run(() =>
        {
            try
            {
                var result = AuthorizationNative.VerifySessionPassword(ref bytes[0]);
                if (result < 0)
                {
                    AppLogger.Warning("Authenticator", "Session password verification is unavailable. Check /etc/pam.d/hyprnetshell and the current user account.");
                }

                return result;
            }
            catch (Exception exception)
            {
                AppLogger.Error("Authenticator", "Could not verify the session password", exception);
                return -1;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        });
    }

    private void SetImportMode(bool enabled)
    {
        inputs.SetValue(_importInput, "");
        _rows.Reset();
        _importMode = enabled;
        inputs.Activate(enabled ? _importInput : _searchInput);
    }

    private void SubmitImport()
    {
        var uri = _importInput.Value;
        inputs.SetValue(_importInput, "");
        if (!_disposed && !_service.IsBusy && !string.IsNullOrWhiteSpace(uri))
        {
            StartOperation(() => _service.ImportAsync(uri));
        }
    }

    private void StartOperation(Func<Task> operation)
    {
        _copyStatus = "";
        _ = Task.Run(async () =>
        {
            try
            {
                await operation();
            }
            catch (ObjectDisposedException) when (_disposed)
            {
            }
            catch (Exception)
            {
                AppLogger.Warning("Authenticator", "Could not complete authenticator operation. Retry after unlocking the desktop keyring.");
                _copyStatus = "Operation failed. Unlock the desktop keyring and retry.";
            }
        });
    }

    private async Task CopyAccountAsync(AuthenticatorAccountSnapshot account, bool retry = false)
    {
        try
        {
            var copied = account.Type == "hotp"
                ? retry ? await CodeCopy.RetryCopyAsync(account.Id) : await CodeCopy.GenerateAndCopyAsync(account.Id)
                : await clipboard.CopySensitiveTextAsync(account.Code);
            _copyStatus = copied
                ? "Code copied with a privacy hint. External clipboard managers may ignore it."
                : account.Type == "hotp" && CodeCopy.CanRetry(account.Id)
                    ? "Copy failed. Retry copy reuses this code for up to 5 minutes without advancing the counter."
                    : "Copy failed. Check native Wayland data-control support and the authenticator status.";
        }
        catch (Exception)
        {
            AppLogger.Warning("Authenticator", "Could not copy authenticator code with the sensitive clipboard operation.");
            _copyStatus = "Copy failed. Check native Wayland data-control support. For HOTP, use Retry copy if available; generating again consumes another counter.";
        }
    }
}

using HyprNetShell.Core.Bar.Dialogs;

namespace HyprNetShell.Core.Bar.Common;

public static class AuthenticationInput
{
    public delegate void AppendText(ReadOnlySpan<char> text);

    public static void Handle(int pressedKey, ReadOnlySpan<char> text, bool controlPressed,
        AppendText append, Action backspace, Action submit, Action cancel, Action<int>? navigate = null)
    {
        var key = DialogService.ToDialogKey(pressedKey, text);
        if (key == DialogKey.Escape)
        {
            cancel();
            return;
        }

        // One poll can contain printable text followed by Enter or Backspace.
        if (!controlPressed && !text.IsEmpty)
        {
            append(text);
        }

        switch (key)
        {
            case DialogKey.Backspace:
                backspace();
                break;
            case DialogKey.Enter:
                submit();
                break;
            case DialogKey.Up:
                navigate?.Invoke(-1);
                break;
            case DialogKey.Down:
                navigate?.Invoke(1);
                break;
        }
    }
}

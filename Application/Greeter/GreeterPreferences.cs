using HyprNetShell.Core.Logging;
using HyprNetShell.Rendering;

namespace HyprNetShell.Application.Greeter;

internal static class GreeterPreferences
{
    private const string WALLPAPER_VARIABLE = "HYPRNETSHELL_GREETER_WALLPAPER";
    private const string DEFAULT_WALLPAPER = "/usr/share/hypr/wall0.png";

    internal static string? ReadLastAccount()
    {
        try
        {
            return File.ReadAllText(GetLastAccountPath()).Trim();
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLogger.Warning("Greeter", "Could not read the last login account from the greeter state directory.", exception);
            return null;
        }
    }

    internal static void RememberAccount(string account)
    {
        string? temporaryPath = null;
        try
        {
            var path = GetLastAccountPath();
            var directory = Path.GetDirectoryName(path)!;
            if (OperatingSystem.IsLinux())
            {
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                Directory.CreateDirectory(directory);
            }
            temporaryPath = Path.Combine(directory, $"last-account-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temporaryPath, account + "\n");
            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLogger.Warning("Greeter", "Could not save the last login account; check that the greeter can write to XDG_STATE_HOME.", exception);
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    AppLogger.Warning("Greeter", "Could not remove the temporary last-account file.", exception);
                }
            }
        }
    }

    internal static RawImageData? LoadWallpaper(CancellationToken token)
    {
        var path = Environment.GetEnvironmentVariable(WALLPAPER_VARIABLE);
        if (string.IsNullOrWhiteSpace(path))
        {
            path = DEFAULT_WALLPAPER;
        }

        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                throw new InvalidOperationException($"{WALLPAPER_VARIABLE} must be an absolute path.");
            }

            return ImageBlur.BlurFile(path, "greeter-wallpaper", 0, token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AppLogger.Warning("Greeter", $"Could not load blurred wallpaper '{path}'; using a solid background.", exception);
            return null;
        }
    }

    private static string GetLastAccountPath()
    {
        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrEmpty(stateHome) || !Path.IsPathFullyQualified(stateHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(home))
            {
                throw new InvalidOperationException("Set XDG_STATE_HOME for the greeter account.");
            }

            stateHome = Path.Combine(home, ".local", "state");
        }

        return Path.Combine(stateHome, "hyprnetshell", "greeter-last-account");
    }
}

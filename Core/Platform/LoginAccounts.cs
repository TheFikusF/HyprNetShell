using HyprNetShell.Core.Logging;

namespace HyprNetShell.Core.Platform;

public static class LoginAccounts
{
    private const uint DEFAULT_UID_MIN = 1000;
    private const uint DEFAULT_UID_MAX = 60000;

    public static async Task<string[]> EnumerateAsync(CancellationToken token)
    {
        var (min, max) = ReadUidRange();
        var entries = await CommandRunner.TryReadAsync("getent", "passwd", TimeSpan.FromSeconds(3), token);
        token.ThrowIfCancellationRequested();
        if (entries is null)
        {
            AppLogger.Warning("Greeter", "getent passwd failed; only local accounts from /etc/passwd will be listed.");
            entries = await File.ReadAllTextAsync("/etc/passwd", token);
        }

        var greeter = Environment.UserName;
        return entries.Split('\n')
            .Select(line => line.TrimEnd('\r').Split(':'))
            .Where(fields => fields.Length == 7 && uint.TryParse(fields[2], out var uid) &&
                uid != 0 && uid != 65534 && uid >= min && uid <= max &&
                fields[0].Length > 0 && fields[0] != greeter &&
                Path.GetFileName(fields[6]) is not ("nologin" or "false" or "sync" or "shutdown" or "halt"))
            .Select(fields => fields[0])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static (uint Min, uint Max) ReadUidRange()
    {
        var min = DEFAULT_UID_MIN;
        var max = DEFAULT_UID_MAX;
        try
        {
            foreach (var line in File.ReadLines("/etc/login.defs"))
            {
                var setting = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (setting.Length < 2 || !uint.TryParse(setting[1], out var value))
                {
                    continue;
                }

                switch (setting[0])
                {
                    case "UID_MIN":
                        min = value;
                        break;
                    case "UID_MAX":
                        max = value;
                        break;
                }
            }
        }
        catch (FileNotFoundException) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning("Greeter", "Could not read /etc/login.defs; using the default login UID range.", exception);
            return (DEFAULT_UID_MIN, DEFAULT_UID_MAX);
        }

        if (min > max)
        {
            AppLogger.Warning("Greeter", "UID_MIN exceeds UID_MAX in /etc/login.defs; using the default login UID range.");
            return (DEFAULT_UID_MIN, DEFAULT_UID_MAX);
        }

        return (min, max);
    }
}

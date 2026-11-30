using HyprNetShell.Core.Logging;
using HyprNetShell.Native.Interop;

namespace HyprNetShell.Core.Features.System;

internal static class DefaultApplicationsService
{
    internal sealed record Association(string? CurrentName, string[] CandidateIds, bool Mixed);

    internal static Association Read(IReadOnlyList<string> contentTypes)
    {
        (string? Id, string? Name) firstDefault = default;
        var mixed = false;
        for (var index = 0; index < contentTypes.Count; index++)
        {
            var type = contentTypes[index];
            var current = DesktopAssociationNative.GetDefault(type, type.StartsWith("x-scheme-handler/", StringComparison.Ordinal));
            if (index == 0)
            {
                firstDefault = current;
            }
            else if (!string.Equals(firstDefault.Id, current.Id, StringComparison.Ordinal) ||
                (firstDefault.Id is null && firstDefault.Name != current.Name))
            {
                mixed = true;
            }
        }

        return new Association(firstDefault.Name, ReadCandidates(contentTypes).Order(StringComparer.OrdinalIgnoreCase).ToArray(), mixed);
    }

    internal static bool Set(IReadOnlyList<string> contentTypes, string desktopId)
    {
        if (!ReadCandidates(contentTypes).Contains(desktopId))
        {
            AppLogger.Warning("DefaultApps", $"'{desktopId}' is no longer registered for all requested content types");
            return false;
        }

        if (!DesktopAssociationNative.TrySetDefaults(contentTypes, desktopId, out var failure))
        {
            AppLogger.Warning("DefaultApps", failure ?? "Could not set default application associations");
            return false;
        }

        return true;
    }

    private static HashSet<string> ReadCandidates(IReadOnlyList<string> contentTypes)
    {
        HashSet<string>? candidates = null;
        foreach (var type in contentTypes)
        {
            var handlers = DesktopAssociationNative.GetHandlers(type);
            if (candidates is null)
            {
                candidates = handlers;
            }
            else
            {
                candidates.IntersectWith(handlers);
            }

            if (candidates.Count == 0)
            {
                break;
            }
        }

        return candidates ?? new HashSet<string>(StringComparer.Ordinal);
    }
}

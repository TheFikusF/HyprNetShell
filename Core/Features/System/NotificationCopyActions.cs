using System.Text.RegularExpressions;
using HyprNetShell.Core.Models;
using HyprNetShell.Core.Platform;

namespace HyprNetShell.Core.Features.System;

internal static partial class NotificationCopyActions
{
    internal readonly record struct Item(string Kind, string Value);

    public static Item[] Find(NotificationSnapshot notification)
    {
        var items = new HashSet<Item>();
        AddMatches(notification.Title, items);
        AddMatches(notification.Body, items);
        return [.. items];
    }

    private static void AddMatches(string text, HashSet<Item> items)
    {
        var occupied = new List<(int Start, int End)>();
        Add(Tokens(), "link", 0, value =>
        {
            var candidate = TrimToken(value);
            return UrlLauncher.TryParseLink(candidate, out _) ? candidate : "";
        });
        Add(Emails(), "email", 0);
        Add(Codes(), "code", 1);
        Add(LeadingCodes(), "code", 1);
        Add(Tokens(), "phone", 0, value =>
        {
            var candidate = TrimToken(value);
            return Phones().IsMatch(candidate) ? candidate : "";
        });

        void Add(Regex pattern, string kind, int groupIndex, Func<string, string>? normalize = null)
        {
            foreach (Match match in pattern.Matches(text))
            {
                var group = match.Groups[groupIndex];
                if (occupied.Any(range => group.Index < range.End && group.Index + group.Length > range.Start))
                {
                    continue;
                }

                var value = normalize is null ? group.Value : normalize(group.Value);
                if (value.Length != 0)
                {
                    occupied.Add((group.Index, group.Index + group.Length));
                    items.Add(new Item(kind, value));
                }
            }
        }
    }

    private static string TrimToken(string value) => value.TrimStart('(', '[', '{')
        .TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '}');

    [GeneratedRegex(@"[^\s<>""']+")]
    private static partial Regex Tokens();

    [GeneratedRegex(@"[A-Z0-9_%+.-]+@[A-Z0-9-]+(?:\.[A-Z0-9-]+)*\.[A-Z]{2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Emails();

    [GeneratedRegex(@"\b(?:code|otp|one[- ]time password|pin)\b[\s:=\-]*(?:is\s+)?([0-9]{4,8})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Codes();

    [GeneratedRegex(@"\b([0-9]{4,8})\s+is\s+(?:your\s+)?(?:[a-z-]+\s+){0,5}(?:code|otp|pin)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LeadingCodes();

    [GeneratedRegex(@"^\+[1-9]{1}[0-9]{7,11}$")]
    private static partial Regex Phones();
}

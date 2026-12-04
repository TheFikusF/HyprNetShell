using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using HyprNetShell.Core.Logging;

namespace HyprNetShell.Core.Features.Portals;

internal static class FileChooserPlaces
{
    internal enum Kind
    {
        Home,
        Bookmark,
        Desktop,
        Documents,
        Downloads,
        Music,
        Pictures,
        Videos,
    }

    internal readonly record struct Place(string Path, string Label, Kind Type);

    private const int MAX_BOOKMARK_LINES = 512;
    private const int MAX_RECENT_ENTRIES = 200;

    public static Place[] ReadPlaces(CancellationToken cancellationToken)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var config = XdgDirectory("XDG_CONFIG_HOME", home, ".config");
        var places = new List<Place>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Add(home, "Home", Kind.Home);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop", Kind.Desktop);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Documents", Kind.Documents);
        Add(Path.Combine(home, "Downloads"), "Downloads", Kind.Downloads);
        AddUserFolder(Environment.SpecialFolder.MyMusic, "Music", Kind.Music);
        Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Pictures", Kind.Pictures);
        AddUserFolder(Environment.SpecialFolder.MyVideos, "Videos", Kind.Videos);

        foreach (var file in new[] { Path.Combine(config, "gtk-4.0", "bookmarks"),
                     Path.Combine(config, "gtk-3.0", "bookmarks"), Path.Combine(home, ".gtk-bookmarks") })
        {
            try
            {
                foreach (var line in File.ReadLines(file).Take(MAX_BOOKMARK_LINES))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var separator = line.IndexOf(' ');
                    var uri = separator < 0 ? line : line[..separator];
                    if (LocalFilePath(uri) is { } path)
                    {
                        var label = separator < 0 ? "" : line[(separator + 1)..].Trim();
                        Add(path, label.Length == 0 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) : label, Kind.Bookmark);
                    }
                }
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning(nameof(FileChooserPlaces), "Could not read the file chooser bookmarks", exception);
            }
        }

        return [.. places];

        void AddUserFolder(Environment.SpecialFolder folder, string name, Kind kind)
        {
            var configured = Environment.GetFolderPath(folder);
            Add(configured.Length == 0 || configured == home ? Path.Combine(home, name) : configured, name, kind);
        }

        void Add(string path, string label, Kind kind)
        {
            path = Path.TrimEndingDirectorySeparator(path);
            if (Path.IsPathFullyQualified(path) && Directory.Exists(path) && seen.Add(path))
            {
                places.Add(new Place(path, label.Length == 0 ? path : label, kind));
            }
        }
    }

    public static string[] ReadRecents(bool foldersOnly, bool showHidden, CancellationToken cancellationToken)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var file = Path.Combine(XdgDirectory("XDG_DATA_HOME", home, ".local/share"), "recently-used.xbel");
        try
        {
            using var stream = File.OpenRead(file);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 8 * 1024 * 1024,
            });
            var bookmarks = XDocument.Load(reader).Root?.Elements("bookmark") ?? [];
            var entries = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var bookmark in bookmarks.OrderByDescending(LastUsed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (LocalFilePath((string?)bookmark.Attribute("href")) is not { } path)
                {
                    continue;
                }

                path = Path.TrimEndingDirectorySeparator(path);
                var exists = File.Exists(path);
                var candidate = foldersOnly && exists ? Path.GetDirectoryName(path) : path;
                if (candidate is null || (!showHidden && Path.GetFileName(candidate).StartsWith('.')) ||
                    !seen.Add(candidate) || (foldersOnly ? !Directory.Exists(candidate) : !exists))
                {
                    continue;
                }

                entries.Add(candidate);
                if (entries.Count == MAX_RECENT_ENTRIES)
                {
                    break;
                }
            }

            return [.. entries];
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private static DateTimeOffset LastUsed(XElement bookmark)
    {
        var visited = Timestamp("visited");
        var modified = Timestamp("modified");
        return visited > modified ? visited : modified;

        DateTimeOffset Timestamp(string attribute) => DateTimeOffset.TryParse((string?)bookmark.Attribute(attribute),
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : DateTimeOffset.MinValue;
    }

    private static string? LocalFilePath(string? value) => value is not null &&
        value.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Host.Length == 0 || uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) &&
        Path.IsPathFullyQualified(uri.LocalPath) ? uri.LocalPath : null;

    private static string XdgDirectory(string variable, string home, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        return value is not null && Path.IsPathFullyQualified(value) ? value : Path.Combine(home, fallback);
    }
}

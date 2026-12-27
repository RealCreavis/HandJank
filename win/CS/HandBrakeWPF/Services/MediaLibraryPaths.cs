namespace HandBrakeWPF.Services
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;

    using HandBrakeWPF.Helpers;

    internal static class MediaLibraryPaths
    {
        public static string MapFolder(string serverPath, string serverRoot, string windowsRoot)
        {
            if (string.IsNullOrWhiteSpace(serverPath))
            {
                throw new InvalidOperationException("The server did not provide a path.");
            }

            if (string.IsNullOrWhiteSpace(serverRoot) || string.IsNullOrWhiteSpace(windowsRoot) ||
                !Path.IsPathFullyQualified(windowsRoot))
            {
                throw new InvalidOperationException("Set both the server root and the Windows folder for this service.");
            }

            string relative;
            string root = serverRoot.Trim().Replace('\\', '/').TrimEnd('/');
            string path = serverPath?.Replace('\\', '/').TrimEnd('/') ?? string.Empty;
            var comparison = serverRoot.Trim().StartsWith('/') ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (string.Equals(path, root, comparison))
            {
                relative = string.Empty;
            }
            else if (path.StartsWith(root + "/", comparison))
            {
                relative = path[(root.Length + 1)..];
            }
            else
            {
                throw new InvalidOperationException("The server path is outside the configured root.");
            }

            return CombineRelative(windowsRoot, relative);
        }

        public static string CombineRelative(string root, string relative)
        {
            if (relative.Length == 0)
            {
                return Path.GetFullPath(root);
            }

            string[] pieces = relative.Replace('\\', '/').Split('/');
            if (pieces.Any(piece => !EpisodeOutputNaming.IsFolderName(piece)))
            {
                throw new InvalidOperationException("The server returned an invalid relative path.");
            }

            return Path.GetFullPath(Path.Combine(root, Path.Combine(pieces)));
        }

        public static string CleanTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                throw new InvalidOperationException("The library entry has no title.");
            }

            string safe = string.Concat(title.Select(character =>
                Path.GetInvalidFileNameChars().Contains(character) ? ' ' : character));
            return Regex.Replace(safe, @"\s+", " ").Trim(' ', '.');
        }
    }
}

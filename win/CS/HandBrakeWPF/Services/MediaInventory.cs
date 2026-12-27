namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    internal static class MediaInventory
    {
        public static MediaDownload[] SelectForQueue(IEnumerable<MediaDownload> rows, HashSet<string> currentKeys,
            MediaAutomationSettings settings, bool watching, MediaDownload selected, DateTimeOffset now)
        {
            // Refresh has no selection. It can never implicitly opt in to the automatic queue.
            if (!watching && selected == null)
            {
                return Array.Empty<MediaDownload>();
            }

            return rows.Where(row => currentKeys.Contains(row.Key) && row.CanEncode &&
                    (watching ? row.CanAutoEncode(settings, now) :
                        row.Key == selected.Key && row.Output == selected.Output && row.Source == selected.Source))
                .Take(watching ? 2 : 1).ToArray();
        }

        // Only check exact output paths. Never walk a library, probe videos, or transfer files here.
        public static async Task Review(IEnumerable<MediaDownload> rows, MediaAutomationSettings settings,
            JellyfinSettings jellyfin, CancellationToken token)
        {
            var cache = new Dictionary<string, JsonObject[]>();
            string root = settings.ExistingEncodes;
            bool checkLocal = !string.IsNullOrWhiteSpace(root);
            bool available = !checkLocal || (Path.IsPathFullyQualified(root) && Directory.Exists(root));
            bool offline = false;
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.JellyfinPath != null || row.Stage == "Queued" || string.IsNullOrWhiteSpace(row.Output))
                {
                    continue;
                }

                string stem = Path.GetFileNameWithoutExtension(row.Output);
                string parent = Path.GetDirectoryName(row.Output);
                string series = row.Sonarr ? Path.GetFileName(Path.GetDirectoryName(parent)) : null;
                if (!available)
                {
                    Hold(row, "The existing encodes folder is unavailable. Check Connections.");
                }
                else if (checkLocal && row.Stage != "Encoded")
                {
                    string relative = row.Sonarr ? Path.Combine(series, Path.GetFileName(parent), stem) : Path.Combine(stem, stem);
                    string prefix = MediaLibraryPaths.CombineRelative(root, relative);
                    var files = new[] { ".mp4", ".mkv", ".m4v", ".mov", ".webm" }
                        .Select(ext => prefix + ext).Where(File.Exists).ToArray();
                    row.ExistingFile = null;
                    if (files.Length == 1 && new FileInfo(files[0]).Length > 0 &&
                        !string.Equals(files[0], row.Source, StringComparison.OrdinalIgnoreCase))
                    {
                        row.ExistingFile = files[0];
                        row.LibraryStatus = "Local encode found";
                        row.Message = "Matching filename found. Verify the video before transferring.";
                    }
                    else if (files.Length > 0)
                    {
                        Hold(row, "Check the existing files for this title. Automatic encoding blocked.");
                    }
                }

                if (string.IsNullOrWhiteSpace(jellyfin.ApiKey) && string.IsNullOrWhiteSpace(jellyfin.ApiUrl))
                {
                    continue;
                }

                if (offline)
                {
                    Hold(row, "Jellyfin check unavailable. Refresh before encoding.");
                    continue;
                }

                try
                {
                    var target = row.Sonarr ? new JellyfinTarget(series, stem) : new JellyfinTarget(stem, null);
                    var review = await JellyfinReview.Check(jellyfin, target, TimeSpan.Zero, token, cache);
                    if (!string.IsNullOrWhiteSpace(review.ExistingPath))
                    {
                        row.JellyfinPath = review.ExistingPath;
                        row.LibraryStatus = "In Jellyfin";
                        row.Message = review.ExistingPath;
                    }
                    else if (review.Conflict)
                    {
                        Hold(row, review.Detail);
                    }
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException)
                {
                    offline = ex is HttpRequestException or OperationCanceledException;
                    Hold(row, "Could not verify this item with Jellyfin. Check the title and connection.");
                }
            }

            static void Hold(MediaDownload row, string reason)
            {
                if (row.Stage == "Ready")
                {
                    row.Stage = "Needs review";
                }
                row.Message = reason;
            }
        }
    }
}

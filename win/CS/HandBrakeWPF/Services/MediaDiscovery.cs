namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;

    using HandBrakeWPF.Helpers;

    internal static class MediaDiscovery
    {
        private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".3g2", ".3gp", ".asf", ".avi", ".flv", ".m2ts", ".m4v", ".mkv", ".mov", ".mp4",
            ".mpeg", ".mpg", ".mts", ".mxf", ".ogv", ".ts", ".vob", ".webm", ".wmv"
        };

        private static readonly HashSet<string> SupplementNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "sample", "samples", "extra", "extras", "bonus", "featurette", "featurettes", "trailer", "trailers"
        };

        public static async Task<IReadOnlyList<MediaDownload>> Discover(MediaAutomationSettings settings,
            MediaServerClient torrent, MediaServerClient radarr, MediaServerClient sonarr,
            IReadOnlyList<MediaDownload> previous, string extension, CancellationToken token, bool newOnly = false)
        {
            string torrentServer = ServerUrl(settings.TorrentUrl);
            var movies = new Lazy<Task<JsonArray>>(() => radarr.Titles(false, token));
            var shows = new Lazy<Task<JsonArray>>(() => sonarr.Titles(true, token));
            var episodes = new Dictionary<int, Task<JsonArray>>();
            var results = new Dictionary<string, MediaDownload>(StringComparer.Ordinal);
            var claimed = previous.Where(row => row.Stage is "Queued" or "Encoded" or "Failed" || row.JellyfinPath != null)
                .ToDictionary(row => row.Key, StringComparer.Ordinal);

            var now = DateTimeOffset.UtcNow;
            JsonArray completed = await torrent.CompletedTorrents(token);
            foreach (JsonNode entry in completed ?? throw new InvalidOperationException("qBittorrent returned no torrent list."))
            {
                token.ThrowIfCancellationRequested();
                string[] tags = (Value<string>(entry, "tags") ?? string.Empty)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                bool movie = HasTag(tags, settings.MovieTag);
                bool show = HasTag(tags, settings.SeriesTag);
                if ((!movie && !show) || Value<double>(entry, "progress") != 1)
                {
                    continue;
                }

                string hash = Value<string>(entry, "hash")?.ToLowerInvariant();
                if (string.IsNullOrEmpty(hash))
                {
                    continue;
                }

                string name = Value<string>(entry, "name") ?? hash;
                string serverFolder = Value<string>(entry, "save_path")?.Replace('\\', '/');
                long completion = Value<long>(entry, "completion_on");
                DateTimeOffset? downloadedAt = completion > 0 && completion <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                    ? DateTimeOffset.FromUnixTimeSeconds(completion) : null;

                long added = Value<long>(entry, "added_on");
                DateTimeOffset? addedAt = added > 0 && added <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                    ? DateTimeOffset.FromUnixTimeSeconds(added) : null;
                // The timer never enumerates files or calls library parsers for the backlog.
                if (newOnly && !settings.IsNew(addedAt, downloadedAt, now))
                {
                    continue;
                }

                JsonArray files;
                try
                {
                    files = await torrent.TorrentFiles(hash, token);
                }
                catch (Exception error) when (IsDiscoveryError(error, token))
                {
                    ObserveTorrent($"Could not read the torrent file list. {error.Message}");
                    continue;
                }

                bool foundVideo = false;
                bool unnamedSelectedFile = false;
                foreach (JsonNode file in files ?? new JsonArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (Read<int>(file, "priority") == 0)
                    {
                        continue;
                    }

                    string relative = Value<string>(file, "name")?.Replace('\\', '/');
                    if (string.IsNullOrWhiteSpace(relative))
                    {
                        unnamedSelectedFile = true;
                        continue;
                    }

                    if (!VideoExtensions.Contains(Path.GetExtension(relative)))
                    {
                        continue;
                    }

                    foundVideo = true;
                    MediaDownload row = CreateRow(relative);
                    if (claimed.TryGetValue(row.Key, out MediaDownload existing))
                    {
                        results[row.Key] = existing;
                        continue;
                    }

                    results[row.Key] = row;
                    row.ServerSource = string.IsNullOrWhiteSpace(serverFolder) ? relative : serverFolder.TrimEnd('/') + "/" + relative;
                    try
                    {
                        if (movie && show)
                        {
                            throw new InvalidOperationException("The torrent has both automation tags.");
                        }

                        long size = Value<long>(file, "size");
                        if (Value<int>(file, "priority") <= 0 || Value<double>(file, "progress") != 1 || size <= 0)
                        {
                            throw new InvalidOperationException("qBittorrent has not confirmed this selected video is complete.");
                        }

                        if (string.IsNullOrWhiteSpace(serverFolder))
                        {
                            throw new InvalidOperationException("qBittorrent returned no server download folder for this torrent.");
                        }

                        string localFolder = MediaLibraryPaths.MapFolder(serverFolder, settings.TorrentRoot, settings.DownloadsFolder);
                        row.Source = MediaLibraryPaths.CombineRelative(localFolder, relative);
                        var sourceInfo = new FileInfo(row.Source);
                        if (!sourceInfo.Exists || sourceInfo.Length != size)
                        {
                            throw new InvalidOperationException("The mapped download is missing or its size differs from qBittorrent.");
                        }

                        string[] segments = relative.Split('/');
                        string filename = segments[^1];
                        string[] nameParts = Path.GetFileNameWithoutExtension(filename)
                            .Split(new[] { '.', ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
                        if (segments.SkipLast(1).Any(SupplementNames.Contains) ||
                            SupplementNames.Contains(nameParts.LastOrDefault() ?? string.Empty))
                        {
                            throw new InvalidOperationException("The selected video appears to be a sample or extra.");
                        }

                        MediaServerClient library = show ? sonarr : radarr;
                        if (library == null)
                        {
                            throw new InvalidOperationException($"Configure {(show ? "Sonarr" : "Radarr")} to check this tagged video.");
                        }

                        if (extension is not (".mkv" or ".mp4" or ".m4v" or ".mov" or ".webm"))
                        {
                            throw new InvalidOperationException("The selected preset has no supported library container.");
                        }

                        row.LibraryUrl = ServerUrl(show ? settings.SonarrUrl : settings.RadarrUrl);
                        JsonNode parsed = await library.ParseTitle(filename, token);
                        JsonArray inventory = await (show ? shows.Value : movies.Value);
                        string outputName;
                        string episodeId = null;
                        JsonNode title;
                        if (show)
                        {
                            title = MatchSeries(parsed, inventory, out int season, out int[] numbers);
                            int id = Value<int>(title, "id");
                            if (!episodes.TryGetValue(id, out Task<JsonArray> listedEpisodes))
                            {
                                listedEpisodes = sonarr.Episodes(id, token);
                                episodes.Add(id, listedEpisodes);
                            }

                            row.EpisodeIds = MatchEpisodes(parsed, await listedEpisodes, season, numbers);
                            string episodeCode = string.Concat(numbers.Select(number => "E" + number.ToString("D2", CultureInfo.InvariantCulture)));
                            episodeId = FormattableString.Invariant($"S{season:D2}{episodeCode}");
                            outputName = episodeId + extension;
                        }
                        else
                        {
                            title = MatchMovie(parsed, inventory);
                            outputName = FormattableString.Invariant($"{TitleForFilename(title)} ({Value<int>(title, "year")}){extension}");
                        }

                        row.LibraryId = Value<int>(title, "id");
                        string localRoot = show ? settings.ShowsFolder : settings.MovieFolder;
                        string serverRoot = show ? settings.SonarrRoot : settings.RadarrRoot;
                        string libraryPath = Value<string>(title, "path");
                        if (string.IsNullOrWhiteSpace(libraryPath))
                        {
                            throw new InvalidOperationException("The tracked title has no library folder.");
                        }

                        string trackedFolder = MediaLibraryPaths.MapFolder(libraryPath, serverRoot, localRoot);
                        if (!Directory.Exists(localRoot) ||
                            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(localRoot)),
                                Path.TrimEndingDirectorySeparator(trackedFolder), StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException("The mapped library root is unavailable or the tracked title has no folder inside it.");
                        }

                        if (episodeId != null)
                        {
                            trackedFolder = EpisodeOutputNaming.SeasonDirectory(trackedFolder, episodeId);
                            string previousName = $"{TitleForFilename(title)} {outputName}";
                            if (HasExistingOutput(MediaLibraryPaths.CombineRelative(trackedFolder, previousName)))
                            {
                                throw new InvalidOperationException("A video already exists for this episode under the previous naming format.");
                            }
                        }

                        row.Output = MediaLibraryPaths.CombineRelative(trackedFolder, outputName);
                        if (HasExistingOutput(row.Output))
                        {
                            throw new InvalidOperationException("A matching video or folder already exists at the intended library destination.");
                        }

                        row.LibraryStatus = "Tracked, awaiting encode";
                        row.Stage = "Ready";
                        row.Message = $"Matched {Value<string>(title, "title")} in {(show ? "Sonarr" : "Radarr")}.";
                    }
                    catch (Exception error) when (IsDiscoveryError(error, token))
                    {
                        row.Message = error.Message;
                    }
                }

                if (unnamedSelectedFile || !foundVideo)
                {
                    ObserveTorrent(unnamedSelectedFile
                        ? "qBittorrent returned a selected file without a relative name."
                        : "qBittorrent reported no selected video files in the torrent.");
                }

                MediaDownload CreateRow(string relative) => new()
                {
                    Key = torrentServer + "\n" + hash + "\n" + (relative ?? string.Empty),
                    TorrentServer = torrentServer,
                    TorrentName = name,
                    TorrentHash = hash,
                    TorrentLevel = relative == null,
                    AddedAt = addedAt,
                    DownloadedAt = downloadedAt,
                    Sonarr = show && !movie,
                    Stage = "Needs review"
                };

                void ObserveTorrent(string message)
                {
                    MediaDownload row = CreateRow(null);
                    row.ServerSource = serverFolder;
                    row.Message = message;
                    results[row.Key] = row;
                }
            }

            HoldConflicts(results.Values, claimed.Values);
            return results.Values.ToArray();
        }

        private static JsonNode MatchMovie(JsonNode parsed, JsonArray movies)
        {
            JsonNode info = Child(parsed, "parsedMovieInfo");
            string releaseTitle = Value<string>(info, "movieTitle") ?? Value<string>(info, "primaryMovieTitle");
            int year = Value<int>(info, "year");
            if (year <= 0 || string.IsNullOrWhiteSpace(releaseTitle))
            {
                throw new InvalidOperationException("Radarr could not parse a movie title and release year from this file.");
            }

            JsonNode movie = UniqueTitle(movies, Child(parsed, "movie"), releaseTitle, year, "Radarr");
            if (Value<bool>(movie, "hasFile") || Value<int>(movie, "movieFileId") > 0 || Child(movie, "movieFile") is JsonObject)
            {
                throw new InvalidOperationException("Radarr already has a file for this movie.");
            }

            if (Read<bool>(movie, "hasFile") != false && Read<int>(movie, "movieFileId") != 0)
            {
                throw new InvalidOperationException("Radarr could not confirm this movie is missing a file.");
            }

            return movie;
        }

        private static JsonNode MatchSeries(JsonNode parsed, JsonArray shows, out int season, out int[] numbers)
        {
            JsonNode info = Child(parsed, "parsedEpisodeInfo");
            JsonNode titleInfo = Child(info, "seriesTitleInfo");
            string releaseTitle = Value<string>(titleInfo, "titleWithoutYear") ?? Value<string>(info, "seriesTitle");
            int[] seasons = ReadNumbers(info, "seasonNumbers");
            season = Read<int>(info, "seasonNumber") ?? -1;
            numbers = ReadNumbers(info, "episodeNumbers").Order().ToArray();
            if (seasons.Length == 1)
            {
                season = seasons[0];
            }

            if (string.IsNullOrWhiteSpace(releaseTitle) || season < 0 || seasons.Length > 1 ||
                Value<bool>(info, "fullSeason") || Value<bool>(info, "isSplitEpisode") || Value<bool>(info, "isSeasonExtra") ||
                numbers.Length == 0 || numbers.Any(number => number <= 0) || numbers.Distinct().Count() != numbers.Length)
            {
                throw new InvalidOperationException("Sonarr could not confirm one season and specific episodes from this file.");
            }

            if (numbers[^1] - numbers[0] != numbers.Length - 1)
            {
                throw new InvalidOperationException("This file contains nonconsecutive episodes. Review its episode numbering before encoding.");
            }

            return UniqueTitle(shows, Child(parsed, "series"), releaseTitle, Value<int>(titleInfo, "year"), "Sonarr");
        }

        private static int[] MatchEpisodes(JsonNode parsed, JsonArray inventory, int season, int[] numbers)
        {
            JsonNode[] matches = inventory.Where(episode => Read<int>(episode, "seasonNumber") == season &&
                numbers.Contains(Value<int>(episode, "episodeNumber"))).ToArray();
            var parsedIds = (Child(parsed, "episodes") as JsonArray ?? new JsonArray())
                .Select(episode => Value<int>(episode, "id")).Order().ToArray();
            int[] ids = matches.Select(episode => Value<int>(episode, "id")).Order().ToArray();
            if (!matches.Select(episode => Value<int>(episode, "episodeNumber")).Order().SequenceEqual(numbers) ||
                ids.Any(id => id <= 0) || !ids.SequenceEqual(parsedIds))
            {
                throw new InvalidOperationException("The parsed episodes do not match one set of tracked Sonarr episodes.");
            }

            if (matches.Any(episode => Value<bool>(episode, "hasFile") || Value<int>(episode, "episodeFileId") > 0))
            {
                throw new InvalidOperationException("Sonarr already has a file for at least one of these episodes.");
            }

            if (matches.Any(episode => Read<bool>(episode, "hasFile") != false && Read<int>(episode, "episodeFileId") != 0))
            {
                throw new InvalidOperationException("Sonarr could not confirm all matching episodes are missing their files.");
            }

            return ids;
        }

        private static JsonNode UniqueTitle(JsonArray inventory, JsonNode parsedTitle, string releaseTitle, int year, string provider)
        {
            string normalized = NormalizeTitle(releaseTitle);
            JsonNode[] matches = inventory.Where(title => normalized.Length > 0 &&
                (year <= 0 || Value<int>(title, "year") == year) &&
                MatchesName(title, normalized)).Take(2).ToArray();
            string parsedLabel = year > 0 ? FormattableString.Invariant($"{releaseTitle} ({year})") : releaseTitle;

            if (matches.Length > 1)
            {
                throw new InvalidOperationException($"More than one tracked {provider} entry matches “{parsedLabel}”.");
            }

            int parsedId = Value<int>(parsedTitle, "id");
            if (matches.Length != 1 || parsedId <= 0 || Value<int>(matches[0], "id") != parsedId)
            {
                throw new InvalidOperationException($"The parsed title “{parsedLabel}” does not uniquely match an entry tracked by {provider}.");
            }

            return matches[0];
        }

        private static bool MatchesName(JsonNode title, string normalized)
        {
            if (NormalizeTitle(Value<string>(title, "title")) == normalized ||
                NormalizeTitle(Value<string>(title, "originalTitle")) == normalized)
            {
                return true;
            }

            return Child(title, "alternateTitles") is JsonArray aliases &&
                aliases.Any(alias => NormalizeTitle(Value<string>(alias, "title")) == normalized);
        }

        private static string TitleForFilename(JsonNode title)
        {
            string name = MediaLibraryPaths.CleanTitle(Value<string>(title, "title"));
            if (name.Length == 0)
            {
                throw new InvalidOperationException("The tracked title has no usable Windows filename.");
            }

            return name;
        }

        private static bool HasExistingOutput(string output)
        {
            if (File.Exists(output) || Directory.Exists(output))
            {
                return true;
            }

            string folder = Path.GetDirectoryName(output);
            string stem = Path.GetFileNameWithoutExtension(output);
            return Directory.Exists(folder) && Directory.EnumerateFiles(folder).Any(file =>
                VideoExtensions.Contains(Path.GetExtension(file)) &&
                string.Equals(Path.GetFileNameWithoutExtension(file), stem, StringComparison.OrdinalIgnoreCase));
        }

        private static void HoldConflicts(IEnumerable<MediaDownload> discovered, IEnumerable<MediaDownload> previous)
        {
            MediaDownload[] candidates = discovered.Where(row => row.CanEncode).ToArray();
            MediaDownload[] reserved = previous.Where(row => row.Stage is "Queued" or "Encoded" || row.JellyfinPath != null).ToArray();
            var sharedOutputs = candidates.Concat(reserved).Where(row => !string.IsNullOrEmpty(row.Output))
                .GroupBy(row => row.Output, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1)
                .SelectMany(group => group).ToHashSet();
            var sharedTitles = candidates.Concat(reserved).Where(row => row.LibraryId > 0)
                .SelectMany(row => (row.Sonarr ? row.EpisodeIds ?? Array.Empty<int>() : new[] { row.LibraryId })
                    .Select(id => (Row: row, Claim: (row.LibraryUrl, row.Sonarr, Id: id))))
                .GroupBy(pair => pair.Claim).Where(group => group.Count() > 1)
                .SelectMany(group => group.Select(pair => pair.Row)).ToHashSet();

            foreach (MediaDownload row in candidates.Where(row => sharedOutputs.Contains(row) || sharedTitles.Contains(row)))
            {
                row.Stage = "Needs review";
                row.LibraryStatus = "Destination conflict";
                row.Message = "Another download targets the same library file, movie, or episode.";
            }
        }

        private static bool HasTag(string[] tags, string tag) =>
            !string.IsNullOrWhiteSpace(tag) && tags.Contains(tag.Trim(), StringComparer.OrdinalIgnoreCase);

        private static string NormalizeTitle(string title) =>
            string.Concat((title ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant();

        private static string ServerUrl(string url) => new Uri(url.Trim()).AbsoluteUri.TrimEnd('/');

        private static JsonNode Child(JsonNode node, string key) => (node as JsonObject)?[key];

        private static T Value<T>(JsonNode node, string key) =>
            Child(node, key) is JsonValue value && value.TryGetValue(out T result) ? result : default;

        private static T? Read<T>(JsonNode node, string key) where T : struct =>
            Child(node, key) is JsonValue value && value.TryGetValue(out T result) ? result : null;

        private static int[] ReadNumbers(JsonNode node, string key) => Child(node, key) is JsonArray list
            ? list.Select(item => item is JsonValue value && value.TryGetValue(out int number) ? number : -1).ToArray()
            : Array.Empty<int>();

        private static bool IsDiscoveryError(Exception error, CancellationToken token) =>
            !token.IsCancellationRequested && error is HttpRequestException or IOException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException or JsonException or OperationCanceledException;
    }
}

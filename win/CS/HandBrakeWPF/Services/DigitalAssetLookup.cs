namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    using HandBrakeWPF.Helpers;

    internal sealed record DigitalAssetMatch(string Title, int Year, string Provider, bool InLibrary, string Detail,
        string Filename, byte[] Poster);

    internal static class DigitalAssetLookup
    {
        private const string YearPattern = @"(?<year>18[89][0-9]|19[0-9]{2}|20[0-9]{2})";
        private const RegexOptions ReleaseOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private const string TagSeparator = @"[ ._\[\]()-]+";
        private const string VideoTag = @"[0-9]{3,4}[pi]|4k|uhd|blu[ ._-]?ray|b[dr]rip|h[ ._-]?d[ ._-]?rip|web(?:[ ._-]?(?:dl|rip))?|" +
            @"hdtv|dvd(?:rip)?|remux|x26[45]|h[ ._-]?26[45]|hevc|av1|avc|hdr(?:10)?|dv|10bit";
        private const string EditionTag = @"remaster(?:ed)?|proper|repack[0-9]*|extended|unrated|uncut|criterion|theatrical|" +
            @"director(?:[’']?s)?[ ._-]?cut|(?:special|ultimate|collector(?:[’']?s)?)[ ._-]?edition";
        // Language labels can precede the resolution. Only accept them as a sequence of
        // complete tokens leading to a real release marker, never arbitrary title words.
        private const string LanguageTag = @"nordic|scandinavian|multi(?:[0-9]+|subs)?|dual(?:[ ._-]?audio)?|dl|dubbed|subbed|subs?|" +
            @"eng(?:lish)?|dan(?:ish)?|swedish|swe|nor(?:wegian)?|fin(?:nish)?|icelandic|german|ger|deu|french|fre|fra|" +
            @"italian|ita|spanish|spa|latino|dutch|polish|portuguese|russian|hindi|japanese|korean|chinese";
        private const string ReleaseSuffix = TagSeparator + "(?:(?:" + LanguageTag + ")" + TagSeparator + "){0,6}(?:" + VideoTag + "|" + EditionTag + ")(?![a-z0-9])";
        private static readonly Regex ExplicitYear = new(@"\(" + YearPattern + @"\)(?=$|" + ReleaseSuffix + ")", ReleaseOptions);
        private static readonly Regex ReleaseYear = new("(?:[._]+" + YearPattern + @"(?=$|" + ReleaseSuffix + ")|" +
            "[ -]+" + YearPattern + @"(?=" + ReleaseSuffix + "))", ReleaseOptions);
        private static readonly Regex VideoExtension = new(@"\.(?:3g2|3gp|asf|avi|flv|m2ts|m4v|mkv|mov|mp4|mpeg|mpg|mts|mxf|ogv|ts|vob|webm|wmv)$", ReleaseOptions);
        private static readonly Regex GenericMovie = new(@"^(?:movie|film|feature|main)$", ReleaseOptions);
        private static readonly Regex NonMovie = new(@"(?<![a-z0-9])(?:(?:season|episode|s|e|cd|disc|disk|part)[ ._-]*[0-9]{1,4}|samples?|extras?|featurettes?|trailers?|bonus)(?![a-z0-9])", ReleaseOptions);
        private static readonly Regex SeriesYear = new(@"(?:[ ._]+" + YearPattern + @"| *\(" + YearPattern + @"\))$");
        private static readonly Regex EpisodeRange = new(@"(?<![a-z0-9])(?:S[0-9]{1,3}E[0-9]{1,4}(?:E[0-9]{1,4})*|[0-9]{1,3}x[0-9]{1,4})[ ._]*-[ ._]*[0-9]{1,4}(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex EpisodeCode = new(@"(?<![a-z0-9])(?:(?:S[0-9]{1,3})?(?:E[0-9]{1,4})+|[0-9]{1,3}x[0-9]{1,4})(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed record Release(string Title, int Year, string Episode);

        internal sealed record FolderIdentity(string Title, int Year, bool IsSeries)
        {
            public string FolderName => !this.IsSeries && this.Year > 0
                ? FormattableString.Invariant($"{this.Title} ({this.Year})")
                : this.Title;

            public string Provider => this.IsSeries ? "Sonarr" : "Radarr";

            public bool IsConfigured(MediaAutomationSettings settings) =>
                !string.IsNullOrWhiteSpace(this.IsSeries ? settings?.SonarrUrl : settings?.RadarrUrl) &&
                !string.IsNullOrWhiteSpace(this.IsSeries ? settings?.SonarrKey : settings?.RadarrKey);
        }

        internal sealed record FolderSuggestion(string Name, string Status);

        internal static FolderIdentity IdentifyFolder(IEnumerable<string> sources)
        {
            FolderIdentity[] recognized = sources.Select(IdentifyFolder).ToArray();
            if (recognized.Any(item => item == null))
            {
                return null;
            }

            var groups = recognized.GroupBy(item => (item.IsSeries, Title: NormalizeTitle(item.Title))).ToArray();
            if (groups.Length != 1 || recognized.Where(item => item.Year > 0).Select(item => item.Year).Distinct().Count() > 1)
            {
                return null;
            }

            return groups[0].MaxBy(item => item.Year);
        }

        internal static async Task<FolderSuggestion> SuggestFolder(FolderIdentity identity, MediaAutomationSettings settings,
            CancellationToken token)
        {
            using var client = new MediaServerClient(identity.IsSeries ? settings.SonarrUrl : settings.RadarrUrl,
                identity.IsSeries ? settings.SonarrKey : settings.RadarrKey);
            JsonArray inventory = await client.Titles(identity.IsSeries, token);
            return SuggestFolder(identity, inventory);
        }

        internal static FolderSuggestion SuggestFolder(FolderIdentity identity, JsonArray inventory)
        {
            string provider = identity.Provider;
            JsonObject[] matches = InventoryMatches(inventory, identity.Title, identity.Year);
            if (matches.Length != 1)
            {
                string status = matches.Length == 0
                    ? $"No matching title in {provider}. The filename suggestion is ready to edit."
                    : $"Multiple titles match in {provider}. Review the folder name before queuing.";
                return new FolderSuggestion(null, status);
            }

            string title = Value<string>(matches[0], "title");
            if (string.IsNullOrWhiteSpace(title) || Value<int>(matches[0], "id") <= 0)
            {
                return new FolderSuggestion(null, $"{provider} did not confirm a title.");
            }

            var confirmed = identity with { Title = MediaLibraryPaths.CleanTitle(title), Year = Value<int>(matches[0], "year") };
            string name = confirmed.FolderName;
            if (!EpisodeOutputNaming.IsFolderName(name))
            {
                return new FolderSuggestion(null, $"{provider} returned a title that needs a custom folder name.");
            }

            return new FolderSuggestion(name, $"Matched in {provider}: {name}");
        }

        internal static FolderIdentity IdentifyFolder(string source)
        {
            var (_, series) = EpisodeOutputNaming.ParseSource(Path.GetFileName(source));
            if (series != null)
            {
                Match yearSuffix = SeriesYear.Match(series);
                int year = ReadYear(yearSuffix);
                string title = year > 0 && yearSuffix.Index > 0 ? series[..yearSuffix.Index].TrimEnd() : series;
                return NormalizeTitle(title).Length > 0 ? new FolderIdentity(title, year, true) : null;
            }

            Release movie = Parse(source);
            return movie is { Episode: null } ? new FolderIdentity(movie.Title, movie.Year, false) : null;
        }

        internal static JsonObject[] InventoryMatches(JsonArray inventory, string title, int year)
        {
            string normalized = NormalizeTitle(title);
            return inventory.OfType<JsonObject>().Where(item =>
                (year == 0 || Value<int>(item, "year") == year) && MatchesTitle(item, normalized)).Take(2).ToArray();
        }

        public static string FormatName(string source, string destination) =>
            SuggestedName(Parse(source), destination);

        public static async Task<IReadOnlyList<DigitalAssetMatch>> Search(string source, string destination,
            MediaAutomationSettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Release release = Parse(source);
            if (release == null)
            {
                return Array.Empty<DigitalAssetMatch>();
            }

            bool tv = release.Episode != null;
            string provider = tv ? "Sonarr" : "Radarr";
            string url = tv ? settings?.SonarrUrl : settings?.RadarrUrl;
            string key = tv ? settings?.SonarrKey : settings?.RadarrKey;

            IReadOnlyList<DigitalAssetMatch> Parsed(string detail, string checkedProvider = "Filename") => new[]
            {
                new DigitalAssetMatch(release.Title, release.Year, checkedProvider, false, detail, SuggestedName(release, destination), null)
            };

            if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
            {
                return Parsed($"Parsed from the filename. Configure {provider} to check the library.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using var client = new MediaServerClient(url, key);
                JsonArray inventory = await client.Titles(tv, timeout.Token);
                JsonObject[] matches = InventoryMatches(inventory, release.Title, release.Year);
                if (matches.Length == 0)
                {
                    return Parsed($"No matching title was found in {provider}.", provider);
                }

                if (matches.Length > 1)
                {
                    return Parsed($"More than one {provider} entry matches the filename.");
                }

                JsonObject entry = matches[0];
                string title = Value<string>(entry, "title");
                int id = Value<int>(entry, "id");
                if (id <= 0 || string.IsNullOrWhiteSpace(title))
                {
                    return Parsed($"{provider} could not confirm the matching library entry.");
                }

                string detail;
                if (tv)
                {
                    string[] parts = release.Episode[1..].Split('E');
                    int season = int.Parse(parts[0], CultureInfo.InvariantCulture);
                    int[] numbers = parts.Skip(1).Select(part => int.Parse(part, CultureInfo.InvariantCulture)).ToArray();
                    JsonArray episodes = await client.Episodes(id, timeout.Token);
                    JsonObject[] matchingEpisodes = episodes.OfType<JsonObject>().Where(episode =>
                        Read<int>(episode, "seasonNumber") == season && numbers.Contains(Value<int>(episode, "episodeNumber")) &&
                        (Read<int>(episode, "seriesId") is not int seriesId || seriesId == id)).ToArray();
                    if (!matchingEpisodes.Select(episode => Value<int>(episode, "episodeNumber")).Order().SequenceEqual(numbers) ||
                        matchingEpisodes.Any(episode => Value<int>(episode, "id") <= 0) ||
                        matchingEpisodes.Select(episode => Value<int>(episode, "id")).Distinct().Count() != numbers.Length)
                    {
                        return Parsed($"{provider} tracks the series, but could not confirm {release.Episode}.");
                    }

                    detail = release.Episode + ". " + FileDetail(matchingEpisodes.Select(episode => FileStatus(episode, "episodeFileId")));
                }
                else
                {
                    detail = FileDetail(new[] { FileStatus(entry, "movieFileId") });
                }

                byte[] poster = null;
                try
                {
                    poster = await client.Poster(id, timeout.Token);
                }
                catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
                {
                    // A missing or unavailable cover does not affect the inventory match.
                }

                token.ThrowIfCancellationRequested();
                Release confirmed = release with { Title = title, Year = Value<int>(entry, "year") };
                return new[] { new DigitalAssetMatch(title, confirmed.Year, provider, true, detail, SuggestedName(confirmed, destination), poster) };
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or
                OperationCanceledException or JsonException or ArgumentException or FormatException)
            {
                string detail = error switch
                {
                    HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => " Check its API key.",
                    ArgumentException or FormatException => " Check its base URL and API key.",
                    JsonException => " The server returned an unexpected response.",
                    _ => " Check that the server is running and reachable."
                };
                throw new InvalidOperationException($"Could not check the {provider} library.{detail}");
            }
        }

        private static Release Parse(string source)
        {
            string stem = Path.GetFileName(source) ?? string.Empty;
            (string episode, string series) = EpisodeOutputNaming.ParseSource(stem);
            if (episode != null)
            {
                if (!episode.StartsWith('S') || string.IsNullOrEmpty(series) || EpisodeRange.IsMatch(stem) || EpisodeCode.Count(stem) != 1)
                {
                    return null;
                }

                Match yearSuffix = SeriesYear.Match(series);
                int year = ReadYear(yearSuffix);
                string title = year > 0 && yearSuffix.Index > 0 ? series[..yearSuffix.Index].TrimEnd() : series;
                return NormalizeTitle(title).Length == 0 ? null : new Release(title, year, episode);
            }

            if (series != null)
            {
                return null;
            }

            if (VideoExtension.IsMatch(stem))
            {
                stem = Path.GetFileNameWithoutExtension(stem);
                if (GenericMovie.IsMatch(stem))
                {
                    // Do not inherit a movie identity for a sample, episode or numbered disc.
                    stem = Path.GetFileName(Path.GetDirectoryName(source)) ?? string.Empty;
                    if (EpisodeCode.IsMatch(stem) || EpisodeOutputNaming.ParseSource(stem).Series != null)
                    {
                        return null;
                    }
                }
            }

            Match[] years = ExplicitYear.Matches(stem).Where(match => ReadYear(match) > 0).ToArray();
            if (years.Length == 0)
            {
                years = ReleaseYear.Matches(stem).Where(match => ReadYear(match) > 0).ToArray();
            }

            if (years.Length != 1)
            {
                return null;
            }

            Match filmYear = years[0];
            if (NonMovie.IsMatch(stem, filmYear.Index + filmYear.Length))
            {
                return null;
            }

            string film = Regex.Replace(stem[..filmYear.Index].Replace('.', ' ').Replace('_', ' '), @"\s+", " ").Trim(' ', '-');
            return NormalizeTitle(film).Length == 0 ? null : new Release(film, ReadYear(filmYear), null);
        }

        private static int ReadYear(Match match) =>
            int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int year) &&
            year <= DateTime.UtcNow.Year + 1 ? year : 0;

        private static string SuggestedName(Release release, string destination)
        {
            string fallback = Path.GetFileName(destination);
            if (release == null)
            {
                return fallback;
            }

            string title = MediaLibraryPaths.CleanTitle(release.Title);
            string suffix = release.Episode ?? FormattableString.Invariant($"({release.Year})");
            string filename = $"{title} {suffix}{Path.GetExtension(destination)}";
            return title.Length > 0 && EpisodeOutputNaming.IsFolderName(filename) ? filename : fallback;
        }

        private static string NormalizeTitle(string title) =>
            string.Concat((title ?? string.Empty).Where(char.IsLetterOrDigit)).ToUpperInvariant();

        private static bool MatchesTitle(JsonObject entry, string normalized) =>
            NormalizeTitle(Value<string>(entry, "title")) == normalized ||
            NormalizeTitle(Value<string>(entry, "originalTitle")) == normalized ||
            (entry["alternateTitles"] is JsonArray aliases && aliases.OfType<JsonObject>().Any(alias =>
                NormalizeTitle(Value<string>(alias, "title")) == normalized));

        private static T Value<T>(JsonObject entry, string property) =>
            entry[property] is JsonValue value && value.TryGetValue(out T result) ? result : default;

        private static T? Read<T>(JsonObject entry, string property) where T : struct =>
            entry[property] is JsonValue value && value.TryGetValue(out T result) ? result : null;

        private static bool? FileStatus(JsonObject entry, string fileId)
        {
            bool? hasFile = Read<bool>(entry, "hasFile");
            int? id = Read<int>(entry, fileId);
            return hasFile == true || id > 0 || entry["movieFile"] is JsonObject ? true : hasFile ?? (id == 0 ? false : null);
        }

        private static string FileDetail(IEnumerable<bool?> files)
        {
            bool?[] statuses = files.Distinct().ToArray();
            return statuses.Length == 1 ? statuses[0] switch
            {
                true => "Already has a library file.",
                false => "Tracked and awaiting a library file.",
                null => "Tracked. File status is unavailable."
            } : statuses.Contains(null) ? "Tracked. Some file statuses are unavailable."
                : "Tracked. Only some episodes have a library file.";
        }
    }
}

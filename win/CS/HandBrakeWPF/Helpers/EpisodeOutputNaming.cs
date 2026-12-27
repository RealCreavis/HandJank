namespace HandBrakeWPF.Helpers
{
    using System;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;

    internal static class EpisodeOutputNaming
    {
        private static readonly Regex SourceId = new(
            @"(?<![a-z0-9])(?:(?:s(?<season>[0-9]{1,3}))?e(?<episode>[0-9]{1,4})(?:e[0-9]{1,4})*|(?<season>[0-9]{1,3})x(?<episode>[0-9]{1,4}))(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SeasonOnly = new(@"(?<![a-z0-9])s[0-9]{1,3}(?![a-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex QueueId = new(@"^(?:S(?<season>[0-9]{1,3}))?(?:E[0-9]{1,4})+$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DeviceName = new(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static (string Id, string Series) ParseSource(string stem)
        {
            Match match = SourceId.Match(stem ?? string.Empty);
            if (!match.Success)
            {
                Match season = SeasonOnly.Match(stem ?? string.Empty);
                return (null, season.Success ? SeriesPrefix(stem, season.Index) : null);
            }

            string id = match.Value.Contains('x', StringComparison.OrdinalIgnoreCase)
                ? $"S{match.Groups["season"].Value}E{match.Groups["episode"].Value}"
                : match.Value;
            return (NormalizeId(id), SeriesPrefix(stem, match.Index));
        }

        private static string SeriesPrefix(string stem, int index)
        {
            string series = Regex.Replace(stem[..index].Replace('.', ' ').Replace('_', ' '), @"\s+", " ").Trim(' ', '-');
            return IsFolderName(series) ? series : null;
        }

        public static string NormalizeId(string value)
        {
            value = value?.Trim().ToUpperInvariant();
            Match match = QueueId.Match(value ?? string.Empty);
            if (!match.Success)
            {
                return null;
            }

            int[] episodes = value[(value.IndexOf('E') + 1)..].Split('E')
                .Select(number => int.Parse(number, CultureInfo.InvariantCulture)).ToArray();
            if (episodes.Any(number => number == 0) || !episodes.SequenceEqual(episodes.Distinct().Order()))
            {
                return null;
            }

            string season = match.Groups["season"].Success
                ? "S" + int.Parse(match.Groups["season"].Value, CultureInfo.InvariantCulture).ToString("D2", CultureInfo.InvariantCulture)
                : string.Empty;
            return season + string.Concat(episodes.Select(number => "E" + number.ToString("D2", CultureInfo.InvariantCulture)));
        }

        public static bool IsFolderName(string value) =>
            !string.IsNullOrWhiteSpace(value) && value.Length <= 255 && !value.EndsWith('.') && !value.EndsWith(' ') &&
            value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !DeviceName.IsMatch(value);

        public static string SeasonDirectory(string seriesDirectory, string id, bool checkExisting = true)
        {
            Group season = QueueId.Match(id ?? string.Empty).Groups["season"];
            if (!season.Success)
            {
                return seriesDirectory;
            }

            int number = int.Parse(season.Value, CultureInfo.InvariantCulture);
            string directory = Path.Combine(seriesDirectory, FormattableString.Invariant($"Season {number}"));
            string padded = Path.Combine(seriesDirectory, FormattableString.Invariant($"Season {number:D2}"));
            return checkExisting && !Directory.Exists(directory) && Directory.Exists(padded) ? padded : directory;
        }

        public static string MovieDestination(string destination, string name, bool ownFolder, bool replaceOutputFolder)
        {
            string filename = name + Path.GetExtension(destination);
            if (!IsFolderName(name) || !IsFolderName(filename) || name.StartsWith('.'))
            {
                throw new ArgumentException("Enter a valid movie title.");
            }

            string directory = Path.GetDirectoryName(Path.GetFullPath(destination));
            if (ownFolder && !string.Equals(Path.GetFileName(directory), name, StringComparison.OrdinalIgnoreCase))
            {
                directory = Path.Combine(replaceOutputFolder ? Path.GetDirectoryName(directory) ?? directory : directory, name);
            }
            return Path.Combine(directory, filename);
        }

        public static string MakeDestination(string destination, string id, string series, bool replaceOutputFolder)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(destination));
            if (!string.IsNullOrEmpty(series))
            {
                string parent = Path.GetDirectoryName(directory);
                if (string.Equals(Path.GetFileName(parent), series, StringComparison.OrdinalIgnoreCase) &&
                    Regex.IsMatch(Path.GetFileName(directory), @"^Season [0-9]{1,3}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    directory = parent;
                }
                else if (!string.Equals(Path.GetFileName(directory), series, StringComparison.OrdinalIgnoreCase))
                {
                    directory = Path.Combine(replaceOutputFolder ? parent ?? directory : directory, series);
                }

                directory = SeasonDirectory(directory, id);
            }

            string filename = id == null ? Path.GetFileName(destination) : id + Path.GetExtension(destination);
            return Path.Combine(directory, filename);
        }
    }
}

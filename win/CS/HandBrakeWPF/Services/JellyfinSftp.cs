namespace HandBrakeWPF.Services
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text.RegularExpressions;
    using System.Threading;

    using HandBrakeWPF.Helpers;
    using Renci.SshNet;
    using Renci.SshNet.Sftp;

    internal sealed record JellyfinSettings
    {
        public string Host { get; init; } = "";
        public int Port { get; init; } = 22;
        public string User { get; init; } = "";
        public string Password { get; init; } = "";
        public string Fingerprint { get; init; } = "";
        public string Movies { get; init; } = "";
        public bool MoviesByGenre { get; init; } = true;
        public string Shows { get; init; } = "";
        public string LocalRoot { get; init; } = "";
        public string ApiUrl { get; init; } = "";
        public string ApiKey { get; init; } = "";
        public bool Automatic { get; init; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string HostKey => Regex.Replace(this.Fingerprint.Trim().Split(' ')[^1], "^SHA256:", "", RegexOptions.IgnoreCase).TrimEnd('=');

        public override string ToString() => $"SFTP {this.Host}:{this.Port}";

        public void Validate()
        {
            if (Uri.CheckHostName(this.Host) == UriHostNameType.Unknown || this.Port is < 1 or > 65535 ||
                string.IsNullOrWhiteSpace(this.User) || string.IsNullOrEmpty(this.Password))
            {
                throw new InvalidOperationException("Enter the SFTP host, port, username and password.");
            }

            if (!Regex.IsMatch(this.HostKey, @"^[A-Za-z0-9+/]{43}$"))
            {
                throw new InvalidOperationException("Enter the SHA-256 host key fingerprint shown by your trusted WinSCP session.");
            }

            foreach (string path in new[] { this.Movies, this.Shows })
            {
                if (!path.StartsWith('/') || path[1..].Split('/').Any(part => !EpisodeOutputNaming.IsFolderName(part) || part.StartsWith('.')))
                {
                    throw new InvalidOperationException("Use absolute SFTP folders such as /media/Movies and /media/Shows. Root and relative paths are blocked.");
                }
            }

            if (Contains(this.Movies, this.Shows) || Contains(this.Shows, this.Movies))
            {
                throw new InvalidOperationException("Movies and Shows must be separate folders.");
            }

            if (this.Automatic && (!Path.IsPathFullyQualified(this.LocalRoot) ||
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(this.LocalRoot))) == null))
            {
                throw new InvalidOperationException("Choose a dedicated Windows output folder for automatic uploads.");
            }

            static bool Contains(string parent, string child) => (child + "/").StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed record JellyfinPlan(string Source, string Destination, long Size, DateTime Modified);

    internal sealed record JellyfinTarget(string Title, string EpisodeId, string Genre = null, string MovieName = null)
    {
        public bool IsEpisode => !string.IsNullOrEmpty(this.EpisodeId);
        public int Season => this.IsEpisode ? int.Parse(this.EpisodeId[1..this.EpisodeId.IndexOf('E')]) : 0;
        public int Number => this.IsEpisode ? int.Parse(this.EpisodeId[(this.EpisodeId.IndexOf('E') + 1)..]) : 0;
        public string MovieStem(JellyfinSettings settings)
        {
            if (!settings.MoviesByGenre)
            {
                return this.Title;
            }

            string name = string.IsNullOrWhiteSpace(this.MovieName)
                ? Regex.Replace(this.Title, @" \([0-9]{4}\)\z", string.Empty)
                : this.MovieName.Trim();
            if (!EpisodeOutputNaming.IsFolderName(name) || name.StartsWith('.') || name != name.Trim())
            {
                throw new InvalidOperationException("Choose a valid movie folder and file name.");
            }

            return name;
        }

        public void Validate()
        {
            if (!EpisodeOutputNaming.IsFolderName(this.Title) || this.Title.StartsWith('.') || this.Title != this.Title.Trim() ||
                (this.IsEpisode ? !Regex.IsMatch(this.EpisodeId, @"^S[0-9]{2,3}E[0-9]{2,4}\z") ||
                    EpisodeOutputNaming.NormalizeId(this.EpisodeId) != this.EpisodeId :
                    !Regex.IsMatch(this.Title, @"^.+ \((?:18|19|20)[0-9]{2}\)\z")))
            {
                throw new InvalidOperationException("Enter a movie title with a year, or a series name and one episode ID such as S02E06.");
            }
        }

        internal static string MovieRoot(JellyfinSettings settings, string genre)
        {
            if (!settings.MoviesByGenre)
            {
                return settings.Movies;
            }

            if (!EpisodeOutputNaming.IsFolderName(genre) || genre.StartsWith('.') || genre != genre.Trim())
            {
                throw new InvalidOperationException("Select an existing movie genre and check the destination again.");
            }

            return settings.Movies + "/" + genre;
        }

        public string SuggestPath(JellyfinSettings settings, string file)
        {
            this.Validate();
            string stem = this.IsEpisode ? this.EpisodeId : this.MovieStem(settings);
            string parent = this.IsEpisode
                ? $"{settings.Shows}/{this.Title}/Season {this.Season}"
                : $"{MovieRoot(settings, this.Genre)}/{stem}";
            return $"{parent}/{stem}{Path.GetExtension(file)}";
        }
    }

    internal static class JellyfinSftp
    {
        private static readonly Regex Movie = new(@"^(.+?) \((?:18|19|20)[0-9]{2}\)$");
        private static readonly Regex Episode = new(@"^S([0-9]{2,3})E([0-9]{2,4})$", RegexOptions.IgnoreCase);
        private static readonly Regex Season = new(@"^Season[ ._-]*([0-9]{1,3})$", RegexOptions.IgnoreCase);
        private static readonly Regex Video = new(@"\.(mp4|mkv|m4v|mov|webm)$", RegexOptions.IgnoreCase);

        public static JellyfinPlan Run(JellyfinSettings settings, string source, bool publish, JellyfinPlan reviewed,
            Action<string> status, CancellationToken token, JellyfinTarget target = null, string movieGenre = null)
        {
            settings.Validate();
            target?.Validate();
            if (publish && target != null && reviewed == null)
            {
                throw new InvalidOperationException("Review the destination before merging.");
            }

            var file = ValidateFile(settings, source, publish && reviewed == null);
            bool moveLocal = publish && target != null;
            using var input = moveLocal ? LocalMergeFile.Open(file) :
                new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan);
            status("Checking the server and library for conflicts…");
            using var client = Connect(settings, token);
            string genre = target?.Genre ?? movieGenre;
            JellyfinPlan plan = Inspect(client, settings, file, target, genre, false);
            if (reviewed != null && reviewed != plan)
            {
                throw new InvalidOperationException("The source or destination changed. Preview again.");
            }

            if (!publish)
            {
                return plan;
            }

            token.ThrowIfCancellationRequested();
            if (Inspect(client, settings, file, target, genre, true) != plan)
            {
                throw new InvalidOperationException("The library changed. Preview again.");
            }

            string temporary = plan.Destination[..(plan.Destination.LastIndexOf('/') + 1)] + $".handjank-{Guid.NewGuid():N}.part";
            // Only create an exclusive temporary file. Never write to an existing library file.
            int percentage = -1;
            client.UploadFile(input, temporary, false, bytes =>
            {
                int current = (int)(100d * bytes / plan.Size);
                if (Interlocked.Exchange(ref percentage, current) != current)
                {
                    status($"Uploading {file.Name}  {current}%");
                }
            });

            token.ThrowIfCancellationRequested();
            status("Verifying the uploaded file against the local encode…");
            input.Position = 0;
            using (var hash = SHA256.Create())
            using (var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
            {
                client.DownloadFile(temporary, sink);
                sink.FlushFinalBlock();
                if (!SHA256.HashData(input).SequenceEqual(hash.Hash))
                {
                    throw new IOException("Verification failed. The upload remains hidden as a .part file.");
                }
            }

            token.ThrowIfCancellationRequested();
            if (Inspect(client, settings, file, target, genre, false, temporary) != plan)
            {
                throw new InvalidOperationException("The library changed during upload. The file remains unpublished.");
            }

            // Standard SFTP v3 rename must fail if the destination exists. POSIX rename can replace it.
            client.RenameFile(temporary, plan.Destination, isPosix: false);
            if (moveLocal)
            {
                token.ThrowIfCancellationRequested();
                var final = client.Get(plan.Destination);
                if (final.IsSymbolicLink || !final.IsRegularFile || final.Length != plan.Size)
                {
                    throw new IOException("Could not confirm the final server file. Local encode kept.");
                }

                LocalMergeFile.RemoveVerified(input);
            }

            return plan;
        }

        // Validate the local boundary before sending a movie name to Radarr, then
        // check it again in Run, after any network lookups and before opening the file.
        internal static string AutomaticMovieTitle(JellyfinSettings settings, string source)
        {
            settings.Validate();
            var file = ValidateFile(settings, source, true);
            string stem = Path.GetFileNameWithoutExtension(file.Name);
            if (Episode.IsMatch(stem))
            {
                return null;
            }

            var target = new JellyfinTarget(stem, null);
            target.Validate();
            target.MovieStem(settings);
            return stem;
        }

        private static FileInfo ValidateFile(JellyfinSettings settings, string source, bool automatic)
        {
            var file = new FileInfo(source);
            if (!file.Exists || file.Length == 0 || !Video.IsMatch(file.Name) || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidOperationException("Select a finished MP4, MKV, M4V, MOV or WebM file.");
            }

            if (automatic)
            {
                string relative = Path.GetRelativePath(settings.LocalRoot, file.FullName);
                if (!settings.Automatic || Path.IsPathRooted(relative) || relative.StartsWith(@"..\", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Outside the automatic upload folder.");
                }

                if (Episode.IsMatch(Path.GetFileNameWithoutExtension(file.Name)) && relative.Split(Path.DirectorySeparatorChar).Length < 3)
                {
                    throw new InvalidOperationException("Choose an output folder containing the series and season folders.");
                }

                for (var dir = file.Directory; dir != null; dir = dir.Parent)
                {
                    if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        throw new InvalidOperationException("Automatic uploads cannot follow folder links.");
                    }
                }
            }

            return file;
        }

        private static JellyfinPlan Inspect(SftpClient client, JellyfinSettings settings, FileInfo file, JellyfinTarget target, string genre, bool create, string uploaded = null)
        {
            string stem = target == null ? Path.GetFileNameWithoutExtension(file.Name) : target.IsEpisode ? target.EpisodeId : target.Title;
            Match episode = Episode.Match(stem);
            bool show = target?.IsEpisode ?? episode.Success;
            int season = show ? int.Parse(episode.Groups[1].Value) : 0;
            string title = target?.Title ?? (show ? file.Directory?.Parent?.Name : stem);
            if (!EpisodeOutputNaming.IsFolderName(title) || title.StartsWith('.') ||
                (show ? EpisodeOutputNaming.NormalizeId(stem) != stem || (target == null && !IsSeason(file.Directory.Name, season)) : !Movie.IsMatch(stem)))
            {
                throw new InvalidOperationException("Use Movie (2024).mp4 or Series/Season 2/S02E06.mp4. Unclear names are skipped.");
            }

            string root = show ? settings.Shows : settings.Movies;
            ValidateRoot(client, root);
            string originalKey = TitleKey(title);
            if (!show && settings.MoviesByGenre)
            {
                stem = title = (target ?? new JellyfinTarget(title, null)).MovieStem(settings);
                root = JellyfinTarget.MovieRoot(settings, genre);
            }

            string key = TitleKey(title);
            bool Matches(ISftpFile entry)
            {
                string name = TitleKey(entry.Name);
                return name == key || name == originalKey;
            }

            if (key.Length == 0 || originalKey.Length == 0)
            {
                throw new InvalidOperationException("Enter a recognizable title.");
            }

            if (!show && settings.MoviesByGenre)
            {
                var rootEntries = Entries(client, settings.Movies);
                if (rootEntries.Any(Matches))
                {
                    throw new InvalidOperationException("Skipped a possible duplicate in the movie root.");
                }

                var genres = GenreFolders(rootEntries);
                if (!genres.Contains(genre, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException("The selected movie genre is missing or linked. Reload the server folders.");
                }

                // A copy in a different genre is still a conflict. Repeat before publishing.
                foreach (string other in genres.Where(name => name != genre))
                {
                    if (Entries(client, settings.Movies + "/" + other).Any(Matches))
                    {
                        throw new InvalidOperationException($"Skipped a possible duplicate in {settings.Movies}/{other}.");
                    }
                }
            }

            string path = root;
            var matches = Entries(client, root).Where(Matches).ToArray();
            if (matches.Length > 1 || (matches.Length == 1 &&
                ((!show && uploaded == null) || matches[0].IsSymbolicLink || !matches[0].IsDirectory || matches[0].Name != title)))
            {
                throw new InvalidOperationException($"Skipped a possible duplicate or ambiguous title in {root}.");
            }

            path += "/" + title;
            bool exists = matches.Length == 1;
            if (!exists && create)
            {
                client.CreateDirectory(path);
                exists = true;
            }

            if (show)
            {
                var children = exists ? Entries(client, path) : [];
                var seasons = children.Where(e => IsSeason(e.Name, season)).ToArray();
                if (seasons.Length > 1 || seasons.Any(e => e.IsSymbolicLink || !e.IsDirectory) ||
                    children.Any(e => !e.IsDirectory && !IsSidecar(e.Name) && !IsTemporary(e.Name)))
                {
                    throw new InvalidOperationException($"Skipped an ambiguous season or loose media in {path}.");
                }

                path += "/" + (seasons.SingleOrDefault()?.Name ?? $"Season {season}");
                exists = seasons.Length == 1;
                if (!exists && create)
                {
                    client.CreateDirectory(path);
                    exists = true;
                }
            }

            bool foundUpload = false;
            if (exists)
            {
                foreach (var entry in Entries(client, path))
                {
                    if (path + "/" + entry.Name == uploaded && entry.IsRegularFile && !entry.IsSymbolicLink && entry.Length == file.Length)
                    {
                        foundUpload = true;
                        continue;
                    }

                    if (show && entry.IsRegularFile && !entry.IsSymbolicLink && IsSidecar(entry.Name))
                    {
                        continue;
                    }

                    var other = Episode.Match(Path.GetFileNameWithoutExtension(entry.Name));
                    if (!show || entry.IsDirectory || entry.IsSymbolicLink || !other.Success ||
                        !Video.IsMatch(entry.Name) || int.Parse(other.Groups[1].Value) != season ||
                        int.Parse(other.Groups[2].Value) == int.Parse(episode.Groups[2].Value))
                    {
                        throw new InvalidOperationException($"Skipped a conflict or unrecognized file in {path} ({entry.Name}).");
                    }
                }
            }

            if (uploaded != null && !foundUpload)
            {
                throw new IOException("The verified upload is missing or changed. Nothing was published.");
            }

            return new JellyfinPlan(file.FullName, path + "/" + stem + file.Extension, file.Length, file.LastWriteTimeUtc);
        }

        private static SftpClient Connect(JellyfinSettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var client = new SftpClient(settings.Host, settings.Port, settings.User, settings.Password);
            bool mismatch = false;
            try
            {
                client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
                client.OperationTimeout = TimeSpan.FromSeconds(45);
                client.HostKeyReceived += (_, key) =>
                {
                    mismatch = !string.Equals(key.FingerPrintSHA256, settings.HostKey, StringComparison.Ordinal);
                    key.CanTrust = !mismatch;
                };
                client.Connect();
                if (client.ProtocolVersion != 3)
                {
                    throw new InvalidOperationException("This uploader requires SFTP v3 with non-replacing rename support.");
                }

                return client;
            }
            catch
            {
                client.Dispose();
                if (mismatch)
                {
                    throw new InvalidOperationException("Host key mismatch. Check the server fingerprint in WinSCP.");
                }

                throw;
            }
        }

        private static void ValidateRoot(SftpClient client, string root)
        {
            string path = "";
            foreach (string part in root[1..].Split('/'))
            {
                var entry = Entries(client, path.Length == 0 ? "/" : path).SingleOrDefault(e => e.Name == part);
                if (entry == null || !entry.IsDirectory || entry.IsSymbolicLink)
                {
                    throw new InvalidOperationException($"Missing or linked library folder {root}. Verify the SFTP path.");
                }

                path += "/" + part;
            }
        }

        internal static string[] ListMovieGenres(JellyfinSettings settings, CancellationToken token)
        {
            settings.Validate();
            using var client = Connect(settings, token);
            ValidateRoot(client, settings.Movies);
            return GenreFolders(Entries(client, settings.Movies));
        }

        private static string[] GenreFolders(ISftpFile[] entries) =>
            entries.Where(e => e.IsDirectory && !e.IsSymbolicLink && !e.Name.StartsWith('.') &&
                            EpisodeOutputNaming.IsFolderName(e.Name) && !Movie.IsMatch(e.Name))
                .Select(e => e.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

        private static ISftpFile[] Entries(SftpClient client, string path) =>
            client.ListDirectory(path).Where(e => e.Name is not ("." or "..")).ToArray();

        private static bool IsSeason(string name, int number) =>
            Season.Match(name) is { Success: true } match && int.Parse(match.Groups[1].Value) == number;

        private static bool IsTemporary(string name) => Regex.IsMatch(name, @"^\.handjank-[0-9a-f]{32}\.part$");

        private static bool IsSidecar(string name) => Regex.IsMatch(name, @"\.(nfo|srt|ass|vtt|jpg|jpeg|png|webp|xml)$", RegexOptions.IgnoreCase);

        private static string TitleKey(string name)
        {
            string baseName = Regex.Replace(Video.Replace(name, ""), @"\s*[\[{].*$", "");
            baseName = Regex.Replace(baseName, @"[ ._(-]+(?:18|19|20)[0-9]{2}\b.*$", "");
            return Regex.Replace(baseName.Normalize(), @"[^\p{L}\p{N}]", "").ToUpperInvariant();
        }
    }
}

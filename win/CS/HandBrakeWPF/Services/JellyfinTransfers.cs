namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    using Renci.SshNet.Common;

    internal sealed class JellyfinTransfers : IDisposable
    {
        private readonly string settingsPath;
        private readonly string historyPath;
        private readonly SemaphoreSlim gate = new(1);
        private readonly CancellationTokenSource shutdown = new();
        private readonly List<string> history = new();
        private int pending;

        public JellyfinTransfers(string profile)
        {
            this.settingsPath = Path.Combine(profile, "jellyfin-sftp.dat");
            this.historyPath = Path.Combine(profile, "jellyfin-transfers.json");
            try
            {
                if (File.Exists(this.settingsPath))
                {
                    this.Settings = JsonSerializer.Deserialize<JellyfinSettings>(ProtectedData.Unprotect(
                        File.ReadAllBytes(this.settingsPath), null, DataProtectionScope.CurrentUser)) ?? throw new JsonException();
                }

                if (File.Exists(this.historyPath))
                {
                    this.history.AddRange(JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(this.historyPath)) ?? []);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            {
                this.Settings = new();
                this.ProfileUnreadable = true;
                this.Status = "Cannot read the SFTP settings or transfer history. Restore the profile and reopen HandJank. Automatic uploads are off.";
            }
        }

        public JellyfinSettings Settings { get; private set; } = new();
        public string Status { get; private set; } = "No active transfer.";
        public bool Busy => this.pending != 0;
        public IReadOnlyList<string> History => this.history;
        public event EventHandler Changed;
        public event Action<JellyfinPlan> Published;

        public bool ProfileUnreadable { get; }

        public void Save(JellyfinSettings settings)
        {
            if (this.ProfileUnreadable)
            {
                throw new InvalidOperationException("Could not read the existing profile. Restore it before saving changes.");
            }

            if (this.Busy)
            {
                throw new InvalidOperationException("Wait for pending transfers to finish before changing the connection.");
            }

            if (settings.Automatic)
            {
                settings.Validate();
                if (!Directory.Exists(settings.LocalRoot))
                {
                    throw new InvalidOperationException("The selected Windows output folder is unavailable.");
                }
            }

            MediaAutomationSettings.WriteAtomically(this.settingsPath, ProtectedData.Protect(
                JsonSerializer.SerializeToUtf8Bytes(settings), null, DataProtectionScope.CurrentUser));
            this.Settings = settings;
            this.Report(settings.Automatic ? "Saved. New completed encodes in the selected folder will upload." : "Saved. Automatic uploads are off.");
        }

        public void AfterEncode(string path, MediaAutomationSettings media)
        {
            if (this.Settings.Automatic && !string.IsNullOrWhiteSpace(path))
            {
                _ = this.Run(this.Settings, path, true, media: media);
            }
        }

        public async Task<JellyfinPlan> Run(JellyfinSettings settings, string file, bool publish, JellyfinPlan reviewed = null,
            JellyfinTarget target = null, CancellationToken cancellation = default, string movieGenre = null,
            MediaAutomationSettings media = null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(this.shutdown.Token, cancellation);
            CancellationToken token = linked.Token;
            this.pending++;
            this.Changed?.Invoke(this, EventArgs.Empty);
            await this.gate.WaitAsync();
            try
            {
                token.ThrowIfCancellationRequested();
                if (publish && reviewed == null && target == null && settings.MoviesByGenre)
                {
                    string movie = await Task.Run(() => JellyfinSftp.AutomaticMovieTitle(settings, file), token);
                    if (movie != null)
                    {
                        this.Report("Checking the movie’s first genre in Radarr…");
                        string first = await MovieRouting.FirstGenre(movie, media, token);
                        var folders = await Task.Run(() => JellyfinSftp.ListMovieGenres(settings, token), token);
                        movieGenre = MovieRouting.MatchGenre(first, folders);
                    }
                }

                var progress = new Progress<string>(this.Report);
                var plan = await Task.Run(() => JellyfinSftp.Run(settings, file, publish, reviewed,
                    ((IProgress<string>)progress).Report, token, target, movieGenre), token);
                this.Report(publish && target != null ? $"Verified and moved to {plan.Destination}. Only the local encode was removed." :
                    publish ? $"Verified and published {plan.Destination}. Local file kept." :
                    $"Preview only. No files changed. {plan.Size:N0} bytes → {plan.Destination}");
                if (publish)
                {
                    this.Published?.Invoke(plan);
                }

                return plan;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                this.Report(error switch
                {
                    OperationCanceledException when !token.IsCancellationRequested => "Radarr lookup timed out. Local file kept.",
                    OperationCanceledException => "Transfer stopped. Local file kept.",
                    HttpRequestException or JsonException => "Could not verify the movie genre with Radarr. Local file kept.",
                    SshAuthenticationException => "SFTP authentication failed. Check the username and password.",
                    SftpPermissionDeniedException => "Access denied. Check the SFTP account and library folder permissions.",
                    InvalidOperationException or IOException => error.Message,
                    _ => "SFTP failed. Check the server, port, host key and folder permissions. The local file was kept."
                });
                return null;
            }
            finally
            {
                this.history.Insert(0, $"{DateTime.Now:g}   {Path.GetFileName(file)}   {this.Status}");
                if (this.history.Count > 50)
                {
                    this.history.RemoveRange(50, this.history.Count - 50);
                }

                try
                {
                    MediaAutomationSettings.WriteAtomically(this.historyPath, JsonSerializer.SerializeToUtf8Bytes(this.history));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    this.Status += " Could not save the transfer history.";
                }

                this.pending--;
                this.gate.Release();
                this.Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public void Dispose() => this.shutdown.Cancel();

        private void Report(string message)
        {
            this.Status = message;
            this.Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

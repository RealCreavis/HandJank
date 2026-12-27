namespace HandBrakeWPF.Services
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows.Threading;

    using HandBrake.App.Core.Utilities;
    using HandBrake.Interop.Interop;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services.Encode.EventArgs;
    using HandBrakeWPF.Services.Interfaces;
    using HandBrakeWPF.Services.Logging.Interfaces;
    using HandBrakeWPF.Services.Presets.Interfaces;
    using HandBrakeWPF.Services.Queue;
    using HandBrakeWPF.Services.Queue.Interfaces;
    using HandBrakeWPF.Services.Queue.Model;

    internal sealed class MediaAutomation : IDisposable
    {
        private readonly IPresetService presets;
        private readonly IQueueService queue;
        private readonly INotificationService notifications;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMinutes(1) };
        private readonly CancellationTokenSource lifetime = new();
        private readonly string settingsPath;
        private readonly string workPath;
        private readonly List<MediaDownload> downloads = new();
        private MediaServerClient torrent;
        private MediaServerClient radarr;
        private MediaServerClient sonarr;
        private int revision;
        private int clientRevision = -1;
        private bool busy;
        private bool checkAgain;
        private bool disposed;

        public MediaAutomation(IPresetService presets, IQueueService queue, INotificationService notifications)
        {
            this.presets = presets;
            this.queue = queue;
            this.notifications = notifications;
            string profile = DirectoryUtilities.GetUserStoragePath(HandBrakeVersionHelper.IsNightly());
            this.settingsPath = Path.Combine(profile, "media-connections.dat");
            this.workPath = Path.Combine(profile, "media-checklist.json");
            this.Transfers = new JellyfinTransfers(profile);
            try
            {
                this.Settings = MediaAutomationSettings.Load(this.settingsPath);
                // Legacy Enabled meant bulk processing. Upgrade to review-only with a fresh cutoff.
                if (this.Settings.Enabled && this.Settings.WatchSince == null)
                {
                    this.Settings = this.Settings with { AutoEncodeNew = false, WatchSince = DateTimeOffset.UtcNow };
                    this.Settings.Save(this.settingsPath);
                }
                if (File.Exists(this.workPath))
                {
                    this.downloads = JsonSerializer.Deserialize<List<MediaDownload>>(File.ReadAllBytes(this.workPath)) ?? new();
                }

                this.Status = this.WatchStatus;
            }
            catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException or JsonException)
            {
                this.Settings = new MediaAutomationSettings();
                this.ProfileUnreadable = true;
                this.Status = "Cannot read the saved connections or checklist. Restore the profile and reopen HandJank. Automatic encoding is off.";
            }

            this.Transfers.Published += this.OnPublished;
            this.queue.EncodeCompleted += this.EncodeCompleted;
            this.queue.QueueCompleted += this.QueueCompleted;
            this.timer.Tick += async (_, _) => await this.CheckNow();
            this.timer.Start();
        }

        public MediaAutomationSettings Settings { get; private set; }

        public JellyfinTransfers Transfers { get; }

        public IReadOnlyList<MediaDownload> Downloads => this.downloads;

        public string Status { get; private set; }

        public bool IsChecking => this.busy;

        private string WatchStatus => !this.Settings.Enabled ? "Watching is off. Refresh to review tagged downloads." :
            this.Settings.AutoEncodeNew && this.Settings.WatchSince != null
                ? "Automatic encoding is on for new downloads only."
                : "Watching new downloads. Encoding is manual.";

        public event EventHandler Changed;

        public bool ProfileUnreadable { get; }

        public void UpdateSettings(MediaAutomationSettings settings)
        {
            if (this.ProfileUnreadable)
            {
                throw new InvalidOperationException("Could not read the existing profile. Restore it before saving changes.");
            }

            if (settings.Enabled)
            {
                if (string.IsNullOrWhiteSpace(settings.MovieTag) || string.IsNullOrWhiteSpace(settings.SeriesTag) ||
                    settings.MovieTag.Contains(',') || settings.SeriesTag.Contains(',') ||
                    string.Equals(settings.MovieTag.Trim(), settings.SeriesTag.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException("Use distinct movie and series tags without commas.");
                }

                using var client = new MediaServerClient(settings.TorrentUrl, settings.TorrentSecret, true, settings.TorrentUser);
                MediaLibraryPaths.MapFolder(settings.TorrentRoot, settings.TorrentRoot, settings.DownloadsFolder);
                if (string.IsNullOrWhiteSpace(settings.RadarrKey) && string.IsNullOrWhiteSpace(settings.SonarrKey))
                {
                    throw new ArgumentException("Set up at least one library connection.");
                }
                this.ValidateLibrary(settings.RadarrUrl, settings.RadarrKey, settings.RadarrRoot, settings.MovieFolder);
                this.ValidateLibrary(settings.SonarrUrl, settings.SonarrKey, settings.SonarrRoot, settings.ShowsFolder);
            }

            settings = settings.ApplyWatch(this.Settings, DateTimeOffset.UtcNow);
            settings.Save(this.settingsPath);
            this.Settings = settings;
            this.revision++;
            this.PublishStatus(settings.Enabled ? "Settings saved. Checking for tagged downloads…" : "Automatic encoding is off.");
            _ = this.CheckNow();
        }

        public Task CheckNow() => this.Check(true);

        public Task Refresh() => this.Check(false);

        public Task EncodeSelected(MediaDownload item) =>
            item?.CanEncode == true && this.downloads.Contains(item) ? this.Check(false, item) : Task.CompletedTask;

        private async Task Check(bool watching, MediaDownload selected = null)
        {
            if (this.busy || this.disposed || this.ProfileUnreadable || (watching && !this.Settings.Enabled))
            {
                return;
            }

            this.busy = true;
            int checkRevision = this.revision;
            CancellationToken token = this.lifetime.Token;
            try
            {
                this.PublishStatus("Checking completed qBittorrent downloads…");
                this.Connect();
                var preset = this.presets.GetDefaultPreset() ?? throw new InvalidOperationException("Select a default encode preset first.");
                var settings = this.Settings;
                var jellyfin = this.Transfers.Settings;
                var seen = await MediaDiscovery.Discover(settings, this.torrent, this.radarr, this.sonarr,
                    this.downloads.ToArray(), MediaQueueJob.Extension(preset), token, newOnly: watching);
                await MediaInventory.Review(seen, settings, jellyfin, token);
                if (checkRevision != this.revision || token.IsCancellationRequested)
                {
                    return;
                }

                if (!watching && selected == null)
                {
                    // A manual refresh is authoritative for pending rows. Preserve job and transfer history.
                    var keys = seen.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
                    this.downloads.RemoveAll(row => row.Stage is "Ready" or "Needs review" &&
                        row.JellyfinPath == null && row.ExistingFile == null && !keys.Contains(row.Key));
                }
                this.Merge(seen);
                this.ReconcileQueue();
                var currentKeys = seen.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
                if (watching)
                {
                    await this.CheckLibraries(currentKeys, token);
                    if (checkRevision != this.revision || token.IsCancellationRequested)
                    {
                        return;
                    }
                    this.SendReminders(currentKeys, DateTimeOffset.UtcNow);
                }

                this.SaveChecklist();
                string status = this.WatchStatus;
                var ready = MediaInventory.SelectForQueue(this.downloads, currentKeys, settings, watching, selected, DateTimeOffset.UtcNow);
                if (selected != null && ready.Length == 0)
                {
                    status = "Nothing queued. The selected download changed or is no longer eligible. Review its details.";
                }
                else if (ready.Length > 0 && this.QueueIdle && jellyfin == this.Transfers.Settings)
                {
                    await this.QueueDownloads(ready, preset, checkRevision, token);
                }
                else if (selected != null)
                {
                    status = "Nothing queued. Wait for an idle queue and check your connections.";
                }

                if (checkRevision == this.revision)
                {
                    this.PublishStatus(status);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                this.PublishStatus(ex switch
                {
                    System.Net.Http.HttpRequestException { StatusCode: { } status } =>
                        $"A service returned HTTP {(int)status}. Check Preferences → Connections.",
                    System.Net.Http.HttpRequestException => "Could not reach a service. Check its URL and connection.",
                    InvalidOperationException or ArgumentException => ex.Message,
                    _ => "Automation could not finish this check. Review Preferences → Connections and the download checklist."
                });
            }
            finally
            {
                this.busy = false;
                if (!this.disposed)
                {
                    this.Changed?.Invoke(this, EventArgs.Empty);
                    if (checkRevision != this.revision || this.checkAgain)
                    {
                        this.checkAgain = false;
                        _ = this.CheckNow();
                    }
                }
            }
        }

        public async Task Retry(MediaDownload item)
        {
            if (this.busy || item == null || !this.downloads.Contains(item) || item.Stage is not ("Failed" or "Needs review"))
            {
                return;
            }

            item.Stage = "Needs review";
            item.Message = "Waiting for the next check.";
            item.TemporaryOutput = null;
            this.SaveChecklist();
            await this.Refresh();
        }

        private void OnPublished(JellyfinPlan plan)
        {
            var matches = this.downloads.Where(row =>
                string.Equals(row.DisplayOutput, plan.Source, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (this.ProfileUnreadable || matches.Length == 0)
            {
                return;
            }

            foreach (var row in matches)
            {
                row.JellyfinPath = plan.Destination;
                row.LibraryStatus = "Verified transfer";
                row.Message = plan.Destination;
            }
            try
            {
                this.SaveChecklist();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                this.Status = "Transfer verified. Could not save the checklist. Refresh after Jellyfin indexes the file.";
            }
            this.Changed?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            this.disposed = true;
            this.timer.Stop();
            this.Transfers.Published -= this.OnPublished;
            this.Transfers.Dispose();
            this.lifetime.Cancel();
            this.queue.EncodeCompleted -= this.EncodeCompleted;
            this.queue.QueueCompleted -= this.QueueCompleted;
            this.torrent?.Dispose();
            this.radarr?.Dispose();
            this.sonarr?.Dispose();
            this.lifetime.Dispose();
        }

        private void ValidateLibrary(string url, string key, string root, string folder)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                using var client = new MediaServerClient(url, key);
                MediaLibraryPaths.MapFolder(root, root, folder);
            }
        }

        private void Connect()
        {
            if (this.clientRevision == this.revision)
            {
                return;
            }

            this.torrent?.Dispose();
            this.radarr?.Dispose();
            this.sonarr?.Dispose();
            this.torrent = new MediaServerClient(this.Settings.TorrentUrl, this.Settings.TorrentSecret, true, this.Settings.TorrentUser);
            this.radarr = string.IsNullOrWhiteSpace(this.Settings.RadarrKey) ? null : new MediaServerClient(this.Settings.RadarrUrl, this.Settings.RadarrKey);
            this.sonarr = string.IsNullOrWhiteSpace(this.Settings.SonarrKey) ? null : new MediaServerClient(this.Settings.SonarrUrl, this.Settings.SonarrKey);
            this.clientRevision = this.revision;
        }

        private void Merge(IReadOnlyList<MediaDownload> seen)
        {
            var knownTorrents = seen.Where(item => !item.TorrentLevel)
                .Select(item => (item.TorrentServer, item.TorrentHash)).ToHashSet();
            var seenKeys = seen.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
            this.downloads.RemoveAll(item => item.TorrentLevel && !seenKeys.Contains(item.Key) &&
                knownTorrents.Contains((item.TorrentServer, item.TorrentHash)));

            foreach (MediaDownload item in seen)
            {
                int index = this.downloads.FindIndex(previous => previous.Key == item.Key);
                if (index < 0)
                {
                    this.downloads.Add(item);
                }
                else if (this.downloads[index].JellyfinPath == null && this.downloads[index].Stage is "Ready" or "Needs review")
                {
                    item.OverdueNotified |= this.downloads[index].OverdueNotified;
                    this.downloads[index] = item;
                }
            }
        }

        private bool QueueIdle => !this.queue.IsProcessing && !this.queue.IsPaused &&
            this.queue.ActiveJobCount == 0 && this.queue.Count == 0;

        private async Task QueueDownloads(MediaDownload[] ready, HandBrakeWPF.Services.Presets.Model.Preset preset,
            int checkRevision, CancellationToken token)
        {
            bool pair = ready.Length == 2 && NvencDevice.CanRoute(preset.Task.VideoEncoder) &&
                IoCHelper.Get<IUserSettingService>().GetUserSetting<bool>(UserSettingConstants.DualNvenc) &&
                NvencDevice.FindPair().Count == 2;
            var prepared = new List<(MediaDownload Item, QueueTask Job)>();
            // Scan sequentially, then submit together so manual jobs added during a scan stay untouched.
            foreach (MediaDownload item in ready.Take(pair ? 2 : 1))
            {
                try
                {
                    prepared.Add((item, await MediaQueueJob.Build(item, preset, token)));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    item.Stage = "Failed";
                    item.Message = ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException
                        ? ex.Message
                        : "HandJank could not prepare this encode. See the activity log.";
                    IoCHelper.Get<ILog>().LogMessage($"Could not prepare automatic encode:{Environment.NewLine}{ex}");
                    this.SaveChecklist();
                }

                if (checkRevision != this.revision || token.IsCancellationRequested || !this.QueueIdle || !item.CanEncode)
                {
                    return;
                }
            }

            if (prepared.Count == 0 || prepared.Any(entry => !entry.Item.CanEncode))
            {
                return;
            }

            foreach (var (item, _) in prepared)
            {
                item.Stage = "Queued";
                item.Message = "Encoding with the default preset.";
            }

            this.SaveChecklist();
            this.queue.Add(prepared.Select(entry => entry.Job).ToList());
            this.queue.Start();
        }

        private void QueueCompleted(object sender, HandBrakeWPF.EventArgs.QueueCompletedEventArgs e)
        {
            if (!e.WasManuallyStopped && this.downloads.Any(item => item.CanAutoEncode(this.Settings, DateTimeOffset.UtcNow)))
            {
                this.RequestCheck();
            }
        }

        private void RequestCheck()
        {
            if (this.busy)
            {
                this.checkAgain = true;
                return;
            }

            _ = this.CheckNow();
        }

        private void EncodeCompleted(object sender, EncodeCompletedEventArgs e)
        {
            this.dispatcher.BeginInvoke(() =>
            {
                if (this.disposed)
                {
                    return;
                }

                MediaDownload item = this.downloads.FirstOrDefault(download => download.Stage == "Queued" &&
                    string.Equals(download.TemporaryOutput, e.FileName, StringComparison.OrdinalIgnoreCase));
                if (item == null)
                {
                    if (e.Successful && !string.Equals(Path.GetExtension(e.FileName), ".part", StringComparison.OrdinalIgnoreCase))
                    {
                        this.Transfers.AfterEncode(e.FileName, this.Settings);
                    }

                    return;
                }

                try
                {
                    if (!e.Successful || !File.Exists(item.TemporaryOutput) || new FileInfo(item.TemporaryOutput).Length == 0)
                    {
                        throw new IOException("The encode did not finish. Check the HandJank activity log.");
                    }

                    File.Move(item.TemporaryOutput, item.Output);
                    this.Transfers.AfterEncode(item.Output, this.Settings);
                    item.CompletedAt = DateTimeOffset.UtcNow;
                    item.Stage = "Encoded";
                    item.Message = "Published to the library folder.";
                    item.LibraryStatus = "Waiting for library scan";
                    QueueTask completed = this.queue.Queue.FirstOrDefault(task =>
                        string.Equals(task.Task?.Destination, item.TemporaryOutput, StringComparison.OrdinalIgnoreCase));
                    if (completed != null)
                    {
                        completed.Task.Destination = item.Output;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    item.Stage = "Failed";
                    item.Message = ex.Message;
                }

                this.SaveChecklist();
                this.Changed?.Invoke(this, EventArgs.Empty);
                this.RequestCheck();
            });
        }

        private void ReconcileQueue()
        {
            foreach (MediaDownload item in this.downloads.Where(item => item.Stage == "Queued"))
            {
                if (!this.queue.Queue.Any(task => string.Equals(task.Task?.Destination, item.TemporaryOutput, StringComparison.OrdinalIgnoreCase) &&
                    task.Status is QueueItemStatus.Waiting or QueueItemStatus.InProgress or QueueItemStatus.Completed))
                {
                    item.Stage = "Failed";
                    item.Message = "The encode was interrupted or removed from the queue. Retry from the checklist.";
                }
            }
        }

        private async Task CheckLibraries(HashSet<string> currentKeys, CancellationToken token)
        {
            foreach (MediaDownload item in this.downloads.Where(item => currentKeys.Contains(item.Key) && item.Stage == "Encoded" && item.JellyfinPath == null && item.LibraryStatus != "Recognized"))
            {
                if (!File.Exists(item.Output))
                {
                    item.LibraryStatus = "Output missing";
                    continue;
                }
                MediaServerClient client = item.Sonarr ? this.sonarr : this.radarr;
                string configuredUrl = item.Sonarr ? this.Settings.SonarrUrl : this.Settings.RadarrUrl;
                if (client == null || !string.Equals(configuredUrl?.Trim().TrimEnd('/'), item.LibraryUrl?.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
                {
                    item.LibraryStatus = "Original library connection unavailable";
                    continue;
                }

                try
                {
                    if (!item.RescanRequested)
                    {
                        await client.RequestRescan(item.Sonarr, item.LibraryId, token);
                        item.RescanRequested = true;
                    }

                    var matches = new List<bool>();
                    if (item.Sonarr)
                    {
                        foreach (int id in item.EpisodeIds)
                        {
                            JsonNode episode = await client.EpisodeStatus(id, token);
                            int fileId = episode["episodeFileId"]?.GetValue<int>() ?? 0;
                            matches.Add(await this.IsPublishedFile(client, item, fileId, token));
                        }
                    }
                    else
                    {
                        JsonNode movie = await client.TitleStatus(false, item.LibraryId, token);
                        int fileId = movie["movieFileId"]?.GetValue<int>() ?? movie["movieFile"]?["id"]?.GetValue<int>() ?? 0;
                        matches.Add(await this.IsPublishedFile(client, item, fileId, token));
                    }

                    item.LibraryStatus = matches.Count > 0 && matches.All(match => match) ? "Recognized" : "Waiting for library recognition";
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Net.Http.HttpRequestException or JsonException)
                {
                    item.LibraryStatus = $"Library check failed. {ex.Message}";
                }
            }
        }

        private async Task<bool> IsPublishedFile(MediaServerClient client, MediaDownload item, int fileId, CancellationToken token)
        {
            if (fileId <= 0)
            {
                return false;
            }

            JsonNode file = await client.FileStatus(item.Sonarr, fileId, token);
            string remotePath = file["path"]?.GetValue<string>();
            if (string.IsNullOrEmpty(remotePath))
            {
                JsonNode title = await client.TitleStatus(item.Sonarr, item.LibraryId, token);
                remotePath = title["path"]?.GetValue<string>()?.TrimEnd('/', '\\') + "/" + file["relativePath"]?.GetValue<string>();
            }
            string mapped = MediaLibraryPaths.MapFolder(remotePath, item.Sonarr ? this.Settings.SonarrRoot : this.Settings.RadarrRoot,
                item.Sonarr ? this.Settings.ShowsFolder : this.Settings.MovieFolder);
            return string.Equals(mapped, item.Output, StringComparison.OrdinalIgnoreCase);
        }

        private void SendReminders(HashSet<string> current, DateTimeOffset now)
        {
            foreach (var torrentGroup in this.downloads.Where(item => current.Contains(item.Key)).GroupBy(item => (item.TorrentServer, item.TorrentHash)))
            {
                var items = torrentGroup.ToArray();
                MediaDownload first = items[0];
                if (items.Any(item => item.Stage != "Encoded" && item.ExistingFile == null && item.JellyfinPath == null) && items.Any(item => item.DownloadedAt <= now.AddDays(-1)) &&
                    !items.Any(item => item.OverdueNotified))
                {
                    if (this.notifications.SendNotification("Tagged download still needs encoding", first.TorrentName))
                    {
                        Array.ForEach(items, item => item.OverdueNotified = true);
                    }
                }
                if (items.All(item => item.Stage == "Encoded" && (item.JellyfinPath != null || (item.LibraryStatus == "Recognized" && File.Exists(item.Output))) &&
                                  item.CompletedAt <= now.AddDays(-3)) && !items.Any(item => item.CleanupNotified))
                {
                    if (this.notifications.SendNotification("Review qBittorrent cleanup", $"{first.TorrentName} has been in the library for at least three days."))
                    {
                        Array.ForEach(items, item => item.CleanupNotified = true);
                    }
                }
            }
        }

        private void SaveChecklist() =>
            MediaAutomationSettings.WriteAtomically(this.workPath, JsonSerializer.SerializeToUtf8Bytes(this.downloads));

        private void PublishStatus(string value)
        {
            this.Status = value;
            this.Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

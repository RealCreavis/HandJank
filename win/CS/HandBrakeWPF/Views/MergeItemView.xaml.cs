namespace HandBrakeWPF.Views
{
    using System;
    using System.ComponentModel;
    using System.IO;
    using System.Linq;
    using System.Net.Http;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Helpers;
    using HandBrakeWPF.Services;
    using HandBrakeWPF.Services.Queue.Model;

    public partial class MergeItemView : Window
    {
        private readonly QueueTask item;
        private readonly MediaAutomation automation;
        private readonly CancellationTokenSource lifetime = new();
        private JellyfinPlan plan;
        private JellyfinTarget target;
        private JellyfinSettings settings;
        private VideoDetails video;
        private bool moving;

        internal MergeItemView(QueueTask item, MediaAutomation automation)
        {
            this.item = item;
            this.automation = automation;
            this.InitializeComponent();
            string output = item.Task.Destination;
            this.LocalPath.Text = output;
            var (id, title) = EpisodeOutputNaming.ParseSource(Path.GetFileNameWithoutExtension(output));
            string parent = Path.GetDirectoryName(output);
            if (id != null && string.IsNullOrEmpty(title) && Regex.IsMatch(Path.GetFileName(parent) ?? "", @"^Season \d+$", RegexOptions.IgnoreCase))
            {
                title = Path.GetFileName(Path.GetDirectoryName(parent));
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                var source = EpisodeOutputNaming.ParseSource(Path.GetFileNameWithoutExtension(item.Task.Source));
                id ??= source.Id;
                title = source.Series;
            }

            if (id == null)
            {
                var movie = DigitalAssetLookup.IdentifyFolder(new[] { output }) ?? DigitalAssetLookup.IdentifyFolder(new[] { item.Task.Source });
                title = movie?.FolderName ?? Path.GetFileNameWithoutExtension(output);
            }

            this.TitleField.Text = title;
            this.EpisodeField.Text = id;
            this.MovieGenre.Changed += (_, _) => this.InvalidatePlan();
        }

        private JellyfinTransfers Transfers => this.automation.Transfers;
        private JellyfinTarget ReadTarget() => new(this.TitleField.Text.Trim(), this.EpisodeField.Text.Trim().ToUpperInvariant(),
            this.MovieGenre.Genre, this.MovieGenre.Visibility == Visibility.Visible ? this.MovieName.Text.Trim() : null);

        private void ConfigureGenre() => this.MovieGenre.Configure(this.Transfers.Settings, this.automation.Settings,
            string.IsNullOrWhiteSpace(this.EpisodeField.Text) ? this.TitleField.Text.Trim() : null, this.LocalPath.Text);

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= this.OnLoaded;
            await this.Review();
        }

        private async void CheckAgain(object sender, RoutedEventArgs e) => await this.Review();

        private async void OpenSettings(object sender, RoutedEventArgs e)
        {
            // Reuse the Preferences page without losing the open queue review.
            var page = new Options.OptionsJellyfin { Margin = new Thickness(16) };
            page.LoadProfile(this.Transfers);
            var dialog = new Window
            {
                Title = "Preferences · Jellyfin & SFTP",
                Owner = this,
                Width = 820,
                Height = 670,
                MinWidth = 600,
                MinHeight = 400,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = this.Background,
                Foreground = this.Foreground,
                Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
            };
            dialog.Closing += (_, args) => args.Cancel = page.HasChanges && !Options.MediaPreferences.ConfirmDiscard(dialog, "Jellyfin");
            dialog.ShowDialog();
            page.ClearProfile();
            await this.Review();
        }

        private void Edited(object sender, TextChangedEventArgs e)
        {
            if (!this.IsLoaded)
            {
                return;
            }

            this.ConfigureGenre();
            this.InvalidatePlan();
        }

        private void InvalidatePlan()
        {
            this.Accept.IsEnabled = false;
            this.plan = null;
            this.Library.Clear();
            this.PathCheck.Text = "";
            this.Feedback.Text = "Check the new destination before accepting.";
            try
            {
                this.RemotePath.Text = this.ReadTarget().SuggestPath(this.Transfers.Settings, this.LocalPath.Text);
            }
            catch (InvalidOperationException)
            {
                this.RemotePath.Clear();
            }
        }

        private void Busy(bool busy)
        {
            this.MovieGenre.IsEnabled = this.MovieNamePanel.IsEnabled = this.Fields.IsEnabled =
                this.Settings.IsEnabled = this.Check.IsEnabled = !busy;
            this.Accept.IsEnabled = !busy && this.plan != null;
            this.Cancel.IsEnabled = !this.moving;
        }

        private FileInfo CheckLocal()
        {
            var file = new FileInfo(this.LocalPath.Text);
            if (this.item.Status != QueueItemStatus.Completed || this.item.Task.Destination != file.FullName ||
                string.IsNullOrWhiteSpace(this.item.Task.Source) ||
                string.Equals(Path.GetFullPath(this.item.Task.Source), file.FullName, StringComparison.OrdinalIgnoreCase) ||
                !file.Exists || file.Length <= 0 || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                (this.item.Statistics.FinalFileSizeBytes is > 0 && this.item.Statistics.FinalFileSizeBytes != file.Length))
            {
                throw new InvalidOperationException("The completed output is missing, changed or is the source file. Merge is unavailable.");
            }

            return file;
        }

        private async Task Review()
        {
            this.plan = null;
            this.Busy(true);
            this.settings = this.Transfers.Settings;
            this.ConfigureGenre();
            this.ServerLabel.Text = "SFTP destination   •   " + (string.IsNullOrEmpty(this.settings.Host) ? "Not configured" : this.settings.Host);
            this.Library.Clear();
            this.RemotePath.Clear();
            this.PathCheck.Text = "";
            this.Feedback.Text = "Checking the finished encode…";
            try
            {
                var file = this.CheckLocal();
                if (!await this.MovieGenre.EnsureGenre())
                {
                    this.Feedback.Text = "Choose a movie genre and check again.";
                    return;
                }

                this.lifetime.Token.ThrowIfCancellationRequested();
                this.target = this.ReadTarget();
                this.video = await VideoDetails.Probe(file.FullName, this.lifetime.Token);
                TimeSpan.TryParse(this.item.Statistics.ContentLength, out var expected);
                this.LocalInfo.Text = this.video.Description(expected);
                this.Reference.Text = $"Selected runtime   {this.item.Statistics.ContentLength}     •     Original   {this.item.Statistics.SourceLength}";
                this.RemotePath.Text = this.target.SuggestPath(this.settings, file.FullName);
                this.Feedback.Text = "Checking Jellyfin and the proposed location…";
                var review = await JellyfinReview.Check(this.settings, this.target, this.video.Length, this.lifetime.Token);
                this.Library.Text = review.Detail;
                if (review.Conflict)
                {
                    this.Feedback.Text = "Existing or ambiguous library item. Merge blocked.";
                    return;
                }

                var inspected = await this.Transfers.Run(this.settings, file.FullName, false, null, this.target, this.lifetime.Token);
                if (inspected == null)
                {
                    this.Feedback.Text = this.Transfers.Status;
                    return;
                }

                this.RemotePath.Text = inspected.Destination;
                this.PathCheck.Text = "✓ No SFTP conflict found.";
                if (this.video.Height < 720 || !this.video.Matches(expected) || inspected.Size != file.Length || inspected.Modified != file.LastWriteTimeUtc)
                {
                    this.Feedback.Text = "Merge blocked. Check runtime, file changes and the 720p minimum.";
                    return;
                }

                this.plan = inspected;
                this.Feedback.Text = this.video.Height < 1080 ? "⚠ Below 1080p. You can still accept this encode." : "Ready for review. Nothing has been moved.";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                this.ShowError(ex);
            }
            finally
            {
                this.Busy(false);
            }
        }

        private async void AcceptMove(object sender, RoutedEventArgs e)
        {
            if (this.plan == null || this.moving)
            {
                return;
            }

            var reviewed = this.plan;
            this.plan = null;
            this.moving = true;
            this.Busy(true);
            this.Feedback.Text = "Rechecking the library before moving…";
            try
            {
                this.CheckLocal();
                if (this.settings != this.Transfers.Settings || this.target != this.ReadTarget() || this.Transfers.Busy)
                {
                    throw new InvalidOperationException("Settings changed or another transfer is active. Check again.");
                }

                var review = await JellyfinReview.Check(this.settings, this.target, this.video.Length, this.lifetime.Token);
                this.Library.Text = review.Detail;
                if (review.Conflict)
                {
                    this.Feedback.Text = "An existing item was found. Nothing was moved.";
                    return;
                }

                this.Transfers.Changed += this.Progress;
                var result = await this.Transfers.Run(this.settings, reviewed.Source, true, reviewed, this.target, this.lifetime.Token);
                this.Feedback.Text = this.Transfers.Status;
                if (result != null)
                {
                    this.item.MergedDestination = result.Destination;
                    this.moving = false;
                    this.DialogResult = true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                this.ShowError(ex);
            }
            finally
            {
                this.Transfers.Changed -= this.Progress;
                this.moving = false;
                this.Busy(false);
            }
        }

        private void Progress(object sender, EventArgs e) => this.Feedback.Text = this.Transfers.Status;

        private void ShowError(Exception error) => this.Feedback.Text = error switch
        {
            HttpRequestException => "Jellyfin could not be checked. Verify the URL, permissions and API key.",
            OperationCanceledException => "Check timed out or was cancelled. Try again.",
            InvalidOperationException or IOException => error.Message,
            _ => "Unable to verify the media or library response. Review your settings before trying again."
        };

        private void OnClosingReview(object sender, CancelEventArgs e)
        {
            e.Cancel = this.moving;
            if (!this.moving)
            {
                this.lifetime.Cancel();
                this.MovieGenre.CancelLookup();
            }
        }
    }
}

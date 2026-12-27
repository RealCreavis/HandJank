namespace HandBrakeWPF.Views
{
    using System;
    using System.Linq;
    using System.Windows;
    using System.Windows.Automation.Peers;
    using System.Windows.Controls;

    using HandBrakeWPF.Services;

    public partial class MediaAutomationView : Window
    {
        private readonly MediaAutomation automation;
        private bool checking;
        private bool previewing;
        private JellyfinPlan preview;
        private JellyfinSettings previewSettings;
        private string previewGenre;

        private bool CanRunActions => !this.automation.ProfileUnreadable && !this.checking && !this.automation.IsChecking;

        internal MediaAutomationView(MediaAutomation automation)
        {
            this.automation = automation;
            this.InitializeComponent();

            this.MovieGenre.Changed += (_, _) => this.InvalidatePreview();
            this.SftpFile.TextChanged += (_, _) =>
            {
                this.InvalidatePreview();
                string name = System.IO.Path.GetFileNameWithoutExtension(this.SftpFile.Text.Trim());
                this.MovieGenre.Configure(this.automation.Transfers.Settings, this.automation.Settings,
                    !string.IsNullOrEmpty(name) && Helpers.EpisodeOutputNaming.NormalizeId(name) == null ? name : null, this.SftpFile.Text.Trim());
            };
            this.automation.Changed += this.AutomationChanged;
            this.RefreshChecklist();
            this.automation.Transfers.Changed += this.RefreshTransfers;
            this.RefreshTransfers(null, EventArgs.Empty);
        }

        protected override void OnClosed(EventArgs e)
        {
            this.MovieGenre.CancelLookup();
            this.automation.Changed -= this.AutomationChanged;
            this.automation.Transfers.Changed -= this.RefreshTransfers;
            base.OnClosed(e);
        }

        private void RefreshTransfers(object sender, EventArgs e)
        {
            var service = this.automation.Transfers;
            this.UpdateTransferActions();
            this.UpdateChecklistActions();
            SetFeedback(this.TransferStatus, service.Status);
            if (!service.Busy)
            {
                this.TransferHistory.ItemsSource = service.History.ToArray();
            }
        }

        private void OpenPreferences(object sender, RoutedEventArgs e)
        {
            var tab = this.TransfersTab.IsSelected ? Model.OptionsTab.Jellyfin : Model.OptionsTab.Connections;
            this.Close();
            new Commands.OpenOptionsScreenCommand().Execute(tab);
        }

        private void ChooseUploadFile(object sender, RoutedEventArgs e)
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Filter = "Finished videos|*.mp4;*.mkv;*.mov;*.m4v;*.webm" };
            if (picker.ShowDialog(this) == true)
            {
                this.SftpFile.Text = picker.FileName;
            }
        }

        private void InvalidatePreview()
        {
            this.SftpSend.IsEnabled = false;
            this.preview = null;
        }

        private void UpdateTransferActions()
        {
            bool available = !this.previewing && !this.automation.Transfers.Busy;
            this.SftpFile.IsEnabled = this.BrowseUpload.IsEnabled = this.MovieGenre.IsEnabled = this.SftpPreview.IsEnabled = available;
            this.SftpSend.IsEnabled = available && this.preview != null;
        }

        private async void PreviewUpload(object sender, RoutedEventArgs e)
        {
            this.preview = null;
            this.previewing = true;
            this.UpdateTransferActions();
            try
            {
                this.previewSettings = this.automation.Transfers.Settings;
                if (!await this.MovieGenre.EnsureGenre())
                {
                    SetFeedback(this.TransferStatus, "Choose a movie genre and preview again.");
                    return;
                }

                if (!this.IsLoaded || this.previewSettings != this.automation.Transfers.Settings)
                {
                    return;
                }

                this.previewGenre = this.MovieGenre.Genre;
                this.preview = await this.automation.Transfers.Run(this.previewSettings, this.SftpFile.Text.Trim(), false, movieGenre: this.previewGenre);
            }
            finally
            {
                this.previewing = false;
                this.UpdateTransferActions();
            }
        }

        private async void SendUpload(object sender, RoutedEventArgs e)
        {
            var plan = this.preview;
            this.preview = null;
            this.SftpSend.IsEnabled = false;
            if (plan == null || this.automation.Transfers.Settings != this.previewSettings || this.MovieGenre.Genre != this.previewGenre || this.SftpFile.Text.Trim() != plan.Source)
            {
                SetFeedback(this.TransferStatus, "The file or settings changed. Preview again.");
                return;
            }

            if (MessageBox.Show(this, $"Copy {plan.Source} to {this.previewSettings.Host}?\n\n{plan.Destination}\n\nThe local file will be kept.",
                "Confirm SFTP upload", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                await this.automation.Transfers.Run(this.previewSettings, plan.Source, true, plan, movieGenre: this.previewGenre);
            }
        }

        private async void CheckNow(object sender, RoutedEventArgs e)
        {
            if (!this.CanRunActions)
            {
                this.RefreshChecklist();
                return;
            }

            this.checking = true;
            this.UpdateChecklistActions();
            SetFeedback(this.StatusText, "Checking for completed downloads…");
            try
            {
                await this.automation.Refresh();
                this.RefreshChecklist();
            }
            catch (Exception)
            {
                SetFeedback(this.StatusText, "Could not finish the download check. Review the connection settings and try again.");
            }
            finally
            {
                this.checking = false;
                this.UpdateChecklistActions();
            }
        }

        private void ChecklistSelectionChanged(object sender, SelectionChangedEventArgs e) => this.UpdateChecklistActions();

        private void ToggleFinished(object sender, RoutedEventArgs e) => this.RefreshChecklist();

        private async void EncodeSelected(object sender, RoutedEventArgs e)
        {
            if (this.CanRunActions && this.Checklist.SelectedItem is MediaDownload { CanEncode: true } item &&
                MessageBox.Show(this, $"Encode only {item.DisplayTitle} with the default preset?\n\n{item.Source}\n→ {item.Output}",
                    "Encode selected download", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                await this.automation.EncodeSelected(item);
            }
        }

        private void ReviewTransfer(object sender, RoutedEventArgs e)
        {
            if (this.Checklist.SelectedItem is MediaDownload { AwaitingMove: true } item)
            {
                this.SftpFile.Text = item.DisplayOutput;
                this.TransfersTab.IsSelected = true;
            }
        }

        private async void RetrySelected(object sender, RoutedEventArgs e)
        {
            var item = this.Checklist.SelectedItem as MediaDownload;
            if (!this.CanRunActions || !CanRetry(item))
            {
                this.RefreshChecklist();
                return;
            }

            try
            {
                await this.automation.Retry(item);
                this.RefreshChecklist();
            }
            catch (Exception)
            {
                SetFeedback(this.StatusText, "Could not retry the selected download.");
            }
        }

        private void AutomationChanged(object sender, EventArgs e)
        {
            if (this.Dispatcher.CheckAccess())
            {
                this.RefreshChecklist();
                return;
            }

            _ = this.Dispatcher.InvokeAsync(this.RefreshChecklist);
        }

        private void RefreshChecklist()
        {
            var selected = this.Checklist.SelectedItem as MediaDownload;
            var all = this.automation.Downloads;
            int finished = all.Count(item => item.JellyfinPath != null);
            int waiting = all.Count(item => item.AwaitingMove);
            this.Counts.Text = $"{all.Count - finished} pending   ·   {waiting} awaiting move   ·   {finished} in Jellyfin";
            MediaDownload[] downloads = all.Where(item => this.ShowFinished.IsChecked == true || item.JellyfinPath == null).ToArray();
            this.Checklist.ItemsSource = downloads;
            if (selected != null)
            {
                this.Checklist.SelectedItem = downloads.FirstOrDefault(download => download.Key == selected.Key);
            }

            SetFeedback(this.StatusText, this.automation.Status);
            this.UpdateChecklistActions();
        }

        private void UpdateChecklistActions()
        {
            if (this.RetryButton != null)
            {
                bool canRunActions = this.CanRunActions;
                this.CheckButton.IsEnabled = canRunActions;
                var item = this.Checklist.SelectedItem as MediaDownload;
                this.EncodeButton.IsEnabled = canRunActions && item?.CanEncode == true;
                this.TransferButton.IsEnabled = canRunActions && item?.AwaitingMove == true && !this.automation.Transfers.Busy;
                this.RetryButton.IsEnabled = canRunActions && item?.JellyfinPath == null && CanRetry(item);
            }
        }

        private static bool CanRetry(MediaDownload item) => item?.Stage is "Failed" or "Needs review";

        private static void SetFeedback(TextBlock element, string text)
        {
            if (element.Text != text)
            {
                element.Text = text ?? string.Empty;
                UIElementAutomationPeer.FromElement(element)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }
    }
}

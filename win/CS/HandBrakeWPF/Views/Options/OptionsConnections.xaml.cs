namespace HandBrakeWPF.Views.Options
{
    using System;
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Services;

    public partial class OptionsConnections : UserControl
    {
        private MediaAutomation automation;
        private MediaAutomationSettings original;

        public OptionsConnections()
        {
            this.InitializeComponent();
        }

        internal bool HasChanges => this.original != null && this.ReadSettings() != this.original;

        internal void LoadProfile(MediaAutomation automation)
        {
            this.automation = automation;
            MediaAutomationSettings settings = automation.Settings;
            this.EnabledSetting.IsChecked = settings.Enabled;
            this.AutoSetting.IsChecked = settings.AutoEncodeNew;
            this.ExistingEncodes.Text = settings.ExistingEncodes;
            this.TorrentUrl.Text = settings.TorrentUrl;
            this.TorrentUser.Text = settings.TorrentUser;
            this.TorrentSecret.Password = settings.TorrentSecret ?? string.Empty;
            this.MovieTag.Text = settings.MovieTag;
            this.SeriesTag.Text = settings.SeriesTag;
            this.TorrentRoot.Text = settings.TorrentRoot;
            this.DownloadsFolder.Text = settings.DownloadsFolder;
            this.RadarrUrl.Text = settings.RadarrUrl;
            this.RadarrKey.Password = settings.RadarrKey ?? string.Empty;
            this.RadarrRoot.Text = settings.RadarrRoot;
            this.MovieFolder.Text = settings.MovieFolder;
            this.SonarrUrl.Text = settings.SonarrUrl;
            this.SonarrKey.Password = settings.SonarrKey ?? string.Empty;
            this.SonarrRoot.Text = settings.SonarrRoot;
            this.ShowsFolder.Text = settings.ShowsFolder;
            this.original = this.ReadSettings();
            this.IsEnabled = !automation.ProfileUnreadable;
            this.SettingsFeedback.Text = automation.ProfileUnreadable ? automation.Status : "Save connections to apply changes.";
        }

        internal void ClearProfile()
        {
            this.original = null;
            this.TorrentSecret.Clear();
            this.RadarrKey.Clear();
            this.SonarrKey.Clear();
        }

        private void BrowseFolder(object sender, RoutedEventArgs e) => MediaPreferences.BrowseFolder((Button)sender);

        private MediaAutomationSettings ReadSettings() => new()
        {
            Enabled = this.EnabledSetting.IsChecked == true,
            AutoEncodeNew = this.EnabledSetting.IsChecked == true && this.AutoSetting.IsChecked == true,
            ExistingEncodes = this.ExistingEncodes.Text.Trim(),
            TorrentUrl = this.TorrentUrl.Text.Trim(),
            TorrentUser = this.TorrentUser.Text.Trim(),
            TorrentSecret = this.TorrentSecret.Password,
            MovieTag = this.MovieTag.Text.Trim(),
            SeriesTag = this.SeriesTag.Text.Trim(),
            TorrentRoot = this.TorrentRoot.Text.Trim(),
            DownloadsFolder = this.DownloadsFolder.Text.Trim(),
            RadarrUrl = this.RadarrUrl.Text.Trim(),
            RadarrKey = this.RadarrKey.Password,
            RadarrRoot = this.RadarrRoot.Text.Trim(),
            MovieFolder = this.MovieFolder.Text.Trim(),
            SonarrUrl = this.SonarrUrl.Text.Trim(),
            SonarrKey = this.SonarrKey.Password,
            SonarrRoot = this.SonarrRoot.Text.Trim(),
            ShowsFolder = this.ShowsFolder.Text.Trim()
        };

        private void SaveSettings(object sender, RoutedEventArgs e)
        {
            if (!this.HasChanges)
            {
                this.SettingsFeedback.Text = "No changes to save.";
                return;
            }

            var settings = this.ReadSettings();
            try
            {
                if (settings.AutoEncodeNew && MessageBox.Show(Window.GetWindow(this),
                    $"Automatically encode only new, fully downloaded tagged torrents from {settings.TorrentUrl}? Existing downloads stay manual.\n\nMovies: {settings.MovieFolder}\nSeries: {settings.ShowsFolder}",
                    "Apply automatic encoding settings", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                this.automation.UpdateSettings(settings);
                this.original = settings;
                this.AutoSetting.IsChecked = settings.AutoEncodeNew;
                this.SettingsFeedback.Text = settings.Enabled ? "Saved. Check the media checklist for progress." : "Saved. Automatic encoding is off.";
            }
            catch (Exception ex)
            {
                this.SettingsFeedback.Text = ex is InvalidOperationException or ArgumentException
                    ? ex.Message : "Could not save connections. Check your profile folder.";
            }
        }
    }
}

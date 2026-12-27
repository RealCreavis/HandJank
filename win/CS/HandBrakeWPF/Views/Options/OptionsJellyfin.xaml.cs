namespace HandBrakeWPF.Views.Options
{
    using System;
    using System.Windows;
    using System.Windows.Controls;

    using HandBrakeWPF.Services;

    public partial class OptionsJellyfin : UserControl
    {
        private JellyfinTransfers transfers;
        private JellyfinSettings loaded;
        private JellyfinSettings original;

        public OptionsJellyfin()
        {
            this.InitializeComponent();
        }

        internal bool HasChanges => this.original != null && this.ReadSftp() != this.original;

        internal void LoadProfile(JellyfinTransfers transfers)
        {
            this.transfers = transfers;
            this.loaded = transfers.Settings;
            var server = this.loaded;
            this.SftpHost.Text = server.Host;
            this.SftpPort.Text = server.Port.ToString();
            this.SftpUser.Text = server.User;
            this.SftpPassword.Password = server.Password ?? string.Empty;
            this.SftpKey.Text = server.Fingerprint;
            this.SftpMovies.Text = server.Movies;
            this.SftpShows.Text = server.Shows;
            this.MoviesByGenre.IsChecked = server.MoviesByGenre;
            this.SftpRoot.Text = server.LocalRoot;
            this.JellyfinUrl.Text = server.ApiUrl;
            this.JellyfinApiKey.Password = server.ApiKey ?? string.Empty;
            this.SftpAuto.IsChecked = server.Automatic;
            this.original = this.ReadSftp();
            this.IsEnabled = !transfers.ProfileUnreadable;
            this.TransferStatus.Text = transfers.ProfileUnreadable ? transfers.Status : "Save Jellyfin settings to apply changes.";
        }

        internal void ClearProfile()
        {
            this.loaded = this.original = null;
            this.SftpPassword.Clear();
            this.JellyfinApiKey.Clear();
        }

        private void BrowseFolder(object sender, RoutedEventArgs e) => MediaPreferences.BrowseFolder((Button)sender);

        private JellyfinSettings ReadSftp() => new()
        {
            Host = this.SftpHost.Text.Trim(),
            Port = int.TryParse(this.SftpPort.Text, out int port) ? port : 0,
            User = this.SftpUser.Text.Trim(),
            Password = this.SftpPassword.Password,
            Fingerprint = this.SftpKey.Text.Trim(),
            Movies = this.SftpMovies.Text.Trim().TrimEnd('/'),
            Shows = this.SftpShows.Text.Trim().TrimEnd('/'),
            MoviesByGenre = this.MoviesByGenre.IsChecked == true,
            LocalRoot = this.SftpRoot.Text.Trim(),
            ApiUrl = this.JellyfinUrl.Text.Trim().TrimEnd('/'),
            ApiKey = this.JellyfinApiKey.Password.Trim(),
            Automatic = this.SftpAuto.IsChecked == true
        };

        private void SaveSftp(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!this.HasChanges)
                {
                    this.TransferStatus.Text = "No changes to save.";
                    return;
                }

                if (!ReferenceEquals(this.loaded, this.transfers.Settings))
                {
                    this.TransferStatus.Text = "Settings changed in another window. Reopen Preferences to load the new values.";
                    return;
                }

                var settings = this.ReadSftp();
                if (settings.Port is < 1 or > 65535)
                {
                    this.TransferStatus.Text = "Enter an SFTP port from 1 to 65535.";
                    return;
                }

                if (settings.Automatic && settings != this.transfers.Settings &&
                    MessageBox.Show(Window.GetWindow(this), $"Automatically copy new completed encodes from {settings.LocalRoot} to {settings.Host}?\n\nMovies: {settings.Movies}\nShows: {settings.Shows}\n\nExisting files will be skipped. Local files will be kept.",
                        "Enable automatic SFTP uploads", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                this.transfers.Save(settings);
                this.loaded = settings;
                this.original = settings;
                this.TransferStatus.Text = this.transfers.Status;
            }
            catch (Exception ex)
            {
                this.TransferStatus.Text = ex is InvalidOperationException ? ex.Message : "Could not save SFTP settings.";
            }
        }
    }
}

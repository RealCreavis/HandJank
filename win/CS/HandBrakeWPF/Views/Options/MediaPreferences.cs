namespace HandBrakeWPF.Views.Options
{
    using System.Windows;
    using System.Windows.Controls;

    internal static class MediaPreferences
    {
        internal static void BrowseFolder(Button button)
        {
            if (button.Tag is TextBox folder)
            {
                var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Select the Windows folder" };
                if (picker.ShowDialog(Window.GetWindow(button)) == true)
                {
                    folder.Text = picker.FolderName;
                }
            }
        }

        internal static bool ConfirmDiscard(Window owner, string section) =>
            MessageBox.Show(owner, $"Discard unsaved changes in {section}? Choose No to go back and save them.",
                "Unsaved preferences", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
    }
}

namespace HandBrakeWPF.Services
{
    using System;
    using System.ComponentModel;
    using System.IO;
    using System.Runtime.InteropServices;
    using Microsoft.Win32.SafeHandles;

    // Hold the same local file through verification and removal. A replacement at the
    // original path must never become the target of a delayed cleanup operation.
    internal static class LocalMergeFile
    {
        public static FileStream Open(FileInfo file)
        {
            if (file.FullName.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(file.Directory.Root.FullName).DriveType != DriveType.Fixed)
            {
                throw new InvalidOperationException("Merge requires an encode on a local fixed drive. Network files cannot be removed.");
            }

            for (var folder = file.Directory; folder != null; folder = folder.Parent)
            {
                if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    throw new InvalidOperationException("Move the encode out of linked folders before merging.");
                }
            }

            const uint readAndDelete = 0x80000000 | 0x10000;
            const uint openExisting = 3;
            const uint openReparsePoint = 0x00200000;
            var handle = CreateFileW(file.FullName, readAndDelete, FileShare.Read, IntPtr.Zero, openExisting, openReparsePoint, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                throw new IOException("Cannot lock the local encode for merging. Close other programs using it.", new Win32Exception());
            }

            try
            {
                if (File.GetAttributes(handle).HasFlag(FileAttributes.ReparsePoint) ||
                    RandomAccess.GetLength(handle) != file.Length || File.GetLastWriteTimeUtc(handle) != file.LastWriteTimeUtc)
                {
                    throw new IOException("The local encode has changed. Review the file again.");
                }

                return new FileStream(handle, FileAccess.Read, 131072);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        public static void RemoveVerified(FileStream local)
        {
            const int fileDispositionInfo = 4;
            int remove = 1;
            if (!SetFileInformationByHandle(local.SafeFileHandle, fileDispositionInfo, ref remove, sizeof(int)))
            {
                throw new IOException("Server copy verified and published. Windows could not remove the local encode.", new Win32Exception());
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
            uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int info, int length);
    }
}

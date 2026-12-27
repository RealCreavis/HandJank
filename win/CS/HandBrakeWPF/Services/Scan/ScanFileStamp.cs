namespace HandBrakeWPF.Services.Scan
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Threading.Tasks;

    internal readonly record struct ScanFileStamp(string Path, string FullPath,
        long Length, DateTime LastWriteTimeUtc, DateTime CreationTimeUtc)
    {
        private const FileAttributes UncacheableAttributes = FileAttributes.Directory | FileAttributes.ReparsePoint;
        private const int NetworkCaptureThreshold = 4;
        private const int ParallelThreshold = 8;

        private static readonly ParallelOptions FileCheckParallelism = new() { MaxDegreeOfParallelism = 4 };
        private static readonly ParallelOptions MixedNetworkDirectoryParallelism = new() { MaxDegreeOfParallelism = 8 };

        // The first stamp stores the batch's validation options so warm hits need no drive queries.
        private ParallelOptions ValidationParallelism { get; init; }

        public static ScanFileStamp[] Capture(IReadOnlyList<string> paths)
        {
            var files = new ScanFileStamp[paths.Count];
            if (paths.Count >= NetworkCaptureThreshold && GetNetworkCaptureParallelism(paths) is ParallelOptions options)
            {
                bool complete = Parallel.For(0, files.Length, options, (index, loop) =>
                {
                    if (!TryReadFile(paths[index], out files[index]))
                    {
                        loop.Stop();
                    }
                }).IsCompleted;
                if (!complete)
                {
                    return null;
                }
            }
            else
            {
                for (int index = 0; index < paths.Count; index++)
                {
                    if (!TryReadFile(paths[index], out files[index]))
                    {
                        return null;
                    }
                }
            }

            if (files.Length >= ParallelThreshold)
            {
                files[0] = files[0] with { ValidationParallelism = GetCheckParallelism(files) };
            }

            return files;
        }

        public static bool Matches(IReadOnlyList<string> paths, ScanFileStamp[] previous)
        {
            if (previous == null || paths.Count != previous.Length)
            {
                return false;
            }

            for (int index = 0; index < previous.Length; index++)
            {
                if (paths[index] != previous[index].Path)
                {
                    return false;
                }
            }

            // Query each file directly. Directory listings can retain stale attributes after a hardlink write.
            if (previous.Length >= ParallelThreshold && previous[0].ValidationParallelism is ParallelOptions options)
            {
                return Parallel.For(0, previous.Length, options, (index, loop) =>
                {
                    if (!MatchesFile(previous[index]))
                    {
                        loop.Stop();
                    }
                }).IsCompleted;
            }

            foreach (ScanFileStamp stamp in previous)
            {
                if (!MatchesFile(stamp))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool MatchesFile(ScanFileStamp stamp) =>
            TryReadFile(stamp.Path, out ScanFileStamp current) && current.FullPath == stamp.FullPath &&
            current.Length == stamp.Length && current.LastWriteTimeUtc == stamp.LastWriteTimeUtc &&
            current.CreationTimeUtc == stamp.CreationTimeUtc;

        private static ParallelOptions GetCheckParallelism(ScanFileStamp[] files)
        {
            var distinct = new HashSet<string>(files.Length, StringComparer.OrdinalIgnoreCase);
            ReadOnlySpan<char> firstDirectory = System.IO.Path.GetDirectoryName(files[0].FullPath.AsSpan());
            bool multipleDirectories = false;
            foreach (ScanFileStamp file in files)
            {
                if (!distinct.Add(file.FullPath))
                {
                    return null;
                }

                ReadOnlySpan<char> directory = System.IO.Path.GetDirectoryName(file.FullPath.AsSpan());
                multipleDirectories |= !firstDirectory.Equals(directory, StringComparison.OrdinalIgnoreCase);
            }

            bool networkPath = IsNetworkPath(files[0].FullPath);
            if (networkPath && multipleDirectories)
            {
                return MixedNetworkDirectoryParallelism;
            }

            return networkPath || multipleDirectories ? FileCheckParallelism : null;
        }

        private static ParallelOptions GetNetworkCaptureParallelism(IReadOnlyList<string> paths)
        {
            ReadOnlySpan<char> firstRoot = System.IO.Path.GetPathRoot(paths[0].AsSpan());
            ReadOnlySpan<char> firstDirectory = System.IO.Path.GetDirectoryName(paths[0].AsSpan());
            bool networkPath = IsNetworkPath(paths[0]);
            bool multipleDirectories = false;
            for (int index = 1; index < paths.Count; index++)
            {
                string path = paths[index];
                if (!networkPath && !firstRoot.Equals(System.IO.Path.GetPathRoot(path.AsSpan()), StringComparison.OrdinalIgnoreCase))
                {
                    networkPath = IsNetworkPath(path);
                }

                multipleDirectories |= !firstDirectory.Equals(System.IO.Path.GetDirectoryName(path.AsSpan()), StringComparison.OrdinalIgnoreCase);
                if (networkPath && multipleDirectories)
                {
                    return MixedNetworkDirectoryParallelism;
                }
            }

            return networkPath ? FileCheckParallelism : null;
        }

        internal static bool IsNetworkPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                string root = System.IO.Path.GetPathRoot(path) ?? string.Empty;
                if (root.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
                    (root.Length > 2 && root.StartsWith(@"\\", StringComparison.Ordinal) && root[2] is not ('?' or '.')))
                {
                    return true;
                }

                ReadOnlySpan<char> drive = root.AsSpan();
                if (drive.StartsWith(@"\\?\", StringComparison.Ordinal) || drive.StartsWith(@"\\.\", StringComparison.Ordinal))
                {
                    drive = drive[4..];
                }

                return drive.Length > 1 && char.IsAsciiLetter(drive[0]) && drive[1] == ':' &&
                    new DriveInfo(drive[..2].ToString()).DriveType == DriveType.Network;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        private static bool TryReadFile(string path, out ScanFileStamp stamp)
        {
            stamp = default;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & UncacheableAttributes) != 0)
                {
                    return false;
                }

                stamp = new ScanFileStamp(path, info.FullName, info.Length,
                    info.LastWriteTimeUtc, info.CreationTimeUtc);
                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }
    }
}

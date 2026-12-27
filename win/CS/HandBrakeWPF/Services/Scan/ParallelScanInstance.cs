// This file is part of the HandBrake source code and is licensed under the GNU General Public License.

namespace HandBrakeWPF.Services.Scan
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    using HandBrake.Interop.Interop;
    using HandBrake.Interop.Interop.Interfaces;
    using HandBrake.Interop.Interop.Interfaces.EventArgs;
    using HandBrake.Interop.Interop.Interfaces.Model.Preview;
    using HandBrake.Interop.Interop.Json.Encode;
    using HandBrake.Interop.Interop.Json.Scan;
    using HandBrake.Interop.Interop.Json.State;

    internal sealed class ParallelScanInstance(Func<IScanInstance> createInstance, int workerCount = 3) : IScanInstance
    {
        internal const int MinimumFiles = 2;
        internal const int MaximumWorkers = 9;

        private readonly object scanLock = new();
        private readonly object progressLock = new();
        private readonly List<Shard> shards = new();
        private readonly Dictionary<int, TitleRoute> titleRoutes = new();
        private JsonState progressState = JsonState.CreateDummy();
        private int fileCount;
        private int remainingShards;
        private bool stopped;
        private bool disposed;

        public event EventHandler<ScanProgressEventArgs> ScanProgress;

        public event EventHandler<System.EventArgs> ScanCompleted;

        public int FeatureTitle => this.Titles?.MainFeature ?? 0;

        public JsonScanObject Titles { get; private set; }

        public string Version
        {
            get
            {
                lock (this.scanLock)
                {
                    return this.shards.FirstOrDefault()?.Instance.Version;
                }
            }
        }

        public int Build
        {
            get
            {
                lock (this.scanLock)
                {
                    return this.shards.FirstOrDefault()?.Instance.Build ?? 0;
                }
            }
        }

        public bool IsRemoteInstance => false;

        public void Initialize(int verbosity, bool noHardware)
        {
            // The factory initializes each native handle with the selected configuration.
        }

        public void StartScan(List<string> paths, int previewCount, TimeSpan minDuration, TimeSpan maxDuration,
            int titleIndex, List<string> excludedExtensions, int hwDecode, bool keepDuplicateTitles)
        {
            if (paths.Count < MinimumFiles || titleIndex != 0 || hwDecode != 0)
            {
                throw new ArgumentException("Parallel scans require at least two video files and software decoding.");
            }

            lock (this.scanLock)
            {
                ObjectDisposedException.ThrowIf(this.disposed, this);
                if (this.shards.Count != 0 || this.stopped)
                {
                    throw new InvalidOperationException("This instance has already been used for a scan.");
                }

                int shardCount = Math.Clamp(workerCount, 2, Math.Min(paths.Count, MaximumWorkers));
                this.fileCount = paths.Count;
                this.remainingShards = shardCount;
                this.progressState = new JsonState { State = TaskState.Scanning.Code };
                for (int i = 0; i < shardCount; i++)
                {
                    int start = (int)((long)i * paths.Count / shardCount);
                    int end = (int)((long)(i + 1) * paths.Count / shardCount);
                    IScanInstance instance = createInstance();
                    var shard = new Shard(instance, start, end - start);
                    this.shards.Add(shard);
                    instance.ScanProgress += this.ShardProgress;
                    instance.ScanCompleted += this.ShardCompleted;

                    List<string> shardPaths = paths.GetRange(start, shard.FileCount);
                    if (shardPaths.Count == 1)
                    {
                        // An empty path is rejected by libhb's batch scanner. Keeping the batch path
                        // for a singleton avoids disc/folder probing and preserves local title index 1.
                        shardPaths.Add(string.Empty);
                    }

                    instance.StartScan(shardPaths, previewCount, minDuration, maxDuration,
                        titleIndex, excludedExtensions, hwDecode, keepDuplicateTitles);
                    shard.Started = true;
                }
            }
        }

        public JsonState GetProgress()
        {
            lock (this.scanLock)
            {
                return this.progressState;
            }
        }

        public RawPreviewData GetPreview(JsonEncodeObject settings, int previewNumber)
        {
            lock (this.scanLock)
            {
                if (!this.titleRoutes.TryGetValue(settings.Source.Title, out TitleRoute route))
                {
                    return null;
                }

                // The job in the UI and queue keeps the original user-visible title number.
                var previewSettings = new JsonEncodeObject
                {
                    Audio = settings.Audio,
                    Destination = settings.Destination,
                    Filters = settings.Filters,
                    PAR = settings.PAR,
                    Metadata = settings.Metadata,
                    CoverArts = settings.CoverArts,
                    SequenceID = settings.SequenceID,
                    Subtitle = settings.Subtitle,
                    Video = settings.Video,
                    Source = new Source
                    {
                        Angle = settings.Source.Angle,
                        Path = settings.Source.Path,
                        Range = settings.Source.Range,
                        HWDecode = settings.Source.HWDecode,
                        KeepDuplicateTitles = settings.Source.KeepDuplicateTitles,
                        Title = route.NativeIndex
                    }
                };
                return route.Instance.GetPreview(previewSettings, previewNumber);
            }
        }

        public RawCoverArtData GetCoverArt(int title, int id)
        {
            lock (this.scanLock)
            {
                return this.titleRoutes.TryGetValue(title, out TitleRoute route)
                    ? route.Instance.GetCoverArt(route.NativeListPosition, id)
                    : null;
            }
        }

        public void StopScan()
        {
            var failures = new List<Exception>();
            lock (this.scanLock)
            {
                if (this.stopped || this.disposed || this.remainingShards == 0)
                {
                    return;
                }

                this.stopped = true;
                this.progressState = new JsonState { State = TaskState.Idle.Code };
                foreach (Shard shard in this.shards)
                {
                    if (shard.Started && !shard.Completed)
                    {
                        try
                        {
                            shard.Instance.StopScan();
                        }
                        catch (Exception exc)
                        {
                            failures.Add(exc);
                        }
                    }
                }
            }

            if (failures.Count != 0)
            {
                throw new AggregateException("Could not stop all parallel scan handles.", failures);
            }
        }

        public void Dispose()
        {
            Shard[] toDispose;
            lock (this.scanLock)
            {
                if (this.disposed)
                {
                    return;
                }

                this.disposed = true;
                toDispose = this.shards.ToArray();
                this.shards.Clear();
                this.titleRoutes.Clear();
                this.Titles = null;
            }

            foreach (Shard shard in toDispose)
            {
                shard.Instance.ScanProgress -= this.ShardProgress;
                shard.Instance.ScanCompleted -= this.ShardCompleted;
                try
                {
                    if (shard.Started && !shard.Completed)
                    {
                        shard.Instance.StopScan();
                    }
                }
                catch (Exception exc)
                {
                    HandBrakeUtils.SendErrorEvent(exc.ToString());
                }

                try
                {
                    shard.Instance.Dispose();
                }
                catch (Exception exc)
                {
                    HandBrakeUtils.SendErrorEvent(exc.ToString());
                }
            }
        }

        private void ShardProgress(object sender, ScanProgressEventArgs e)
        {
            // Child timers can report concurrently. Deliver their aggregate updates in order.
            lock (this.progressLock)
            {
                ScanProgressEventArgs aggregate;
                lock (this.scanLock)
                {
                    if (this.stopped || this.disposed || this.remainingShards == 0)
                    {
                        return;
                    }

                    Shard shard = this.shards.Find(item => ReferenceEquals(item.Instance, sender));
                    if (shard == null || shard.Completed)
                    {
                        return;
                    }

                    shard.Progress = Math.Max(shard.Progress, Math.Clamp(e.Progress, 0, 1));
                    double progress = this.shards.Sum(item => item.Progress * item.FileCount) / this.fileCount;
                    int currentTitle = shard.FileOffset + Math.Clamp(e.CurrentTitle, 1, shard.FileCount);
                    aggregate = new ScanProgressEventArgs(progress, e.CurrentPreview, e.Previews, currentTitle, this.fileCount);
                    this.progressState = new JsonState
                    {
                        State = TaskState.Scanning.Code,
                        Scanning = new Scanning
                        {
                            Progress = progress,
                            Preview = e.CurrentPreview,
                            PreviewCount = e.Previews,
                            Title = currentTitle,
                            TitleCount = this.fileCount
                        }
                    };
                }

                this.ScanProgress?.Invoke(this, aggregate);
            }
        }

        private void ShardCompleted(object sender, System.EventArgs e)
        {
            string error = null;
            lock (this.scanLock)
            {
                if (this.stopped || this.disposed)
                {
                    return;
                }

                Shard shard = this.shards.Find(item => ReferenceEquals(item.Instance, sender));
                if (shard == null || shard.Completed)
                {
                    return;
                }

                shard.Completed = true;
                shard.Progress = 1;
                this.remainingShards--;
                if (this.remainingShards != 0)
                {
                    return;
                }

                try
                {
                    this.Titles = this.CollectTitles();
                    this.progressState = new JsonState { State = TaskState.ScanDone.Code };
                }
                catch (InvalidDataException exc)
                {
                    error = exc.Message;
                    this.titleRoutes.Clear();
                    this.progressState = new JsonState { State = TaskState.Idle.Code };
                }
            }

            if (error != null)
            {
                HandBrakeUtils.SendErrorEvent(error);
            }

            this.ScanCompleted?.Invoke(this, System.EventArgs.Empty);
        }

        private JsonScanObject CollectTitles()
        {
            var titles = new List<SourceTitle>(this.fileCount);
            foreach (Shard shard in this.shards)
            {
                List<SourceTitle> localTitles = shard.Instance.Titles?.TitleList;
                if (localTitles == null)
                {
                    throw new InvalidDataException("A parallel scan failed to return its title list.");
                }

                for (int i = 0; i < localTitles.Count; i++)
                {
                    SourceTitle title = localTitles[i];
                    int nativeIndex = title.Index;
                    int originalIndex = shard.FileOffset + nativeIndex;
                    if (nativeIndex < 1 || nativeIndex > shard.FileCount ||
                        !this.titleRoutes.TryAdd(originalIndex, new TitleRoute(shard.Instance, nativeIndex, i + 1)))
                    {
                        throw new InvalidDataException("A parallel scan returned an invalid title number.");
                    }

                    // The managed result uses the original index. The native handle retains its own index.
                    title.Index = originalIndex;
                    titles.Add(title);
                }
            }

            // A native multi-file scan has no main feature.
            return new JsonScanObject { MainFeature = 0, TitleList = titles };
        }

        private sealed class Shard(IScanInstance instance, int fileOffset, int fileCount)
        {
            public IScanInstance Instance { get; } = instance;

            public int FileOffset { get; } = fileOffset;

            public int FileCount { get; } = fileCount;

            public bool Started { get; set; }

            public bool Completed { get; set; }

            public double Progress { get; set; }
        }

        private sealed record TitleRoute(IScanInstance Instance, int NativeIndex, int NativeListPosition);
    }
}

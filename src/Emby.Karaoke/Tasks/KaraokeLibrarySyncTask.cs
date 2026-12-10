using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Configuration;
using Emby.Karaoke.Core.Library;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Scanning;
using Emby.Karaoke.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Karaoke.Tasks
{
    public sealed class KaraokeLibrarySyncTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly IServerApplicationHost _serverApplicationHost;
        private readonly ILogger _logger;

        public KaraokeLibrarySyncTask(
            ILibraryManager libraryManager,
            IProviderManager providerManager,
            IFileSystem fileSystem,
            IServerApplicationHost serverApplicationHost,
            ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _serverApplicationHost = serverApplicationHost;
            _logger = logManager.GetLogger("Emby.Karaoke.Sync");
        }

        public string Name => "Sync Karaoke Library";

        public string Key => "EmbyKaraokeLibrarySync";

        public string Description =>
            "Scans your configured karaoke archive (zipped CDG+MP3, loose CDG+MP3, and video files), updates the lightweight Home Videos mirror (.strm + .nfo), and refreshes only the Karaoke library.";

        public string Category => "Karaoke";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return new[]
            {
                new TaskTriggerInfo
                {
                    Type = TaskTriggerInfo.TriggerDaily,
                    TimeOfDayTicks = TimeSpan.FromHours(4).Ticks
                }
            };
        }

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            KaraokeRuntime runtime = KaraokeRuntime.Current;
            KaraokePluginOptions options = Plugin.Instance?.GetCurrentOptions();

            if (runtime == null || options == null)
            {
                _logger.Warn("[Karaoke] Plugin runtime or options not available; skipping sync.");
                progress?.Report(100);
                return;
            }

            if (string.IsNullOrWhiteSpace(options.ArchivePath) || !Directory.Exists(options.ArchivePath))
            {
                _logger.Warn("[Karaoke] Karaoke Archive Folder is not configured or does not exist: '{0}'. Configure it in Dashboard -> Plugins -> Emby Karaoke.", options.ArchivePath);
                progress?.Report(100);
                return;
            }

            string mirrorPath = runtime.GetEffectiveMirrorPath(options);
            string streamBaseUrl = await ResolveStreamBaseUrlAsync(options, cancellationToken).ConfigureAwait(false);

            _logger.Info(
                "[Karaoke] Starting library sync. Archive='{0}', Mirror='{1}', StreamBaseUrl='{2}', Layout={3}",
                options.ArchivePath,
                mirrorPath,
                streamBaseUrl,
                options.LayoutMode);

            progress?.Report(2);

            var totalSw = Stopwatch.StartNew();
            var phaseSw = Stopwatch.StartNew();

            var scanner = new KaraokeArchiveScanner();
            var scanOptions = new KaraokeScanOptions
            {
                NormalizeLastNameFirst = options.NormalizeLastNameFirst,
                ValidateZipArchivesOnScan = options.ValidateZipArchivesOnScan,
                IncludeVideos = options.IncludeVideos,
                IncludeZipCdg = options.IncludeZipCdg,
                IncludeLooseCdg = options.IncludeLooseCdg,
                DefaultLanguage = options.DefaultLanguage
            };

            var (tracks, scannedFiles, skippedInvalid) = scanner.Scan(
                options.ArchivePath,
                scanOptions,
                p => progress?.Report(2 + (p * 18.0)),
                cancellationToken,
                msg => _logger.Warn("[Karaoke] {0}", msg));

            double scanSec = phaseSw.Elapsed.TotalSeconds;
            cancellationToken.ThrowIfCancellationRequested();

            phaseSw.Restart();
            runtime.GetIndexStore().ReplaceAllAndSave(tracks);
            double indexSec = phaseSw.Elapsed.TotalSeconds;
            progress?.Report(25);

            phaseSw.Restart();
            var mirrorSync = new KaraokeMirrorSync();
            var syncOptions = new MirrorSyncOptions
            {
                MirrorRootPath = mirrorPath,
                StreamBaseUrl = streamBaseUrl,
                StreamTokenSecret = options.StreamTokenSecret,
                LayoutMode = options.LayoutMode,
                IncludeKaraokeLabelInTitle = options.IncludeKaraokeLabelInTitle,
                IndexArtistsAsPeople = options.IndexArtistsAsPeople,
                WriteNfoFiles = true,
                GenerateVendorArtwork = options.GenerateVendorArtwork,
                ArtworkDirectory = Path.Combine(runtime.GetPluginDataDirectory(), "Artwork"),
                DefaultLanguage = options.DefaultLanguage
            };

            var (written, unchanged, removed) = mirrorSync.Sync(
                tracks,
                syncOptions,
                p => progress?.Report(25 + (p * 20.0)),
                cancellationToken,
                msg => _logger.Warn("[Karaoke] {0}", msg));

            double mirrorSec = phaseSw.Elapsed.TotalSeconds;
            progress?.Report(45);
            totalSw.Stop();

            long? karaokeLibraryId = FindKaraokeLibraryId(mirrorPath);
            bool libraryCreated = false;

            if (!karaokeLibraryId.HasValue && options.AutoCreateHomeVideosLibrary)
            {
                karaokeLibraryId = CreateHomeVideosLibrary(options.LibraryName, mirrorPath);
                libraryCreated = karaokeLibraryId.HasValue;
            }

            int zipCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.ZipCdgMp3);
            int looseCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.LooseCdgMp3);
            int videoCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.Video);

            _logger.Info(
                "[Karaoke] Sync complete in {9:0.00}s (Scan={10:0.00}s, Index={11:0.00}s, Mirror={12:0.00}s). Scanned={0}, Indexed={1} (ZipCDG={2}, LooseCDG={3}, Video={4}), Skipped={5}, MirrorWritten={6}, MirrorUnchanged={7}, OrphansRemoved={8}.",
                scannedFiles,
                tracks.Count,
                zipCount,
                looseCount,
                videoCount,
                skippedInvalid,
                written,
                unchanged,
                removed,
                totalSw.Elapsed.TotalSeconds,
                scanSec,
                indexSec,
                mirrorSec);

            if ((written > 0 || removed > 0 || libraryCreated) && karaokeLibraryId.HasValue)
            {
                _logger.Info(
                    "[Karaoke] Running targeted Emby metadata & artwork refresh for Karaoke library ID {0} only (waiting for full completion before reporting 100%).",
                    karaokeLibraryId.Value);

                var refreshOptions = new MetadataRefreshOptions(_fileSystem)
                {
                    Recursive = true,
                    EnableRemoteContentProbe = false,
                    EnableThumbnailImageExtraction = false,
                    EnableSubtitleDownloading = false,
                    MetadataRefreshMode = MetadataRefreshMode.Default,
                    ImageRefreshMode = MetadataRefreshMode.Default,
                    IsAutomated = true
                };

                var refreshSw = Stopwatch.StartNew();
                runtime.BeginPluginRefresh();
                try
                {
                    var embyProgress = new Progress<double>(p =>
                    {
                        double clamped = Math.Max(0.0, Math.Min(100.0, p));
                        progress?.Report(45.0 + (clamped * 0.50));
                    });

                    Folder karaokeFolder = _libraryManager.GetItemById(karaokeLibraryId.Value) as Folder;
                    if (karaokeFolder != null)
                    {
                        await karaokeFolder.ValidateChildren(embyProgress, cancellationToken, refreshOptions, recursive: true).ConfigureAwait(false);
                    }
                    else
                    {
                        _providerManager.QueueRefresh(karaokeLibraryId.Value, refreshOptions, RefreshPriority.Normal);
                    }

                    // Also await any residual queued local metadata/image refreshes so 100% truly means all titles & vendor cards are ready
                    var queueProgress = new Progress<double>(p =>
                    {
                        double clamped = Math.Max(0.0, Math.Min(100.0, p));
                        progress?.Report(95.0 + (clamped * 0.04));
                    });

                    await _providerManager.WaitForRefreshQueue(queueProgress, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    runtime.EndPluginRefresh();
                    refreshSw.Stop();
                    _logger.Info(
                        "[Karaoke] Emby Karaoke metadata & artwork refresh finished in {0:0.00}s.",
                        refreshSw.Elapsed.TotalSeconds);
                }
            }
            else if (written > 0 || removed > 0)
            {
                _logger.Warn("[Karaoke] Mirror updated ({0} written, {1} removed), but no Emby library is pointed at '{2}' yet. Create a Home Videos library pointing there or enable Auto-Create.", written, removed, mirrorPath);
            }

            progress?.Report(100);
        }

        private async Task<string> ResolveStreamBaseUrlAsync(KaraokePluginOptions options, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(options.StreamBaseUrl))
            {
                return options.StreamBaseUrl.Trim().TrimEnd('/');
            }

            try
            {
                string localApi = await _serverApplicationHost.GetLocalApiUrl(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(localApi))
                {
                    return localApi.Trim().TrimEnd('/');
                }
            }
            catch (Exception ex)
            {
                _logger.Warn("[Karaoke] Could not auto-detect server LAN API URL: {0}", ex.Message);
            }

            return $"http://127.0.0.1:{_serverApplicationHost.HttpPort}";
        }

        private long? FindKaraokeLibraryId(string mirrorPath)
        {
            string normalizedTarget = Path.GetFullPath(mirrorPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            List<VirtualFolderInfo> folders = _libraryManager.GetVirtualFolders();

            foreach (VirtualFolderInfo vf in folders)
            {
                if (vf.Locations == null)
                {
                    continue;
                }

                bool matches = vf.Locations.Any(loc =>
                    !string.IsNullOrWhiteSpace(loc) &&
                    Path.GetFullPath(loc).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase));

                if (matches && long.TryParse(vf.ItemId, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id))
                {
                    return id;
                }
            }

            return null;
        }

        private long? CreateHomeVideosLibrary(string libraryName, string mirrorPath)
        {
            string normalizedTarget = Path.GetFullPath(mirrorPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string name = string.IsNullOrWhiteSpace(libraryName) ? "Karaoke" : libraryName.Trim();

            var libraryOptions = new LibraryOptions
            {
                ContentType = CollectionType.HomeVideos.ToString(),
                PathInfos = new[] { new MediaPathInfo { Path = normalizedTarget } },
                EnablePhotos = false,
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                ExtractChapterImagesDuringLibraryScan = false,
                SaveLocalThumbnailSets = false,
                ThumbnailImagesIntervalSeconds = 0,
                AutoGenerateChapters = false,
                DownloadImagesInAdvance = false,
                EnableMarkerDetection = false,
                EnableMarkerDetectionDuringLibraryScan = false,
                MinResumeDurationSeconds = 86400,
                MinResumePct = 99,
                MaxResumePct = 100,
                SaveLocalMetadata = false,
                MetadataSavers = Array.Empty<string>(),
                TypeOptions = new[]
                {
                    new TypeOptions
                    {
                        Type = "Video",
                        MetadataFetchers = Array.Empty<string>(),
                        MetadataFetcherOrder = Array.Empty<string>(),
                        ImageFetchers = Array.Empty<string>(),
                        ImageFetcherOrder = Array.Empty<string>()
                    }
                }
            };

            _logger.Info("[Karaoke] Auto-creating Emby 'Home Videos' library '{0}' at '{1}' (thumbnails/screen grabber disabled).", name, normalizedTarget);
            CollectionFolder created = _libraryManager.AddVirtualFolder(name, libraryOptions, refreshLibrary: false);
            return created?.InternalId ?? FindKaraokeLibraryId(mirrorPath);
        }
    }
}

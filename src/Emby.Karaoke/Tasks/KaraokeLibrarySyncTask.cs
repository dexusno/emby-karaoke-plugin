using System;
using System.Collections.Generic;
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
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace Emby.Karaoke.Tasks
{
    public sealed class KaraokeLibrarySyncTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IServerApplicationHost _serverApplicationHost;
        private readonly ILogger _logger;

        public KaraokeLibrarySyncTask(
            ILibraryManager libraryManager,
            IServerApplicationHost serverApplicationHost,
            ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _serverApplicationHost = serverApplicationHost;
            _logger = logManager.GetLogger("Emby.Karaoke.Sync");
        }

        public string Name => "Sync Karaoke Library";

        public string Key => "EmbyKaraokeLibrarySync";

        public string Description =>
            "Scans your configured karaoke archive (zipped CDG+MP3, loose CDG+MP3, and video files), updates the lightweight Home Videos mirror (.strm + .nfo), and triggers an Emby library refresh when changes occur.";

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

            var scanner = new KaraokeArchiveScanner();
            var scanOptions = new KaraokeScanOptions
            {
                NormalizeLastNameFirst = options.NormalizeLastNameFirst,
                ValidateZipArchivesOnScan = options.ValidateZipArchivesOnScan,
                IncludeVideos = options.IncludeVideos,
                IncludeZipCdg = options.IncludeZipCdg,
                IncludeLooseCdg = options.IncludeLooseCdg
            };

            var (tracks, scannedFiles, skippedInvalid) = scanner.Scan(
                options.ArchivePath,
                scanOptions,
                p => progress?.Report(2 + (p * 43.0)),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            runtime.GetIndexStore().ReplaceAllAndSave(tracks);
            progress?.Report(50);

            var mirrorSync = new KaraokeMirrorSync();
            var syncOptions = new MirrorSyncOptions
            {
                MirrorRootPath = mirrorPath,
                StreamBaseUrl = streamBaseUrl,
                StreamTokenSecret = options.StreamTokenSecret,
                LayoutMode = options.LayoutMode,
                IncludeKaraokeLabelInTitle = options.IncludeKaraokeLabelInTitle,
                WriteNfoFiles = true
            };

            var (written, unchanged, removed) = mirrorSync.Sync(
                tracks,
                syncOptions,
                p => progress?.Report(50 + (p * 35.0)),
                cancellationToken);

            bool libraryCreated = false;
            if (options.AutoCreateHomeVideosLibrary)
            {
                libraryCreated = EnsureHomeVideosLibraryExists(options.LibraryName, mirrorPath);
            }

            int zipCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.ZipCdgMp3);
            int looseCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.LooseCdgMp3);
            int videoCount = tracks.Count(t => t.MediaKind == KaraokeMediaKind.Video);

            _logger.Info(
                "[Karaoke] Sync complete. Scanned={0}, Indexed={1} (ZipCDG={2}, LooseCDG={3}, Video={4}), Skipped={5}, MirrorWritten={6}, MirrorUnchanged={7}, OrphansRemoved={8}.",
                scannedFiles,
                tracks.Count,
                zipCount,
                looseCount,
                videoCount,
                skippedInvalid,
                written,
                unchanged,
                removed);

            if ((written > 0 || removed > 0) && !libraryCreated)
            {
                _logger.Info("[Karaoke] Triggering Emby library scan to pick up {0} written and {1} removed karaoke mirror entries.", written, removed);
                await _libraryManager.ValidateMediaLibrary(
                    new Progress<double>(p => progress?.Report(85 + (p * 0.15))),
                    cancellationToken).ConfigureAwait(false);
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

        private bool EnsureHomeVideosLibraryExists(string libraryName, string mirrorPath)
        {
            string normalizedTarget = Path.GetFullPath(mirrorPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            List<VirtualFolderInfo> folders = _libraryManager.GetVirtualFolders();

            bool alreadyConfigured = folders.Any(vf =>
                vf.Locations != null &&
                vf.Locations.Any(loc =>
                    !string.IsNullOrWhiteSpace(loc) &&
                    Path.GetFullPath(loc).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        .Equals(normalizedTarget, StringComparison.OrdinalIgnoreCase)));

            if (alreadyConfigured)
            {
                return false;
            }

            string name = string.IsNullOrWhiteSpace(libraryName) ? "Karaoke" : libraryName.Trim();
            var libraryOptions = new LibraryOptions
            {
                ContentType = CollectionType.HomeVideos.ToString(),
                PathInfos = new[] { new MediaPathInfo { Path = normalizedTarget } },
                EnablePhotos = false,
                EnableRealtimeMonitor = false,
                EnableChapterImageExtraction = false,
                EnableMarkerDetection = false,
                EnableMarkerDetectionDuringLibraryScan = false,
                SaveLocalMetadata = false,
                MetadataSavers = Array.Empty<string>()
            };

            _logger.Info("[Karaoke] Auto-creating Emby 'Home Videos' library '{0}' at '{1}'.", name, normalizedTarget);
            _libraryManager.AddVirtualFolder(name, libraryOptions, refreshLibrary: true);
            return true;
        }
    }
}

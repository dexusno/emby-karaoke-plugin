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
                NamingConvention = options.FilenameNamingConvention,
                CustomNamingPattern = options.CustomNamingPattern,
                NormalizeLastNameFirst = options.NormalizeLastNameFirst,
                ReplaceUnderscoresWithSpaces = options.ReplaceUnderscoresWithSpaces,
                FallbackToAutoDetect = options.FallbackToAutoDetect,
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
                CustomVendorsFilePath = Path.Combine(runtime.GetPluginDataDirectory(), "vendors.json"),
                DefaultLanguage = options.DefaultLanguage
            };

            var (written, unchanged, removed, trackMetadataByStrmPath) = mirrorSync.SyncWithMetadata(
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

            if (karaokeLibraryId.HasValue)
            {
                await RefreshAndReconcileEmbyLibraryAsync(
                    karaokeLibraryId.Value,
                    mirrorPath,
                    trackMetadataByStrmPath,
                    written > 0 || removed > 0 || libraryCreated,
                    runtime,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (written > 0 || removed > 0)
            {
                _logger.Warn("[Karaoke] Mirror updated ({0} written, {1} removed), but no Emby library is pointed at '{2}' yet. Create a Home Videos library pointing there or enable Auto-Create.", written, removed, mirrorPath);
            }

            progress?.Report(100);
        }

        private async Task RefreshAndReconcileEmbyLibraryAsync(
            long karaokeLibraryId,
            string mirrorPath,
            IReadOnlyDictionary<string, KaraokeTrackMetadata> expectedByStrmPath,
            bool mirrorChanged,
            KaraokeRuntime runtime,
            IProgress<double> progress,
            CancellationToken cancellationToken)
        {
            var refreshSw = Stopwatch.StartNew();
            runtime.BeginPluginRefresh();
            try
            {
                // If Emby was already running an earlier manual 'Scan Library Files' started BEFORE our mirror
                // finished writing new .strm/.nfo files, wait for it to finish first so our post-mirror discovery
                // never races against stale directory listings.
                if (_providerManager.IsProcessingRefreshQueue)
                {
                    _logger.Info("[Karaoke] Waiting for active Emby refresh queue to settle before post-mirror Karaoke sync...");
                    var settleProgress = new Progress<double>(p =>
                    {
                        double clamped = Math.Max(0.0, Math.Min(100.0, p));
                        progress?.Report(45.0 + (clamped * 0.15));
                    });
                    await _providerManager.WaitForRefreshQueue(settleProgress, cancellationToken).ConfigureAwait(false);
                }

                progress?.Report(60);

                BaseItem[] dbItems = QueryKaraokeVideoItems(karaokeLibraryId, cancellationToken);
                List<string> missingStrms = FindMissingStrmPaths(dbItems, expectedByStrmPath);
                bool needsDiscovery = mirrorChanged || missingStrms.Count > 0;

                if (needsDiscovery)
                {
                    _logger.Info(
                        "[Karaoke] Running targeted Emby discovery & artwork refresh for Karaoke library ID {0} (MirrorChanged={1}, MissingInDb={2})...",
                        karaokeLibraryId,
                        mirrorChanged,
                        missingStrms.Count);

                    Folder targetFolder = (_libraryManager.FindByPath(mirrorPath, isFolder: true) as Folder)
                        ?? (_libraryManager.GetItemById(karaokeLibraryId) as Folder);

                    var refreshOptions = CreateFastLocalRefreshOptions(MetadataRefreshMode.Default);
                    var embyProgress = new Progress<double>(p =>
                    {
                        double clamped = Math.Max(0.0, Math.Min(100.0, p));
                        progress?.Report(60.0 + (clamped * 0.12));
                    });

                    if (targetFolder != null)
                    {
                        await targetFolder.ValidateChildren(embyProgress, cancellationToken, refreshOptions, recursive: true).ConfigureAwait(false);
                    }
                    else
                    {
                        _providerManager.QueueRefresh(karaokeLibraryId, refreshOptions, RefreshPriority.Normal);
                    }

                    var queueProgress = new Progress<double>(p =>
                    {
                        double clamped = Math.Max(0.0, Math.Min(100.0, p));
                        progress?.Report(72.0 + (clamped * 0.04));
                    });
                    await _providerManager.WaitForRefreshQueue(queueProgress, cancellationToken).ConfigureAwait(false);
                    dbItems = QueryKaraokeVideoItems(karaokeLibraryId, cancellationToken);
                    missingStrms = FindMissingStrmPaths(dbItems, expectedByStrmPath);

                    // If any brand-new .strm files were still missed due to cached directory mtimes from an earlier
                    // concurrent scan, run one targeted refresh on only the affected folders (or mirror root for new folders).
                    if (missingStrms.Count > 0)
                    {
                        _logger.Info(
                            "[Karaoke] {0} new track(s) not yet registered in Emby DB after initial pass; running targeted folder discovery...",
                            missingStrms.Count);

                        bool hasUnindexedArtistFolder = false;
                        var foldersToRefresh = new HashSet<Folder>();

                        foreach (string missingPath in missingStrms)
                        {
                            string parentDir = Path.GetDirectoryName(missingPath);
                            if (string.IsNullOrWhiteSpace(parentDir))
                            {
                                continue;
                            }

                            if (_libraryManager.FindByPath(parentDir, isFolder: true) is Folder artistFolder)
                            {
                                foldersToRefresh.Add(artistFolder);
                            }
                            else
                            {
                                hasUnindexedArtistFolder = true;
                            }
                        }

                        var targetedRefresh = CreateFastLocalRefreshOptions(MetadataRefreshMode.FullRefresh);
                        var noopProgress = new Progress<double>(_ => { });

                        if (hasUnindexedArtistFolder && targetFolder != null)
                        {
                            await targetFolder.ValidateChildren(noopProgress, cancellationToken, targetedRefresh, recursive: true).ConfigureAwait(false);
                        }
                        else
                        {
                            foreach (Folder folder in foldersToRefresh)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                await folder.ValidateChildren(noopProgress, cancellationToken, targetedRefresh, recursive: false).ConfigureAwait(false);
                            }
                        }

                        await _providerManager.WaitForRefreshQueue(noopProgress, cancellationToken).ConfigureAwait(false);
                        dbItems = QueryKaraokeVideoItems(karaokeLibraryId, cancellationToken);
                        missingStrms = FindMissingStrmPaths(dbItems, expectedByStrmPath);
                    }
                }

                progress?.Report(76);

                // Direct batched Emby DB metadata reconciliation:
                // Unlocks legacy lockdata=true items and writes exact Genres (incl. Language), Tags, Studios (Vendor),
                // Titles, SortNames, Overview, and Taglines straight into library.db so updates appear immediately
                // across all clients without requiring a full library wipe or slow NFO re-scrape.
                var metaSw = Stopwatch.StartNew();
                var (updatedCount, unlockedCount) = ReconcileItemMetadataInBatches(
                    dbItems,
                    expectedByStrmPath,
                    p => progress?.Report(76.0 + (p * 23.0)),
                    cancellationToken);
                metaSw.Stop();

                _logger.Info(
                    "[Karaoke] Emby Karaoke metadata & artwork sync complete in {0:0.00}s (MetadataReconcile={1:0.00}s). DBTracks={2}/{3}, Updated={4} (Unlocked={5}), MissingInDb={6}.",
                    refreshSw.Elapsed.TotalSeconds,
                    metaSw.Elapsed.TotalSeconds,
                    dbItems.Length,
                    expectedByStrmPath.Count,
                    updatedCount,
                    unlockedCount,
                    missingStrms.Count);
            }
            finally
            {
                runtime.EndPluginRefresh();
                refreshSw.Stop();
            }
        }

        private MetadataRefreshOptions CreateFastLocalRefreshOptions(MetadataRefreshMode metadataMode)
        {
            return new MetadataRefreshOptions(_fileSystem)
            {
                Recursive = true,
                EnableRemoteContentProbe = false,
                EnableThumbnailImageExtraction = false,
                EnableSubtitleDownloading = false,
                MetadataRefreshMode = metadataMode,
                ImageRefreshMode = MetadataRefreshMode.Default,
                IsAutomated = true
            };
        }

        private BaseItem[] QueryKaraokeVideoItems(long karaokeLibraryId, CancellationToken cancellationToken)
        {
            return _libraryManager.GetItemList(
                new InternalItemsQuery
                {
                    AncestorIds = new[] { karaokeLibraryId },
                    Recursive = true,
                    IncludeItemTypes = new[] { "Video" }
                },
                cancellationToken) ?? Array.Empty<BaseItem>();
        }

        private static List<string> FindMissingStrmPaths(
            BaseItem[] dbItems,
            IReadOnlyDictionary<string, KaraokeTrackMetadata> expectedByStrmPath)
        {
            bool isCaseSensitiveFs = Path.DirectorySeparatorChar == '/';
            StringComparer comparer = isCaseSensitiveFs ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var present = new HashSet<string>(comparer);

            for (int i = 0; i < dbItems.Length; i++)
            {
                string path = dbItems[i]?.Path;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    present.Add(path);
                }
            }

            var missing = new List<string>();
            foreach (string expectedPath in expectedByStrmPath.Keys)
            {
                if (!present.Contains(expectedPath))
                {
                    missing.Add(expectedPath);
                }
            }

            return missing;
        }

        private (int Updated, int Unlocked) ReconcileItemMetadataInBatches(
            BaseItem[] dbItems,
            IReadOnlyDictionary<string, KaraokeTrackMetadata> expectedByStrmPath,
            Action<double> progressCallback,
            CancellationToken cancellationToken)
        {
            var dirtyItems = new List<BaseItem>();
            int unlockedCount = 0;

            // Optional case-insensitive fallback lookup in case Emby normalized path casing
            Dictionary<string, KaraokeTrackMetadata> caseInsensitiveLookup = null;

            for (int i = 0; i < dbItems.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                BaseItem item = dbItems[i];
                if (item == null || string.IsNullOrWhiteSpace(item.Path))
                {
                    continue;
                }

                if (!expectedByStrmPath.TryGetValue(item.Path, out KaraokeTrackMetadata expected))
                {
                    if (caseInsensitiveLookup == null)
                    {
                        caseInsensitiveLookup = new Dictionary<string, KaraokeTrackMetadata>(StringComparer.OrdinalIgnoreCase);
                        foreach (var kvp in expectedByStrmPath)
                        {
                            if (!caseInsensitiveLookup.ContainsKey(kvp.Key))
                            {
                                caseInsensitiveLookup[kvp.Key] = kvp.Value;
                            }
                        }
                    }

                    if (!caseInsensitiveLookup.TryGetValue(item.Path, out expected))
                    {
                        continue;
                    }
                }

                item.EnsureTaggedItemsLoaded();

                string[] expectedStudios = string.IsNullOrWhiteSpace(expected.Studio)
                    ? Array.Empty<string>()
                    : new[] { expected.Studio };

                bool wasLocked = item.IsLocked || (item.LockedFields != null && item.LockedFields.Length > 0);
                bool needsUpdate = wasLocked
                    || !string.Equals(item.Name ?? string.Empty, expected.Title ?? string.Empty, StringComparison.Ordinal)
                    || !string.Equals(item.SortName ?? string.Empty, expected.SortTitle ?? string.Empty, StringComparison.Ordinal)
                    || !string.Equals(item.Overview ?? string.Empty, expected.Overview ?? string.Empty, StringComparison.Ordinal)
                    || !string.Equals(item.Tagline ?? string.Empty, expected.Tagline ?? string.Empty, StringComparison.Ordinal)
                    || !SetEqualsIgnoreCase(item.Genres, expected.Genres)
                    || !SetEqualsIgnoreCase(item.Tags, expected.Tags)
                    || !SetEqualsIgnoreCase(item.Studios, expectedStudios);

                if (!needsUpdate)
                {
                    continue;
                }

                if (wasLocked)
                {
                    unlockedCount++;
                }

                item.IsLocked = false;
                item.LockedFields = Array.Empty<MetadataFields>();
                item.Name = expected.Title;
                item.SortName = expected.SortTitle;
                item.Overview = expected.Overview;
                item.Tagline = expected.Tagline;
                item.SetGenres(expected.Genres);
                item.SetTags(expected.Tags);
                item.SetStudios(expectedStudios);

                dirtyItems.Add(item);
            }

            if (dirtyItems.Count == 0)
            {
                progressCallback?.Invoke(1.0);
                return (0, 0);
            }

            const int batchSize = 500;
            int updatedCount = 0;

            for (int offset = 0; offset < dirtyItems.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(batchSize, dirtyItems.Count - offset);
                var batch = dirtyItems.GetRange(offset, count);

                try
                {
                    _libraryManager.UpdateItems(
                        batch,
                        parent: null,
                        ItemUpdateType.MetadataEdit,
                        setDateLastSaved: true,
                        saveMetadata: false,
                        metadataRefreshOptions: null,
                        cancellationToken);
                    updatedCount += batch.Count;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception batchEx)
                {
                    _logger.Warn("[Karaoke] Batch metadata update failed for {0} items ({1}); retrying individually.", batch.Count, batchEx.Message);
                    foreach (BaseItem single in batch)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            _libraryManager.UpdateItem(single, single.Parent, ItemUpdateType.MetadataEdit);
                            updatedCount++;
                        }
                        catch (Exception itemEx)
                        {
                            _logger.Warn("[Karaoke] Failed to update metadata for '{0}': {1}", single.Path, itemEx.Message);
                        }
                    }
                }

                progressCallback?.Invoke((double)(offset + count) / dirtyItems.Count);
            }

            return (updatedCount, unlockedCount);
        }

        private static bool SetEqualsIgnoreCase(string[] current, string[] expected)
        {
            int curLen = current?.Length ?? 0;
            int expLen = expected?.Length ?? 0;

            if (curLen == 0 && expLen == 0)
            {
                return true;
            }

            if (curLen != expLen)
            {
                return false;
            }

            var set = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            if (set.Count != expLen)
            {
                return false;
            }

            for (int i = 0; i < expLen; i++)
            {
                if (!set.Contains(expected[i]))
                {
                    return false;
                }
            }

            return true;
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

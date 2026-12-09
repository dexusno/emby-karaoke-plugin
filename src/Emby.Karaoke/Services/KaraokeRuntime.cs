using System;
using System.IO;
using System.Linq;
using System.Threading;
using Emby.Karaoke.Configuration;
using Emby.Karaoke.Core.Indexing;
using Emby.Karaoke.Core.Transcoding;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;

namespace Emby.Karaoke.Services
{
    public sealed class KaraokeRuntime : IServerEntryPoint
    {
        private readonly IApplicationPaths _appPaths;
        private readonly IFfmpegManager _ffmpegManager;
        private readonly IUserDataManager _userDataManager;
        private readonly ILogger _logger;
        private readonly object _initLock = new object();

        private KaraokeIndexStore _indexStore;
        private KaraokeTranscodeManager _transcodeManager;
        private bool _userDataHooked;

        public KaraokeRuntime(
            IApplicationPaths appPaths,
            IFfmpegManager ffmpegManager,
            IUserDataManager userDataManager,
            ILogManager logManager)
        {
            _appPaths = appPaths;
            _ffmpegManager = ffmpegManager;
            _userDataManager = userDataManager;
            _logger = logManager.GetLogger("Emby.Karaoke");
            Current = this;
        }

        public static KaraokeRuntime Current { get; private set; }

        public FfmpegCapabilitiesInfo ResolvedFfmpeg => FfmpegResolver.ResolveBestFfmpeg(
            Plugin.Instance?.GetCurrentOptions().FfmpegPathOverride,
            _ffmpegManager?.FfmpegConfiguration?.EncoderPath,
            msg => _logger.Warn("[Karaoke] {0}", msg));

        public string ResolvedFfmpegPath => ResolvedFfmpeg.ExecutablePath;

        public bool HasCdgFfmpegSupport => ResolvedFfmpeg.SupportsCdgDemuxer;

        public bool HasNvencSupport => ResolvedFfmpeg.SupportsNvenc;

        public string GetPluginDataDirectory()
        {
            string baseDir = Plugin.Instance?.DataFolderPath;
            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = Path.Combine(_appPaths.PluginConfigurationsPath, "Emby.Karaoke");
            }

            Directory.CreateDirectory(baseDir);
            return baseDir;
        }

        public string GetEffectiveMirrorPath(KaraokePluginOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options?.MirrorLibraryPath))
            {
                return options.MirrorLibraryPath.Trim();
            }

            return Path.Combine(GetPluginDataDirectory(), "Library");
        }

        public string GetEffectiveCachePath(KaraokePluginOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options?.CacheDirectory))
            {
                return options.CacheDirectory.Trim();
            }

            return Path.Combine(_appPaths.CachePath, "karaoke-transcode");
        }

        public KaraokeIndexStore GetIndexStore()
        {
            EnsureInitialized();
            return _indexStore;
        }

        public KaraokeTranscodeManager GetTranscodeManager()
        {
            EnsureInitialized();
            return _transcodeManager;
        }

        public void Run()
        {
            EnsureInitialized();

            if (!_userDataHooked && _userDataManager != null)
            {
                _userDataManager.UserDataSaved += OnUserDataSaved;
                _userDataHooked = true;
            }

            FfmpegCapabilitiesInfo caps = ResolvedFfmpeg;
            _logger.Info(
                "[Karaoke] Started v{0}. Indexed tracks: {1}. FFmpeg: '{2}' (CDG mode: {3}, NVENC GPU: {4}).",
                KaraokePluginOptions.PluginVersionString,
                _indexStore.Count,
                caps.ExecutablePath,
                caps.SupportsCdgDemuxer ? "native ffmpeg cdg demuxer" : "built-in pure C# CD+G decoder -> Emby FFmpeg pipe",
                caps.SupportsNvenc ? "available" : "cpu low-priority x264");
        }

        private void OnUserDataSaved(object sender, UserDataSaveEventArgs e)
        {
            try
            {
                if (e?.Item == null || e.User == null || e.UserData == null)
                {
                    return;
                }

                if (e.SaveReason == UserDataSaveReason.UpdateHideFromResume)
                {
                    return;
                }

                if (e.UserData.PlaybackPositionTicks <= 0 && e.UserData.HideFromResume)
                {
                    return;
                }

                KaraokePluginOptions opts = Plugin.Instance?.GetCurrentOptions();
                if (opts != null && !opts.HideFromContinueWatching)
                {
                    return;
                }

                if (!IsKaraokeItem(e.Item, opts))
                {
                    return;
                }

                e.UserData.PlaybackPositionTicks = 0;
                e.UserData.HideFromResume = true;
                _userDataManager.SaveUserData(
                    e.User,
                    e.Item,
                    e.UserData,
                    UserDataSaveReason.UpdateHideFromResume,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Warn("[Karaoke] Could not clear resume state for '{0}': {1}", e?.Item?.Name, ex.Message);
            }
        }

        private bool IsKaraokeItem(BaseItem item, KaraokePluginOptions opts)
        {
            if (item == null)
            {
                return false;
            }

            if (item.ProviderIds != null &&
                item.ProviderIds.Keys.Any(k => string.Equals(k, "karaokeid", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (item.Tags != null &&
                item.Tags.Any(t => string.Equals(t, "Karaoke", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(item.Path))
            {
                string mirrorRoot = GetEffectiveMirrorPath(opts);
                if (!string.IsNullOrWhiteSpace(mirrorRoot))
                {
                    string normalizedMirror = mirrorRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
                    if (item.Path.StartsWith(normalizedMirror, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void EnsureInitialized()
        {
            if (_indexStore != null && _transcodeManager != null)
            {
                return;
            }

            lock (_initLock)
            {
                if (_indexStore == null)
                {
                    string indexFile = Path.Combine(GetPluginDataDirectory(), "karaoke-index.json");
                    _indexStore = new KaraokeIndexStore(indexFile);
                    try
                    {
                        _indexStore.Load();
                    }
                    catch (Exception ex)
                    {
                        _logger.ErrorException("[Karaoke] Failed to load existing index at '{0}'.", ex, indexFile);
                    }
                }

                if (_transcodeManager == null)
                {
                    _transcodeManager = new KaraokeTranscodeManager(
                        BuildTranscodeOptions,
                        msg => _logger.Info("[Karaoke] {0}", msg),
                        msg => _logger.Error("[Karaoke] {0}", msg));
                }
            }
        }

        private TranscodeOptions BuildTranscodeOptions()
        {
            KaraokePluginOptions opts = Plugin.Instance?.GetCurrentOptions() ?? new KaraokePluginOptions();
            FfmpegCapabilitiesInfo caps = ResolvedFfmpeg;
            return new TranscodeOptions
            {
                FfmpegExecutablePath = caps.ExecutablePath,
                FfmpegSupportsCdgDemuxer = caps.SupportsCdgDemuxer,
                PreferHardwareGpuEncoding = opts.PreferHardwareGpuEncoding,
                FfmpegSupportsNvenc = caps.SupportsNvenc,
                CacheDirectory = GetEffectiveCachePath(opts),
                MaxCacheSizeMegabytes = opts.MaxCacheSizeMegabytes,
                MaxConcurrentEncodes = opts.MaxConcurrentEncodes,
                MaxThreadsPerEncode = opts.MaxThreadsPerEncode,
                OutputWidth = opts.OutputWidth,
                OutputHeight = opts.OutputHeight,
                FrameRate = opts.FrameRate,
                AudioBitrateKbps = opts.AudioBitrateKbps,
                VideoPreset = opts.VideoPreset,
                CdgSyncOffsetSeconds = opts.CdgSyncOffsetSeconds
            };
        }

        public void Dispose()
        {
            if (_userDataHooked && _userDataManager != null)
            {
                _userDataManager.UserDataSaved -= OnUserDataSaved;
                _userDataHooked = false;
            }

            _transcodeManager?.Dispose();
            if (ReferenceEquals(Current, this))
            {
                Current = null;
            }
        }
    }
}

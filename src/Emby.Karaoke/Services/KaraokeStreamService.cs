using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Configuration;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Security;
using Emby.Karaoke.Core.Transcoding;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Net;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;

namespace Emby.Karaoke.Services
{
    public sealed class KaraokeStreamService : IService, IRequiresRequest
    {
        private static readonly Regex TrackIdRegex = new Regex("^[a-f0-9]{16,64}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IHttpResultFactory _httpResultFactory;
        private readonly ILogger _logger;

        public KaraokeStreamService(IHttpResultFactory httpResultFactory, ILogManager logManager)
        {
            _httpResultFactory = httpResultFactory;
            _logger = logManager.GetLogger("Emby.Karaoke.Stream");
        }

        public IRequest Request { get; set; }

        public Task<object> Get(GetKaraokeStream request)
        {
            return ServeStreamAsync(request, isHeadRequest: false);
        }

        public Task<object> Head(GetKaraokeStream request)
        {
            return ServeStreamAsync(request, isHeadRequest: true);
        }

        public KaraokeStatusResponse Get(GetKaraokeStatus request)
        {
            KaraokeRuntime runtime = KaraokeRuntime.Current;
            KaraokePluginOptions opts = Plugin.Instance?.GetCurrentOptions() ?? new KaraokePluginOptions();

            return new KaraokeStatusResponse
            {
                IndexedTracks = runtime?.GetIndexStore().Count ?? 0,
                ArchivePath = opts.ArchivePath,
                MirrorLibraryPath = runtime?.GetEffectiveMirrorPath(opts) ?? opts.MirrorLibraryPath,
                CacheDirectory = runtime?.GetEffectiveCachePath(opts) ?? opts.CacheDirectory,
                ResolvedFfmpegPath = runtime?.ResolvedFfmpegPath ?? string.Empty,
                FfmpegSupportsCdg = runtime?.HasCdgFfmpegSupport ?? false,
                CdgDecodeMode = (runtime?.HasCdgFfmpegSupport ?? false) ? "ffmpeg-native" : "builtin-csharp-decoder",
                FfmpegSupportsNvenc = runtime?.HasNvencSupport ?? false,
                TranscodeExecutionsSinceStartup = runtime?.GetTranscodeManager().TranscodeExecutions ?? 0
            };
        }

        private async Task<object> ServeStreamAsync(GetKaraokeStream request, bool isHeadRequest)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.TrackId) || !TrackIdRegex.IsMatch(request.TrackId))
            {
                throw new ResourceNotFoundException("Invalid karaoke track identifier.");
            }

            KaraokeRuntime runtime = KaraokeRuntime.Current
                ?? throw new ResourceNotFoundException("Emby Karaoke runtime is not initialized.");

            KaraokePluginOptions options = Plugin.Instance?.GetCurrentOptions()
                ?? throw new ResourceNotFoundException("Emby Karaoke plugin options unavailable.");

            if (!StreamTokenService.ValidateToken(options.StreamTokenSecret, request.TrackId, request.Token))
            {
                _logger.Warn("[Karaoke] Rejected stream request with invalid token for TrackId '{0}' from {1}.", request.TrackId, Request?.RemoteIp);
                throw new SecurityException("Invalid karaoke stream token.");
            }

            if (!runtime.GetIndexStore().TryGetTrack(request.TrackId, out KaraokeTrack track))
            {
                throw new ResourceNotFoundException($"Karaoke track '{request.TrackId}' was not found in the index.");
            }

            if (isHeadRequest)
            {
                string cachedPath = runtime.GetTranscodeManager().TryGetCachedMp4Path(track);
                if (!string.IsNullOrEmpty(cachedPath))
                {
                    return await _httpResultFactory.GetStaticFileResult(Request, new StaticFileResultOptions
                    {
                        Path = cachedPath,
                        ContentType = "video/mp4",
                        SupportsRangeRequests = true,
                        FileShare = FileShareMode.Read,
                        IsHeadRequest = true
                    }).ConfigureAwait(false);
                }

                // Never trigger an FFmpeg transcode on a probe/HEAD check for an uncached track.
                return _httpResultFactory.GetResult(Request, ReadOnlyMemory<byte>.Empty, "video/mp4", null);
            }

            KaraokeStreamHandle handle = await runtime.GetTranscodeManager()
                .OpenStreamOrCacheAsync(track, CancellationToken.None)
                .ConfigureAwait(false);

            if (handle.IsCachedFile)
            {
                var fileOptions = new StaticFileResultOptions
                {
                    Path = handle.CachedFilePath,
                    ContentType = "video/mp4",
                    SupportsRangeRequests = true,
                    FileShare = FileShareMode.Read,
                    IsHeadRequest = false
                };

                return await _httpResultFactory.GetStaticFileResult(Request, fileOptions).ConfigureAwait(false);
            }

            return _httpResultFactory.GetResult(Request, handle.ProgressiveStream, "video/mp4", null);
        }
    }
}

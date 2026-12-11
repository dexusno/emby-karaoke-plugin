using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Scanning;

namespace Emby.Karaoke.Core.Transcoding
{
    public sealed class KaraokeStreamHandle
    {
        public string CachedFilePath { get; set; }
        public Stream ProgressiveStream { get; set; }
        public bool IsCachedFile => !string.IsNullOrEmpty(CachedFilePath);
    }

    public sealed class KaraokeTranscodeManager : IDisposable
    {
        private const int MinimumReadyBytesForStreamStart = 24 * 1024;

        private readonly Func<TranscodeOptions> _optionsProvider;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logError;

        private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlight =
            new ConcurrentDictionary<string, Lazy<Task<string>>>(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, ProgressiveTranscodeSession> _liveSessions =
            new ConcurrentDictionary<string, ProgressiveTranscodeSession>(StringComparer.OrdinalIgnoreCase);

        private readonly object _evictionLock = new object();
        private SemaphoreSlim _concurrencyGate;
        private int _configuredConcurrency;
        private volatile bool _nvencFailedOnce;
        private bool _disposed;

        public KaraokeTranscodeManager(
            Func<TranscodeOptions> optionsProvider,
            Action<string> logInfo = null,
            Action<string> logError = null)
        {
            _optionsProvider = optionsProvider ?? throw new ArgumentNullException(nameof(optionsProvider));
            _logInfo = logInfo;
            _logError = logError;

            int initial = Math.Max(1, _optionsProvider().MaxConcurrentEncodes);
            _configuredConcurrency = initial;
            _concurrencyGate = new SemaphoreSlim(initial, initial);
        }

        public int TranscodeExecutions { get; private set; }

        public string TryGetCachedMp4Path(KaraokeTrack track)
        {
            if (track == null)
            {
                return null;
            }

            if (track.MediaKind == KaraokeMediaKind.Video)
            {
                return File.Exists(track.SourcePath) ? track.SourcePath : null;
            }

            TranscodeOptions options = _optionsProvider();
            if (string.IsNullOrWhiteSpace(options.CacheDirectory))
            {
                return null;
            }

            string cachePath = GetCacheFilePath(options, track);
            if (IsCacheValid(cachePath, track.LastWriteUtcTicks))
            {
                TouchLruTimestamp(cachePath);
                return cachePath;
            }

            return null;
        }

        /// <summary>
        /// Opens either an instant cached MP4 file path (8ms Direct Play + full seeking)
        /// or a live progressive fragmented MP4 stream that begins playing within ~1 second
        /// while finishing in the background into the shared LRU disk cache.
        /// </summary>
        public async Task<KaraokeStreamHandle> OpenStreamOrCacheAsync(KaraokeTrack track, CancellationToken cancellationToken = default)
        {
            if (track == null)
            {
                throw new ArgumentNullException(nameof(track));
            }

            if (track.MediaKind == KaraokeMediaKind.Video)
            {
                if (!File.Exists(track.SourcePath))
                {
                    throw new FileNotFoundException("Karaoke video file not found.", track.SourcePath);
                }

                return new KaraokeStreamHandle { CachedFilePath = track.SourcePath };
            }

            TranscodeOptions options = _optionsProvider();
            if (string.IsNullOrWhiteSpace(options.CacheDirectory))
            {
                throw new InvalidOperationException("Transcode CacheDirectory must be configured.");
            }

            Directory.CreateDirectory(options.CacheDirectory);
            string finalCachePath = GetCacheFilePath(options, track);

            if (IsCacheValid(finalCachePath, track.LastWriteUtcTicks))
            {
                TouchLruTimestamp(finalCachePath);
                return new KaraokeStreamHandle { CachedFilePath = finalCachePath };
            }

            ProgressiveTranscodeSession session = GetOrStartLiveSession(track, options, finalCachePath);

            // Wait just until FFmpeg writes the ftyp/moov + first media fragment (~0.5-1.5s)
            var sw = Stopwatch.StartNew();
            int timeoutMs = Math.Max(30, options.TimeoutSeconds) * 1000;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(session.LiveFilePath))
                {
                    try
                    {
                        var fi = new FileInfo(session.LiveFilePath);
                        if (fi.Length >= MinimumReadyBytesForStreamStart || (session.IsCompleted && fi.Length > 1024))
                        {
                            if (session.TryAddReader())
                            {
                                return new KaraokeStreamHandle
                                {
                                    ProgressiveStream = new ProgressiveFileStream(session, readerAlreadyAcquired: true)
                                };
                            }
                        }
                    }
                    catch
                    {
                        // Retry briefly or fall through to completed final cache file
                    }
                }

                if (session.IsCompleted)
                {
                    if (session.FailureException != null)
                    {
                        throw new InvalidOperationException("Karaoke transcode failed.", session.FailureException);
                    }

                    if (File.Exists(finalCachePath))
                    {
                        return new KaraokeStreamHandle { CachedFilePath = finalCachePath };
                    }

                    throw new InvalidOperationException($"Karaoke transcode completed without producing output for '{track.TrackId}'.");
                }

                if (sw.ElapsedMilliseconds > timeoutMs)
                {
                    throw new TimeoutException($"Timed out waiting for karaoke live stream startup for '{track.TrackId}'.");
                }

                await session.WaitForUpdateAsync(40, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<string> GetOrTranscodeMp4Async(KaraokeTrack track, CancellationToken cancellationToken = default)
        {
            if (track == null)
            {
                throw new ArgumentNullException(nameof(track));
            }

            if (track.MediaKind == KaraokeMediaKind.Video)
            {
                if (!File.Exists(track.SourcePath))
                {
                    throw new FileNotFoundException("Karaoke video file not found.", track.SourcePath);
                }

                return track.SourcePath;
            }

            TranscodeOptions options = _optionsProvider();
            if (string.IsNullOrWhiteSpace(options.CacheDirectory))
            {
                throw new InvalidOperationException("Transcode CacheDirectory must be configured.");
            }

            Directory.CreateDirectory(options.CacheDirectory);
            string cachePath = GetCacheFilePath(options, track);

            if (IsCacheValid(cachePath, track.LastWriteUtcTicks))
            {
                TouchLruTimestamp(cachePath);
                return cachePath;
            }

            string inFlightKey = cachePath;
            var lazyTask = _inFlight.GetOrAdd(
                inFlightKey,
                _ => new Lazy<Task<string>>(
                    () => ExecuteDedupedTranscodeAsync(track, options, cachePath, inFlightKey),
                    LazyThreadSafetyMode.ExecutionAndPublication));

            Task<string> encodeTask = lazyTask.Value;
            if (!cancellationToken.CanBeCanceled)
            {
                return await encodeTask.ConfigureAwait(false);
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(s => ((TaskCompletionSource<bool>)s).TrySetResult(true), tcs))
            {
                Task completed = await Task.WhenAny(encodeTask, tcs.Task).ConfigureAwait(false);
                if (completed != encodeTask)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return await encodeTask.ConfigureAwait(false);
            }
        }

        public static string GetCacheFilePath(TranscodeOptions options, KaraokeTrack track)
        {
            string profile = options.ComputeProfileFingerprint();
            return Path.Combine(options.CacheDirectory, $"{track.TrackId}_{profile}.mp4");
        }

        public int EvictCacheIfNeeded(TranscodeOptions options = null)
        {
            options ??= _optionsProvider();
            long maxBytes = Math.Max(64L, options.MaxCacheSizeMegabytes) * 1024L * 1024L;
            return EvictCacheToByteLimit(options.CacheDirectory, maxBytes);
        }

        public int EvictCacheToByteLimit(string cacheDirectory, long maxBytes)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            {
                return 0;
            }

            int deletedCount = 0;

            lock (_evictionLock)
            {
                var mp4Files = new DirectoryInfo(cacheDirectory)
                    .EnumerateFiles("*.mp4", SearchOption.TopDirectoryOnly)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToList();

                long totalBytes = mp4Files.Sum(f => f.Length);
                if (totalBytes <= maxBytes)
                {
                    return 0;
                }

                foreach (FileInfo file in mp4Files)
                {
                    if (totalBytes <= maxBytes)
                    {
                        break;
                    }

                    try
                    {
                        long len = file.Length;
                        file.Delete();
                        totalBytes -= len;
                        deletedCount++;
                    }
                    catch
                    {
                        // File is likely currently being streamed to a client; skip it
                    }
                }
            }

            return deletedCount;
        }

        private ProgressiveTranscodeSession GetOrStartLiveSession(KaraokeTrack track, TranscodeOptions options, string finalCachePath)
        {
            bool createdByUs = false;
            ProgressiveTranscodeSession session = _liveSessions.GetOrAdd(finalCachePath, _ =>
            {
                createdByUs = true;
                string liveDir = Path.Combine(options.CacheDirectory, ".live");
                Directory.CreateDirectory(liveDir);
                string liveFile = Path.Combine(liveDir, $"{track.TrackId}_{Guid.NewGuid():N}.mp4");
                return new ProgressiveTranscodeSession(liveFile, finalCachePath);
            });

            if (createdByUs)
            {
                _ = Task.Run(() => RunProgressiveSessionAsync(track, options, session));
            }

            return session;
        }

        private async Task RunProgressiveSessionAsync(KaraokeTrack track, TranscodeOptions options, ProgressiveTranscodeSession session)
        {
            SemaphoreSlim gate = GetOrUpdateSemaphore(options.MaxConcurrentEncodes);
            await gate.WaitAsync().ConfigureAwait(false);

            string workDir = Path.Combine(options.CacheDirectory, ".work", $"{track.TrackId}_{Guid.NewGuid():N}");
            bool promoted = false;

            try
            {
                Directory.CreateDirectory(workDir);

                string cdgPath;
                string audioPath;
                if (track.MediaKind == KaraokeMediaKind.ZipCdgMp3)
                {
                    (cdgPath, audioPath) = ExtractCdgAndAudioFromZip(track.SourcePath, workDir);
                }
                else
                {
                    cdgPath = track.SourcePath;
                    audioPath = track.CompanionAudioPath;
                    if (!File.Exists(cdgPath) || !File.Exists(audioPath))
                    {
                        throw new FileNotFoundException("Loose CDG or companion audio file not found.", cdgPath);
                    }
                }

                bool useBuiltInCdgDecoder = !options.FfmpegSupportsCdgDemuxer;
                bool tryNvenc = options.PreferHardwareGpuEncoding && options.FfmpegSupportsNvenc && !_nvencFailedOnce;

                var sw = Stopwatch.StartNew();
                _logInfo?.Invoke($"Starting progressive karaoke stream for '{track.Artist} - {track.Title}' ({track.TrackId}), threads={options.MaxThreadsPerEncode}, res={options.OutputWidth}x{options.OutputHeight}@{options.FrameRate}fps, cdgMode={(useBuiltInCdgDecoder ? "C#-pipe" : "ffmpeg-native")}");

                if (tryNvenc)
                {
                    try
                    {
                        await EncodeOnceAsync(cdgPath, audioPath, session.LiveFilePath, options, useBuiltInCdgDecoder, useNvenc: true, fragmentedLive: true).ConfigureAwait(false);
                    }
                    catch (Exception gpuEx)
                    {
                        _nvencFailedOnce = true;
                        _logInfo?.Invoke($"GPU h264_nvenc unavailable ({gpuEx.Message}); switching to CPU x264 (-threads {options.MaxThreadsPerEncode}).");
                        await EncodeOnceAsync(cdgPath, audioPath, session.LiveFilePath, options, useBuiltInCdgDecoder, useNvenc: false, fragmentedLive: true).ConfigureAwait(false);
                    }
                }
                else
                {
                    await EncodeOnceAsync(cdgPath, audioPath, session.LiveFilePath, options, useBuiltInCdgDecoder, useNvenc: false, fragmentedLive: true).ConfigureAwait(false);
                }

                sw.Stop();
                var outInfo = new FileInfo(session.LiveFilePath);
                if (!outInfo.Exists || outInfo.Length < 1024)
                {
                    throw new InvalidOperationException($"FFmpeg produced no valid MP4 output for '{track.TrackId}'.");
                }

                // Promote live file into final LRU cache cleanly (copy first if readers hold handles on Windows, or atomic move on Linux!)
                PromoteLiveFileToCache(session.LiveFilePath, session.FinalCachePath);
                promoted = true;

                TranscodeExecutions++;
                _logInfo?.Invoke($"Completed progressive karaoke cache for '{track.Artist} - {track.Title}' in {sw.Elapsed.TotalSeconds:0.00}s ({outInfo.Length / (1024.0 * 1024.0):0.00} MB).");
                EvictCacheIfNeeded(options);

                session.OnLastReaderClosed = () =>
                {
                    try { if (File.Exists(session.LiveFilePath)) File.Delete(session.LiveFilePath); } catch { }
                };

                session.MarkCompleted(null);
            }
            catch (Exception ex)
            {
                _logError?.Invoke($"Progressive karaoke transcode failed for '{track.TrackId}': {ex.Message}");
                session.OnLastReaderClosed = () =>
                {
                    try { if (File.Exists(session.LiveFilePath)) File.Delete(session.LiveFilePath); } catch { }
                };
                session.MarkCompleted(ex);
            }
            finally
            {
                _liveSessions.TryRemove(session.FinalCachePath, out _);
                gate.Release();

                if (!promoted && session.ActiveReaders == 0)
                {
                    try { if (File.Exists(session.LiveFilePath)) File.Delete(session.LiveFilePath); } catch { }
                }

                try
                {
                    if (Directory.Exists(workDir))
                    {
                        Directory.Delete(workDir, recursive: true);
                    }
                }
                catch { }
            }
        }

        private static void PromoteLiveFileToCache(string liveFilePath, string finalCachePath)
        {
            string tempStaged = finalCachePath + $".{Guid.NewGuid():N}.tmp";
            File.Copy(liveFilePath, tempStaged, overwrite: true);
            try
            {
                if (File.Exists(finalCachePath))
                {
                    File.Delete(finalCachePath);
                }

                File.Move(tempStaged, finalCachePath);
            }
            catch
            {
                try { if (File.Exists(tempStaged)) File.Delete(tempStaged); } catch { }
                if (!File.Exists(finalCachePath))
                {
                    throw;
                }
            }
        }

        private async Task<string> ExecuteDedupedTranscodeAsync(
            KaraokeTrack track,
            TranscodeOptions options,
            string finalCachePath,
            string inFlightKey)
        {
            SemaphoreSlim gate = GetOrUpdateSemaphore(options.MaxConcurrentEncodes);
            await gate.WaitAsync().ConfigureAwait(false);

            string workDir = Path.Combine(options.CacheDirectory, ".work", $"{track.TrackId}_{Guid.NewGuid():N}");
            try
            {
                if (IsCacheValid(finalCachePath, track.LastWriteUtcTicks))
                {
                    TouchLruTimestamp(finalCachePath);
                    return finalCachePath;
                }

                Directory.CreateDirectory(workDir);

                string cdgPath;
                string audioPath;

                if (track.MediaKind == KaraokeMediaKind.ZipCdgMp3)
                {
                    (cdgPath, audioPath) = ExtractCdgAndAudioFromZip(track.SourcePath, workDir);
                }
                else
                {
                    cdgPath = track.SourcePath;
                    audioPath = track.CompanionAudioPath;
                    if (!File.Exists(cdgPath) || !File.Exists(audioPath))
                    {
                        throw new FileNotFoundException("Loose CDG or companion audio file not found.", cdgPath);
                    }
                }

                string tempOutputMp4 = Path.Combine(workDir, "output.mp4");
                bool useBuiltInCdgDecoder = !options.FfmpegSupportsCdgDemuxer;
                bool tryNvenc = options.PreferHardwareGpuEncoding && options.FfmpegSupportsNvenc && !_nvencFailedOnce;

                var sw = Stopwatch.StartNew();

                if (tryNvenc)
                {
                    try
                    {
                        _logInfo?.Invoke($"Transcoding '{track.Artist} - {track.Title}' ({track.TrackId}) with GPU (h264_nvenc), cdgMode={(useBuiltInCdgDecoder ? "C#-pipe" : "ffmpeg-native")}");
                        await EncodeOnceAsync(cdgPath, audioPath, tempOutputMp4, options, useBuiltInCdgDecoder, useNvenc: true, fragmentedLive: false).ConfigureAwait(false);
                    }
                    catch (Exception gpuEx)
                    {
                        _nvencFailedOnce = true;
                        _logInfo?.Invoke($"GPU h264_nvenc unavailable for CDG encode ({gpuEx.Message}); falling back cleanly to low-priority CPU x264 (-threads {Math.Max(1, options.MaxThreadsPerEncode)}).");
                        await EncodeOnceAsync(cdgPath, audioPath, tempOutputMp4, options, useBuiltInCdgDecoder, useNvenc: false, fragmentedLive: false).ConfigureAwait(false);
                    }
                }
                else
                {
                    _logInfo?.Invoke($"Transcoding '{track.Artist} - {track.Title}' ({track.TrackId}) with low-priority x264 (-threads {Math.Max(1, options.MaxThreadsPerEncode)}), cdgMode={(useBuiltInCdgDecoder ? "C#-pipe" : "ffmpeg-native")}");
                    await EncodeOnceAsync(cdgPath, audioPath, tempOutputMp4, options, useBuiltInCdgDecoder, useNvenc: false, fragmentedLive: false).ConfigureAwait(false);
                }

                sw.Stop();
                var outInfo = new FileInfo(tempOutputMp4);
                if (!outInfo.Exists || outInfo.Length < 1024)
                {
                    throw new InvalidOperationException($"FFmpeg completed without producing a valid MP4 output for track '{track.TrackId}'.");
                }

                string tempStaged = finalCachePath + $".{Guid.NewGuid():N}.tmp";
                File.Move(tempOutputMp4, tempStaged);
                try
                {
                    if (File.Exists(finalCachePath))
                    {
                        File.Delete(finalCachePath);
                    }

                    File.Move(tempStaged, finalCachePath);
                }
                catch
                {
                    try { if (File.Exists(tempStaged)) File.Delete(tempStaged); } catch { }
                    if (!File.Exists(finalCachePath))
                    {
                        throw;
                    }
                }

                TranscodeExecutions++;
                _logInfo?.Invoke($"Transcoded '{track.Artist} - {track.Title}' in {sw.Elapsed.TotalSeconds:0.00}s ({outInfo.Length / (1024.0 * 1024.0):0.00} MB).");

                EvictCacheIfNeeded(options);
                return finalCachePath;
            }
            catch (Exception ex)
            {
                _logError?.Invoke($"Failed to transcode karaoke track '{track.TrackId}' ({track.SourcePath}): {ex.Message}");
                throw;
            }
            finally
            {
                _inFlight.TryRemove(inFlightKey, out _);
                gate.Release();
                try
                {
                    if (Directory.Exists(workDir))
                    {
                        Directory.Delete(workDir, recursive: true);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup
                }
            }
        }

        private static async Task EncodeOnceAsync(
            string cdgPath,
            string audioPath,
            string outputMp4Path,
            TranscodeOptions options,
            bool useBuiltInCdgDecoder,
            bool useNvenc,
            bool fragmentedLive)
        {
            if (useBuiltInCdgDecoder)
            {
                string args = BuildFfmpegPipeArguments(audioPath, outputMp4Path, options, useNvenc, fragmentedLive);
                await RunFfmpegWithCdgPipeAsync(options.FfmpegExecutablePath, args, cdgPath, options.FrameRate, options.TimeoutSeconds).ConfigureAwait(false);
            }
            else
            {
                string args = BuildFfmpegArguments(cdgPath, audioPath, outputMp4Path, options, useNvenc, fragmentedLive);
                await RunFfmpegAsync(options.FfmpegExecutablePath, args, options.TimeoutSeconds).ConfigureAwait(false);
            }
        }

        public static bool CanStreamCopyAudioIntoMp4(string audioPath)
        {
            if (string.IsNullOrWhiteSpace(audioPath))
            {
                return false;
            }

            string ext = Path.GetExtension(audioPath);
            return ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".aac", StringComparison.OrdinalIgnoreCase);
        }

        public static string BuildFfmpegArguments(string cdgPath, string audioPath, string outputMp4Path, TranscodeOptions options, bool useNvenc = false, bool fragmentedLive = false)
        {
            var sb = new StringBuilder();
            int threads = Math.Max(1, Math.Min(32, options.MaxThreadsPerEncode));
            sb.AppendFormat(CultureInfo.InvariantCulture, "-y -hide_banner -loglevel error -threads {0} ", threads);

            if (Math.Abs(options.CdgSyncOffsetSeconds) > 0.001)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-itsoffset {0:0.###} ", options.CdgSyncOffsetSeconds);
            }

            sb.AppendFormat(CultureInfo.InvariantCulture, "-i \"{0}\" -i \"{1}\" ", cdgPath, audioPath);
            AppendVideoAndAudioOutputArgs(sb, audioPath, outputMp4Path, options, useNvenc, fragmentedLive);
            return sb.ToString();
        }

        public static string BuildFfmpegPipeArguments(string audioPath, string outputMp4Path, TranscodeOptions options, bool useNvenc = false, bool fragmentedLive = false)
        {
            var sb = new StringBuilder();
            int threads = Math.Max(1, Math.Min(32, options.MaxThreadsPerEncode));
            int fps = Math.Max(10, Math.Min(60, options.FrameRate));

            sb.AppendFormat(CultureInfo.InvariantCulture, "-y -hide_banner -loglevel error -threads {0} ", threads);

            if (Math.Abs(options.CdgSyncOffsetSeconds) > 0.001)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-itsoffset {0:0.###} ", options.CdgSyncOffsetSeconds);
            }

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-f rawvideo -pix_fmt rgb24 -s {0}x{1} -r {2} -i pipe:0 -i \"{3}\" ",
                CdgDecoder.Width,
                CdgDecoder.Height,
                fps,
                audioPath);

            AppendVideoAndAudioOutputArgs(sb, audioPath, outputMp4Path, options, useNvenc, fragmentedLive);
            return sb.ToString();
        }

        private static void AppendVideoAndAudioOutputArgs(StringBuilder sb, string audioPath, string outputMp4Path, TranscodeOptions options, bool useNvenc, bool fragmentedLive)
        {
            int width = Math.Max(300, options.OutputWidth);
            int height = Math.Max(216, options.OutputHeight);
            int fps = Math.Max(10, Math.Min(60, options.FrameRate));
            int crf = Math.Max(14, Math.Min(35, options.Crf));
            int audioKbps = Math.Max(96, Math.Min(320, options.AudioBitrateKbps));
            string preset = string.IsNullOrWhiteSpace(options.VideoPreset) ? "ultrafast" : options.VideoPreset.Trim();

            sb.AppendFormat(CultureInfo.InvariantCulture, "-vf \"scale={0}:{1}:flags=neighbor\" -r {2} ", width, height, fps);

            if (fragmentedLive)
            {
                // Keyframe every 1s so fragmented MP4 writes the first playable fragment immediately (<0.5s)
                sb.AppendFormat(CultureInfo.InvariantCulture, "-g {0} ", fps);
            }
            else
            {
                // Keyframe every 2s so TV remote Fast-Forward, Rewind, and timeline scrubbing snap instantaneously
                sb.AppendFormat(CultureInfo.InvariantCulture, "-g {0} -keyint_min {1} ", fps * 2, fps);
            }

            if (useNvenc)
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "-c:v h264_nvenc -preset p1 -cq {0} -pix_fmt yuv420p ",
                    crf);
            }
            else if (fragmentedLive)
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "-c:v libx264 -preset {0} -tune zerolatency -crf {1} -pix_fmt yuv420p ",
                    preset,
                    crf);
            }
            else
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    "-c:v libx264 -preset {0} -tune stillimage -crf {1} -pix_fmt yuv420p ",
                    preset,
                    crf);
            }

            string audioArgs = CanStreamCopyAudioIntoMp4(audioPath)
                ? "-c:a copy"
                : string.Format(CultureInfo.InvariantCulture, "-c:a aac -b:a {0}k", audioKbps);

            string movFlags = fragmentedLive
                ? "-movflags +frag_keyframe+empty_moov+default_base_moof -frag_duration 500000"
                : "-movflags +faststart";

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0} {1} -shortest \"{2}\"",
                audioArgs,
                movFlags,
                outputMp4Path);
        }

        private static (string CdgPath, string AudioPath) ExtractCdgAndAudioFromZip(string zipPath, string workDir)
        {
            if (!File.Exists(zipPath))
            {
                throw new FileNotFoundException("Karaoke zip archive not found.", zipPath);
            }

            string cdgPath = null;
            string audioPath = null;

            using var archive = ZipFile.OpenRead(zipPath);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.Length <= 0 || string.IsNullOrWhiteSpace(entry.Name))
                {
                    continue;
                }

                string ext = Path.GetExtension(entry.Name);
                if (cdgPath == null && ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                {
                    cdgPath = Path.Combine(workDir, "track.cdg");
                    entry.ExtractToFile(cdgPath, overwrite: true);
                }
                else if (audioPath == null && KaraokeArchiveScanner.SupportedCompanionAudioExtensions.Any(e => ext.Equals(e, StringComparison.OrdinalIgnoreCase)))
                {
                    audioPath = Path.Combine(workDir, "track" + ext.ToLowerInvariant());
                    entry.ExtractToFile(audioPath, overwrite: true);
                }

                if (cdgPath != null && audioPath != null)
                {
                    break;
                }
            }

            if (cdgPath == null || audioPath == null)
            {
                throw new InvalidDataException($"Zip archive '{Path.GetFileName(zipPath)}' does not contain both a .cdg and audio file.");
            }

            return (cdgPath, audioPath);
        }

        private static async Task RunFfmpegAsync(string ffmpegPath, string arguments, int timeoutSeconds)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            FfmpegResolver.ApplyEmbyFfmpegEnvironment(psi, ffmpegPath);

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                throw new InvalidOperationException($"Unable to start FFmpeg process at '{ffmpegPath}'.");
            }

            TryLowerProcessPriority(proc);

            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();

            var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, __) => exitTcs.TrySetResult(true);

            if (proc.HasExited)
            {
                exitTcs.TrySetResult(true);
            }

            int timeoutMs = Math.Max(30, timeoutSeconds) * 1000;
            Task completed = await Task.WhenAny(exitTcs.Task, Task.Delay(timeoutMs)).ConfigureAwait(false);

            if (completed != exitTcs.Task)
            {
                try { proc.Kill(); } catch { }
                throw new TimeoutException($"FFmpeg transcode timed out after {timeoutSeconds} seconds.");
            }

            string stderr = await stderrTask.ConfigureAwait(false);
            await stdoutTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? $"exit code {proc.ExitCode}" : stderr.Trim();
                throw new InvalidOperationException($"FFmpeg failed ({proc.ExitCode}): {detail}");
            }
        }

        private static async Task RunFfmpegWithCdgPipeAsync(
            string ffmpegPath,
            string arguments,
            string cdgPath,
            int targetFps,
            int timeoutSeconds)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            FfmpegResolver.ApplyEmbyFfmpegEnvironment(psi, ffmpegPath);

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                throw new InvalidOperationException($"Unable to start FFmpeg process at '{ffmpegPath}'.");
            }

            TryLowerProcessPriority(proc);

            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();

            var exitTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            proc.EnableRaisingEvents = true;
            proc.Exited += (_, __) => exitTcs.TrySetResult(true);

            if (proc.HasExited)
            {
                exitTcs.TrySetResult(true);
            }

            using var cts = new CancellationTokenSource(Math.Max(30, timeoutSeconds) * 1000);
            try
            {
                var decoder = new CdgDecoder();
                using (var cdgStream = new FileStream(cdgPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    try
                    {
                        await decoder.DecodeToRawRgb24StreamAsync(cdgStream, proc.StandardInput.BaseStream, targetFps, cts.Token).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                        // FFmpeg may close stdin early due to -shortest
                    }
                }

                try { proc.StandardInput.Close(); } catch { }

                Task completed = await Task.WhenAny(exitTcs.Task, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
                if (completed != exitTcs.Task)
                {
                    try { proc.Kill(); } catch { }
                    throw new TimeoutException($"FFmpeg CDG-pipe transcode timed out after {timeoutSeconds} seconds.");
                }
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(); } catch { }
                throw new TimeoutException($"FFmpeg CDG-pipe transcode timed out after {timeoutSeconds} seconds.");
            }

            string stderr = await stderrTask.ConfigureAwait(false);
            await stdoutTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? $"exit code {proc.ExitCode}" : stderr.Trim();
                throw new InvalidOperationException($"FFmpeg failed ({proc.ExitCode}): {detail}");
            }
        }

        private static void TryLowerProcessPriority(Process proc)
        {
            try
            {
                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch
            {
                // Non-fatal if OS/container disallows priority change
            }
        }

        private static bool IsCacheValid(string cachePath, long sourceLastWriteUtcTicks)
        {
            if (!File.Exists(cachePath))
            {
                return false;
            }

            try
            {
                var info = new FileInfo(cachePath);
                return info.Length > 1024 && info.LastWriteTimeUtc.Ticks >= sourceLastWriteUtcTicks;
            }
            catch
            {
                return false;
            }
        }

        private static void TouchLruTimestamp(string cachePath)
        {
            try
            {
                File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow);
            }
            catch
            {
                // Ignore if locked by concurrent readers
            }
        }

        private SemaphoreSlim GetOrUpdateSemaphore(int desiredConcurrency)
        {
            int normalized = Math.Max(1, Math.Min(16, desiredConcurrency));
            if (normalized != _configuredConcurrency)
            {
                lock (_evictionLock)
                {
                    if (normalized != _configuredConcurrency)
                    {
                        _configuredConcurrency = normalized;
                        _concurrencyGate = new SemaphoreSlim(normalized, normalized);
                    }
                }
            }

            return _concurrencyGate;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _concurrencyGate?.Dispose();
        }
    }
}

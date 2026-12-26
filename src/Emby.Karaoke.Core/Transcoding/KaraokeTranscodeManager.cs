using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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
                        _logInfo?.Invoke($"GPU h264_nvenc unavailable for CDG encode ({gpuEx.Message}); falling back cleanly to parallel C# YUV420P x264 (-threads {Math.Max(1, options.MaxThreadsPerEncode)}).");
                        await EncodeFastSeekableCpuAsync(cdgPath, audioPath, tempOutputMp4, workDir, options, track).ConfigureAwait(false);
                    }
                }
                else
                {
                    await EncodeFastSeekableCpuAsync(cdgPath, audioPath, tempOutputMp4, workDir, options, track).ConfigureAwait(false);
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

        public static (int WorkerCount, int ThreadsPerWorker) ComputeParallelEncodeLayout(
            int totalFrames,
            int fps,
            int maxThreadsPerEncode,
            int processorCount)
        {
            int safeFps = Math.Max(10, Math.Min(60, fps));
            int threadBudget = Math.Max(1, Math.Min(32, maxThreadsPerEncode));
            int minChunkFrames = Math.Max(safeFps * 12, 120);

            if (totalFrames < minChunkFrames * 2 || processorCount < 4 || threadBudget < 4)
            {
                return (1, threadBudget);
            }

            int maxByThreads = Math.Max(1, threadBudget / 2);
            int maxByFrames = Math.Max(1, totalFrames / minChunkFrames);
            int workers = Math.Max(1, Math.Min(8, Math.Min(maxByThreads, maxByFrames)));
            int threadsPerWorker = Math.Max(1, threadBudget / workers);
            return (workers, threadsPerWorker);
        }

        private async Task EncodeFastSeekableCpuAsync(
            string cdgPath,
            string audioPath,
            string outputMp4Path,
            string workDir,
            TranscodeOptions options,
            KaraokeTrack track)
        {
            byte[] cdgBytes = File.ReadAllBytes(cdgPath);
            int fps = Math.Max(10, Math.Min(60, options.FrameRate));
            int totalFrames = CdgDecoder.ComputeTotalFrames(cdgBytes.Length, fps);
            if (totalFrames <= 0)
            {
                bool useBuiltIn = !options.FfmpegSupportsCdgDemuxer;
                await EncodeOnceAsync(cdgPath, audioPath, outputMp4Path, options, useBuiltIn, useNvenc: false, fragmentedLive: false).ConfigureAwait(false);
                return;
            }

            int width = Math.Max(300, options.OutputWidth);
            int height = Math.Max(216, options.OutputHeight);
            int crf = Math.Max(14, Math.Min(35, options.Crf));
            string preset = string.IsNullOrWhiteSpace(options.VideoPreset) ? "ultrafast" : options.VideoPreset.Trim();

            // Render exact 600x432 (2x) or 300x216 (1x) planar YUV420P directly in C# to eliminate
            // FFmpeg's 300fps cdg demuxer & pal8->yuv420p swscale bottleneck entirely.
            bool scale2xInCSharp = (width == CdgDecoder.Width * 2 && height == CdgDecoder.Height * 2);
            int pipeW = scale2xInCSharp ? CdgDecoder.Width * 2 : CdgDecoder.Width;
            int pipeH = scale2xInCSharp ? CdgDecoder.Height * 2 : CdgDecoder.Height;
            bool needsFfmpegScale = (pipeW != width || pipeH != height);

            var (workerCount, threadsPerWorker) = ComputeParallelEncodeLayout(
                totalFrames,
                fps,
                options.MaxThreadsPerEncode,
                Environment.ProcessorCount);

            bool lowerPriority = (workerCount * threadsPerWorker) > Math.Max(2, Environment.ProcessorCount / 2);

            _logInfo?.Invoke(
                $"Transcoding '{track.Artist} - {track.Title}' ({track.TrackId}) with fast C# YUV420P x264 ({workerCount}x{threadsPerWorker}t, {width}x{height}@{fps}fps, csharpScale={(scale2xInCSharp ? "2x" : "1x")})");

            if (workerCount <= 1)
            {
                string singleArgs = BuildFastYuvSinglePassArguments(
                    pipeW,
                    pipeH,
                    width,
                    height,
                    needsFfmpegScale,
                    fps,
                    crf,
                    preset,
                    threadsPerWorker,
                    audioPath,
                    outputMp4Path,
                    options);

                var decoder = new CdgDecoder();
                await RunFfmpegWithYuvRangeAsync(
                    options.FfmpegExecutablePath,
                    singleArgs,
                    decoder,
                    cdgBytes,
                    startFrame: 0,
                    frameCount: totalFrames,
                    fps,
                    scale2xInCSharp,
                    options.TimeoutSeconds,
                    lowerPriority).ConfigureAwait(false);
                return;
            }

            CdgDecoder.ParallelChunkPlan[] plans = CdgDecoder.BuildParallelChunkPlans(cdgBytes, fps, workerCount);
            if (plans.Length <= 1)
            {
                string singleArgs = BuildFastYuvSinglePassArguments(
                    pipeW,
                    pipeH,
                    width,
                    height,
                    needsFfmpegScale,
                    fps,
                    crf,
                    preset,
                    Math.Max(1, Math.Min(32, options.MaxThreadsPerEncode)),
                    audioPath,
                    outputMp4Path,
                    options);

                var decoder = new CdgDecoder();
                await RunFfmpegWithYuvRangeAsync(
                    options.FfmpegExecutablePath,
                    singleArgs,
                    decoder,
                    cdgBytes,
                    startFrame: 0,
                    frameCount: totalFrames,
                    fps,
                    scale2xInCSharp,
                    options.TimeoutSeconds,
                    lowerPriority).ConfigureAwait(false);
                return;
            }

            string[] chunkPaths = new string[plans.Length];
            Task[] workerTasks = new Task[plans.Length];

            for (int i = 0; i < plans.Length; i++)
            {
                CdgDecoder.ParallelChunkPlan plan = plans[i];
                string chunkH264Path = Path.Combine(workDir, $"chunk_{i:D2}.h264");
                chunkPaths[i] = chunkH264Path;

                string chunkArgs = BuildFastYuvChunkArguments(
                    pipeW,
                    pipeH,
                    width,
                    height,
                    needsFfmpegScale,
                    fps,
                    crf,
                    preset,
                    threadsPerWorker,
                    chunkH264Path);

                workerTasks[i] = RunFfmpegWithYuvRangeAsync(
                    options.FfmpegExecutablePath,
                    chunkArgs,
                    plan.InitialState,
                    cdgBytes,
                    plan.StartFrame,
                    plan.FrameCount,
                    fps,
                    scale2xInCSharp,
                    options.TimeoutSeconds,
                    lowerPriority);
            }

            await Task.WhenAll(workerTasks).ConfigureAwait(false);

            // Concatenate GOP-aligned Annex-B H.264 streams sequentially (exact frame order, zero B-frame drift)
            string combinedH264 = Path.Combine(workDir, "combined.h264");
            using (var outStream = new FileStream(combinedH264, FileMode.Create, FileAccess.Write, FileShare.None, 262144))
            {
                byte[] copyBuf = new byte[262144];
                for (int i = 0; i < chunkPaths.Length; i++)
                {
                    using var inStream = new FileStream(chunkPaths[i], FileMode.Open, FileAccess.Read, FileShare.Read, 262144);
                    int read;
                    while ((read = inStream.Read(copyBuf, 0, copyBuf.Length)) > 0)
                    {
                        outStream.Write(copyBuf, 0, read);
                    }
                }
            }

            // Instant zero-reencode mux into seekable +faststart MP4 with bit-identical audio passthrough
            string muxArgs = BuildFastMuxArguments(combinedH264, audioPath, outputMp4Path, fps, options);
            await RunFfmpegAsync(options.FfmpegExecutablePath, muxArgs, options.TimeoutSeconds, lowerPriority: false).ConfigureAwait(false);
        }

        private static string BuildFastYuvSinglePassArguments(
            int pipeW,
            int pipeH,
            int outW,
            int outH,
            bool needsScale,
            int fps,
            int crf,
            string preset,
            int threads,
            string audioPath,
            string outputMp4Path,
            TranscodeOptions options)
        {
            var sb = new StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture, "-y -hide_banner -loglevel error -threads {0} ", threads);

            if (Math.Abs(options.CdgSyncOffsetSeconds) > 0.001)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-itsoffset {0:0.###} ", options.CdgSyncOffsetSeconds);
            }

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-f rawvideo -pix_fmt yuv420p -s {0}x{1} -r {2} -i pipe:0 -i \"{3}\" ",
                pipeW,
                pipeH,
                fps,
                audioPath);

            if (needsScale)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-vf \"scale={0}:{1}:flags=neighbor\" ", outW, outH);
            }

            int audioKbps = Math.Max(96, Math.Min(320, options.AudioBitrateKbps));
            string audioArgs = CanStreamCopyAudioIntoMp4(audioPath)
                ? "-c:a copy"
                : string.Format(CultureInfo.InvariantCulture, "-c:a aac -b:a {0}k", audioKbps);

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-g {0} -keyint_min {1} -bf 0 -c:v libx264 -preset {2} -crf {3} -pix_fmt yuv420p {4} -movflags +faststart -shortest \"{5}\"",
                fps * 2,
                fps,
                preset,
                crf,
                audioArgs,
                outputMp4Path);

            return sb.ToString();
        }

        private static string BuildFastYuvChunkArguments(
            int pipeW,
            int pipeH,
            int outW,
            int outH,
            bool needsScale,
            int fps,
            int crf,
            string preset,
            int threads,
            string chunkH264Path)
        {
            var sb = new StringBuilder();
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-y -hide_banner -loglevel error -threads {0} -f rawvideo -pix_fmt yuv420p -s {1}x{2} -r {3} -i pipe:0 ",
                threads,
                pipeW,
                pipeH,
                fps);

            if (needsScale)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-vf \"scale={0}:{1}:flags=neighbor\" ", outW, outH);
            }

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-g {0} -keyint_min {1} -bf 0 -c:v libx264 -preset {2} -crf {3} -pix_fmt yuv420p -f h264 \"{4}\"",
                fps * 2,
                fps,
                preset,
                crf,
                chunkH264Path);

            return sb.ToString();
        }

        private static string BuildFastMuxArguments(
            string combinedH264Path,
            string audioPath,
            string outputMp4Path,
            int fps,
            TranscodeOptions options)
        {
            var sb = new StringBuilder();
            sb.Append("-y -hide_banner -loglevel error ");

            if (Math.Abs(options.CdgSyncOffsetSeconds) > 0.001)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-itsoffset {0:0.###} ", options.CdgSyncOffsetSeconds);
            }

            int audioKbps = Math.Max(96, Math.Min(320, options.AudioBitrateKbps));
            string audioArgs = CanStreamCopyAudioIntoMp4(audioPath)
                ? "-c:a copy"
                : string.Format(CultureInfo.InvariantCulture, "-c:a aac -b:a {0}k", audioKbps);

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-r {0} -i \"{1}\" -i \"{2}\" -c:v copy {3} -movflags +faststart -shortest \"{4}\"",
                fps,
                combinedH264Path,
                audioPath,
                audioArgs,
                outputMp4Path);

            return sb.ToString();
        }

        private static async Task RunFfmpegWithYuvRangeAsync(
            string ffmpegPath,
            string arguments,
            CdgDecoder decoder,
            byte[] cdgBytes,
            int startFrame,
            int frameCount,
            int targetFps,
            bool scale2x,
            int timeoutSeconds,
            bool lowerPriority)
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

            if (lowerPriority)
            {
                TryLowerProcessPriority(proc);
            }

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
                await Task.Run(() =>
                {
                    try
                    {
                        using var buffered = new BufferedStream(proc.StandardInput.BaseStream, 262144);
                        decoder.WriteYuv420pRangeToStream(
                            cdgBytes,
                            startFrame,
                            frameCount,
                            targetFps,
                            scale2x,
                            buffered,
                            cts.Token);
                    }
                    catch (IOException)
                    {
                        // FFmpeg may close stdin early due to -shortest
                    }
                }, cts.Token).ConfigureAwait(false);

                try { proc.StandardInput.Close(); } catch { }

                Task completed = await Task.WhenAny(exitTcs.Task, Task.Delay(Timeout.Infinite, cts.Token)).ConfigureAwait(false);
                if (completed != exitTcs.Task)
                {
                    try { proc.Kill(); } catch { }
                    throw new TimeoutException($"FFmpeg parallel CDG transcode timed out after {timeoutSeconds} seconds.");
                }
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(); } catch { }
                throw new TimeoutException($"FFmpeg parallel CDG transcode timed out after {timeoutSeconds} seconds.");
            }

            string stderr = await stderrTask.ConfigureAwait(false);
            await stdoutTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                string detail = string.IsNullOrWhiteSpace(stderr) ? $"exit code {proc.ExitCode}" : stderr.Trim();
                throw new InvalidOperationException($"FFmpeg failed ({proc.ExitCode}): {detail}");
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

            // Drop redundant 300fps CDG frames BEFORE scaling & swscale conversion for a 2.5-3x native speedup
            sb.AppendFormat(CultureInfo.InvariantCulture, "-vf \"fps={2},scale={0}:{1}:flags=neighbor\" ", width, height, fps);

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
                    "-c:v libx264 -preset {0} -bf 0 -crf {1} -pix_fmt yuv420p ",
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

        public static (string CdgPath, string AudioPath) ExtractCdgAndAudioFromZip(string zipPath, string workDir)
        {
            if (!File.Exists(zipPath))
            {
                throw new FileNotFoundException("Karaoke zip archive not found.", zipPath);
            }

            using var archive = ZipFile.OpenRead(zipPath);
            var validEntries = new List<(ZipArchiveEntry Entry, string Dir, int Depth, string Stem, string Ext, int Index)>();
            int index = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (entry.Length <= 0 || string.IsNullOrWhiteSpace(entry.Name))
                {
                    index++;
                    continue;
                }

                string normalized = (entry.FullName ?? entry.Name).Replace('\\', '/').TrimStart('/');
                if (IsMacOsMetadataEntry(normalized, entry.Name))
                {
                    index++;
                    continue;
                }

                int lastSlash = normalized.LastIndexOf('/');
                string dir = lastSlash >= 0 ? normalized.Substring(0, lastSlash) : string.Empty;
                int depth = 0;
                for (int i = 0; i < normalized.Length; i++)
                {
                    if (normalized[i] == '/')
                    {
                        depth++;
                    }
                }

                string ext = Path.GetExtension(entry.Name);
                string stem = Path.GetFileNameWithoutExtension(entry.Name);
                validEntries.Add((entry, dir, depth, stem, ext, index));
                index++;
            }

            var cdgCandidate = validEntries
                .Where(x => x.Ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.Depth)
                .ThenBy(x => x.Index)
                .FirstOrDefault();

            if (cdgCandidate.Entry == null)
            {
                throw new InvalidDataException($"Zip archive '{Path.GetFileName(zipPath)}' does not contain both a .cdg and audio file.");
            }

            var audioCandidate = validEntries
                .Where(x => KaraokeArchiveScanner.SupportedCompanionAudioExtensions.Any(e => x.Ext.Equals(e, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(x => ScoreCompanionAudioEntry(x.Dir, x.Stem, cdgCandidate.Dir, cdgCandidate.Stem))
                .ThenBy(x => x.Depth)
                .ThenBy(x => x.Index)
                .FirstOrDefault();

            if (audioCandidate.Entry == null)
            {
                throw new InvalidDataException($"Zip archive '{Path.GetFileName(zipPath)}' does not contain both a .cdg and audio file.");
            }

            string cdgPath = Path.Combine(workDir, "track.cdg");
            cdgCandidate.Entry.ExtractToFile(cdgPath, overwrite: true);

            string audioPath = Path.Combine(workDir, "track" + audioCandidate.Ext.ToLowerInvariant());
            audioCandidate.Entry.ExtractToFile(audioPath, overwrite: true);

            return (cdgPath, audioPath);
        }

        private static bool IsMacOsMetadataEntry(string normalizedFullName, string entryName)
        {
            return entryName.StartsWith("._", StringComparison.Ordinal)
                || normalizedFullName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
                || normalizedFullName.IndexOf("/__MACOSX/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static int ScoreCompanionAudioEntry(string audioDir, string audioStem, string cdgDir, string cdgStem)
        {
            bool sameDir = string.Equals(audioDir, cdgDir, StringComparison.OrdinalIgnoreCase);
            bool sameStem = string.Equals(audioStem, cdgStem, StringComparison.OrdinalIgnoreCase);
            if (sameDir && sameStem)
            {
                return 0;
            }

            if (sameStem)
            {
                return 1;
            }

            if (sameDir)
            {
                return 2;
            }

            bool isStemSubdir = audioDir.Equals("stems", StringComparison.OrdinalIgnoreCase)
                || audioDir.StartsWith("stems/", StringComparison.OrdinalIgnoreCase)
                || audioDir.IndexOf("/stems/", StringComparison.OrdinalIgnoreCase) >= 0;
            return isStemSubdir ? 4 : 3;
        }

        private static async Task RunFfmpegAsync(string ffmpegPath, string arguments, int timeoutSeconds, bool lowerPriority = true)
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

            if (lowerPriority)
            {
                TryLowerProcessPriority(proc);
            }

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

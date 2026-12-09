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
    public sealed class KaraokeTranscodeManager : IDisposable
    {
        private readonly Func<TranscodeOptions> _optionsProvider;
        private readonly Action<string> _logInfo;
        private readonly Action<string> _logError;

        private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _inFlight =
            new ConcurrentDictionary<string, Lazy<Task<string>>>(StringComparer.OrdinalIgnoreCase);

        private readonly object _evictionLock = new object();
        private SemaphoreSlim _concurrencyGate;
        private int _configuredConcurrency;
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

            // Allow caller's cancellation token to cancel waiting without killing an in-flight shared encode needed by other users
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
                // Double-check cache after acquiring semaphore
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
                string ffmpegArgs = BuildFfmpegArguments(cdgPath, audioPath, tempOutputMp4, options);

                _logInfo?.Invoke($"Transcoding karaoke track '{track.Artist} - {track.Title}' ({track.TrackId}) via '{options.FfmpegExecutablePath}'");
                var sw = Stopwatch.StartNew();

                await RunFfmpegAsync(options.FfmpegExecutablePath, ffmpegArgs, options.TimeoutSeconds).ConfigureAwait(false);

                sw.Stop();
                var outInfo = new FileInfo(tempOutputMp4);
                if (!outInfo.Exists || outInfo.Length < 1024)
                {
                    throw new InvalidOperationException($"FFmpeg completed without producing a valid MP4 output for track '{track.TrackId}'.");
                }

                // Atomic replace into shared cache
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

        public static string BuildFfmpegArguments(string cdgPath, string audioPath, string outputMp4Path, TranscodeOptions options)
        {
            var sb = new StringBuilder();
            sb.Append("-y -hide_banner -loglevel error ");

            if (Math.Abs(options.CdgSyncOffsetSeconds) > 0.001)
            {
                sb.AppendFormat(CultureInfo.InvariantCulture, "-itsoffset {0:0.###} ", options.CdgSyncOffsetSeconds);
            }

            sb.AppendFormat(CultureInfo.InvariantCulture, "-i \"{0}\" -i \"{1}\" ", cdgPath, audioPath);

            int width = Math.Max(300, options.OutputWidth);
            int height = Math.Max(216, options.OutputHeight);
            int fps = Math.Max(15, Math.Min(60, options.FrameRate));
            int crf = Math.Max(14, Math.Min(35, options.Crf));
            int audioKbps = Math.Max(96, Math.Min(320, options.AudioBitrateKbps));
            string preset = string.IsNullOrWhiteSpace(options.VideoPreset) ? "ultrafast" : options.VideoPreset.Trim();

            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "-vf \"scale={0}:{1}:flags=neighbor\" -r {2} -c:v libx264 -preset {3} -crf {4} -pix_fmt yuv420p -c:a aac -b:a {5}k -movflags +faststart -shortest \"{6}\"",
                width,
                height,
                fps,
                preset,
                crf,
                audioKbps,
                outputMp4Path);

            return sb.ToString();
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

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                throw new InvalidOperationException($"Unable to start FFmpeg process at '{ffmpegPath}'.");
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

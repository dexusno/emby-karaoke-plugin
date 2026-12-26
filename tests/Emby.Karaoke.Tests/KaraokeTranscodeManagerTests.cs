using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Transcoding;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeTranscodeManagerTests : IDisposable
    {
        private readonly string _cacheDir;

        public KaraokeTranscodeManagerTests()
        {
            _cacheDir = Path.Combine(Path.GetTempPath(), "emby_karaoke_cache_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_cacheDir);
        }

        [Fact]
        public void BuildFfmpegArguments_UsesInvariantDecimalFormatUnderNorwegianLocale()
        {
            var prev = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("nb-NO");
                var opts = new TranscodeOptions
                {
                    CdgSyncOffsetSeconds = 0.5,
                    OutputWidth = 1280,
                    OutputHeight = 720,
                    FrameRate = 30,
                    Crf = 23,
                    AudioBitrateKbps = 192,
                    VideoPreset = "ultrafast"
                };

                string args = KaraokeTranscodeManager.BuildFfmpegArguments("in.cdg", "in.mp3", "out.mp4", opts);
                Assert.Contains("-itsoffset 0.5 ", args);
                Assert.DoesNotContain("-itsoffset 0,5", args);
                Assert.Contains("scale=1280:720:flags=neighbor", args);
                Assert.Contains("-c:a copy", args);
                Assert.DoesNotContain("-c:a aac", args);
                Assert.Contains("fps=30,scale=1280:720:flags=neighbor", args);
                Assert.Contains("-g 60 -keyint_min 30 ", args);
                Assert.Contains("-movflags +faststart", args);

                string wavArgs = KaraokeTranscodeManager.BuildFfmpegArguments("in.cdg", "in.wav", "out.mp4", opts, useNvenc: false, fragmentedLive: true);
                Assert.Contains("-c:a aac -b:a 192k", wavArgs);
                Assert.Contains("-movflags +frag_keyframe+empty_moov+default_base_moof", wavArgs);
                Assert.Contains("-tune zerolatency", wavArgs);
            }
            finally
            {
                CultureInfo.CurrentCulture = prev;
            }
        }

        [Fact]
        public void ComputeParallelEncodeLayout_ScalesWorkersWithinThreadBudget()
        {
            // Short clip -> single worker
            Assert.Equal((1, 8), KaraokeTranscodeManager.ComputeParallelEncodeLayout(totalFrames: 180, fps: 15, maxThreadsPerEncode: 8, processorCount: 40));

            // 4-minute song @ 15fps (3600 frames) with 8 threads on 40-core server -> 4 parallel chunks x 2 threads
            Assert.Equal((4, 2), KaraokeTranscodeManager.ComputeParallelEncodeLayout(totalFrames: 3600, fps: 15, maxThreadsPerEncode: 8, processorCount: 40));

            // 4-minute song with 16 threads -> 8 parallel chunks x 2 threads
            Assert.Equal((8, 2), KaraokeTranscodeManager.ComputeParallelEncodeLayout(totalFrames: 3600, fps: 15, maxThreadsPerEncode: 16, processorCount: 40));

            // Small 2-core NAS -> stays single worker
            Assert.Equal((1, 4), KaraokeTranscodeManager.ComputeParallelEncodeLayout(totalFrames: 3600, fps: 15, maxThreadsPerEncode: 4, processorCount: 2));
        }

        [Fact]
        public void EvictCacheToByteLimit_DeletesOldestFilesFirst()
        {
            string oldFile = Path.Combine(_cacheDir, "old.mp4");
            string midFile = Path.Combine(_cacheDir, "mid.mp4");
            string newFile = Path.Combine(_cacheDir, "new.mp4");

            File.WriteAllBytes(oldFile, new byte[4000]);
            File.WriteAllBytes(midFile, new byte[4000]);
            File.WriteAllBytes(newFile, new byte[4000]);

            File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddMinutes(-30));
            File.SetLastWriteTimeUtc(midFile, DateTime.UtcNow.AddMinutes(-15));
            File.SetLastWriteTimeUtc(newFile, DateTime.UtcNow);

            using var mgr = new KaraokeTranscodeManager(() => new TranscodeOptions { CacheDirectory = _cacheDir });
            int deleted = mgr.EvictCacheToByteLimit(_cacheDir, maxBytes: 5000);

            Assert.Equal(2, deleted);
            Assert.False(File.Exists(oldFile));
            Assert.False(File.Exists(midFile));
            Assert.True(File.Exists(newFile));
        }

        [Fact]
        public async Task GetOrTranscodeMp4Async_RealCdgZip_DeduplicatesConcurrentRequestsAndCaches()
        {
            string sampleZip = @"M:\CDG\Main\All Hits\AH2000\AH2000-05 - The Hollies - Long Cool Woman In A Black Dress.zip";
            string ffmpeg = FfmpegResolver.ResolveFfmpegWithCdgSupport(null, null);
            if (!File.Exists(sampleZip) || !FfmpegResolver.SupportsCdgDemuxer(ffmpeg))
            {
                return;
            }

            var track = new KaraokeTrack
            {
                TrackId = "test_hollies_001",
                DiscId = "AH2000-05",
                Artist = "The Hollies",
                Title = "Long Cool Woman In A Black Dress",
                SourcePath = sampleZip,
                MediaKind = KaraokeMediaKind.ZipCdgMp3,
                LastWriteUtcTicks = File.GetLastWriteTimeUtc(sampleZip).Ticks
            };

            using var mgr = new KaraokeTranscodeManager(() => new TranscodeOptions
            {
                FfmpegExecutablePath = ffmpeg,
                CacheDirectory = _cacheDir,
                MaxConcurrentEncodes = 2,
                OutputWidth = 640,
                OutputHeight = 480,
                FrameRate = 30,
                VideoPreset = "ultrafast"
            });

            // Fire 3 concurrent requests for the same uncached track -> must execute FFmpeg ONLY ONCE!
            Task<string>[] concurrent = Enumerable.Range(0, 3)
                .Select(_ => mgr.GetOrTranscodeMp4Async(track, CancellationToken.None))
                .ToArray();

            string[] paths = await Task.WhenAll(concurrent);

            Assert.All(paths, p => Assert.Equal(paths[0], p));
            Assert.True(File.Exists(paths[0]));
            Assert.True(new FileInfo(paths[0]).Length > 100_000);
            Assert.Equal(1, mgr.TranscodeExecutions);

            // Subsequent request must be an instant cache hit (still 1 execution)
            string cachedPath = await mgr.GetOrTranscodeMp4Async(track, CancellationToken.None);
            Assert.Equal(paths[0], cachedPath);
            Assert.Equal(1, mgr.TranscodeExecutions);
        }

        [Fact]
        public async Task OpenStreamOrCacheAsync_StreamsProgressivelyBeforeCompletionAndPromotesToCache()
        {
            string sampleZip = @"M:\CDG\Main\All Hits\AH2000\AH2000-05 - The Hollies - Long Cool Woman In A Black Dress.zip";
            string ffmpeg = FfmpegResolver.ResolveFfmpegWithCdgSupport(null, null);
            if (!File.Exists(sampleZip) || !FfmpegResolver.SupportsCdgDemuxer(ffmpeg))
            {
                return;
            }

            var track = new KaraokeTrack
            {
                TrackId = "test_progressive_001",
                DiscId = "AH2000-05",
                Artist = "The Hollies",
                Title = "Long Cool Woman In A Black Dress",
                SourcePath = sampleZip,
                MediaKind = KaraokeMediaKind.ZipCdgMp3,
                LastWriteUtcTicks = File.GetLastWriteTimeUtc(sampleZip).Ticks
            };

            using var mgr = new KaraokeTranscodeManager(() => new TranscodeOptions
            {
                FfmpegExecutablePath = ffmpeg,
                FfmpegSupportsCdgDemuxer = true,
                PreferHardwareGpuEncoding = false,
                CacheDirectory = _cacheDir,
                MaxConcurrentEncodes = 2,
                MaxThreadsPerEncode = 4,
                OutputWidth = 600,
                OutputHeight = 432,
                FrameRate = 15,
                VideoPreset = "ultrafast"
            });

            var handle = await mgr.OpenStreamOrCacheAsync(track, CancellationToken.None);
            Assert.False(handle.IsCachedFile);
            Assert.NotNull(handle.ProgressiveStream);

            long totalBytes = 0;
            byte[] buf = new byte[65536];
            using (handle.ProgressiveStream)
            {
                int read;
                while ((read = await handle.ProgressiveStream.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    totalBytes += read;
                }
            }

            Assert.True(totalBytes > 500_000);

            // Second call must hit the promoted final cache file immediately!
            var cachedHandle = await mgr.OpenStreamOrCacheAsync(track, CancellationToken.None);
            Assert.True(cachedHandle.IsCachedFile);
            Assert.True(File.Exists(cachedHandle.CachedFilePath));
        }

        [Fact]
        public void ExtractCdgAndAudioFromZip_PrefersCdgMatchingRootAudioOverEarlierStemsAndMacOsJunk()
        {
            string zipPath = Path.Combine(_cacheDir, "repacked_mfk.zip");
            string extractDir = Path.Combine(_cacheDir, "extract_mfk");
            Directory.CreateDirectory(extractDir);

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                // Intentionally place macOS junk and stems/* BEFORE the real root audio + cdg
                WriteZipEntry(archive, "__MACOSX/._MFK0001 - Test - Song.mp3", "MACOS-JUNK-AUDIO");
                WriteZipEntry(archive, "__MACOSX/._MFK0001 - Test - Song.cdg", "MACOS-JUNK-CDG");
                WriteZipEntry(archive, "stems/backing.mp3", "STEM-BACKING");
                WriteZipEntry(archive, "stems/music.mp3", "STEM-MUSIC");
                WriteZipEntry(archive, "stems/vocal1.mp3", "STEM-VOCAL1");
                WriteZipEntry(archive, "syng-mfk.json", "{\"format\":\"mfk\"}");
                WriteZipEntry(archive, "MFK0001 - Test - Song.cdg", "REAL-CDG-DATA");
                WriteZipEntry(archive, "MFK0001 - Test - Song.mp3", "REAL-MIXED-MP3");
            }

            var (cdgPath, audioPath) = KaraokeTranscodeManager.ExtractCdgAndAudioFromZip(zipPath, extractDir);

            Assert.Equal("REAL-CDG-DATA", File.ReadAllText(cdgPath, Encoding.UTF8));
            Assert.Equal("REAL-MIXED-MP3", File.ReadAllText(audioPath, Encoding.UTF8));
            Assert.EndsWith(".mp3", audioPath, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ExtractCdgAndAudioFromZip_PrefersSameDirRootAudioWhenFilenamesDiffer()
        {
            string zipPath = Path.Combine(_cacheDir, "mismatched_names_mfk.zip");
            string extractDir = Path.Combine(_cacheDir, "extract_mismatch");
            Directory.CreateDirectory(extractDir);

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteZipEntry(archive, "stems/backing.mp3", "STEM-BACKING");
                WriteZipEntry(archive, "stems/music.mp3", "STEM-MUSIC");
                WriteZipEntry(archive, "karaoke_graphics.cdg", "REAL-CDG-DATA");
                WriteZipEntry(archive, "mixed_track.mp3", "ROOT-MIXED-MP3");
            }

            var (cdgPath, audioPath) = KaraokeTranscodeManager.ExtractCdgAndAudioFromZip(zipPath, extractDir);

            Assert.Equal("REAL-CDG-DATA", File.ReadAllText(cdgPath, Encoding.UTF8));
            Assert.Equal("ROOT-MIXED-MP3", File.ReadAllText(audioPath, Encoding.UTF8));
        }

        private static void WriteZipEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true); } catch { }
        }
    }
}

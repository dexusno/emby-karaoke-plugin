using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Transcoding;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class CdgDecoderTests : IDisposable
    {
        private readonly string _cacheDir;

        public CdgDecoderTests()
        {
            _cacheDir = Path.Combine(Path.GetTempPath(), "emby_karaoke_cdgdec_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_cacheDir);
        }

        [Fact]
        public void ProcessPacket_LoadPaletteAndMemoryPreset_RendersExpectedRgbColor()
        {
            var decoder = new CdgDecoder();

            // Load color table low: set index 1 to pure red (R=15, G=0, B=0 -> high=(15<<2)=0x3C, low=0x00)
            byte[] palettePacket = new byte[24];
            palettePacket[0] = 0x09; // CDG command
            palettePacket[1] = 30;   // LOAD_COLOR_TABLE_LOW
            palettePacket[4 + 2] = 0x3C; // color index 1 high byte
            palettePacket[4 + 3] = 0x00; // color index 1 low byte
            decoder.ProcessPacket(palettePacket);

            // Memory preset to color index 1
            byte[] presetPacket = new byte[24];
            presetPacket[0] = 0x09;
            presetPacket[1] = 1; // MEMORY_PRESET
            presetPacket[4] = 1; // color 1
            presetPacket[5] = 0; // repeat 0
            decoder.ProcessPacket(presetPacket);

            byte[] rgb = new byte[CdgDecoder.Width * CdgDecoder.Height * 3];
            decoder.RenderRgb24Frame(rgb);

            Assert.Equal(255, rgb[0]);
            Assert.Equal(0, rgb[1]);
            Assert.Equal(0, rgb[2]);
            // Verify last pixel too
            int last = (CdgDecoder.Width * CdgDecoder.Height - 1) * 3;
            Assert.Equal(255, rgb[last]);
            Assert.Equal(0, rgb[last + 1]);
            Assert.Equal(0, rgb[last + 2]);
        }

        [Fact]
        public void RenderYuv420pFrame1xAnd2x_MatchBt601BlackAndColorAndTrackDirtyFlag()
        {
            var decoder = new CdgDecoder();
            Assert.True(decoder.IsDirty);

            byte[] yuv1x = new byte[(CdgDecoder.Width * CdgDecoder.Height * 3) / 2];
            decoder.RenderYuv420pFrame1x(yuv1x);
            Assert.False(decoder.IsDirty);
            // Default BT.601 TV black: Y=16, U=128, V=128
            Assert.Equal(16, yuv1x[0]);
            Assert.Equal(128, yuv1x[CdgDecoder.Width * CdgDecoder.Height]);
            Assert.Equal(128, yuv1x[CdgDecoder.Width * CdgDecoder.Height + (CdgDecoder.Width * CdgDecoder.Height) / 4]);

            // Load color index 2 = pure red (R=255, G=0, B=0 -> Y=82, U=90, V=240)
            byte[] palettePacket = new byte[24];
            palettePacket[0] = 0x09;
            palettePacket[1] = 30;
            palettePacket[4 + 4] = 0x3C;
            palettePacket[4 + 5] = 0x00;
            decoder.ProcessPacket(palettePacket);
            Assert.True(decoder.IsDirty);

            byte[] presetPacket = new byte[24];
            presetPacket[0] = 0x09;
            presetPacket[1] = 1;
            presetPacket[4] = 2;
            presetPacket[5] = 0;
            decoder.ProcessPacket(presetPacket);

            byte[] yuv2x = new byte[((CdgDecoder.Width * 2) * (CdgDecoder.Height * 2) * 3) / 2];
            decoder.RenderYuv420pFrame2x(yuv2x);
            Assert.False(decoder.IsDirty);

            int ySize2x = (CdgDecoder.Width * 2) * (CdgDecoder.Height * 2);
            int uvSize2x = CdgDecoder.Width * CdgDecoder.Height;
            Assert.Equal(82, yuv2x[0]);
            Assert.Equal(82, yuv2x[ySize2x - 1]);
            Assert.Equal(90, yuv2x[ySize2x]);
            Assert.Equal(240, yuv2x[ySize2x + uvSize2x]);
        }

        [Fact]
        public void BuildParallelChunkPlans_ProducesByteIdenticalYuvStreamToSequentialDecode()
        {
            // Synthesize 4 seconds (1,200 packets -> 60 frames @ 15fps) with palette loads, memory presets, and tile draws
            const int totalPackets = 1200;
            const int fps = 15;
            byte[] cdg = new byte[totalPackets * CdgDecoder.PacketSize];

            // Packet 0: load palette index 1 = red, index 2 = white
            cdg[0] = 0x09;
            cdg[1] = 30;
            cdg[4 + 2] = 0x3C; // idx 1 = red
            cdg[4 + 3] = 0x00;
            cdg[4 + 4] = 0x3F; // idx 2 = white
            cdg[4 + 5] = 0x3F;

            // Packet 10: memory preset color 1
            int p10 = 10 * 24;
            cdg[p10] = 0x09;
            cdg[p10 + 1] = 1;
            cdg[p10 + 4] = 1;

            // Packet 500 & 900: tile block writes across chunk boundaries
            foreach (int pIdx in new[] { 150, 500, 900 })
            {
                int o = pIdx * 24;
                cdg[o] = 0x09;
                cdg[o + 1] = 6; // TILE_BLOCK
                cdg[o + 4] = 1;
                cdg[o + 5] = 2;
                cdg[o + 6] = (byte)(pIdx / 100);
                cdg[o + 7] = (byte)(pIdx / 50);
                for (int r = 0; r < 12; r++)
                {
                    cdg[o + 8 + r] = 0x2A;
                }
            }

            int totalFrames = CdgDecoder.ComputeTotalFrames(cdg.Length, fps);
            Assert.Equal(60, totalFrames);

            // Single sequential render
            using var seqMs = new MemoryStream();
            new CdgDecoder().WriteYuv420pRangeToStream(cdg, 0, totalFrames, fps, scale2x: false, seqMs);
            byte[] seqBytes = seqMs.ToArray();

            // Parallel 2-chunk render
            var plans = CdgDecoder.BuildParallelChunkPlans(cdg, fps, requestedWorkers: 4);
            Assert.True(plans.Length >= 1);
            int sumFrames = 0;
            using var parMs = new MemoryStream();
            foreach (var plan in plans)
            {
                sumFrames += plan.FrameCount;
                plan.InitialState.WriteYuv420pRangeToStream(cdg, plan.StartFrame, plan.FrameCount, fps, scale2x: false, parMs);
            }

            Assert.Equal(totalFrames, sumFrames);
            Assert.Equal(seqBytes, parMs.ToArray());
        }

        [Fact]
        public async Task GetOrTranscodeMp4Async_ParallelYuv420p600x432_ProducesFaststartSeekableMp4()
        {
            string sampleZip = @"M:\CDG\Download\ASK1206-09 - Carrie Underwood - Two Black Cadillacs.zip";
            var caps = FfmpegResolver.ResolveBestFfmpeg(null, null);
            if (!File.Exists(sampleZip) || string.IsNullOrEmpty(caps.ExecutablePath))
            {
                return;
            }

            var track = new KaraokeTrack
            {
                TrackId = "test_parallel_faststart_001",
                DiscId = "ASK1206-09",
                Artist = "Carrie Underwood",
                Title = "Two Black Cadillacs",
                SourcePath = sampleZip,
                MediaKind = KaraokeMediaKind.ZipCdgMp3,
                LastWriteUtcTicks = File.GetLastWriteTimeUtc(sampleZip).Ticks
            };

            string lastLog = string.Empty;
            using var mgr = new KaraokeTranscodeManager(
                () => new TranscodeOptions
                {
                    FfmpegExecutablePath = caps.ExecutablePath,
                    FfmpegSupportsCdgDemuxer = caps.SupportsCdgDemuxer,
                    PreferHardwareGpuEncoding = false,
                    CacheDirectory = _cacheDir,
                    MaxConcurrentEncodes = 2,
                    MaxThreadsPerEncode = 8,
                    OutputWidth = 600,
                    OutputHeight = 432,
                    FrameRate = 15,
                    VideoPreset = "ultrafast"
                },
                msg => lastLog = msg);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            string mp4Path = await mgr.GetOrTranscodeMp4Async(track, CancellationToken.None);
            sw.Stop();

            Assert.True(File.Exists(mp4Path));
            byte[] headerBytes = new byte[Math.Min(262144, (int)new FileInfo(mp4Path).Length)];
            using (var fs = File.OpenRead(mp4Path))
            {
                _ = fs.Read(headerBytes, 0, headerBytes.Length);
            }

            // Verify true +faststart layout: moov atom appears BEFORE mdat atom for instant TV seeking!
            string latin1 = System.Text.Encoding.ASCII.GetString(headerBytes);
            int moovIdx = latin1.IndexOf("moov", StringComparison.Ordinal);
            int mdatIdx = latin1.IndexOf("mdat", StringComparison.Ordinal);
            Assert.True(moovIdx > 0, $"Expected moov atom in MP4 header (log: {lastLog})");
            Assert.True(mdatIdx < 0 || moovIdx < mdatIdx, $"Expected moov ({moovIdx}) before mdat ({mdatIdx}) for +faststart seeking");
            Assert.Equal(1, mgr.TranscodeExecutions);
            Console.WriteLine($"[Benchmark] Parallel 600x432@15fps faststart MP4 completed in {sw.ElapsedMilliseconds}ms ({new FileInfo(mp4Path).Length / (1024.0 * 1024.0):0.00} MB) | {lastLog}");
        }

        [Fact]
        public async Task GetOrTranscodeMp4Async_ForcedBuiltInCSharpDecoderPipe_ProducesValidMp4FromRealZip()
        {
            string sampleZip = @"M:\CDG\Main\All Hits\AH2000\AH2000-05 - The Hollies - Long Cool Woman In A Black Dress.zip";
            var caps = FfmpegResolver.ResolveBestFfmpeg(null, null);
            if (!File.Exists(sampleZip) || string.IsNullOrEmpty(caps.ExecutablePath))
            {
                return;
            }

            var track = new KaraokeTrack
            {
                TrackId = "test_csharp_pipe_001",
                DiscId = "AH2000-05",
                Artist = "The Hollies",
                Title = "Long Cool Woman In A Black Dress",
                SourcePath = sampleZip,
                MediaKind = KaraokeMediaKind.ZipCdgMp3,
                LastWriteUtcTicks = File.GetLastWriteTimeUtc(sampleZip).Ticks
            };

            // Force FfmpegSupportsCdgDemuxer = false to test our pure C# CdgDecoder -> FFmpeg rawvideo pipe!
            using var mgr = new KaraokeTranscodeManager(() => new TranscodeOptions
            {
                FfmpegExecutablePath = caps.ExecutablePath,
                FfmpegSupportsCdgDemuxer = false,
                PreferHardwareGpuEncoding = false,
                CacheDirectory = _cacheDir,
                MaxConcurrentEncodes = 2,
                MaxThreadsPerEncode = 2,
                OutputWidth = 600,
                OutputHeight = 432,
                FrameRate = 15,
                VideoPreset = "ultrafast"
            });

            string mp4Path = await mgr.GetOrTranscodeMp4Async(track, CancellationToken.None);

            Assert.True(File.Exists(mp4Path));
            Assert.True(new FileInfo(mp4Path).Length > 500_000);
            Assert.Equal(1, mgr.TranscodeExecutions);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, true); } catch { }
        }
    }
}

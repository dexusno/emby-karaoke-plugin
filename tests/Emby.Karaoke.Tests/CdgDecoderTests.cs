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

using System;
using System.Globalization;

namespace Emby.Karaoke.Core.Transcoding
{
    public sealed class TranscodeOptions
    {
        public string FfmpegExecutablePath { get; set; } = "ffmpeg";
        public bool FfmpegSupportsCdgDemuxer { get; set; } = true;
        public bool PreferHardwareGpuEncoding { get; set; } = false;
        public bool FfmpegSupportsNvenc { get; set; } = false;
        public string CacheDirectory { get; set; } = string.Empty;
        public long MaxCacheSizeMegabytes { get; set; } = 10240; // 10 GB (~2,000+ songs at 600x432@15fps)
        public int MaxConcurrentEncodes { get; set; } = 2;
        public int MaxThreadsPerEncode { get; set; } = 8;
        public int OutputWidth { get; set; } = 600;
        public int OutputHeight { get; set; } = 432;
        public int FrameRate { get; set; } = 15;
        public int Crf { get; set; } = 24;
        public string VideoPreset { get; set; } = "ultrafast";
        public int AudioBitrateKbps { get; set; } = 192;
        public double CdgSyncOffsetSeconds { get; set; } = 0.0;
        public int TimeoutSeconds { get; set; } = 180;

        public string ComputeProfileFingerprint()
        {
            string raw = string.Format(
                CultureInfo.InvariantCulture,
                "v3_seek_acopy_{0}x{1}@{2}_{3}_crf{4}_a{5}_off{6:0.###}",
                OutputWidth,
                OutputHeight,
                FrameRate,
                VideoPreset ?? "ultrafast",
                Crf,
                AudioBitrateKbps,
                CdgSyncOffsetSeconds);

            unchecked
            {
                uint hash = 2166136261;
                foreach (char c in raw)
                {
                    hash ^= c;
                    hash *= 16777619;
                }

                return hash.ToString("x8", CultureInfo.InvariantCulture);
            }
        }
    }
}

using System;
using System.Globalization;

namespace Emby.Karaoke.Core.Transcoding
{
    public sealed class TranscodeOptions
    {
        public string FfmpegExecutablePath { get; set; } = "ffmpeg";
        public string CacheDirectory { get; set; } = string.Empty;
        public long MaxCacheSizeMegabytes { get; set; } = 10240; // 10 GB default
        public int MaxConcurrentEncodes { get; set; } = 4;
        public int OutputWidth { get; set; } = 1280;
        public int OutputHeight { get; set; } = 720;
        public int FrameRate { get; set; } = 30;
        public int Crf { get; set; } = 23;
        public string VideoPreset { get; set; } = "ultrafast";
        public int AudioBitrateKbps { get; set; } = 192;
        public double CdgSyncOffsetSeconds { get; set; } = 0.0;
        public int TimeoutSeconds { get; set; } = 180;

        public string ComputeProfileFingerprint()
        {
            string raw = string.Format(
                CultureInfo.InvariantCulture,
                "{0}x{1}@{2}_{3}_crf{4}_a{5}_off{6:0.###}",
                OutputWidth,
                OutputHeight,
                FrameRate,
                VideoPreset ?? "ultrafast",
                Crf,
                AudioBitrateKbps,
                CdgSyncOffsetSeconds);

            // Short deterministic tag safe for filenames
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

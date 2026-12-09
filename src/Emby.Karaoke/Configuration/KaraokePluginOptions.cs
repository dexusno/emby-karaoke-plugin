using System.ComponentModel;
using Emby.Karaoke.Core.Library;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.Karaoke.Configuration
{
    public sealed class KaraokePluginOptions : EditableOptionsBase
    {
        public override string EditorTitle => "Emby Karaoke Settings";

        public override string EditorDescription =>
            "Configure your karaoke archive folder (zipped CDG+MP3, loose CDG+MP3, and video files) and the dedicated Home Videos library mirror. " +
            "After saving settings, run Scheduled Tasks -> Karaoke -> Sync Karaoke Library.";

        [DisplayName("Karaoke Archive Folder")]
        [Description("Root folder containing your karaoke archive (e.g. M:\\CDG). Original files are never modified.")]
        [EditFolderPicker]
        public string ArchivePath { get; set; } = string.Empty;

        [DisplayName("Mirror Library Folder (Optional)")]
        [Description("Lightweight folder where Emby Karaoke writes .strm and .nfo files for your Home Videos library. Leave blank to use Emby's plugin data folder automatically.")]
        [EditFolderPicker]
        public string MirrorLibraryPath { get; set; } = string.Empty;

        [DisplayName("Emby Library Name")]
        [Description("Display name of the Home Videos library created/managed for your karaoke tracks.")]
        public string LibraryName { get; set; } = "Karaoke";

        [DisplayName("Auto-Create 'Home Videos' Library")]
        [Description("Automatically create an Emby Home Videos library pointing to the Mirror Library Folder if one does not already exist.")]
        public bool AutoCreateHomeVideosLibrary { get; set; } = true;

        [DisplayName("Public / Server Stream Base URL (Optional)")]
        [Description("Base URL embedded in CDG .strm links (e.g. https://emby.yourdomain.com). Required for remote WAN users behind a reverse proxy. Leave blank to auto-detect your server's LAN URL for local testing.")]
        public string StreamBaseUrl { get; set; } = string.Empty;

        [DisplayName("Library Folder Layout")]
        [Description("How songs are organized inside the Karaoke library: ByArtist, ByCategoryAndArtist, or PreserveSourceFolders.")]
        public MirrorLayoutMode LayoutMode { get; set; } = MirrorLayoutMode.ByArtist;

        [DisplayName("Normalize 'Last, First' Artist Names")]
        [Description("Converts names such as 'Hollies, The' -> 'The Hollies' and 'Martin, Ricky' -> 'Ricky Martin' while preserving bands like 'Earth, Wind & Fire'.")]
        public bool NormalizeLastNameFirst { get; set; } = true;

        [DisplayName("Append '[Karaoke]' to Track Titles")]
        [Description("Adds '[Karaoke]' to the end of each song title so karaoke results are unmistakably marked even in unfiltered Top Results.")]
        public bool IncludeKaraokeLabelInTitle { get; set; } = false;

        [DisplayName("Include Zipped CDG+MP3 (.zip)")]
        [Description("Index and play .zip archives containing .cdg graphics and audio tracks.")]
        public bool IncludeZipCdg { get; set; } = true;

        [DisplayName("Include Loose CDG+MP3 Pairs (.cdg)")]
        [Description("Index and play loose .cdg files paired with a matching .mp3/.wav/.ogg/.flac/.m4a file.")]
        public bool IncludeLooseCdg { get; set; } = true;

        [DisplayName("Include Karaoke Video Files")]
        [Description("Index and play native karaoke video files (.mp4, .mkv, .mpg, .mpeg, .avi, .webm, .mov, .m4v, .wmv).")]
        public bool IncludeVideos { get; set; } = true;

        [DisplayName("Validate Zip Contents During Scan")]
        [Description("Opens every .zip archive during library sync to verify it contains both a .cdg and audio file. Leave off for faster initial scans over SMB/NAS shares.")]
        [IsAdvanced]
        public bool ValidateZipArchivesOnScan { get; set; } = false;

        [DisplayName("Transcode Cache Folder (Optional)")]
        [Description("Shared LRU disk cache folder for transcoded CDG+MP3 MP4 files. Leave blank to use Emby's plugin cache directory.")]
        [EditFolderPicker]
        [IsAdvanced]
        public string CacheDirectory { get; set; } = string.Empty;

        [DisplayName("Max Cache Size (MB)")]
        [Description("Maximum disk space used by cached CDG MP4 videos before oldest-used songs are automatically evicted (default 10240 MB = 10 GB).")]
        [MinValue(256)]
        [MaxValue(512000)]
        public int MaxCacheSizeMegabytes { get; set; } = 10240;

        [DisplayName("Max Concurrent FFmpeg Encodes")]
        [Description("Caps simultaneous on-demand CDG transcodes across all users to protect server CPU/GPU (recommended 2).")]
        [MinValue(1)]
        [MaxValue(16)]
        public int MaxConcurrentEncodes { get; set; } = 2;

        [DisplayName("Max CPU Threads per Encode")]
        [Description("Limits CPU threads per low-priority x264 encode so karaoke never lags Movies/TV streaming (recommended 2).")]
        [MinValue(1)]
        [MaxValue(8)]
        [IsAdvanced]
        public int MaxThreadsPerEncode { get; set; } = 2;

        [DisplayName("Prefer Hardware GPU Encoding (NVENC)")]
        [Description("Automatically uses GPU hardware encoding (h264_nvenc) if supported by FFmpeg, with automatic fallback to low-priority CPU x264.")]
        public bool PreferHardwareGpuEncoding { get; set; } = true;

        [DisplayName("FFmpeg Executable Override (Optional)")]
        [Description("Leave blank to use Emby's own bundled FFmpeg automatically. Our built-in pure C# CD+G decoder works with Emby's bundled FFmpeg on Windows, Linux, Docker, and NAS with no external FFmpeg required.")]
        [EditFilePicker]
        [IsAdvanced]
        public string FfmpegPathOverride { get; set; } = string.Empty;

        [DisplayName("CDG Video Width (px)")]
        [Description("Output video width for transcoded CDG graphics (default 600 = exact 2x sharp pixel scale of native 300x216 CD+G for ultra-fast low-CPU encoding).")]
        [MinValue(300)]
        [MaxValue(1920)]
        [IsAdvanced]
        public int OutputWidth { get; set; } = 600;

        [DisplayName("CDG Video Height (px)")]
        [Description("Output video height for transcoded CDG graphics (default 432 = exact 2x scale of native 300x216 CD+G).")]
        [MinValue(216)]
        [MaxValue(1080)]
        [IsAdvanced]
        public int OutputHeight { get; set; } = 432;

        [DisplayName("CDG Frame Rate (fps)")]
        [Description("Output frame rate for transcoded CDG video (default 15 fps — smooth lyrics with ~8x less CPU than 720p30).")]
        [MinValue(10)]
        [MaxValue(60)]
        [IsAdvanced]
        public int FrameRate { get; set; } = 15;

        [DisplayName("Audio Bitrate (kbps)")]
        [Description("AAC audio bitrate for transcoded CDG tracks (default 192 kbps).")]
        [MinValue(96)]
        [MaxValue(320)]
        [IsAdvanced]
        public int AudioBitrateKbps { get; set; } = 192;

        [DisplayName("x264 Preset")]
        [Description("FFmpeg x264 speed preset: ultrafast (fastest start, recommended), superfast, or veryfast.")]
        [IsAdvanced]
        public string VideoPreset { get; set; } = "ultrafast";

        [DisplayName("CDG Sync Offset (seconds)")]
        [Description("Optional lyric graphics timing offset passed to FFmpeg -itsoffset (e.g. 0.0 or 0.5).")]
        [IsAdvanced]
        public double CdgSyncOffsetSeconds { get; set; } = 0.0;

        [Browsable(false)]
        public string StreamTokenSecret { get; set; } = string.Empty;
    }
}

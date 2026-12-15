using System.ComponentModel;
using Emby.Karaoke.Core.Library;
using Emby.Karaoke.Core.Parsing;
using Emby.Web.GenericEdit;
using MediaBrowser.Model.Attributes;

namespace Emby.Karaoke.Configuration
{
    public sealed class KaraokePluginOptions : EditableOptionsBase
    {
        public static string PluginVersionString =>
            typeof(KaraokePluginOptions).Assembly.GetName().Version?.ToString() ?? "1.2.11.0";

        public override string EditorTitle => $"Emby Karaoke Settings (v{PluginVersionString})";

        public override string EditorDescription =>
            $"Installed version: v{PluginVersionString}. Configure your karaoke archive folder (zipped CDG+MP3, loose CDG+MP3, and video files) and dedicated Home Videos library mirror. " +
            "Uncached CDG tracks encode in ~1-2 seconds via parallel YUV420P H.264 into a seekable +faststart MP4 cache with instant TV fast-forward, rewind, and instant replays.";

        [DisplayName("Installed Plugin Version")]
        [Description("Currently loaded Emby Karaoke plugin assembly version.")]
        [ReadOnly(true)]
        public string InstalledVersion
        {
            get => $"v{PluginVersionString}";
            set { }
        }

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
        [Description("How songs are organized in Emby's Folders view: ByArtist (browse cleanly by Artist folders while Tags hold source collections, recommended), ByCategoryAndArtist, or PreserveSourceFolders.")]
        public MirrorLayoutMode LayoutMode { get; set; } = MirrorLayoutMode.ByArtist;

        [DisplayName("Filename Naming Convention")]
        [Description("Choose how your archive filenames are structured (default: Auto-Detect handles 'DiscID - Artist - Title', 'Artist - Title', 'Artist - Title - DiscID', 'Artist - Title [DiscID]', and '_-_' automatically). Pick a preset or select CustomTemplate to enter your own token pattern below.")]
        public FilenameNamingConvention FilenameNamingConvention { get; set; } = FilenameNamingConvention.AutoDetect;

        [DisplayName("Custom Naming Pattern (for CustomTemplate)")]
        [Description("Used when Filename Naming Convention is set to CustomTemplate. Supported tokens: {Artist}, {Title}, {DiscId}, {Track}, {Ignore}, {Folder}. Examples: '{Artist} - {Title} ({DiscId})', '{DiscId}_{Artist}_{Title}', '{Track}. {Artist} - {Title}', '{Artist}/{Title}'.")]
        public string CustomNamingPattern { get; set; } = string.Empty;

        [DisplayName("Replace Underscores with Spaces in Artist & Title")]
        [Description("Converts '_' to spaces in parsed artist names and song titles while keeping DiscIDs intact (useful for archives like 'The_Beatles - Hey_Jude.zip').")]
        public bool ReplaceUnderscoresWithSpaces { get; set; } = false;

        [DisplayName("Fallback to Auto-Detect on Unmatched Filenames")]
        [Description("When using a specific naming preset or CustomTemplate, automatically fall back to Auto-Detect for any individual file that does not match the pattern.")]
        [IsAdvanced]
        public bool FallbackToAutoDetect { get; set; } = true;

        [DisplayName("Normalize 'Last, First' Artist Names")]
        [Description("Converts names such as 'Hollies, The' -> 'The Hollies' and 'Martin, Ricky' -> 'Ricky Martin' while preserving bands like 'Earth, Wind & Fire'.")]
        public bool NormalizeLastNameFirst { get; set; } = true;

        [DisplayName("Append '[Karaoke]' to Track Titles")]
        [Description("Adds '[Karaoke]' to the end of each song title so karaoke results are unmistakably marked even in unfiltered Top Results.")]
        public bool IncludeKaraokeLabelInTitle { get; set; } = false;

        [DisplayName("Default Archive Language")]
        [Description("Fallback language tag/genre applied when a track's folder path, DiscID prefix, bracket tag (e.g. [NO], [SV], [ES]), or script does not identify another language (default: English; leave blank to omit).")]
        public string DefaultLanguage { get; set; } = "English";

        [DisplayName("Hide Karaoke from 'Continue Watching'")]
        [Description("Automatically clears resume progress and hides karaoke tracks from Emby's home screen 'Continue Watching' row for all users.")]
        public bool HideFromContinueWatching { get; set; } = true;

        [DisplayName("Generate CD+G Vendor Artwork Cards")]
        [Description("Creates color-coded 16:9 vendor thumbnail cards (Sound Choice, Sunfly, Karaoke Version, Zoom, Chartbuster, etc.) once and hardlinks them to every track with zero extra disk overhead. You can override any vendor card by placing a custom PNG/JPG in the plugin's Artwork folder.")]
        public bool GenerateVendorArtwork { get; set; } = true;

        [DisplayName("Index Karaoke Artists as Emby 'People' (Optional)")]
        [Description("Writes parsed artists as <actor> metadata so artists appear in Emby's People search results and clickable links. Note: this also adds karaoke artists alongside movie/TV actors in global People search.")]
        [IsAdvanced]
        public bool IndexArtistsAsPeople { get; set; } = false;

        [DisplayName("Include Zipped CDG+MP3 (.zip)")]
        [Description("Index and play .zip archives containing .cdg graphics and audio tracks.")]
        public bool IncludeZipCdg { get; set; } = true;

        [DisplayName("Include Loose CDG+MP3 Pairs (.cdg)")]
        [Description("Index and play loose .cdg files paired with a matching .mp3/.wav/.ogg/.flac/.m4a file.")]
        public bool IncludeLooseCdg { get; set; } = true;

        [DisplayName("Include Karaoke Video Files")]
        [Description("Index and direct-play native karaoke video files (.mp4, .mkv, .mpg, .mpeg, .avi, .webm, .mov, .m4v, .wmv, .flv, .ts, .m2ts, .vob, .ogv, .3gp, etc.) without plugin transcoding.")]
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
        [Description("Limits CPU threads per low-priority x264 encode so karaoke never lags Movies/TV streaming (default 8; up to 32 on high-core servers).")]
        [MinValue(1)]
        [MaxValue(32)]
        [IsAdvanced]
        public int MaxThreadsPerEncode { get; set; } = 8;

        [DisplayName("Prefer Hardware GPU Encoding (NVENC)")]
        [Description("Optional: try NVIDIA h264_nvenc before CPU x264. Keep off on older NVIDIA drivers (e.g. 470.x) where FFmpeg NVENC may segfault.")]
        [IsAdvanced]
        public bool PreferHardwareGpuEncoding { get; set; } = false;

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

        [DisplayName("Fallback Audio Bitrate (kbps)")]
        [Description("MP3/M4A/AAC karaoke audio is stream-copied directly (-c:a copy) with zero re-encoding. This AAC bitrate is only used as a fallback for loose WAV/OGG/FLAC pairs (default 192 kbps).")]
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

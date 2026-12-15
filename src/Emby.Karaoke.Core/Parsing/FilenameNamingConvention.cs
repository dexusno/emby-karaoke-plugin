using System.ComponentModel;

namespace Emby.Karaoke.Core.Parsing
{
    public enum FilenameNamingConvention
    {
        [Description("Auto-Detect (Recommended)")]
        AutoDetect = 0,

        [Description("DiscID - Artist - Title (e.g. SC8123-05 - Queen - Bohemian Rhapsody)")]
        DiscArtistTitle = 1,

        [Description("Artist - Title - DiscID (e.g. Queen - Bohemian Rhapsody - SC8123-05)")]
        ArtistTitleDisc = 2,

        [Description("Artist - Title (e.g. Queen - Bohemian Rhapsody)")]
        ArtistTitle = 3,

        [Description("Title - Artist (e.g. Bohemian Rhapsody - Queen)")]
        TitleArtist = 4,

        [Description("Title - Artist - DiscID (e.g. Bohemian Rhapsody - Queen - SC8123-05)")]
        TitleArtistDisc = 5,

        [Description("DiscID - Title - Artist (e.g. SC8123-05 - Bohemian Rhapsody - Queen)")]
        DiscTitleArtist = 6,

        [Description("Artist - Title [DiscID] (e.g. Queen - Bohemian Rhapsody [SC8123-05])")]
        ArtistTitleBracketDisc = 7,

        [Description("Folder = Artist, Filename = Title (e.g. Queen/Bohemian Rhapsody.zip)")]
        FolderArtistTitle = 8,

        [Description("Custom Pattern Template (configured below)")]
        CustomTemplate = 9
    }

    public sealed class KaraokeFilenameParseOptions
    {
        public FilenameNamingConvention Convention { get; set; } = FilenameNamingConvention.AutoDetect;

        /// <summary>
        /// Custom token template used when <see cref="Convention"/> is <see cref="FilenameNamingConvention.CustomTemplate"/>.
        /// Supported tokens: {Artist}, {Title}, {DiscId}, {Track}, {Ignore}, {Folder}.
        /// Examples: "{Artist} - {Title} ({DiscId})", "{DiscId}_{Artist}_{Title}", "{Artist}/{Title}", "{Track}. {Artist} - {Title}".
        /// </summary>
        public string CustomPattern { get; set; } = string.Empty;

        public bool NormalizeLastNameFirst { get; set; } = true;

        /// <summary>
        /// Replaces underscores with spaces in parsed Artist and Title fields (DiscID stays intact).
        /// Useful for archives like "The_Beatles - Hey_Jude.zip" or "SC8123_Queen_Bohemian_Rhapsody.zip".
        /// </summary>
        public bool ReplaceUnderscoresWithSpaces { get; set; } = false;

        /// <summary>
        /// When a file does not match the selected explicit preset or custom template, fall back
        /// to Auto-Detect instead of labeling the track "Unknown Artist".
        /// </summary>
        public bool FallbackToAutoDetect { get; set; } = true;
    }
}

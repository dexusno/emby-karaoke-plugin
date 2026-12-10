namespace Emby.Karaoke.Core.Library
{
    public sealed class MirrorSyncOptions
    {
        public string MirrorRootPath { get; set; } = string.Empty;
        public string StreamBaseUrl { get; set; } = string.Empty;
        public string StreamTokenSecret { get; set; } = string.Empty;
        public MirrorLayoutMode LayoutMode { get; set; } = MirrorLayoutMode.ByArtist;
        public bool IncludeKaraokeLabelInTitle { get; set; } = false;
        public bool IndexArtistsAsPeople { get; set; } = false;
        public bool WriteNfoFiles { get; set; } = true;
        public bool GenerateVendorArtwork { get; set; } = false;
        public string ArtworkDirectory { get; set; } = string.Empty;
        public string CustomVendorsFilePath { get; set; } = string.Empty;
        public string DefaultLanguage { get; set; } = "English";
    }
}

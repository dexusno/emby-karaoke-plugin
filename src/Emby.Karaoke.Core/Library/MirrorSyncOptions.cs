namespace Emby.Karaoke.Core.Library
{
    public sealed class MirrorSyncOptions
    {
        public string MirrorRootPath { get; set; } = string.Empty;
        public string StreamBaseUrl { get; set; } = string.Empty;
        public string StreamTokenSecret { get; set; } = string.Empty;
        public MirrorLayoutMode LayoutMode { get; set; } = MirrorLayoutMode.PreserveSourceFolders;
        public bool IncludeKaraokeLabelInTitle { get; set; } = false;
        public bool WriteNfoFiles { get; set; } = true;
    }
}

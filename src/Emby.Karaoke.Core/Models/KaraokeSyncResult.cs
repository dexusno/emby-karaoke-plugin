namespace Emby.Karaoke.Core.Models
{
    public sealed class KaraokeSyncResult
    {
        public int ScannedFiles { get; set; }
        public int IndexedTracks { get; set; }
        public int ZipTracks { get; set; }
        public int LooseCdgTracks { get; set; }
        public int VideoTracks { get; set; }
        public int SkippedInvalidArchives { get; set; }
        public int WrittenMirrorFiles { get; set; }
        public int UnchangedMirrorFiles { get; set; }
        public int RemovedOrphanFiles { get; set; }
    }
}

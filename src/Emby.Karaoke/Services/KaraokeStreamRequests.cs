using MediaBrowser.Controller.Net;
using MediaBrowser.Model.Services;

namespace Emby.Karaoke.Services
{
    [Route("/Karaoke/Stream/{TrackId}.mp4", "GET,HEAD", Summary = "Streams an on-demand transcoded or cached CDG+MP3 karaoke MP4 track.")]
    [Unauthenticated]
    public sealed class GetKaraokeStream : IReturnVoid
    {
        public string TrackId { get; set; }

        public string Token { get; set; }
    }

    [Route("/Karaoke/Status", "GET", Summary = "Returns Emby Karaoke plugin status, track counts, and FFmpeg CDG capability.")]
    [Authenticated(Roles = "Admin")]
    public sealed class GetKaraokeStatus : IReturn<KaraokeStatusResponse>
    {
    }

    public sealed class KaraokeStatusResponse
    {
        public int IndexedTracks { get; set; }
        public string ArchivePath { get; set; }
        public string MirrorLibraryPath { get; set; }
        public string CacheDirectory { get; set; }
        public string ResolvedFfmpegPath { get; set; }
        public bool FfmpegSupportsCdg { get; set; }
        public string CdgDecodeMode { get; set; }
        public bool FfmpegSupportsNvenc { get; set; }
        public int TranscodeExecutionsSinceStartup { get; set; }
    }
}

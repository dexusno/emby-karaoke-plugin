using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Emby.Karaoke.Core.Library;
using Emby.Karaoke.Core.Models;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeMirrorSyncTests : IDisposable
    {
        private readonly string _mirrorRoot;

        public KaraokeMirrorSyncTests()
        {
            _mirrorRoot = Path.Combine(Path.GetTempPath(), "emby_karaoke_mirror_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_mirrorRoot);
        }

        [Fact]
        public void Sync_WritesValidStrmAndNfo_IsIdempotent_AndPrunesOrphans()
        {
            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "aaa111bbb222ccc333ddd444",
                    DiscId = "AH2000-05",
                    Artist = "The Hollies",
                    RawArtist = "Hollies, The",
                    Title = "Long Cool Woman",
                    SourcePath = @"M:\CDG\Main\AH2000-05 - The Hollies - Long Cool Woman.zip",
                    RelativePath = @"Main\AH2000-05 - The Hollies - Long Cool Woman.zip",
                    Category = "Main",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "eee555fff666000111222333",
                    DiscId = "VID01-01",
                    Artist = "Baby Huey",
                    RawArtist = "Baby Huey",
                    Title = "Hard Times",
                    SourcePath = @"M:\CDG\Video\VID01-01 - Baby Huey - Hard Times.mp4",
                    RelativePath = @"Video\VID01-01 - Baby Huey - Hard Times.mp4",
                    Category = "Video",
                    MediaKind = KaraokeMediaKind.Video
                }
            };

            var options = new MirrorSyncOptions
            {
                MirrorRootPath = _mirrorRoot,
                StreamBaseUrl = "https://emby.example.com",
                StreamTokenSecret = "test-secret-key",
                LayoutMode = MirrorLayoutMode.ByArtist,
                IncludeKaraokeLabelInTitle = false,
                WriteNfoFiles = true
            };

            var sync = new KaraokeMirrorSync();

            // First sync writes 2 .strm + 2 .nfo = 4 files
            var first = sync.Sync(tracks, options);
            Assert.Equal(4, first.Written);
            Assert.Equal(0, first.Unchanged);
            Assert.Equal(0, first.Removed);

            string zipStrm = Path.Combine(_mirrorRoot, "The Hollies", "The Hollies - Long Cool Woman [AH2000-05].strm");
            string zipNfo = Path.Combine(_mirrorRoot, "The Hollies", "The Hollies - Long Cool Woman [AH2000-05].nfo");
            string vidStrm = Path.Combine(_mirrorRoot, "Baby Huey", "Baby Huey - Hard Times [VID01-01].strm");

            Assert.True(File.Exists(zipStrm));
            Assert.True(File.Exists(zipNfo));
            Assert.True(File.Exists(vidStrm));

            // CDG .strm points to plugin stream endpoint with token; Video .strm points to direct file path
            string zipStrmText = File.ReadAllText(zipStrm);
            Assert.StartsWith("https://emby.example.com/emby/Karaoke/Stream/aaa111bbb222ccc333ddd444.mp4?token=", zipStrmText);
            Assert.Equal(@"M:\CDG\Video\VID01-01 - Baby Huey - Hard Times.mp4", File.ReadAllText(vidStrm));

            // Verify valid NFO XML structure & Karaoke markings
            var doc = XDocument.Load(zipNfo);
            Assert.Equal("The Hollies - Long Cool Woman", doc.Root?.Element("title")?.Value);
            Assert.Equal("Karaoke", doc.Root?.Element("genre")?.Value);
            var tags = doc.Root?.Elements("tag").Select(e => e.Value).ToList() ?? new List<string>();
            Assert.Contains("Karaoke", tags);
            Assert.Contains("CDG", tags);
            Assert.Equal("aaa111bbb222ccc333ddd444", doc.Root?.Element("uniqueid")?.Value);
            Assert.Equal("true", doc.Root?.Element("lockdata")?.Value);

            // Trailing /emby in base URL must not double up
            string dedupUrl = KaraokeMirrorSync.BuildStrmContent(tracks[0], "http://192.168.1.50:8096/emby/", "test-secret-key");
            Assert.StartsWith("http://192.168.1.50:8096/emby/Karaoke/Stream/aaa111bbb222ccc333ddd444.mp4?token=", dedupUrl);

            // Second sync is 100% idempotent
            var second = sync.Sync(tracks, options);
            Assert.Equal(0, second.Written);
            Assert.Equal(4, second.Unchanged);
            Assert.Equal(0, second.Removed);

            // Remove second track -> removes its .strm, .nfo, and empty artist directory
            tracks.RemoveAt(1);
            var third = sync.Sync(tracks, options);
            Assert.Equal(0, third.Written);
            Assert.Equal(2, third.Unchanged);
            Assert.Equal(2, third.Removed);
            Assert.False(Directory.Exists(Path.Combine(_mirrorRoot, "Baby Huey")));
        }

        [Fact]
        public void Sync_HandlesDuplicateTrackNamesWithoutOverwriting()
        {
            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "111111111111111111111111",
                    DiscId = "BC794-01",
                    Artist = "Ricky Martin",
                    Title = "Maria",
                    SourcePath = @"M:\CDG\Download\BC794-01 - Martin, Ricky - Maria.zip",
                    RelativePath = @"Download\BC794-01 - Martin, Ricky - Maria.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "222222222222222222222222",
                    DiscId = "BC794-01",
                    Artist = "Ricky Martin",
                    Title = "Maria",
                    SourcePath = @"M:\CDG\Download\BC794-01 - Ricky Martin - Maria.zip",
                    RelativePath = @"Download\BC794-01 - Ricky Martin - Maria.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                }
            };

            var sync = new KaraokeMirrorSync();
            var res = sync.Sync(tracks, new MirrorSyncOptions
            {
                MirrorRootPath = _mirrorRoot,
                StreamBaseUrl = "http://localhost:8096",
                StreamTokenSecret = "sec",
                WriteNfoFiles = false
            });

            Assert.Equal(2, res.Written);
            var strmFiles = Directory.GetFiles(_mirrorRoot, "*.strm", SearchOption.AllDirectories);
            Assert.Equal(2, strmFiles.Length);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_mirrorRoot)) Directory.Delete(_mirrorRoot, true); } catch { }
        }
    }
}

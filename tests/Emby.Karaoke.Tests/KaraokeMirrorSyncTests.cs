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

            string zipStrm = Path.Combine(_mirrorRoot, "The Hollies", "kaaa111bb_The Hollies - Long Cool Woman [AH2000-05].strm");
            string zipNfo = Path.Combine(_mirrorRoot, "The Hollies", "kaaa111bb_The Hollies - Long Cool Woman [AH2000-05].nfo");
            string vidStrm = Path.Combine(_mirrorRoot, "Baby Huey", "keee555ff_Baby Huey - Hard Times [VID01-01].strm");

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
            Assert.Equal("false", doc.Root?.Element("lockdata")?.Value);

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

        [Fact]
        public void Sync_PreventsEmbyMultiVersionCollapsingInSameArtistFolder_AndPreservesScandinavianUtf8()
        {
            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "6cc0693659660b04cb04cf20",
                    DiscId = "SVENSK03-03",
                    Artist = "Gyllene Tider",
                    Title = "Flickorna På TV2",
                    SourcePath = "/media/CDG/Skandinavisk/Svensk/SVENSK03/SVENSK03-03 - Gyllene Tider - Flickorna På TV2.zip",
                    RelativePath = "SVENSK03/SVENSK03-03 - Gyllene Tider - Flickorna På TV2.zip",
                    Category = "SVENSK03",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "59aee237b513c16843e915d1",
                    DiscId = "SVENSKV1-02",
                    Artist = "Gyllene Tider",
                    Title = "Leva Livet",
                    SourcePath = "/media/CDG/Skandinavisk/Svensk/VIDEO/SVENSKV1-02 - Gyllene Tider - Leva Livet.avi",
                    RelativePath = "VIDEO/SVENSKV1-02 - Gyllene Tider - Leva Livet.avi",
                    Category = "VIDEO",
                    MediaKind = KaraokeMediaKind.Video
                },
                new KaraokeTrack
                {
                    TrackId = "45591434bfeee9858f371b9c",
                    DiscId = "SVENSKV1-01",
                    Artist = "Gyllene Tider",
                    Title = "När Vi Två Blir En",
                    SourcePath = "/media/CDG/Skandinavisk/Svensk/VIDEO/SVENSKV1-01 - Gyllene Tider - När Vi Två Blir En.avi",
                    RelativePath = "VIDEO/SVENSKV1-01 - Gyllene Tider - När Vi Två Blir En.avi",
                    Category = "VIDEO",
                    MediaKind = KaraokeMediaKind.Video
                },
                new KaraokeTrack
                {
                    TrackId = "2743603752e350b1faf2601a",
                    DiscId = "SVENSKV1-03",
                    Artist = "Gyllene Tider",
                    Title = "Sommartider",
                    SourcePath = "/media/CDG/Skandinavisk/Svensk/VIDEO/SVENSKV1-03 - Gyllene Tider - Sommartider.avi",
                    RelativePath = "VIDEO/SVENSKV1-03 - Gyllene Tider - Sommartider.avi",
                    Category = "VIDEO",
                    MediaKind = KaraokeMediaKind.Video
                }
            };

            var sync = new KaraokeMirrorSync();
            sync.Sync(tracks, new MirrorSyncOptions
            {
                MirrorRootPath = _mirrorRoot,
                StreamBaseUrl = "http://10.10.10.170:8096",
                StreamTokenSecret = "sec",
                LayoutMode = MirrorLayoutMode.ByArtist,
                WriteNfoFiles = true
            });

            string artistDir = Path.Combine(_mirrorRoot, "Gyllene Tider");
            var strms = Directory.GetFiles(artistDir, "*.strm");
            Assert.Equal(4, strms.Length);

            // None of the .strm filenames may start with "<ParentFolder> - " (which triggers Emby multi-version merging)
            Assert.All(strms, p => Assert.False(
                Path.GetFileName(p).StartsWith("Gyllene Tider - ", StringComparison.OrdinalIgnoreCase),
                $"Filename '{Path.GetFileName(p)}' would trigger Emby multi-version grouping."));

            // Every NFO retains clean UTF-8 Scandinavian titles
            var titles = Directory.GetFiles(artistDir, "*.nfo")
                .Select(n => XDocument.Load(n).Root?.Element("title")?.Value)
                .ToList();
            Assert.Contains("Gyllene Tider - När Vi Två Blir En", titles);
            Assert.Contains("Gyllene Tider - Leva Livet", titles);
            Assert.Contains("Gyllene Tider - Sommartider", titles);
            Assert.Contains("Gyllene Tider - Flickorna På TV2", titles);
        }

        [Fact]
        public void Sync_CanonicalizesMixedCaseArtistFoldersForCaseSensitiveLinuxFilesystems()
        {
            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "aaaa1111bbbb2222cccc3333",
                    DiscId = "SC100-01",
                    Artist = "ABBA",
                    Title = "Dancing Queen",
                    SourcePath = "/media/CDG/Main/Sound Choice/SC100-01 - ABBA - Dancing Queen.zip",
                    RelativePath = "Main/Sound Choice/SC100-01 - ABBA - Dancing Queen.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "dddd4444eeee5555ffff6666",
                    DiscId = "KV-28415",
                    Artist = "Abba",
                    Title = "When I Kissed The Teacher",
                    SourcePath = "/media/CDG/Main/KaraokeVersion/KV-28415 - Abba - When I Kissed The Teacher.zip",
                    RelativePath = "Main/KaraokeVersion/KV-28415 - Abba - When I Kissed The Teacher.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                }
            };

            var sync = new KaraokeMirrorSync();
            var res = sync.Sync(tracks, new MirrorSyncOptions
            {
                MirrorRootPath = _mirrorRoot,
                StreamBaseUrl = "http://10.10.10.170:8096",
                StreamTokenSecret = "sec",
                LayoutMode = MirrorLayoutMode.ByArtist,
                WriteNfoFiles = true,
                GenerateVendorArtwork = true
            });

            Assert.Equal(6, res.Written);
            var strms = Directory.GetFiles(_mirrorRoot, "*.strm", SearchOption.AllDirectories);
            Assert.Equal(2, strms.Length);
            // Both tracks must land in the exact same canonical artist directory casing
            Assert.Equal(Path.GetDirectoryName(strms[0]), Path.GetDirectoryName(strms[1]));
        }

        [Fact]
        public void Sync_IsolatesIndividualBadTrackAndContinuesIndexingViableTracks()
        {
            // Place a regular file where an artist directory would be created so that ONE artist fails,
            // while a second valid artist must still be indexed completely without aborting the sync.
            string blockerFile = Path.Combine(_mirrorRoot, "Blocked Artist");
            File.WriteAllText(blockerFile, "not a directory");

            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "101010101010101010101010",
                    DiscId = "SC01-01",
                    Artist = "Blocked Artist",
                    Title = "Will Fail Gracefully",
                    SourcePath = "/media/CDG/SC01-01 - Blocked Artist - Will Fail Gracefully.zip",
                    RelativePath = "SC01-01 - Blocked Artist - Will Fail Gracefully.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "202020202020202020202020",
                    DiscId = "SC01-02",
                    Artist = "Viable Artist",
                    Title = "Still Succeeds",
                    SourcePath = "/media/CDG/SC01-02 - Viable Artist - Still Succeeds.zip",
                    RelativePath = "SC01-02 - Viable Artist - Still Succeeds.zip",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                }
            };

            var warnings = new List<string>();
            var sync = new KaraokeMirrorSync();
            var res = sync.Sync(
                tracks,
                new MirrorSyncOptions
                {
                    MirrorRootPath = _mirrorRoot,
                    StreamBaseUrl = "http://10.10.10.170:8096",
                    StreamTokenSecret = "sec",
                    LayoutMode = MirrorLayoutMode.ByArtist,
                    WriteNfoFiles = true
                },
                logWarning: w => { lock (warnings) warnings.Add(w); });

            Assert.Equal(2, res.Written); // viable track's .strm + .nfo
            Assert.NotEmpty(warnings);
            var strms = Directory.GetFiles(_mirrorRoot, "*.strm", SearchOption.AllDirectories);
            Assert.Single(strms);
            Assert.Contains("Viable Artist", strms[0]);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_mirrorRoot)) Directory.Delete(_mirrorRoot, true); } catch { }
        }
    }
}

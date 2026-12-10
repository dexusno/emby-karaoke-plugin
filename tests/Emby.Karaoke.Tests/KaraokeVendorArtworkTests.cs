using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using Emby.Karaoke.Core.Library;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Parsing;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeVendorArtworkTests : IDisposable
    {
        private readonly string _tempDir;

        public KaraokeVendorArtworkTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "emby_karaoke_artwork_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [Theory]
        [InlineData("Main/Sound Choice/SC8100/SC8100-01 - Queen - Bohemian Rhapsody.zip", "SC8100-01", KaraokeMediaKind.ZipCdgMp3, "Sound Choice", "sound-choice")]
        [InlineData("Main/Sunfly/SF250/SF250-04 - ABBA - Dancing Queen.zip", "SF250-04", KaraokeMediaKind.ZipCdgMp3, "Sunfly", "sunfly")]
        [InlineData("Download/SFKK51-01_-_Pink_-_Raise_Your_Glass.zip", "SFKK51-01", KaraokeMediaKind.ZipCdgMp3, "Sunfly Kool", "sunfly-kool")]
        [InlineData("Download/ZMP031-02 - Oasis - Wonderwall.zip", "ZMP031-02", KaraokeMediaKind.ZipCdgMp3, "Zoom Karaoke", "zoom")]
        [InlineData("Download/KV1002-01 - Adele - Hello.zip", "KV1002-01", KaraokeMediaKind.ZipCdgMp3, "Karaoke Version", "karaoke-version")]
        [InlineData("Skandinavisk/Svensk/SVENSK01/SVENSK01-11 - Docenterna - Solglasögon.zip", "SVENSK01-11", KaraokeMediaKind.ZipCdgMp3, "Svensk Karaoke", "svensk-karaoke")]
        [InlineData("Skandinavisk/Svensk/VIDEO/SVENSKV1-02 - Gyllene Tider - Leva Livet.avi", "SVENSKV1-02", KaraokeMediaKind.Video, "Svensk Karaoke", "svensk-karaoke-video")]
        [InlineData("Main/Druid Performance Tracks/DR01/DR01-01 - Artist - Song.zip", "DR01-01", KaraokeMediaKind.ZipCdgMp3, "Druid Tracks", "druid")]
        [InlineData("Download/SBI102-01 - Adele - Rolling In The Deep.zip", "SBI102-01", KaraokeMediaKind.ZipCdgMp3, "SBI Karaoke", "sbi-karaoke")]
        [InlineData("Download/STTW042-03 - Coldplay - Yellow.zip", "STTW042-03", KaraokeMediaKind.ZipCdgMp3, "Sing To The World", "sing-to-the-world")]
        [InlineData("Download/ME105-02 - Oasis - Champagne Supernova.zip", "ME105-02", KaraokeMediaKind.ZipCdgMp3, "Mr Entertainer", "mr-entertainer")]
        [InlineData("Download/CBE101-04 - Garth Brooks - Friends In Low Places.zip", "CBE101-04", KaraokeMediaKind.ZipCdgMp3, "Chartbuster Essential", "chartbuster-essential")]
        [InlineData("Download/SGB012-08 - Stevie Wonder - Superstition.zip", "SGB012-08", KaraokeMediaKind.ZipCdgMp3, "Sweet Georgia Brown", "sweet-georgia-brown")]
        [InlineData("Download/PCDG010-05 - Frank Sinatra - My Way.zip", "PCDG010-05", KaraokeMediaKind.ZipCdgMp3, "Pioneer", "pioneer")]
        [InlineData("Download/SYB1020-01 - Britney Spears - Toxic.zip", "SYB1020-01", KaraokeMediaKind.ZipCdgMp3, "Party Tyme", "party-tyme")]
        [InlineData("Download/OPM012-03 - Eraserheads - Ang Huling El Bimbo.zip", "OPM012-03", KaraokeMediaKind.ZipCdgMp3, "OPM Karaoke", "opm-karaoke")]
        [InlineData("Acme Karaoke Studio/AC01/AC01-01 - Artist - Song.zip", "AC01-01", KaraokeMediaKind.ZipCdgMp3, "Acme Karaoke Studio", "acme-karaoke-studio")]
        [InlineData("English/Nordic Hits Custom/NH01-01 - Artist - Song.zip", "NH01-01", KaraokeMediaKind.ZipCdgMp3, "Nordic Hits Custom", "nordic-hits-custom")]
        [InlineData("Downloads/SONG01-01 - Artist - Song.zip", "SONG01-01", KaraokeMediaKind.ZipCdgMp3, "CD+G Karaoke", "cdg-karaoke")]
        [InlineData("Video/VID01-01 - Baby Huey - Hard Times.mkv", "VID01-01", KaraokeMediaKind.Video, "Karaoke Video", "karaoke-video")]
        public void Resolve_DetectsVendorFromFolderHierarchyAndDiscPrefix(
            string relPath,
            string discId,
            KaraokeMediaKind kind,
            string expectedVendor,
            string expectedKey)
        {
            var track = new KaraokeTrack
            {
                TrackId = "abcd1234abcd1234abcd1234",
                DiscId = discId,
                Artist = "Test Artist",
                Title = "Test Song",
                RelativePath = relPath,
                MediaKind = kind
            };

            KaraokeVendorInfo vendor = KaraokeVendorResolver.Resolve(track);
            Assert.Equal(expectedVendor, vendor.DisplayName);
            Assert.Equal(expectedKey, vendor.Key);
        }

        [Fact]
        public void RenderCardPng_ProducesValid480x270Png()
        {
            byte[] png = KaraokeArtworkGenerator.RenderCardPng("Sound Choice", "CD+G KARAOKE", 0x0B2545, 0xF59E0B);

            // PNG signature
            Assert.True(png.Length > 1000);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);

            // Width & Height in IHDR (big-endian at offset 16..23)
            int w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            int h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            Assert.Equal(KaraokeArtworkGenerator.CardWidth, w);
            Assert.Equal(KaraokeArtworkGenerator.CardHeight, h);
        }

        [Fact]
        public void Sync_WithVendorArtworkEnabled_GeneratesOnceLinksPerTrackAndWritesStudioNfo()
        {
            string mirrorDir = Path.Combine(_tempDir, "Library");
            string artDir = Path.Combine(_tempDir, "Artwork");

            var tracks = new List<KaraokeTrack>
            {
                new KaraokeTrack
                {
                    TrackId = "111111112222222233333333",
                    DiscId = "SC8501-01",
                    Artist = "Queen",
                    Title = "Bohemian Rhapsody",
                    SourcePath = "/media/CDG/Main/Sound Choice/SC8501/SC8501-01 - Queen - Bohemian Rhapsody.zip",
                    RelativePath = "Main/Sound Choice/SC8501/SC8501-01 - Queen - Bohemian Rhapsody.zip",
                    Category = "Main",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                },
                new KaraokeTrack
                {
                    TrackId = "444444445555555566666666",
                    DiscId = "SF250-04",
                    Artist = "Queen",
                    Title = "Don't Stop Me Now",
                    SourcePath = "/media/CDG/Main/Sunfly/SF250/SF250-04 - Queen - Don't Stop Me Now.zip",
                    RelativePath = "Main/Sunfly/SF250/SF250-04 - Queen - Don't Stop Me Now.zip",
                    Category = "Main",
                    MediaKind = KaraokeMediaKind.ZipCdgMp3
                }
            };

            var sync = new KaraokeMirrorSync();
            var opts = new MirrorSyncOptions
            {
                MirrorRootPath = mirrorDir,
                ArtworkDirectory = artDir,
                StreamBaseUrl = "http://10.10.10.170:8096",
                StreamTokenSecret = "secret",
                LayoutMode = MirrorLayoutMode.ByArtist,
                WriteNfoFiles = true,
                GenerateVendorArtwork = true
            };

            var first = sync.Sync(tracks, opts);
            Assert.Equal(6, first.Written); // 2 strm + 2 nfo + 2 track pngs

            Assert.True(File.Exists(Path.Combine(artDir, "sound-choice.png")));
            Assert.True(File.Exists(Path.Combine(artDir, "sunfly.png")));
            Assert.True(File.Exists(Path.Combine(artDir, "artist-folder.png")));

            string queenDir = Path.Combine(mirrorDir, "Queen");
            Assert.True(File.Exists(Path.Combine(queenDir, "folder.png")));
            Assert.True(File.Exists(Path.Combine(queenDir, "k11111111_Queen - Bohemian Rhapsody [SC8501-01].png")));
            Assert.True(File.Exists(Path.Combine(queenDir, "k44444444_Queen - Don't Stop Me Now [SF250-04].png")));

            var nfo = XDocument.Load(Path.Combine(queenDir, "k11111111_Queen - Bohemian Rhapsody [SC8501-01].nfo"));
            Assert.Equal("Sound Choice", nfo.Root?.Element("studio")?.Value);

            // Second sync must be 100% idempotent (0 written, 6 unchanged)
            var second = sync.Sync(tracks, opts);
            Assert.Equal(0, second.Written);
            Assert.Equal(6, second.Unchanged);
        }

        [Fact]
        public void Resolve_AppliesOptionalCustomVendorsJsonOverrides()
        {
            string vendorsJson = Path.Combine(_tempDir, "vendors.json");
            File.WriteAllText(vendorsJson, @"{
                ""MYB"": { ""DisplayName"": ""My Boutique Brand"", ""PrimaryRgb"": ""#112233"", ""AccentRgb"": ""#FFAA00"" },
                ""LOC"": ""Local Karaoke Co""
            }");

            var customMap = KaraokeVendorResolver.LoadCustomVendorMap(vendorsJson);
            Assert.Equal(2, customMap.Count);

            var t1 = new KaraokeTrack
            {
                DiscId = "MYB001-05",
                RelativePath = "Downloads/MYB001-05 - Artist - Song.zip",
                MediaKind = KaraokeMediaKind.ZipCdgMp3
            };
            var v1 = KaraokeVendorResolver.Resolve(t1, customMap);
            Assert.Equal("My Boutique Brand", v1.DisplayName);
            Assert.Equal("my-boutique-brand", v1.Key);
            Assert.Equal(0x112233u, v1.PrimaryRgb);
            Assert.Equal(0xFFAA00u, v1.AccentRgb);

            var t2 = new KaraokeTrack
            {
                DiscId = "LOC99-01",
                RelativePath = "Downloads/LOC99-01 - Artist - Song.zip",
                MediaKind = KaraokeMediaKind.ZipCdgMp3
            };
            var v2 = KaraokeVendorResolver.Resolve(t2, customMap);
            Assert.Equal("Local Karaoke Co", v2.DisplayName);
            Assert.Equal("local-karaoke-co", v2.Key);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }
    }
}

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Scanning;
using Xunit;

namespace Emby.Karaoke.Tests
{
    public class KaraokeArchiveScannerTests : IDisposable
    {
        private readonly string _tempRoot;

        public KaraokeArchiveScannerTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "emby_karaoke_scan_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        [Fact]
        public void Scan_FindsZipLooseCdgAndVideoWhileIgnoringAuxiliaryFiles()
        {
            string mainDir = Path.Combine(_tempRoot, "Main");
            string videoDir = Path.Combine(_tempRoot, "Skandinavisk", "Mpg");
            Directory.CreateDirectory(mainDir);
            Directory.CreateDirectory(videoDir);

            // Valid zip with cdg + mp3
            string validZip = Path.Combine(mainDir, "AH2000-05 - Hollies, The - Long Cool Woman.zip");
            CreateDummyZip(validZip, ("song.cdg", new byte[128]), ("song.mp3", new byte[256]));

            // Invalid zip (missing cdg)
            string invalidZip = Path.Combine(mainDir, "BAD-01 - Nobody - Broken.zip");
            CreateDummyZip(invalidZip, ("readme.txt", new byte[32]));

            // Loose cdg + mp3 pair
            File.WriteAllBytes(Path.Combine(mainDir, "KV01-01 - Anouk - Girl.cdg"), new byte[128]);
            File.WriteAllBytes(Path.Combine(mainDir, "KV01-01 - Anouk - Girl.mp3"), new byte[256]);

            // Orphan cdg without audio
            File.WriteAllBytes(Path.Combine(mainDir, "ORPHAN-01 - Solo - Missing Audio.cdg"), new byte[128]);

            // Video file
            File.WriteAllBytes(Path.Combine(videoDir, "NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg"), new byte[512]);

            // Ignored auxiliary files
            File.WriteAllText(Path.Combine(mainDir, "AH2000-05 - Hollies, The - Long Cool Woman.zip.kmh"), "kmh");
            File.WriteAllText(Path.Combine(mainDir, "Thumbs.db"), "db");
            File.WriteAllText(Path.Combine(mainDir, "notes.nfo"), "<nfo/>");

            var scanner = new KaraokeArchiveScanner();
            var (tracks, scannedFiles, skippedInvalid) = scanner.Scan(_tempRoot, new KaraokeScanOptions
            {
                ValidateZipArchivesOnScan = true,
                NormalizeLastNameFirst = true
            });

            Assert.Equal(9, scannedFiles);
            Assert.Equal(2, skippedInvalid); // invalid zip + orphan cdg
            Assert.Equal(3, tracks.Count);

            var zipTrack = tracks.Single(t => t.MediaKind == KaraokeMediaKind.ZipCdgMp3);
            Assert.Equal("The Hollies", zipTrack.Artist);
            Assert.Equal("Long Cool Woman", zipTrack.Title);
            Assert.Equal("Main", zipTrack.Category);

            var looseTrack = tracks.Single(t => t.MediaKind == KaraokeMediaKind.LooseCdgMp3);
            Assert.Equal("Anouk", looseTrack.Artist);
            Assert.EndsWith(".mp3", looseTrack.CompanionAudioPath, StringComparison.OrdinalIgnoreCase);

            var videoTrack = tracks.Single(t => t.MediaKind == KaraokeMediaKind.Video);
            Assert.Equal("Bjørn Eidsvåg", videoTrack.Artist);
            Assert.Equal("Skandinavisk", videoTrack.Category);
        }

        [Fact]
        public void ComputeTrackId_IsDeterministicAndCaseInsensitive()
        {
            string id1 = KaraokeArchiveScanner.ComputeTrackId(@"Main\AH2000\Song.zip");
            string id2 = KaraokeArchiveScanner.ComputeTrackId("main/ah2000/song.zip");
            Assert.Equal(id1, id2);
            Assert.Equal(24, id1.Length);
        }

        private static void CreateDummyZip(string zipPath, params (string Name, byte[] Data)[] entries)
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach (var (name, data) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var s = entry.Open();
                s.Write(data, 0, data.Length);
            }
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Parsing;

namespace Emby.Karaoke.Core.Scanning
{
    public sealed class KaraokeScanOptions
    {
        public bool NormalizeLastNameFirst { get; set; } = true;
        public bool ValidateZipArchivesOnScan { get; set; } = false;
        public bool IncludeVideos { get; set; } = true;
        public bool IncludeZipCdg { get; set; } = true;
        public bool IncludeLooseCdg { get; set; } = true;
    }

    public sealed class KaraokeArchiveScanner
    {
        public static readonly HashSet<string> SupportedVideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".mpg", ".mpeg", ".mpe", ".m2v",
            ".avi", ".divx", ".xvid",
            ".webm", ".ogv",
            ".mov", ".m4v", ".3gp", ".3g2",
            ".wmv", ".asf",
            ".flv", ".f4v",
            ".ts", ".m2ts", ".mts", ".vob",
            ".rm", ".rmvb"
        };

        public static readonly string[] SupportedCompanionAudioExtensions =
        {
            ".mp3", ".wav", ".ogg", ".flac", ".m4a"
        };

        public (List<KaraokeTrack> Tracks, int ScannedFiles, int SkippedInvalidArchives) Scan(
            string rootPath,
            KaraokeScanOptions options = null,
            Action<double> progressCallback = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"Karaoke archive folder not found: '{rootPath}'.");
            }

            options ??= new KaraokeScanOptions();

            string normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var tracks = new List<KaraokeTrack>();
            int scannedFiles = 0;
            int skippedInvalid = 0;

            var allFiles = EnumerateFilesSafe(normalizedRoot, cancellationToken).ToList();
            int total = allFiles.Count;

            for (int i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string filePath = allFiles[i];
                scannedFiles++;

                if (progressCallback != null && total > 0 && (i % 250 == 0 || i == total - 1))
                {
                    progressCallback((double)(i + 1) / total);
                }

                string ext = Path.GetExtension(filePath);
                if (string.IsNullOrEmpty(ext))
                {
                    continue;
                }

                KaraokeMediaKind? mediaKind = null;
                string companionAudio = string.Empty;

                if (options.IncludeZipCdg && ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    if (options.ValidateZipArchivesOnScan && !ContainsCdgAndAudio(filePath))
                    {
                        skippedInvalid++;
                        continue;
                    }

                    mediaKind = KaraokeMediaKind.ZipCdgMp3;
                }
                else if (options.IncludeLooseCdg && ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                {
                    companionAudio = FindCompanionAudioFile(filePath);
                    if (string.IsNullOrEmpty(companionAudio))
                    {
                        skippedInvalid++;
                        continue;
                    }

                    mediaKind = KaraokeMediaKind.LooseCdgMp3;
                }
                else if (options.IncludeVideos && SupportedVideoExtensions.Contains(ext))
                {
                    mediaKind = KaraokeMediaKind.Video;
                }

                if (!mediaKind.HasValue)
                {
                    continue;
                }

                FileInfo info;
                try
                {
                    info = new FileInfo(filePath);
                    if (!info.Exists || info.Length == 0)
                    {
                        skippedInvalid++;
                        continue;
                    }
                }
                catch
                {
                    skippedInvalid++;
                    continue;
                }

                string relativePath = GetRelativePath(normalizedRoot, filePath);
                string category = GetTopLevelCategory(relativePath);
                ParsedKaraokeName parsed = KaraokeFilenameParser.Parse(filePath, options.NormalizeLastNameFirst);

                tracks.Add(new KaraokeTrack
                {
                    TrackId = ComputeTrackId(relativePath),
                    DiscId = parsed.DiscId,
                    Artist = parsed.Artist,
                    RawArtist = parsed.RawArtist,
                    Title = parsed.Title,
                    SourcePath = filePath,
                    CompanionAudioPath = companionAudio,
                    RelativePath = relativePath,
                    Category = category,
                    MediaKind = mediaKind.Value,
                    FileSizeBytes = info.Length,
                    LastWriteUtcTicks = info.LastWriteTimeUtc.Ticks
                });
            }

            return (tracks, scannedFiles, skippedInvalid);
        }

        public static bool ContainsCdgAndAudio(string zipPath)
        {
            try
            {
                using var archive = ZipFile.OpenRead(zipPath);
                bool hasCdg = false;
                bool hasAudio = false;

                foreach (var entry in archive.Entries)
                {
                    if (entry.Length <= 0)
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(entry.Name);
                    if (ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCdg = true;
                    }
                    else if (SupportedCompanionAudioExtensions.Any(a => ext.Equals(a, StringComparison.OrdinalIgnoreCase)))
                    {
                        hasAudio = true;
                    }

                    if (hasCdg && hasAudio)
                    {
                        return true;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        public static string ComputeTrackId(string relativePath)
        {
            string canonical = (relativePath ?? string.Empty).Replace('\\', '/').Trim().ToLowerInvariant();
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(canonical));
            var sb = new StringBuilder(24);
            for (int i = 0; i < 12; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }

            return sb.ToString();
        }

        private static string FindCompanionAudioFile(string cdgPath)
        {
            string dir = Path.GetDirectoryName(cdgPath);
            string baseName = Path.GetFileNameWithoutExtension(cdgPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(baseName))
            {
                return string.Empty;
            }

            foreach (string audioExt in SupportedCompanionAudioExtensions)
            {
                string direct = Path.Combine(dir, baseName + audioExt);
                if (File.Exists(direct))
                {
                    return direct;
                }
            }

            // Case-insensitive fallback for Linux/NAS filesystems
            try
            {
                foreach (string candidate in Directory.EnumerateFiles(dir))
                {
                    string candBase = Path.GetFileNameWithoutExtension(candidate);
                    string candExt = Path.GetExtension(candidate);
                    if (candBase.Equals(baseName, StringComparison.OrdinalIgnoreCase) &&
                        SupportedCompanionAudioExtensions.Any(e => candExt.Equals(e, StringComparison.OrdinalIgnoreCase)))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Ignore directory enumeration failures
            }

            return string.Empty;
        }

        private static IEnumerable<string> EnumerateFilesSafe(string root, CancellationToken cancellationToken)
        {
            var stack = new Stack<string>();
            stack.Push(root);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string currentDir = stack.Pop();

                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(currentDir);
                }
                catch
                {
                    continue;
                }

                foreach (string file in files)
                {
                    yield return file;
                }

                IEnumerable<string> subDirs;
                try
                {
                    subDirs = Directory.EnumerateDirectories(currentDir);
                }
                catch
                {
                    continue;
                }

                foreach (string subDir in subDirs)
                {
                    stack.Push(subDir);
                }
            }
        }

        private static string GetRelativePath(string rootPath, string fullPath)
        {
            string normalizedFull = Path.GetFullPath(fullPath);
            if (normalizedFull.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
            {
                string rel = normalizedFull.Substring(rootPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return rel;
            }

            return Path.GetFileName(fullPath);
        }

        private static string GetTopLevelCategory(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return string.Empty;
            }

            int sep = relativePath.IndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/' });
            return sep > 0 ? relativePath.Substring(0, sep) : string.Empty;
        }
    }
}

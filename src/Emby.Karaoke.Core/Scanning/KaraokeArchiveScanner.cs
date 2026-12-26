using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Parsing;

namespace Emby.Karaoke.Core.Scanning
{
    public sealed class KaraokeScanOptions
    {
        public FilenameNamingConvention NamingConvention { get; set; } = FilenameNamingConvention.AutoDetect;
        public string CustomNamingPattern { get; set; } = string.Empty;
        public bool NormalizeLastNameFirst { get; set; } = true;
        public bool ReplaceUnderscoresWithSpaces { get; set; } = false;
        public bool FallbackToAutoDetect { get; set; } = true;
        public bool ValidateZipArchivesOnScan { get; set; } = false;
        public bool IncludeVideos { get; set; } = true;
        public bool IncludeZipCdg { get; set; } = true;
        public bool IncludeLooseCdg { get; set; } = true;
        public int MaxParallelism { get; set; } = 8;
        public string DefaultLanguage { get; set; } = "English";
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

        private static readonly HashSet<string> SupportedCompanionAudioSet = new HashSet<string>(
            SupportedCompanionAudioExtensions,
            StringComparer.OrdinalIgnoreCase);

        public (List<KaraokeTrack> Tracks, int ScannedFiles, int SkippedInvalidArchives) Scan(
            string rootPath,
            KaraokeScanOptions options = null,
            Action<double> progressCallback = null,
            CancellationToken cancellationToken = default,
            Action<string> logWarning = null)
        {
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                throw new DirectoryNotFoundException($"Karaoke archive folder not found: '{rootPath}'.");
            }

            options ??= new KaraokeScanOptions();

            string normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int maxParallel = Math.Max(1, Math.Min(16, options.MaxParallelism));

            var parseOptions = new KaraokeFilenameParseOptions
            {
                Convention = options.NamingConvention,
                CustomPattern = options.CustomNamingPattern ?? string.Empty,
                NormalizeLastNameFirst = options.NormalizeLastNameFirst,
                ReplaceUnderscoresWithSpaces = options.ReplaceUnderscoresWithSpaces,
                FallbackToAutoDetect = options.FallbackToAutoDetect
            };

            if (parseOptions.Convention == FilenameNamingConvention.CustomTemplate)
            {
                string patternError = KaraokeFilenameParser.ValidateCustomPattern(parseOptions.CustomPattern);
                if (!string.IsNullOrEmpty(patternError))
                {
                    logWarning?.Invoke($"Custom naming pattern is invalid ({patternError}); falling back to Auto-Detect.");
                    parseOptions.Convention = FilenameNamingConvention.AutoDetect;
                }
            }

            // Discover all directories in parallel batches to hide SMB/NAS network round-trip latency
            List<DirectoryInfo> directories = EnumerateDirectoriesParallel(normalizedRoot, maxParallel, cancellationToken);
            int totalDirs = Math.Max(1, directories.Count);

            var tracksBag = new ConcurrentBag<KaraokeTrack>();
            int scannedFiles = 0;
            int skippedInvalid = 0;
            int processedDirs = 0;

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxParallel,
                CancellationToken = cancellationToken
            };

            int warningCount = 0;

            Parallel.ForEach(directories, parallelOptions, dir =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                FileInfo[] files;
                try
                {
                    files = dir.GetFiles();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (Interlocked.Increment(ref warningCount) <= 25)
                    {
                        logWarning?.Invoke($"Skipped unreadable directory '{dir.FullName}': {ex.Message}");
                    }

                    Interlocked.Increment(ref processedDirs);
                    return;
                }

                if (files.Length > 0)
                {
                    Interlocked.Add(ref scannedFiles, files.Length);

                    // Build a local audio lookup only if this folder actually contains any .cdg file
                    Dictionary<string, string> localAudioByStem = null;
                    if (options.IncludeLooseCdg && files.Any(f => f.Extension.Equals(".cdg", StringComparison.OrdinalIgnoreCase)))
                    {
                        localAudioByStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        foreach (FileInfo f in files)
                        {
                            if (SupportedCompanionAudioSet.Contains(f.Extension))
                            {
                                string stem = Path.GetFileNameWithoutExtension(f.Name);
                                if (!localAudioByStem.ContainsKey(stem))
                                {
                                    localAudioByStem[stem] = f.FullName;
                                }
                            }
                        }
                    }

                    foreach (FileInfo info in files)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        try
                        {
                            string ext = info.Extension;
                            if (string.IsNullOrEmpty(ext))
                            {
                                continue;
                            }

                            KaraokeMediaKind? mediaKind = null;
                            string companionAudio = string.Empty;

                            if (options.IncludeZipCdg && ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                            {
                                if (options.ValidateZipArchivesOnScan && !ContainsCdgAndAudio(info.FullName))
                                {
                                    Interlocked.Increment(ref skippedInvalid);
                                    continue;
                                }

                                mediaKind = KaraokeMediaKind.ZipCdgMp3;
                            }
                            else if (options.IncludeLooseCdg && ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                            {
                                string stem = Path.GetFileNameWithoutExtension(info.Name);
                                if (localAudioByStem == null || !localAudioByStem.TryGetValue(stem, out companionAudio))
                                {
                                    Interlocked.Increment(ref skippedInvalid);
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

                            long length = info.Length;
                            if (length == 0)
                            {
                                Interlocked.Increment(ref skippedInvalid);
                                continue;
                            }

                            long lastWriteTicks = info.LastWriteTimeUtc.Ticks;
                            string filePath = info.FullName;
                            string relativePath = GetRelativePath(normalizedRoot, filePath);
                            string category = GetTopLevelCategory(relativePath);
                            ParsedKaraokeName parsed = KaraokeFilenameParser.Parse(filePath, parseOptions);

                            var track = new KaraokeTrack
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
                                FileSizeBytes = length,
                                LastWriteUtcTicks = lastWriteTicks
                            };

                            track.Vendor = KaraokeVendorResolver.Resolve(track).DisplayName;
                            track.Language = KaraokeLanguageResolver.Resolve(track, options.DefaultLanguage);
                            tracksBag.Add(track);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref skippedInvalid);
                            if (Interlocked.Increment(ref warningCount) <= 25)
                            {
                                logWarning?.Invoke($"Skipped problematic file '{info.FullName}': {ex.Message}");
                            }
                        }
                    }
                }

                int done = Interlocked.Increment(ref processedDirs);
                if (progressCallback != null && (done % 10 == 0 || done == totalDirs))
                {
                    progressCallback((double)done / totalDirs);
                }
            });

            List<KaraokeTrack> tracks = tracksBag
                .OrderBy(t => t.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (tracks, scannedFiles, skippedInvalid);
        }

        private static List<DirectoryInfo> EnumerateDirectoriesParallel(string rootPath, int maxParallel, CancellationToken cancellationToken)
        {
            var allDirs = new List<DirectoryInfo>();
            var currentLevel = new List<DirectoryInfo> { new DirectoryInfo(rootPath) };

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = maxParallel,
                CancellationToken = cancellationToken
            };

            while (currentLevel.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                allDirs.AddRange(currentLevel);

                var nextLevelBag = new ConcurrentBag<DirectoryInfo>();
                Parallel.ForEach(currentLevel, parallelOptions, dir =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        foreach (DirectoryInfo child in dir.EnumerateDirectories())
                        {
                            nextLevelBag.Add(child);
                        }
                    }
                    catch
                    {
                        // Ignore inaccessible subdirectories
                    }
                });

                currentLevel = nextLevelBag.ToList();
            }

            return allDirs;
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
                    if (entry.Length <= 0 || string.IsNullOrWhiteSpace(entry.Name))
                    {
                        continue;
                    }

                    string normalized = (entry.FullName ?? entry.Name).Replace('\\', '/').TrimStart('/');
                    if (entry.Name.StartsWith("._", StringComparison.Ordinal)
                        || normalized.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)
                        || normalized.IndexOf("/__MACOSX/", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }

                    string ext = Path.GetExtension(entry.Name);
                    if (ext.Equals(".cdg", StringComparison.OrdinalIgnoreCase))
                    {
                        hasCdg = true;
                    }
                    else if (SupportedCompanionAudioSet.Contains(ext))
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

        private static string GetRelativePath(string rootPath, string fullPath)
        {
            if (fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
            {
                return fullPath.Substring(rootPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }

            string normalizedFull = Path.GetFullPath(fullPath);
            if (normalizedFull.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedFull.Substring(rootPath.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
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

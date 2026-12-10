using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Emby.Karaoke.Core.Models;
using Emby.Karaoke.Core.Parsing;
using Emby.Karaoke.Core.Security;

namespace Emby.Karaoke.Core.Library
{
    public sealed class KaraokeTrackMetadata
    {
        public string StrmPath { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string SortTitle { get; set; } = string.Empty;
        public string Studio { get; set; } = string.Empty;
        public string Overview { get; set; } = string.Empty;
        public string Tagline { get; set; } = string.Empty;
        public string Language { get; set; } = string.Empty;
        public string[] Genres { get; set; } = Array.Empty<string>();
        public string[] Tags { get; set; } = Array.Empty<string>();
    }

    public sealed class KaraokeMirrorSync
    {
        private static readonly HashSet<char> InvalidFileNameChars = new HashSet<char>(
            Path.GetInvalidFileNameChars().Concat(new[] { ':', '*', '?', '"', '<', '>', '|', '/', '\\' }));

        private static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

        public (int Written, int Unchanged, int Removed) Sync(
            IReadOnlyList<KaraokeTrack> tracks,
            MirrorSyncOptions options,
            Action<double> progressCallback = null,
            CancellationToken cancellationToken = default,
            Action<string> logWarning = null)
        {
            var result = SyncWithMetadata(tracks, options, progressCallback, cancellationToken, logWarning);
            return (result.Written, result.Unchanged, result.Removed);
        }

        public (int Written, int Unchanged, int Removed, IReadOnlyDictionary<string, KaraokeTrackMetadata> TrackMetadataByStrmPath) SyncWithMetadata(
            IReadOnlyList<KaraokeTrack> tracks,
            MirrorSyncOptions options,
            Action<double> progressCallback = null,
            CancellationToken cancellationToken = default,
            Action<string> logWarning = null)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (string.IsNullOrWhiteSpace(options.MirrorRootPath))
            {
                throw new ArgumentException("MirrorRootPath must be configured.", nameof(options));
            }

            string mirrorRoot = Path.GetFullPath(options.MirrorRootPath);
            Directory.CreateDirectory(mirrorRoot);

            string baseUrl = (options.StreamBaseUrl ?? string.Empty).Trim().TrimEnd('/');

            // Use case-sensitive path tracking on Linux/macOS (ext4/APFS) and canonicalize folder casing
            // so mixed-case artists like "ABBA" and "Abba" merge into a single artist folder instead of
            // causing DirectoryNotFoundException on case-sensitive Linux filesystems.
            bool isCaseSensitiveFs = Path.DirectorySeparatorChar == '/';
            StringComparer fsComparer = isCaseSensitiveFs ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

            var canonicalFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var expectedFiles = new HashSet<string>(fsComparer);
            var usedBasePaths = new HashSet<string>(fsComparer);
            var distinctFolders = new HashSet<string>(fsComparer);
            var trackMetadataByStrmPath = new Dictionary<string, KaraokeTrackMetadata>(fsComparer);
            var workItems = new List<(KaraokeTrack Track, KaraokeVendorInfo Vendor, KaraokeTrackMetadata Metadata, string BasePath, string StrmPath, string NfoPath)>(tracks.Count);

            string artworkDir = string.Empty;
            string artistFolderAsset = string.Empty;
            var vendorAssetMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (options.GenerateVendorArtwork)
            {
                artworkDir = !string.IsNullOrWhiteSpace(options.ArtworkDirectory)
                    ? Path.GetFullPath(options.ArtworkDirectory)
                    : Path.Combine(Path.GetDirectoryName(mirrorRoot) ?? mirrorRoot, "Artwork");
                Directory.CreateDirectory(artworkDir);
                artistFolderAsset = KaraokeArtworkGenerator.EnsureArtistFolderCardFile(artworkDir);
            }

            string customVendorsPath = options.CustomVendorsFilePath;
            if ((string.IsNullOrWhiteSpace(customVendorsPath) || !File.Exists(customVendorsPath)) && !string.IsNullOrWhiteSpace(artworkDir))
            {
                string inArtwork = Path.Combine(artworkDir, "vendors.json");
                string inParent = Path.Combine(Path.GetDirectoryName(artworkDir) ?? artworkDir, "vendors.json");
                if (File.Exists(inArtwork))
                {
                    customVendorsPath = inArtwork;
                }
                else if (File.Exists(inParent))
                {
                    customVendorsPath = inParent;
                }
            }

            IReadOnlyDictionary<string, KaraokeVendorInfo> customVendors =
                KaraokeVendorResolver.LoadCustomVendorMap(customVendorsPath);

            int total = tracks.Count;

            // Phase 1: deterministically compute all target paths, distinct directories, metadata, and unique vendor artwork assets
            for (int i = 0; i < total; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                KaraokeTrack track = tracks[i];
                KaraokeVendorInfo vendor = KaraokeVendorResolver.Resolve(track, customVendors);

                string rawFolderPath = BuildTargetFolder(mirrorRoot, track, options.LayoutMode);
                if (!canonicalFolders.TryGetValue(rawFolderPath, out string folderPath))
                {
                    folderPath = rawFolderPath;
                    canonicalFolders[rawFolderPath] = folderPath;
                }

                distinctFolders.Add(folderPath);

                string fileStem = BuildSafeFileStem(track);
                string basePath = Path.Combine(folderPath, fileStem);

                if (!usedBasePaths.Add(basePath))
                {
                    string shortId = track.TrackId.Length >= 6 ? track.TrackId.Substring(0, 6) : track.TrackId;
                    basePath = Path.Combine(folderPath, $"{fileStem} ({shortId})");
                    usedBasePaths.Add(basePath);
                }

                string strmPath = basePath + ".strm";
                string nfoPath = basePath + ".nfo";

                expectedFiles.Add(strmPath);
                if (options.WriteNfoFiles)
                {
                    expectedFiles.Add(nfoPath);
                }

                if (options.GenerateVendorArtwork)
                {
                    if (!vendorAssetMap.TryGetValue(vendor.Key, out string assetPath))
                    {
                        assetPath = KaraokeArtworkGenerator.EnsureVendorCardFile(artworkDir, vendor);
                        vendorAssetMap[vendor.Key] = assetPath;
                    }

                    string imgExt = Path.GetExtension(assetPath);
                    expectedFiles.Add(basePath + imgExt);
                }

                KaraokeTrackMetadata metadata = BuildTrackMetadata(
                    track,
                    options.IncludeKaraokeLabelInTitle,
                    vendor,
                    options.DefaultLanguage,
                    strmPath);

                trackMetadataByStrmPath[strmPath] = metadata;
                workItems.Add((track, vendor, metadata, basePath, strmPath, nfoPath));
            }

            if (options.GenerateVendorArtwork && !string.IsNullOrEmpty(artistFolderAsset))
            {
                string folderImgExt = Path.GetExtension(artistFolderAsset);
                foreach (string folder in distinctFolders)
                {
                    if (!string.Equals(folder, mirrorRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        expectedFiles.Add(Path.Combine(folder, "folder" + folderImgExt));
                    }
                }
            }

            var parallelOptions = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount)),
                CancellationToken = cancellationToken
            };

            int warningCount = 0;

            // Phase 2: ensure all target folders exist (and link folder artwork) BEFORE writing files in parallel
            Parallel.ForEach(distinctFolders, parallelOptions, folder =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    Directory.CreateDirectory(folder);

                    if (options.GenerateVendorArtwork &&
                        !string.IsNullOrEmpty(artistFolderAsset) &&
                        !string.Equals(folder, mirrorRoot, StringComparison.OrdinalIgnoreCase))
                    {
                        string folderImgPath = Path.Combine(folder, "folder" + Path.GetExtension(artistFolderAsset));
                        KaraokeArtworkGenerator.EnsureLinkedArtwork(artistFolderAsset, folderImgPath);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    if (Interlocked.Increment(ref warningCount) <= 25)
                    {
                        logWarning?.Invoke($"Could not prepare mirror folder '{folder}': {ex.Message}");
                    }
                }
            });

            // Phase 3: write/verify .strm, .nfo, and hardlinked vendor artwork in parallel with per-track fault isolation
            int written = 0;
            int unchanged = 0;
            int failedTracks = 0;
            int processed = 0;

            Parallel.ForEach(workItems, parallelOptions, item =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    string parentDir = Path.GetDirectoryName(item.StrmPath);
                    if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    string strmContent = BuildStrmContent(item.Track, baseUrl, options.StreamTokenSecret);
                    if (WriteIfChanged(item.StrmPath, strmContent))
                    {
                        Interlocked.Increment(ref written);
                    }
                    else
                    {
                        Interlocked.Increment(ref unchanged);
                    }

                    if (options.WriteNfoFiles)
                    {
                        string nfoContent = BuildNfoContent(item.Track, item.Metadata, options.IndexArtistsAsPeople);
                        if (WriteIfChanged(item.NfoPath, nfoContent))
                        {
                            Interlocked.Increment(ref written);
                        }
                        else
                        {
                            Interlocked.Increment(ref unchanged);
                        }
                    }

                    if (options.GenerateVendorArtwork && vendorAssetMap.TryGetValue(item.Vendor.Key, out string assetPath))
                    {
                        string trackImgPath = item.BasePath + Path.GetExtension(assetPath);
                        if (KaraokeArtworkGenerator.EnsureLinkedArtwork(assetPath, trackImgPath))
                        {
                            Interlocked.Increment(ref written);
                        }
                        else
                        {
                            Interlocked.Increment(ref unchanged);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref failedTracks);
                    if (Interlocked.Increment(ref warningCount) <= 25)
                    {
                        logWarning?.Invoke($"Skipped track '{item.Track.SourcePath}' during mirror sync: {ex.Message}");
                    }
                }

                int done = Interlocked.Increment(ref processed);
                if (progressCallback != null && total > 0 && (done % 250 == 0 || done == total))
                {
                    progressCallback((double)done / total);
                }
            });

            if (failedTracks > 0)
            {
                logWarning?.Invoke($"Mirror sync completed with {failedTracks} skipped track(s); all remaining viable tracks were indexed.");
            }

            int removed = PruneOrphans(mirrorRoot, expectedFiles, cancellationToken);
            return (written, unchanged, removed, trackMetadataByStrmPath);
        }

        public static string BuildStrmContent(KaraokeTrack track, string streamBaseUrl, string streamTokenSecret)
        {
            if (track.MediaKind == KaraokeMediaKind.Video)
            {
                // Emby natively reads local/UNC file paths inside .strm files and handles Direct Play or Premiere transcoding.
                return track.SourcePath;
            }

            string normalizedBase = (streamBaseUrl ?? string.Empty).Trim().TrimEnd('/');
            if (normalizedBase.EndsWith("/emby", StringComparison.OrdinalIgnoreCase))
            {
                normalizedBase = normalizedBase.Substring(0, normalizedBase.Length - 5);
            }

            string token = StreamTokenService.ComputeToken(streamTokenSecret, track.TrackId);
            string query = string.IsNullOrEmpty(token) ? string.Empty : $"?token={token}";
            return $"{normalizedBase}/emby/Karaoke/Stream/{track.TrackId}.mp4{query}";
        }

        public static KaraokeTrackMetadata BuildTrackMetadata(
            KaraokeTrack track,
            bool includeKaraokeLabelInTitle,
            KaraokeVendorInfo vendor = null,
            string defaultLanguage = "English",
            string strmPath = "")
        {
            vendor ??= KaraokeVendorResolver.Resolve(track);
            string language = !string.IsNullOrWhiteSpace(track.Language)
                ? track.Language.Trim()
                : KaraokeLanguageResolver.Resolve(track, defaultLanguage);

            string displayTitle = $"{track.Artist} - {track.Title}";
            if (includeKaraokeLabelInTitle)
            {
                displayTitle += " [Karaoke]";
            }

            string formatTag = track.MediaKind == KaraokeMediaKind.Video ? "Karaoke Video" : "CDG";
            string formatLabel = track.MediaKind == KaraokeMediaKind.Video ? "Video" : "CD+G";

            var plotParts = new List<string>
            {
                $"Karaoke ({formatLabel})",
                $"Vendor: {vendor.DisplayName}",
                $"Artist: {track.Artist}",
                $"Song: {track.Title}"
            };

            if (!string.IsNullOrWhiteSpace(language))
            {
                plotParts.Add($"Language: {language}");
            }

            if (!string.IsNullOrWhiteSpace(track.DiscId))
            {
                plotParts.Add($"Disc: {track.DiscId}");
            }

            if (!string.IsNullOrWhiteSpace(track.Category))
            {
                plotParts.Add($"Collection: {track.Category}");
            }

            string tagline = string.IsNullOrWhiteSpace(track.DiscId)
                ? vendor.DisplayName
                : $"{vendor.DisplayName} — {track.DiscId}";

            var genres = new List<string>();
            AddUnique(genres, "Karaoke");
            AddUnique(genres, language);

            var tags = new List<string>();
            AddUnique(tags, "Karaoke");
            AddUnique(tags, formatTag);
            AddUnique(tags, language);
            AddUnique(tags, track.Category);

            return new KaraokeTrackMetadata
            {
                StrmPath = strmPath ?? string.Empty,
                Title = displayTitle,
                SortTitle = displayTitle,
                Studio = vendor.DisplayName,
                Overview = string.Join(" | ", plotParts),
                Tagline = tagline,
                Language = language ?? string.Empty,
                Genres = genres.ToArray(),
                Tags = tags.ToArray()
            };
        }

        public static string BuildNfoContent(KaraokeTrack track, bool includeKaraokeLabelInTitle, bool indexArtistsAsPeople = false, KaraokeVendorInfo vendor = null, string defaultLanguage = "English")
        {
            KaraokeTrackMetadata metadata = BuildTrackMetadata(track, includeKaraokeLabelInTitle, vendor, defaultLanguage);
            return BuildNfoContent(track, metadata, indexArtistsAsPeople);
        }

        public static string BuildNfoContent(KaraokeTrack track, KaraokeTrackMetadata metadata, bool indexArtistsAsPeople = false)
        {
            var root = new XElement("movie",
                new XElement("title", metadata.Title),
                new XElement("sorttitle", metadata.SortTitle),
                new XElement("artist", track.Artist),
                new XElement("studio", metadata.Studio),
                new XElement("plot", metadata.Overview),
                new XElement("tagline", metadata.Tagline));

            foreach (string genre in metadata.Genres)
            {
                root.Add(new XElement("genre", genre));
            }

            foreach (string tag in metadata.Tags)
            {
                root.Add(new XElement("tag", tag));
            }

            if (indexArtistsAsPeople && !string.IsNullOrWhiteSpace(track.Artist) && !string.Equals(track.Artist, "Unknown Artist", StringComparison.OrdinalIgnoreCase))
            {
                root.Add(new XElement("actor",
                    new XElement("name", track.Artist),
                    new XElement("role", "Karaoke Artist"),
                    new XElement("type", "Actor")));
            }

            // Keep lockdata=false because remote metadata fetchers and savers are disabled on the Karaoke library;
            // locking items prevents Emby from importing future plugin NFO improvements (new tags, genres, languages, studios).
            root.Add(
                new XElement("uniqueid",
                    new XAttribute("type", "karaokeid"),
                    new XAttribute("default", "true"),
                    track.TrackId),
                new XElement("lockdata", "false"));

            var doc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
            using var ms = new MemoryStream();
            using (var writer = new StreamWriter(ms, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                doc.Save(writer);
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }

        private static void AddUnique(List<string> list, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string trimmed = value.Trim();
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            list.Add(trimmed);
        }

        public static string SanitizePathSegment(string input, int maxLength = 100)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return "Unknown";
            }

            var sb = new StringBuilder(input.Length);
            foreach (char c in input.Trim())
            {
                sb.Append(InvalidFileNameChars.Contains(c) ? '_' : c);
            }

            string cleaned = sb.ToString().Trim().TrimEnd('.');
            if (cleaned.Length > maxLength)
            {
                cleaned = cleaned.Substring(0, maxLength).TrimEnd(' ', '.');
            }

            if (string.IsNullOrWhiteSpace(cleaned))
            {
                cleaned = "Unknown";
            }

            if (WindowsReservedNames.Contains(cleaned))
            {
                cleaned = "_" + cleaned;
            }

            return cleaned;
        }

        private static string BuildTargetFolder(string mirrorRoot, KaraokeTrack track, MirrorLayoutMode layoutMode)
        {
            switch (layoutMode)
            {
                case MirrorLayoutMode.ByCategoryAndArtist:
                    string category = string.IsNullOrWhiteSpace(track.Category) ? "General" : SanitizePathSegment(track.Category, 60);
                    return Path.Combine(mirrorRoot, category, SanitizePathSegment(track.Artist, 80));

                case MirrorLayoutMode.PreserveSourceFolders:
                    string relDir = Path.GetDirectoryName(track.RelativePath);
                    if (string.IsNullOrWhiteSpace(relDir))
                    {
                        return mirrorRoot;
                    }

                    string[] segments = relDir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, '/' }, StringSplitOptions.RemoveEmptyEntries);
                    string path = mirrorRoot;
                    foreach (string seg in segments)
                    {
                        path = Path.Combine(path, SanitizePathSegment(seg, 80));
                    }

                    return path;

                case MirrorLayoutMode.ByArtist:
                default:
                    return Path.Combine(mirrorRoot, SanitizePathSegment(track.Artist, 80));
            }
        }

        private static string BuildSafeFileStem(KaraokeTrack track)
        {
            string shortId = !string.IsNullOrWhiteSpace(track.TrackId)
                ? (track.TrackId.Length >= 8 ? track.TrackId.Substring(0, 8) : track.TrackId)
                : "00000000";

            // Prefix with a unique per-track ID token so files inside any folder never start with
            // "<ParentFolderName> - ...", which otherwise causes Emby's Multi-Version grouping rule
            // to collapse multiple songs by the same artist into a single merged library entry.
            // Emby displays the clean "Artist - Title" name from the companion .nfo <title> element.
            string stem = string.IsNullOrWhiteSpace(track.DiscId)
                ? $"k{shortId}_{track.Artist} - {track.Title}"
                : $"k{shortId}_{track.Artist} - {track.Title} [{track.DiscId}]";

            return SanitizePathSegment(stem, 130);
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        private static bool WriteIfChanged(string path, string content)
        {
            byte[] expectedBytes = Utf8NoBom.GetBytes(content);

            if (File.Exists(path))
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Length == expectedBytes.Length)
                    {
                        byte[] existingBytes = File.ReadAllBytes(path);
                        if (BytesEqual(existingBytes, expectedBytes))
                        {
                            return false;
                        }
                    }
                }
                catch
                {
                    // Rewrite if unreadable
                }
            }

            File.WriteAllBytes(path, expectedBytes);
            return true;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static int PruneOrphans(string mirrorRoot, HashSet<string> expectedFiles, CancellationToken cancellationToken)
        {
            int removed = 0;

            foreach (string file in Directory.EnumerateFiles(mirrorRoot, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string ext = Path.GetExtension(file);
                if (!ext.Equals(".strm", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!expectedFiles.Contains(file))
                {
                    try
                    {
                        File.Delete(file);
                        removed++;
                    }
                    catch
                    {
                        // Ignore transient file locks
                    }
                }
            }

            // Clean up empty directories bottom-up
            var dirs = Directory.EnumerateDirectories(mirrorRoot, "*", SearchOption.AllDirectories)
                .OrderByDescending(d => d.Length)
                .ToList();

            foreach (string dir in dirs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    {
                        Directory.Delete(dir);
                    }
                }
                catch
                {
                    // Ignore transient locks
                }
            }

            return removed;
        }
    }
}

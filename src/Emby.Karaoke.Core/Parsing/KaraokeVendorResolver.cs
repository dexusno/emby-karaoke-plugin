using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Parsing
{
    public sealed class KaraokeVendorInfo
    {
        public string Key { get; set; } = "cdg";
        public string DisplayName { get; set; } = "CD+G Karaoke";
        public string FormatBadge { get; set; } = "CD+G KARAOKE";
        public uint PrimaryRgb { get; set; } = 0x1E3A8A;
        public uint AccentRgb { get; set; } = 0x38BDF8;
    }

    public static class KaraokeVendorResolver
    {
        private static readonly Regex LeadingLettersRegex = new Regex("^([A-Za-z]{2,8})", RegexOptions.Compiled);
        private static readonly Regex DiscCodeFolderRegex = new Regex("^[A-Za-z]{1,6}[0-9]{2,}", RegexOptions.Compiled);

        private static readonly HashSet<string> GenericContainerFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "main", "main2", "download", "downloaded", "downloads", "special",
            "video", "videos", "mpg", "avi", "mp4", "mkv", "div", "misc",
            "new folder", "karaoke", "cdg", "skandinavisk", "scandinavian", "temp"
        };

        private static readonly Dictionary<string, KaraokeVendorInfo> PrefixMap =
            new Dictionary<string, KaraokeVendorInfo>(StringComparer.OrdinalIgnoreCase)
            {
                // Sound Choice
                ["SC"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),

                // Sunfly family
                ["SF"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFKK"] = Make("sunfly-kool", "Sunfly Kool", 0x7C2D12, 0xFB923C),
                ["SFG"] = Make("sunfly-gold", "Sunfly Gold", 0x422006, 0xEAB308),
                ["SFMW"] = Make("sunfly-most-wanted", "Sunfly Most Wanted", 0x431407, 0xF59E0B),

                // Karaoke Version
                ["KV"] = Make("karaoke-version", "Karaoke Version", 0x082F49, 0x06B6D4),

                // Custom / CCHM
                ["CCHM"] = Make("cchm", "CCHM Karaoke", 0x1E1B4B, 0x818CF8),

                // Zoom family
                ["ZM"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMP"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMGY"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMVS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMJB"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMH"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMAS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMCS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),

                // Legends
                ["LG"] = Make("legends", "Legends", 0x4C0519, 0xFB7185),
                ["LGB"] = Make("legends-broadway", "Legends Broadway", 0x500724, 0xF43F5E),

                // Top Hits Monthly / Pop Hits Monthly
                ["THM"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THR"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THMF"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THME"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THP"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THMP"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["PH"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHM"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHU"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHC"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHR"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),

                // Major Classic CD+G Vendors
                ["DK"] = Make("dk-karaoke", "DK Karaoke", 0x1E293B, 0x38BDF8),
                ["AH"] = Make("all-hits", "All Hits", 0x0F172A, 0x22D3EE),
                ["SD"] = Make("star-disk", "Star Disk", 0x312E81, 0xA5B4FC),
                ["CB"] = Make("chartbuster", "Chartbuster", 0x450A0A, 0xEF4444),
                ["VS"] = Make("vocal-star", "Vocal Star", 0x14532D, 0x4ADE80),
                ["MM"] = Make("music-maestro", "Music Maestro", 0x3F1D38, 0xE879F9),
                ["PI"] = Make("pioneer", "Pioneer", 0x450A0A, 0xF87171),
                ["BSK"] = Make("backstage", "Backstage", 0x1C1917, 0xFBBF24),
                ["RS"] = Make("radio-starz", "Radio Starz", 0x0C4A6E, 0x38BDF8),
                ["RSZ"] = Make("radio-starz", "Radio Starz", 0x0C4A6E, 0x38BDF8),
                ["EZH"] = Make("easy-hits", "Easy Hits", 0x134E4A, 0x2DD4BF),
                ["EZSP"] = Make("easy-hits", "Easy Hits", 0x134E4A, 0x2DD4BF),
                ["ET"] = Make("essential-top-ten", "Essential Top Ten", 0x1E1B4B, 0x6366F1),
                ["TU"] = Make("top-tunes", "Top Tunes", 0x0F766E, 0x5EEAD4),
                ["BL"] = Make("bassline-legends", "Bassline Legends", 0x2E1065, 0xA78BFA),
                ["SGB"] = Make("sweet-georgia-brown", "Sweet Georgia Brown", 0x451A03, 0xFBBF24),
                ["PS"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["PT"] = Make("party-tyme", "Party Tyme", 0x581C87, 0xD946EF),
                ["PR"] = Make("priddis", "Priddis", 0x1E3A8A, 0x93C5FD),
                ["ME"] = Make("mr-entertainment", "Mr Entertainment", 0x312E81, 0x818CF8),
                ["NT"] = Make("nutech", "Nutech CDG", 0x1E293B, 0x94A3B8),
                ["MH"] = Make("megahits", "Megahits CDG", 0x701A75, 0xF472B6),
                ["SAV"] = Make("sav-p", "SAV P", 0x1F2937, 0x60A5FA),
                ["SO"] = Make("standing-ovation", "Standing Ovation", 0x4C0519, 0xFDA4AF),
                ["SQ"] = Make("star-quest", "Star Quest", 0x0F172A, 0xFACC15),
                ["TT"] = Make("tip-top", "Tip Top", 0x065F46, 0x6EE7B7),
                ["DIS"] = Make("disney", "Disney Karaoke", 0x1D4ED8, 0x93C5FD),

                // Scandinavian collections
                ["SVENSK"] = Make("svensk-karaoke", "Svensk Karaoke", 0x004B87, 0xFECC02),
                ["SVENSKV"] = Make("svensk-karaoke", "Svensk Karaoke", 0x004B87, 0xFECC02),
                ["NORSK"] = Make("norsk-karaoke", "Norsk Karaoke", 0x7F1D1D, 0x3B82F6),
                ["NORSKMPG"] = Make("norsk-karaoke", "Norsk Karaoke", 0x7F1D1D, 0x3B82F6),
                ["DANSK"] = Make("dansk-karaoke", "Dansk Karaoke", 0x991B1B, 0xF8FAFC)
            };

        private static readonly Dictionary<string, KaraokeVendorInfo> FolderAliasMap =
            new Dictionary<string, KaraokeVendorInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["Sound Choice"] = PrefixMap["SC"],
                ["Sunfly"] = PrefixMap["SF"],
                ["Sunfly Gold"] = PrefixMap["SFG"],
                ["Sunfly Kool Karaoke"] = PrefixMap["SFKK"],
                ["Sunfly Most Wanted"] = PrefixMap["SFMW"],
                ["KaraokeVersion"] = PrefixMap["KV"],
                ["Karaoke Version"] = PrefixMap["KV"],
                ["CCHM"] = PrefixMap["CCHM"],
                ["Zoom"] = PrefixMap["ZM"],
                ["Zoom Platinum Artists"] = PrefixMap["ZM"],
                ["Legends"] = PrefixMap["LG"],
                ["Legends Broadway"] = PrefixMap["LGB"],
                ["Top Hits Monthly"] = PrefixMap["THM"],
                ["Pop Hits Monthly"] = PrefixMap["PHM"],
                ["DKkaraoke"] = PrefixMap["DK"],
                ["DK Karaoke"] = PrefixMap["DK"],
                ["All Hits"] = PrefixMap["AH"],
                ["Star Disk"] = PrefixMap["SD"],
                ["ChartBusters"] = PrefixMap["CB"],
                ["Chartbuster"] = PrefixMap["CB"],
                ["Vocal-Star"] = PrefixMap["VS"],
                ["Vocal Star"] = PrefixMap["VS"],
                ["Music Maestro"] = PrefixMap["MM"],
                ["Pioneer"] = PrefixMap["PI"],
                ["Backstage"] = PrefixMap["BSK"],
                ["Radio Starz"] = PrefixMap["RSZ"],
                ["Easy Hits"] = PrefixMap["EZH"],
                ["Essential Top Ten"] = PrefixMap["ET"],
                ["Top Tunes"] = PrefixMap["TU"],
                ["Bassline Legends"] = PrefixMap["BL"],
                ["Sweet Georgia Brown"] = PrefixMap["SGB"],
                ["Pocket Songs"] = PrefixMap["PS"],
                ["Party Tyme-SyberSound"] = PrefixMap["PT"],
                ["Priddis"] = PrefixMap["PR"],
                ["Mr Entertainment"] = PrefixMap["ME"],
                ["Nutech CDG"] = PrefixMap["NT"],
                ["Megahits CDG"] = PrefixMap["MH"],
                ["SAV P"] = PrefixMap["SAV"],
                ["Standing Ovation"] = PrefixMap["SO"],
                ["Star Quest"] = PrefixMap["SQ"],
                ["Tip Top"] = PrefixMap["TT"],
                ["Disney"] = PrefixMap["DIS"],
                ["Svensk"] = PrefixMap["SVENSK"],
                ["Norsk"] = PrefixMap["NORSK"],
                ["Ameri-Sing"] = Make("ameri-sing", "Ameri-Sing", 0x1E3A8A, 0xEF4444),
                ["Bright Spark Karaoke"] = Make("bright-spark", "Bright Spark", 0x713F12, 0xFACC15),
                ["Druid Performance Tracks"] = Make("druid", "Druid Tracks", 0x14532D, 0x86EFAC),
                ["Pro Hits"] = Make("pro-hits", "Pro Hits", 0x1E293B, 0x38BDF8),
                ["Pro Trax"] = Make("pro-trax", "Pro Trax", 0x1E293B, 0x22D3EE),
                ["Retro Classics"] = Make("retro-classics", "Retro Classics", 0x581C87, 0xF59E0B),
                ["Rising Star"] = Make("rising-star", "Rising Star", 0x1E1B4B, 0xFBBF24)
            };

        public static KaraokeVendorInfo Resolve(KaraokeTrack track)
        {
            if (track == null)
            {
                return DefaultCdg();
            }

            string formatBadge = track.MediaKind == KaraokeMediaKind.Video ? "KARAOKE VIDEO" : "CD+G KARAOKE";

            // 1. Check structured vendor folder names in relative path (e.g. Main/Sound Choice/SC8100/...)
            KaraokeVendorInfo fromPath = ResolveFromRelativePath(track.RelativePath);
            if (fromPath != null)
            {
                return CloneWithFormat(fromPath, formatBadge);
            }

            // 2. Check DiscID alphabetic prefix (e.g. SC8501-01 -> SC -> Sound Choice)
            KaraokeVendorInfo fromDisc = ResolveFromDiscId(track.DiscId);
            if (fromDisc != null)
            {
                return CloneWithFormat(fromDisc, formatBadge);
            }

            // 3. Fallback: custom vendor folder under Main/ or Main2/ if not a generic disc code
            KaraokeVendorInfo customFolderVendor = ResolveCustomFolderVendor(track.RelativePath);
            if (customFolderVendor != null)
            {
                return CloneWithFormat(customFolderVendor, formatBadge);
            }

            // 4. Clean format fallback
            if (track.MediaKind == KaraokeMediaKind.Video)
            {
                return new KaraokeVendorInfo
                {
                    Key = "karaoke-video",
                    DisplayName = "Karaoke Video",
                    FormatBadge = "KARAOKE VIDEO",
                    PrimaryRgb = 0x3B0764,
                    AccentRgb = 0xE879F9
                };
            }

            return DefaultCdg();
        }

        private static KaraokeVendorInfo ResolveFromRelativePath(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }

            string dir = Path.GetDirectoryName(relativePath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                return null;
            }

            string[] segments = dir.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string seg in segments)
            {
                string trimmed = seg.Trim();
                if (FolderAliasMap.TryGetValue(trimmed, out KaraokeVendorInfo exact))
                {
                    return exact;
                }

                // Prefix check on folder names like NORSK01, SVENSK05, SFG031, SFMW846
                Match m = LeadingLettersRegex.Match(trimmed);
                if (m.Success && PrefixMap.TryGetValue(m.Groups[1].Value, out KaraokeVendorInfo byFolderPrefix))
                {
                    return byFolderPrefix;
                }
            }

            return null;
        }

        private static KaraokeVendorInfo ResolveFromDiscId(string discId)
        {
            if (string.IsNullOrWhiteSpace(discId))
            {
                return null;
            }

            Match m = LeadingLettersRegex.Match(discId.Trim());
            if (!m.Success)
            {
                return null;
            }

            string letters = m.Groups[1].Value;
            if (PrefixMap.TryGetValue(letters, out KaraokeVendorInfo exact))
            {
                return exact;
            }

            // Try progressively shorter prefixes (e.g., SFKK -> SF, ZMP -> ZM, NORSKMPG -> NORSK)
            for (int len = letters.Length - 1; len >= 2; len--)
            {
                string sub = letters.Substring(0, len);
                if (PrefixMap.TryGetValue(sub, out KaraokeVendorInfo partial))
                {
                    return partial;
                }
            }

            return null;
        }

        private static KaraokeVendorInfo ResolveCustomFolderVendor(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return null;
            }

            string dir = Path.GetDirectoryName(relativePath);
            if (string.IsNullOrWhiteSpace(dir))
            {
                return null;
            }

            string[] segments = dir.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            bool hasKnownTopContainer = segments.Length >= 2 &&
                (segments[0].Equals("Main", StringComparison.OrdinalIgnoreCase) ||
                 segments[0].Equals("Main2", StringComparison.OrdinalIgnoreCase) ||
                 !string.IsNullOrEmpty(KaraokeLanguageResolver.Resolve(new KaraokeTrack { RelativePath = segments[0] + "/x.zip" }, string.Empty)));

            if (hasKnownTopContainer)
            {
                string candidate = segments[1].Trim();
                if (!string.IsNullOrWhiteSpace(candidate) &&
                    !GenericContainerFolders.Contains(candidate) &&
                    !DiscCodeFolderRegex.IsMatch(candidate))
                {
                    string key = Slugify(candidate);
                    uint hash = StableHash(key);
                    uint[] palettePrimary = { 0x0F172A, 0x1E1B4B, 0x064E3B, 0x3B0764, 0x450A0A, 0x0C4A6E };
                    uint[] paletteAccent = { 0x38BDF8, 0xF59E0B, 0x10B981, 0xC084FC, 0xFB7185, 0x22D3EE };
                    return Make(key, candidate, palettePrimary[hash % palettePrimary.Length], paletteAccent[(hash / 7) % paletteAccent.Length]);
                }
            }

            return null;
        }

        private static KaraokeVendorInfo CloneWithFormat(KaraokeVendorInfo src, string formatBadge)
        {
            bool isVideo = string.Equals(formatBadge, "KARAOKE VIDEO", StringComparison.Ordinal);
            return new KaraokeVendorInfo
            {
                Key = isVideo ? src.Key + "-video" : src.Key,
                DisplayName = src.DisplayName,
                FormatBadge = formatBadge,
                PrimaryRgb = src.PrimaryRgb,
                AccentRgb = src.AccentRgb
            };
        }

        private static KaraokeVendorInfo DefaultCdg()
        {
            return new KaraokeVendorInfo
            {
                Key = "cdg-karaoke",
                DisplayName = "CD+G Karaoke",
                FormatBadge = "CD+G KARAOKE",
                PrimaryRgb = 0x0F172A,
                AccentRgb = 0x38BDF8
            };
        }

        private static KaraokeVendorInfo Make(string key, string displayName, uint primaryRgb, uint accentRgb)
        {
            return new KaraokeVendorInfo
            {
                Key = key,
                DisplayName = displayName,
                FormatBadge = "CD+G KARAOKE",
                PrimaryRgb = primaryRgb,
                AccentRgb = accentRgb
            };
        }

        private static string Slugify(string value)
        {
            var chars = value.ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-')
                .ToArray();
            string s = new string(chars);
            while (s.Contains("--"))
            {
                s = s.Replace("--", "-");
            }

            s = s.Trim('-');
            return string.IsNullOrEmpty(s) ? "cdg-karaoke" : s;
        }

        private static uint StableHash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char c in s)
                {
                    h ^= c;
                    h *= 16777619;
                }

                return h;
            }
        }
    }
}

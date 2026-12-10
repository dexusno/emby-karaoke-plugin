using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Parsing
{
    public sealed class KaraokeVendorInfo
    {
        public string Key { get; set; } = "cdg-karaoke";
        public string DisplayName { get; set; } = "CD+G Karaoke";
        public string FormatBadge { get; set; } = "CD+G KARAOKE";
        public uint PrimaryRgb { get; set; } = 0x1E3A8A;
        public uint AccentRgb { get; set; } = 0x38BDF8;
    }

    /// <summary>
    /// Resolves karaoke manufacturers/vendors from optional user overrides (vendors.json),
    /// directory hierarchy, 160+ worldwide CD+G DiscID prefixes, and dynamic custom vendor folders.
    /// Zero audio/zip probing is performed so 28,000+ track libraries scan in seconds.
    /// </summary>
    public static class KaraokeVendorResolver
    {
        private static readonly Regex LeadingLettersRegex = new Regex("^([A-Za-z]{2,10})", RegexOptions.Compiled);
        private static readonly Regex DiscCodeFolderRegex = new Regex("^[A-Za-z]{1,6}[0-9]{2,}", RegexOptions.Compiled);

        // Zero-dependency parser for optional vendors.json entries:
        // Supports both `"PREFIX": "Brand Name"` and `"PREFIX": { "DisplayName": "Brand Name", "PrimaryRgb": "#0B2545", "AccentRgb": "#F59E0B" }`
        private static readonly Regex CustomJsonObjectEntryRegex = new Regex(
            "\"(?<key>[^\"]+)\"\\s*:\\s*\\{(?<body>[^\\}]*)\\}",
            RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly Regex CustomJsonStringEntryRegex = new Regex(
            "\"(?<key>[^\"]+)\"\\s*:\\s*\"(?<val>[^\"]+)\"",
            RegexOptions.Compiled);

        private static readonly HashSet<string> GenericContainerFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "main", "main2", "download", "downloaded", "downloads", "special",
            "video", "videos", "karaoke video", "karaoke videos", "mpg", "mpeg", "avi", "mp4", "mkv", "webm",
            "div", "misc", "other", "new", "new folder", "karaoke", "cdg", "cdgs", "mp3g", "mp3+g",
            "zip", "zips", "skandinavisk", "scandinavian", "international", "temp", "tmp",
            "unsorted", "incoming", "songs", "tracks", "music", "archive", "library",
            "mixed", "various", "collections", "custom", "imported", "general", "all", "root"
        };

        // 2-letter prefixes where an extra 3rd suffix letter (e.g. SCX, SFX, ZMX) still identifies the family
        private static readonly HashSet<string> SafeTwoLetterFamilyPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SC", "SF", "CB", "ZM", "KV", "DK", "LG", "VS", "MM", "PS", "PT", "SD", "AH"
        };

        private static readonly uint[] DynamicPalettePrimary = { 0x0F172A, 0x1E1B4B, 0x064E3B, 0x3B0764, 0x450A0A, 0x0C4A6E, 0x422006, 0x134E4A };
        private static readonly uint[] DynamicPaletteAccent = { 0x38BDF8, 0xF59E0B, 0x10B981, 0xC084FC, 0xFB7185, 0x22D3EE, 0xFACC15, 0x4ADE80 };

        private static readonly Dictionary<string, KaraokeVendorInfo> PrefixMap =
            new Dictionary<string, KaraokeVendorInfo>(StringComparer.OrdinalIgnoreCase)
            {
                // Sound Choice (US)
                ["SC"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCG"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCD"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCC"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCB"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCP"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),
                ["SCS"] = Make("sound-choice", "Sound Choice", 0x0B2545, 0xF59E0B),

                // Sunfly family (UK)
                ["SF"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFD"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFY"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFH"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFP"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFS"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFW"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFC"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["FLO"] = Make("sunfly", "Sunfly", 0x451A03, 0xF97316),
                ["SFKK"] = Make("sunfly-kool", "Sunfly Kool", 0x7C2D12, 0xFB923C),
                ["SFG"] = Make("sunfly-gold", "Sunfly Gold", 0x422006, 0xEAB308),
                ["GD"] = Make("sunfly-gold", "Sunfly Gold", 0x422006, 0xEAB308),
                ["SFMW"] = Make("sunfly-most-wanted", "Sunfly Most Wanted", 0x431407, 0xF59E0B),

                // Chartbuster / Digitrax (US)
                ["CB"] = Make("chartbuster", "Chartbuster", 0x450A0A, 0xEF4444),
                ["CBD"] = Make("chartbuster", "Chartbuster", 0x450A0A, 0xEF4444),
                ["CBG"] = Make("chartbuster", "Chartbuster", 0x450A0A, 0xEF4444),
                ["CBT"] = Make("chartbuster", "Chartbuster", 0x450A0A, 0xEF4444),
                ["CBE"] = Make("chartbuster-essential", "Chartbuster Essential", 0x7F1D1D, 0xF87171),
                ["DTX"] = Make("digitrax", "Digitrax", 0x450A0A, 0xFB923C),

                // Karaoke Version (FR / Global)
                ["KV"] = Make("karaoke-version", "Karaoke Version", 0x082F49, 0x06B6D4),
                ["KVN"] = Make("karaoke-version", "Karaoke Version", 0x082F49, 0x06B6D4),

                // Custom / CCHM
                ["CCHM"] = Make("cchm", "CCHM Karaoke", 0x1E1B4B, 0x818CF8),

                // Zoom Entertainments family (UK)
                ["ZM"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZOOM"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMP"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMT"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZP"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZPA"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMGY"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMVS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMJB"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMH"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMAS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),
                ["ZMCS"] = Make("zoom", "Zoom Karaoke", 0x064E3B, 0x10B981),

                // SBI Karaoke (Sound Back International, UK)
                ["SBI"] = Make("sbi-karaoke", "SBI Karaoke", 0x0F172A, 0x38BDF8),
                ["SBIA"] = Make("sbi-karaoke", "SBI Karaoke", 0x0F172A, 0x38BDF8),
                ["SBIAA"] = Make("sbi-karaoke", "SBI Karaoke", 0x0F172A, 0x38BDF8),

                // Sing To The World (UK / Global)
                ["STTW"] = Make("sing-to-the-world", "Sing To The World", 0x0C4A6E, 0x34D399),
                ["STW"] = Make("sing-to-the-world", "Sing To The World", 0x0C4A6E, 0x34D399),

                // Mr Entertainer / Mr Entertainment (UK)
                ["ME"] = Make("mr-entertainer", "Mr Entertainer", 0x312E81, 0x818CF8),
                ["MRE"] = Make("mr-entertainer", "Mr Entertainer", 0x312E81, 0x818CF8),
                ["MRH"] = Make("mr-entertainer", "Mr Entertainer", 0x312E81, 0x818CF8),

                // Stingray / The Karaoke Channel (CA / Global)
                ["SR"] = Make("stingray", "Stingray Karaoke", 0x082F49, 0x22D3EE),
                ["STR"] = Make("stingray", "Stingray Karaoke", 0x082F49, 0x22D3EE),
                ["TKC"] = Make("stingray", "Stingray Karaoke", 0x082F49, 0x22D3EE),

                // Sing King (UK / Global)
                ["SK"] = Make("sing-king", "Sing King", 0x422006, 0xFACC15),
                ["SKG"] = Make("sing-king", "Sing King", 0x422006, 0xFACC15),

                // KaraFun
                ["KFN"] = Make("karafun", "KaraFun", 0x3B0764, 0xE879F9),
                ["KF"] = Make("karafun", "KaraFun", 0x3B0764, 0xE879F9),

                // Legends
                ["LG"] = Make("legends", "Legends", 0x4C0519, 0xFB7185),
                ["LEG"] = Make("legends", "Legends", 0x4C0519, 0xFB7185),
                ["LGB"] = Make("legends-broadway", "Legends Broadway", 0x500724, 0xF43F5E),

                // Top Hits Monthly (Panorama) & Pop Hits Monthly (Stellar)
                ["THM"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THR"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THMF"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THME"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THMH"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THP"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["THMP"] = Make("top-hits-monthly", "Top Hits Monthly", 0x172554, 0x60A5FA),
                ["PH"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHM"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHU"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHC"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["PHR"] = Make("pop-hits-monthly", "Pop Hits Monthly", 0x3B0764, 0xC084FC),
                ["STE"] = Make("stellar", "Stellar Karaoke", 0x3B0764, 0xA855F7),
                ["STL"] = Make("stellar", "Stellar Karaoke", 0x3B0764, 0xA855F7),

                // Major Classic & Modern CD+G Manufacturers
                ["DK"] = Make("dk-karaoke", "DK Karaoke", 0x1E293B, 0x38BDF8),
                ["DKK"] = Make("dk-karaoke", "DK Karaoke", 0x1E293B, 0x38BDF8),
                ["DKG"] = Make("dk-karaoke", "DK Karaoke", 0x1E293B, 0x38BDF8),
                ["AH"] = Make("all-hits", "All Hits", 0x0F172A, 0x22D3EE),
                ["AHT"] = Make("all-hits", "All Hits", 0x0F172A, 0x22D3EE),
                ["ASK"] = Make("all-star-karaoke", "All Star Karaoke", 0x1E3A8A, 0xFACC15),
                ["AS"] = Make("all-star-karaoke", "All Star Karaoke", 0x1E3A8A, 0xFACC15),
                ["SD"] = Make("star-disk", "Star Disk", 0x312E81, 0xA5B4FC),
                ["SDC"] = Make("star-disk", "Star Disk", 0x312E81, 0xA5B4FC),
                ["SDD"] = Make("star-disk", "Star Disk", 0x312E81, 0xA5B4FC),
                ["VS"] = Make("vocal-star", "Vocal Star", 0x14532D, 0x4ADE80),
                ["VSK"] = Make("vocal-star", "Vocal Star", 0x14532D, 0x4ADE80),
                ["MM"] = Make("music-maestro", "Music Maestro", 0x3F1D38, 0xE879F9),
                ["MMK"] = Make("music-maestro", "Music Maestro", 0x3F1D38, 0xE879F9),
                ["MX"] = Make("mastermix", "Mastermix", 0x1F2937, 0xF59E0B),
                ["MMX"] = Make("mastermix", "Mastermix", 0x1F2937, 0xF59E0B),
                ["PI"] = Make("pioneer", "Pioneer", 0x450A0A, 0xF87171),
                ["PIO"] = Make("pioneer", "Pioneer", 0x450A0A, 0xF87171),
                ["PCDG"] = Make("pioneer", "Pioneer", 0x450A0A, 0xF87171),
                ["PKL"] = Make("pioneer", "Pioneer", 0x450A0A, 0xF87171),
                ["JV"] = Make("jvc", "JVC Karaoke", 0x1E293B, 0xEF4444),
                ["JVC"] = Make("jvc", "JVC Karaoke", 0x1E293B, 0xEF4444),
                ["BS"] = Make("backstage", "Backstage", 0x1C1917, 0xFBBF24),
                ["BSK"] = Make("backstage", "Backstage", 0x1C1917, 0xFBBF24),
                ["RS"] = Make("radio-starz", "Radio Starz", 0x0C4A6E, 0x38BDF8),
                ["RSZ"] = Make("radio-starz", "Radio Starz", 0x0C4A6E, 0x38BDF8),
                ["EZ"] = Make("easy-hits", "Easy Hits", 0x134E4A, 0x2DD4BF),
                ["EZH"] = Make("easy-hits", "Easy Hits", 0x134E4A, 0x2DD4BF),
                ["EZSP"] = Make("easy-hits", "Easy Hits", 0x134E4A, 0x2DD4BF),
                ["EK"] = Make("easy-karaoke", "Easy Karaoke", 0x134E4A, 0x5EEAD4),
                ["ET"] = Make("essential-top-ten", "Essential Top Ten", 0x1E1B4B, 0x6366F1),
                ["TU"] = Make("top-tunes", "Top Tunes", 0x0F766E, 0x5EEAD4),
                ["BL"] = Make("bassline-legends", "Bassline Legends", 0x2E1065, 0xA78BFA),
                ["LS"] = Make("bassline-legends", "Bassline Legends", 0x2E1065, 0xA78BFA),
                ["SGB"] = Make("sweet-georgia-brown", "Sweet Georgia Brown", 0x451A03, 0xFBBF24),
                ["PS"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["PK"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["PB"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["HSPK"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["JTG"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["JTK"] = Make("pocket-songs", "Pocket Songs", 0x064E3B, 0x34D399),
                ["PT"] = Make("party-tyme", "Party Tyme", 0x581C87, 0xD946EF),
                ["PY"] = Make("party-tyme", "Party Tyme", 0x581C87, 0xD946EF),
                ["PTK"] = Make("party-tyme", "Party Tyme", 0x581C87, 0xD946EF),
                ["SYB"] = Make("party-tyme", "Party Tyme", 0x581C87, 0xD946EF),
                ["PR"] = Make("priddis", "Priddis", 0x1E3A8A, 0x93C5FD),
                ["PM"] = Make("priddis", "Priddis", 0x1E3A8A, 0x93C5FD),
                ["PRG"] = Make("priddis", "Priddis", 0x1E3A8A, 0x93C5FD),
                ["NT"] = Make("nutech", "Nutech CDG", 0x1E293B, 0x94A3B8),
                ["NTK"] = Make("nutech", "Nutech CDG", 0x1E293B, 0x94A3B8),
                ["NTEPS"] = Make("nutech", "Nutech CDG", 0x1E293B, 0x94A3B8),
                ["NTPPS"] = Make("nutech", "Nutech CDG", 0x1E293B, 0x94A3B8),
                ["MH"] = Make("megahits", "Megahits CDG", 0x701A75, 0xF472B6),
                ["MHK"] = Make("monster-hits", "Monster Hits", 0x701A75, 0xFB7185),
                ["SAV"] = Make("sav-p", "SAV P", 0x1F2937, 0x60A5FA),
                ["SO"] = Make("standing-ovation", "Standing Ovation", 0x4C0519, 0xFDA4AF),
                ["SQ"] = Make("star-quest", "Star Quest", 0x0F172A, 0xFACC15),
                ["TT"] = Make("tip-top", "Tip Top", 0x065F46, 0x6EE7B7),
                ["DIS"] = Make("disney", "Disney Karaoke", 0x1D4ED8, 0x93C5FD),
                ["DKS"] = Make("disney", "Disney Karaoke", 0x1D4ED8, 0x93C5FD),
                ["DG"] = Make("dangerous", "Dangerous Karaoke", 0x7F1D1D, 0xF59E0B),
                ["DGP"] = Make("dangerous", "Dangerous Karaoke", 0x7F1D1D, 0xF59E0B),
                ["KB"] = Make("karaoke-bay", "Karaoke Bay", 0x0C4A6E, 0x38BDF8),
                ["KBA"] = Make("karaoke-bay", "Karaoke Bay", 0x0C4A6E, 0x38BDF8),
                ["SPC"] = Make("supercore", "Supercore", 0x1E1B4B, 0x60A5FA),
                ["SS"] = Make("stage-stars", "Stage Stars", 0x4C0519, 0xF59E0B),
                ["NS"] = Make("northstar", "NorthStar Karaoke", 0x0F172A, 0x93C5FD),
                ["NSP"] = Make("northstar", "NorthStar Karaoke", 0x0F172A, 0x93C5FD),
                ["HT"] = Make("hit-trax", "Hit Trax", 0x451A03, 0xFB923C),
                ["HV"] = Make("hit-trax", "Hit Trax", 0x451A03, 0xFB923C),
                ["CK"] = Make("classic-karaoke", "Classic Karaoke", 0x1C1917, 0xEAB308),
                ["CKC"] = Make("classic-karaoke", "Classic Karaoke", 0x1C1917, 0xEAB308),
                ["SM"] = Make("singing-machine", "Singing Machine", 0x581C87, 0xF472B6),
                ["SMG"] = Make("singing-machine", "Singing Machine", 0x581C87, 0xF472B6),
                ["RK"] = Make("red-karaoke", "Red Karaoke", 0x7F1D1D, 0xFCA5A5),
                ["AMS"] = Make("ameri-sing", "Ameri-Sing", 0x1E3A8A, 0xEF4444),
                ["BSP"] = Make("bright-spark", "Bright Spark", 0x713F12, 0xFACC15),
                ["DRD"] = Make("druid", "Druid Tracks", 0x14532D, 0x86EFAC),

                // Scandinavian & International Series
                ["SVENSK"] = Make("svensk-karaoke", "Svensk Karaoke", 0x004B87, 0xFECC02),
                ["SVENSKV"] = Make("svensk-karaoke", "Svensk Karaoke", 0x004B87, 0xFECC02),
                ["NORSK"] = Make("norsk-karaoke", "Norsk Karaoke", 0x7F1D1D, 0x3B82F6),
                ["NORSKMPG"] = Make("norsk-karaoke", "Norsk Karaoke", 0x7F1D1D, 0x3B82F6),
                ["DANSK"] = Make("dansk-karaoke", "Dansk Karaoke", 0x991B1B, 0xF8FAFC),
                ["SUOMI"] = Make("suomi-karaoke", "Suomi Karaoke", 0x1E3A8A, 0xF8FAFC),
                ["FINKAR"] = Make("suomi-karaoke", "Suomi Karaoke", 0x1E3A8A, 0xF8FAFC),
                ["MELPLAY"] = Make("melplay", "Melplay Karaoke", 0x1E3A8A, 0x38BDF8),
                ["DEUTSCH"] = Make("deutsch-karaoke", "Deutsch Karaoke", 0x1C1917, 0xFACC15),
                ["ESP"] = Make("latin-karaoke", "Latin Karaoke", 0x7C2D12, 0xFACC15),
                ["LATIN"] = Make("latin-karaoke", "Latin Karaoke", 0x7C2D12, 0xFACC15),
                ["OPM"] = Make("opm-karaoke", "OPM Karaoke", 0x1E3A8A, 0xFACC15),
                ["PINOY"] = Make("opm-karaoke", "OPM Karaoke", 0x1E3A8A, 0xFACC15)
            };

        private static readonly Dictionary<string, KaraokeVendorInfo> FolderAliasMap =
            new Dictionary<string, KaraokeVendorInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["Sound Choice"] = PrefixMap["SC"],
                ["SoundChoice"] = PrefixMap["SC"],
                ["Sunfly"] = PrefixMap["SF"],
                ["Sunfly Karaoke"] = PrefixMap["SF"],
                ["Sunfly Gold"] = PrefixMap["SFG"],
                ["Sunfly Kool"] = PrefixMap["SFKK"],
                ["Sunfly Kool Karaoke"] = PrefixMap["SFKK"],
                ["Sunfly Most Wanted"] = PrefixMap["SFMW"],
                ["KaraokeVersion"] = PrefixMap["KV"],
                ["Karaoke Version"] = PrefixMap["KV"],
                ["Karaoke-Version"] = PrefixMap["KV"],
                ["CCHM"] = PrefixMap["CCHM"],
                ["Zoom"] = PrefixMap["ZM"],
                ["Zoom Karaoke"] = PrefixMap["ZM"],
                ["Zoom Entertainments"] = PrefixMap["ZM"],
                ["Zoom Platinum Artists"] = PrefixMap["ZM"],
                ["SBI"] = PrefixMap["SBI"],
                ["SBI Karaoke"] = PrefixMap["SBI"],
                ["Sound Back International"] = PrefixMap["SBI"],
                ["Sing To The World"] = PrefixMap["STTW"],
                ["Mr Entertainer"] = PrefixMap["ME"],
                ["Mr. Entertainer"] = PrefixMap["ME"],
                ["Mr Entertainment"] = PrefixMap["ME"],
                ["Stingray"] = PrefixMap["SR"],
                ["Stingray Karaoke"] = PrefixMap["SR"],
                ["The Karaoke Channel"] = PrefixMap["SR"],
                ["Sing King"] = PrefixMap["SK"],
                ["SingKing"] = PrefixMap["SK"],
                ["KaraFun"] = PrefixMap["KFN"],
                ["Legends"] = PrefixMap["LG"],
                ["Legends Broadway"] = PrefixMap["LGB"],
                ["Top Hits Monthly"] = PrefixMap["THM"],
                ["Pop Hits Monthly"] = PrefixMap["PHM"],
                ["Stellar"] = PrefixMap["STE"],
                ["Stellar Records"] = PrefixMap["STE"],
                ["DKkaraoke"] = PrefixMap["DK"],
                ["DK Karaoke"] = PrefixMap["DK"],
                ["Daiichi Kosho"] = PrefixMap["DK"],
                ["All Hits"] = PrefixMap["AH"],
                ["All Star Karaoke"] = PrefixMap["ASK"],
                ["All-Star Karaoke"] = PrefixMap["ASK"],
                ["Star Disk"] = PrefixMap["SD"],
                ["Star Disc"] = PrefixMap["SD"],
                ["StarDisc"] = PrefixMap["SD"],
                ["ChartBusters"] = PrefixMap["CB"],
                ["Chartbuster"] = PrefixMap["CB"],
                ["Chartbuster Karaoke"] = PrefixMap["CB"],
                ["Chartbuster Essential"] = PrefixMap["CBE"],
                ["Digitrax"] = PrefixMap["DTX"],
                ["Vocal-Star"] = PrefixMap["VS"],
                ["Vocal Star"] = PrefixMap["VS"],
                ["Music Maestro"] = PrefixMap["MM"],
                ["Mastermix"] = PrefixMap["MX"],
                ["Pioneer"] = PrefixMap["PI"],
                ["JVC"] = PrefixMap["JV"],
                ["JVC Karaoke"] = PrefixMap["JV"],
                ["Backstage"] = PrefixMap["BSK"],
                ["Radio Starz"] = PrefixMap["RSZ"],
                ["Easy Hits"] = PrefixMap["EZH"],
                ["Easy Karaoke"] = PrefixMap["EK"],
                ["Essential Top Ten"] = PrefixMap["ET"],
                ["Top Tunes"] = PrefixMap["TU"],
                ["Bassline Legends"] = PrefixMap["BL"],
                ["Sweet Georgia Brown"] = PrefixMap["SGB"],
                ["Pocket Songs"] = PrefixMap["PS"],
                ["Party Tyme"] = PrefixMap["PT"],
                ["Party Tyme Karaoke"] = PrefixMap["PT"],
                ["Party Tyme-SyberSound"] = PrefixMap["PT"],
                ["Sybersound"] = PrefixMap["PT"],
                ["Priddis"] = PrefixMap["PR"],
                ["Priddis Music"] = PrefixMap["PR"],
                ["Nutech"] = PrefixMap["NT"],
                ["Nutech CDG"] = PrefixMap["NT"],
                ["NuTech Karaoke"] = PrefixMap["NT"],
                ["Megahits CDG"] = PrefixMap["MH"],
                ["Monster Hits"] = PrefixMap["MHK"],
                ["SAV P"] = PrefixMap["SAV"],
                ["Standing Ovation"] = PrefixMap["SO"],
                ["Star Quest"] = PrefixMap["SQ"],
                ["Tip Top"] = PrefixMap["TT"],
                ["Disney"] = PrefixMap["DIS"],
                ["Disney Karaoke"] = PrefixMap["DIS"],
                ["Dangerous"] = PrefixMap["DG"],
                ["Dangerous Karaoke"] = PrefixMap["DG"],
                ["Karaoke Bay"] = PrefixMap["KB"],
                ["Supercore"] = PrefixMap["SPC"],
                ["Stage Stars"] = PrefixMap["SS"],
                ["NorthStar"] = PrefixMap["NS"],
                ["NorthStar Karaoke"] = PrefixMap["NS"],
                ["Hit Trax"] = PrefixMap["HT"],
                ["Classic Karaoke"] = PrefixMap["CK"],
                ["Singing Machine"] = PrefixMap["SM"],
                ["Red Karaoke"] = PrefixMap["RK"],
                ["Svensk"] = PrefixMap["SVENSK"],
                ["Svensk Karaoke"] = PrefixMap["SVENSK"],
                ["Norsk"] = PrefixMap["NORSK"],
                ["Norsk Karaoke"] = PrefixMap["NORSK"],
                ["Dansk"] = PrefixMap["DANSK"],
                ["Dansk Karaoke"] = PrefixMap["DANSK"],
                ["Suomi"] = PrefixMap["SUOMI"],
                ["Melplay"] = PrefixMap["MELPLAY"],
                ["Ameri-Sing"] = PrefixMap["AMS"],
                ["Bright Spark"] = PrefixMap["BSP"],
                ["Bright Spark Karaoke"] = PrefixMap["BSP"],
                ["Druid Performance Tracks"] = PrefixMap["DRD"],
                ["Druid Tracks"] = PrefixMap["DRD"],
                ["Lucky Voice"] = Make("lucky-voice", "Lucky Voice", 0x4C0519, 0xF472B6),
                ["Pro Hits"] = Make("pro-hits", "Pro Hits", 0x1E293B, 0x38BDF8),
                ["Pro Trax"] = Make("pro-trax", "Pro Trax", 0x1E293B, 0x22D3EE),
                ["Proburn"] = Make("proburn", "Proburn", 0x451A03, 0xFB923C),
                ["Retro Classics"] = Make("retro-classics", "Retro Classics", 0x581C87, 0xF59E0B),
                ["Rising Star"] = Make("rising-star", "Rising Star", 0x1E1B4B, 0xFBBF24),
                ["Select-A-Track"] = Make("select-a-track", "Select-A-Track", 0x0C4A6E, 0x38BDF8),
                ["TriceraSoft"] = Make("tricerasoft", "TriceraSoft", 0x1E1B4B, 0x818CF8)
            };

        public static int BuiltInPrefixCount => PrefixMap.Count;

        public static int BuiltInFolderAliasCount => FolderAliasMap.Count;

        /// <summary>
        /// Loads optional custom vendor prefix/folder overrides from a JSON file (e.g. &lt;PluginData&gt;/vendors.json).
        /// Supports `"PREFIX": "Brand Name"` or `"PREFIX": { "DisplayName": "Brand Name", "PrimaryRgb": "#0B2545", "AccentRgb": "#F59E0B" }`.
        /// </summary>
        public static IReadOnlyDictionary<string, KaraokeVendorInfo> LoadCustomVendorMap(string jsonFilePath)
        {
            var result = new Dictionary<string, KaraokeVendorInfo>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(jsonFilePath) || !File.Exists(jsonFilePath))
            {
                return result;
            }

            try
            {
                string raw = File.ReadAllText(jsonFilePath);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    return result;
                }

                // 1. Parse object entries first: "KEY": { "DisplayName": "...", "PrimaryRgb": "#...", "AccentRgb": "#..." }
                string remaining = CustomJsonObjectEntryRegex.Replace(raw, match =>
                {
                    string key = match.Groups["key"].Value.Trim();
                    string body = match.Groups["body"].Value;
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        return string.Empty;
                    }

                    string displayName = ExtractJsonField(body, "DisplayName") ?? ExtractJsonField(body, "Name") ?? key;
                    string slug = Slugify(displayName);
                    uint primary = ParseHexRgb(ExtractJsonField(body, "PrimaryRgb"), PickPrimaryColor(slug));
                    uint accent = ParseHexRgb(ExtractJsonField(body, "AccentRgb"), PickAccentColor(slug));
                    result[key] = Make(slug, displayName.Trim(), primary, accent);
                    return string.Empty;
                });

                // 2. Parse simple string entries: "KEY": "Brand Name"
                foreach (Match m in CustomJsonStringEntryRegex.Matches(remaining))
                {
                    string key = m.Groups["key"].Value.Trim();
                    string displayName = m.Groups["val"].Value.Trim();
                    if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(displayName) || result.ContainsKey(key))
                    {
                        continue;
                    }

                    string slug = Slugify(displayName);
                    result[key] = Make(slug, displayName, PickPrimaryColor(slug), PickAccentColor(slug));
                }
            }
            catch
            {
                // Ignore malformed optional override file; fall back to built-in catalog
            }

            return result;
        }

        public static KaraokeVendorInfo Resolve(KaraokeTrack track, IReadOnlyDictionary<string, KaraokeVendorInfo> customVendors = null)
        {
            if (track == null)
            {
                return DefaultCdg();
            }

            string formatBadge = track.MediaKind == KaraokeMediaKind.Video ? "KARAOKE VIDEO" : "CD+G KARAOKE";

            // 0. Optional admin overrides from vendors.json (highest priority — folder or DiscID prefix)
            if (customVendors != null && customVendors.Count > 0)
            {
                KaraokeVendorInfo fromCustom = ResolveFromCustomMap(track, customVendors);
                if (fromCustom != null)
                {
                    return CloneWithFormat(fromCustom, formatBadge);
                }
            }

            // 1. Built-in structured vendor folder names in relative path (e.g. English/Sound Choice/SC8100/...)
            KaraokeVendorInfo fromPath = ResolveFromRelativePath(track.RelativePath);
            if (fromPath != null)
            {
                return CloneWithFormat(fromPath, formatBadge);
            }

            // 2. Built-in DiscID alphabetic prefix database (160+ global CD+G prefixes)
            KaraokeVendorInfo fromDisc = ResolveFromDiscId(track.DiscId);
            if (fromDisc != null)
            {
                return CloneWithFormat(fromDisc, formatBadge);
            }

            // 3. Dynamic unknown-vendor folder auto-generation (works for <Language>/<Vendor>/<Disc>/,
            //    Main/<Vendor>/<Disc>/, AND direct root-level <Vendor>/<Disc>/ archives!)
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

        private static KaraokeVendorInfo ResolveFromCustomMap(KaraokeTrack track, IReadOnlyDictionary<string, KaraokeVendorInfo> customVendors)
        {
            // Check folder names first
            if (!string.IsNullOrWhiteSpace(track.RelativePath))
            {
                string dir = Path.GetDirectoryName(track.RelativePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string[] segments = dir.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (string seg in segments)
                    {
                        string trimmed = seg.Trim();
                        if (customVendors.TryGetValue(trimmed, out KaraokeVendorInfo byFolder))
                        {
                            return byFolder;
                        }
                    }
                }
            }

            // Check DiscID prefix
            if (!string.IsNullOrWhiteSpace(track.DiscId))
            {
                Match m = LeadingLettersRegex.Match(track.DiscId.Trim());
                if (m.Success)
                {
                    string letters = m.Groups[1].Value;
                    if (customVendors.TryGetValue(letters, out KaraokeVendorInfo exact))
                    {
                        return exact;
                    }

                    for (int len = letters.Length - 1; len >= 2; len--)
                    {
                        string sub = letters.Substring(0, len);
                        if (customVendors.TryGetValue(sub, out KaraokeVendorInfo partial))
                        {
                            return partial;
                        }
                    }
                }
            }

            return null;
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

                // Prefix check on disc-code folders like NORSK01, SVENSK05, SFG031, SFMW846, STTW01
                if (DiscCodeFolderRegex.IsMatch(trimmed))
                {
                    Match m = LeadingLettersRegex.Match(trimmed);
                    if (m.Success && PrefixMap.TryGetValue(m.Groups[1].Value, out KaraokeVendorInfo byFolderPrefix))
                    {
                        return byFolderPrefix;
                    }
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

            // Try progressively shorter prefixes down to 3 characters (e.g., NORSKMPG -> NORSK, SVENSKV -> SVENSK, SBIA -> SBI)
            for (int len = letters.Length - 1; len >= 3; len--)
            {
                string sub = letters.Substring(0, len);
                if (PrefixMap.TryGetValue(sub, out KaraokeVendorInfo partial))
                {
                    return partial;
                }
            }

            // For 3-letter codes only, check well-known 2-letter series families (e.g., SCX -> SC, SFX -> SF, ZMX -> ZM)
            if (letters.Length == 3)
            {
                string two = letters.Substring(0, 2);
                if (SafeTwoLetterFamilyPrefixes.Contains(two) && PrefixMap.TryGetValue(two, out KaraokeVendorInfo family))
                {
                    return family;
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
            if (segments.Length == 0)
            {
                return null;
            }

            string first = segments[0].Trim();
            bool firstIsLanguage = !string.IsNullOrEmpty(
                KaraokeLanguageResolver.Resolve(new KaraokeTrack { RelativePath = first + "/x.zip" }, string.Empty));
            bool firstIsContainer = GenericContainerFolders.Contains(first) || firstIsLanguage;

            string candidate = null;
            if (firstIsContainer && segments.Length >= 2)
            {
                // Standard <Language>/<Vendor>/<Disc>/ or Main/<Vendor>/<Disc>/
                candidate = segments[1].Trim();
            }
            else if (!firstIsContainer)
            {
                // Direct root-level <Vendor>/<Disc>/ or <Vendor>/tracks...
                candidate = first;
            }

            if (!string.IsNullOrWhiteSpace(candidate) &&
                !GenericContainerFolders.Contains(candidate) &&
                !DiscCodeFolderRegex.IsMatch(candidate))
            {
                string key = Slugify(candidate);
                return Make(key, candidate, PickPrimaryColor(key), PickAccentColor(key));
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

        private static uint PickPrimaryColor(string slug)
        {
            uint hash = StableHash(slug);
            return DynamicPalettePrimary[hash % DynamicPalettePrimary.Length];
        }

        private static uint PickAccentColor(string slug)
        {
            uint hash = StableHash(slug);
            return DynamicPaletteAccent[(hash / 7) % DynamicPaletteAccent.Length];
        }

        private static string ExtractJsonField(string body, string fieldName)
        {
            var m = Regex.Match(body, "\"" + Regex.Escape(fieldName) + "\"\\s*:\\s*\"(?<val>[^\"]+)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups["val"].Value : null;
        }

        private static uint ParseHexRgb(string value, uint fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            string clean = value.Trim().TrimStart('#');
            if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean.Substring(2);
            }

            if (clean.Length == 6 && uint.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgb))
            {
                return rgb;
            }

            return fallback;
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

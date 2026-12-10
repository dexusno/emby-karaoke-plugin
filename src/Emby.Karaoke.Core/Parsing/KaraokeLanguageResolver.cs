using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Parsing
{
    /// <summary>
    /// Universal, zero-I/O karaoke language detector that works for any archive worldwide
    /// using folder names, ISO/bracket tags, DiscID prefixes, Unicode scripts, and diacritic/word cues.
    /// </summary>
    public static class KaraokeLanguageResolver
    {
        private static readonly Regex BracketTagRegex = new Regex(@"[\[\(]([A-Za-z]{2,12})[\]\)]", RegexOptions.Compiled);
        private static readonly Regex DiscPrefixRegex = new Regex(@"^([A-Za-z]{2,10})", RegexOptions.Compiled);
        private static readonly Regex WordSplitRegex = new Regex(@"[^\p{L}]+", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> SegmentAliases =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // English
                ["english"] = "English",
                ["engelsk"] = "English",
                ["eng"] = "English",
                ["en"] = "English",

                // Norwegian
                ["norwegian"] = "Norwegian",
                ["norsk"] = "Norwegian",
                ["norske"] = "Norwegian",
                ["nor"] = "Norwegian",
                ["nob"] = "Norwegian",
                ["nno"] = "Norwegian",
                ["no"] = "Norwegian",
                ["nb"] = "Norwegian",
                ["nn"] = "Norwegian",

                // Swedish
                ["swedish"] = "Swedish",
                ["svensk"] = "Swedish",
                ["svenska"] = "Swedish",
                ["swe"] = "Swedish",
                ["sv"] = "Swedish",

                // Danish
                ["danish"] = "Danish",
                ["dansk"] = "Danish",
                ["danske"] = "Danish",
                ["dan"] = "Danish",
                ["da"] = "Danish",
                ["dk"] = "Danish",

                // Finnish
                ["finnish"] = "Finnish",
                ["suomi"] = "Finnish",
                ["finsk"] = "Finnish",
                ["fin"] = "Finnish",
                ["fi"] = "Finnish",

                // Icelandic
                ["icelandic"] = "Icelandic",
                ["islenska"] = "Icelandic",
                ["íslenska"] = "Icelandic",
                ["isl"] = "Icelandic",

                // German
                ["german"] = "German",
                ["deutsch"] = "German",
                ["tysk"] = "German",
                ["deu"] = "German",
                ["ger"] = "German",
                ["de"] = "German",

                // Spanish
                ["spanish"] = "Spanish",
                ["espanol"] = "Spanish",
                ["español"] = "Spanish",
                ["spansk"] = "Spanish",
                ["latin"] = "Spanish",
                ["esp"] = "Spanish",
                ["spa"] = "Spanish",
                ["es"] = "Spanish",

                // French
                ["french"] = "French",
                ["francais"] = "French",
                ["français"] = "French",
                ["fransk"] = "French",
                ["fra"] = "French",
                ["fre"] = "French",
                ["fr"] = "French",

                // Italian
                ["italian"] = "Italian",
                ["italiano"] = "Italian",
                ["italiensk"] = "Italian",
                ["ita"] = "Italian",
                ["it"] = "Italian",

                // Dutch
                ["dutch"] = "Dutch",
                ["nederlands"] = "Dutch",
                ["nederlandstalig"] = "Dutch",
                ["nld"] = "Dutch",
                ["nl"] = "Dutch",

                // Portuguese
                ["portuguese"] = "Portuguese",
                ["portugues"] = "Portuguese",
                ["português"] = "Portuguese",
                ["por"] = "Portuguese",
                ["pt"] = "Portuguese",

                // Polish
                ["polish"] = "Polish",
                ["polski"] = "Polish",
                ["pol"] = "Polish",
                ["pl"] = "Polish",

                // Russian
                ["russian"] = "Russian",
                ["rus"] = "Russian",
                ["ru"] = "Russian",

                // Asian & Others
                ["japanese"] = "Japanese",
                ["jpn"] = "Japanese",
                ["ja"] = "Japanese",
                ["korean"] = "Korean",
                ["kpop"] = "Korean",
                ["kor"] = "Korean",
                ["ko"] = "Korean",
                ["chinese"] = "Chinese",
                ["mandarin"] = "Chinese",
                ["cantonese"] = "Chinese",
                ["zho"] = "Chinese",
                ["zh"] = "Chinese",
                ["tagalog"] = "Tagalog",
                ["filipino"] = "Tagalog",
                ["opm"] = "Tagalog",
                ["greek"] = "Greek",
                ["turkish"] = "Turkish"
            };

        private static readonly Dictionary<string, string> DiscPrefixLanguages =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["NORSK"] = "Norwegian",
                ["NORSKMPG"] = "Norwegian",
                ["SVENSK"] = "Swedish",
                ["SVENSKV"] = "Swedish",
                ["DANSK"] = "Danish",
                ["SUOMI"] = "Finnish",
                ["DEUTSCH"] = "German",
                ["ESP"] = "Spanish",
                ["OPM"] = "Tagalog"
            };

        private static readonly HashSet<string> SwedishWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "och", "jag", "är", "för", "inte", "dig", "mig", "från", "sommaren", "hjärta", "kärlek", "när", "två", "blir", "himmelen", "vackraste", "väckraste", "fångad", "stjärna", "till", "här", "där"
        };

        private static readonly HashSet<string> NorwegianWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "og", "jeg", "ikke", "deg", "meg", "fra", "kjærlighet", "himmel", "skyfri", "drøm", "søndag", "natt", "vår", "hjerte", "alene", "sammen"
        };

        private static readonly HashSet<string> DanishWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "kærlighed", "dansk", "københavn", "drømme", "smuk", "kys"
        };

        private static readonly HashSet<string> GermanWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ich", "und", "nicht", "liebe", "mein", "dein", "über", "schön", "für", "dich", "mich", "ein", "eine", "das", "der", "die"
        };

        private static readonly HashSet<string> SpanishWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "oye", "como", "amor", "corazón", "corazon", "vida", "noche", "contigo", "quiero", "eres", "siempre", "besame", "bésame", "bailando", "despacito", "corazones"
        };

        public static string Resolve(KaraokeTrack track, string defaultLanguage = "English")
        {
            if (track == null)
            {
                return NormalizeDefault(defaultLanguage);
            }

            // 1. Explicit language folder names or folder prefixes in RelativePath (e.g. /Norwegian/, /NORSK01/, /Svensk/, /Spanish/)
            string fromPath = ResolveFromPath(track.RelativePath);
            if (!string.IsNullOrEmpty(fromPath))
            {
                return fromPath;
            }

            // 2. Explicit DiscID language prefixes (e.g. NORSK01-01, SVENSK05-04, DANSK02-01, OPM01-01)
            string fromDisc = ResolveFromDiscId(track.DiscId);
            if (!string.IsNullOrEmpty(fromDisc))
            {
                return fromDisc;
            }

            // 3. Explicit bracketed language tag in filename/title (e.g. "[NO]", "[SV]", "(Spanish)", "(French)")
            string fromBrackets = ResolveFromBracketTags(Path.GetFileNameWithoutExtension(track.SourcePath ?? string.Empty));
            if (!string.IsNullOrEmpty(fromBrackets))
            {
                return fromBrackets;
            }

            // 4. Universal Unicode script & diacritic/word cues on SONG TITLE ONLY.
            // Never inspect Artist names here: artists with diacritics or metal umlauts (e.g. MØ, Blue Öyster Cult,
            // Mötley Crüe, Motörhead, Björk, Beyoncé) frequently sing in English and must not trigger false tags.
            string fromTitle = ResolveFromTextCues(track.Title);
            if (!string.IsNullOrEmpty(fromTitle))
            {
                return fromTitle;
            }

            return NormalizeDefault(defaultLanguage);
        }

        private static string ResolveFromPath(string relativePath)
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
            // Walk deepest-first so /Skandinavisk/Svensk/SVENSK01 resolves cleanly to Swedish
            for (int i = segments.Length - 1; i >= 0; i--)
            {
                string seg = segments[i].Trim();
                if (SegmentAliases.TryGetValue(seg, out string exact))
                {
                    return exact;
                }

                // Strip trailing digits/punctuation (e.g. NORSK01 -> NORSK, SVENSK05 -> SVENSK, German_Hits -> German)
                Match prefix = DiscPrefixRegex.Match(seg);
                if (prefix.Success && SegmentAliases.TryGetValue(prefix.Groups[1].Value, out string byPrefix) && prefix.Groups[1].Value.Length >= 4)
                {
                    return byPrefix;
                }
            }

            return null;
        }

        private static string ResolveFromDiscId(string discId)
        {
            if (string.IsNullOrWhiteSpace(discId))
            {
                return null;
            }

            Match m = DiscPrefixRegex.Match(discId.Trim());
            if (!m.Success)
            {
                return null;
            }

            string letters = m.Groups[1].Value;
            if (DiscPrefixLanguages.TryGetValue(letters, out string lang))
            {
                return lang;
            }

            foreach (var kv in DiscPrefixLanguages)
            {
                if (kv.Key.Length >= 4 && letters.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return kv.Value;
                }
            }

            return null;
        }

        private static string ResolveFromBracketTags(string fileStem)
        {
            if (string.IsNullOrWhiteSpace(fileStem))
            {
                return null;
            }

            foreach (Match m in BracketTagRegex.Matches(fileStem))
            {
                string token = m.Groups[1].Value.Trim();
                if (SegmentAliases.TryGetValue(token, out string lang))
                {
                    return lang;
                }
            }

            return null;
        }

        private static string ResolveFromTextCues(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Non-Latin script detection (instant & unambiguous)
            foreach (char c in text)
            {
                if (c >= '\u3040' && c <= '\u30FF') return "Japanese"; // Hiragana / Katakana
                if (c >= '\uAC00' && c <= '\uD7AF') return "Korean";   // Hangul
                if (c >= '\u4E00' && c <= '\u9FFF') return "Chinese";  // CJK Unified Ideographs
                if (c >= '\u0400' && c <= '\u04FF') return "Russian";  // Cyrillic
                if (c >= '\u0370' && c <= '\u03FF') return "Greek";    // Greek
            }

            string[] words = WordSplitRegex.Split(text).Where(w => w.Length > 0).ToArray();
            var distinctWords = new HashSet<string>(words, StringComparer.OrdinalIgnoreCase);
            bool hasAeOe = text.IndexOfAny(new[] { 'æ', 'Æ', 'ø', 'Ø' }) >= 0;
            bool hasAOUmlaut = text.IndexOfAny(new[] { 'ä', 'Ä', 'ö', 'Ö' }) >= 0;
            bool hasAa = text.IndexOfAny(new[] { 'å', 'Å' }) >= 0;
            bool hasGermanOnly = text.IndexOfAny(new[] { 'ß', 'ü', 'Ü' }) >= 0;
            bool hasSpanish = text.IndexOfAny(new[] { 'ñ', 'Ñ', '¿', '¡' }) >= 0;

            if (hasSpanish)
            {
                return "Spanish";
            }

            if (hasAeOe)
            {
                int danishHits = distinctWords.Count(w => DanishWords.Contains(w));
                int norwegianHits = distinctWords.Count(w => NorwegianWords.Contains(w));
                return danishHits > norwegianHits ? "Danish" : "Norwegian";
            }

            if (hasGermanOnly)
            {
                return "German";
            }

            if (hasAOUmlaut)
            {
                int germanHits = distinctWords.Count(w => GermanWords.Contains(w));
                int swedishHits = distinctWords.Count(w => SwedishWords.Contains(w));
                if (hasAa || swedishHits >= germanHits)
                {
                    return "Swedish";
                }

                return "German";
            }

            if (hasAa)
            {
                int swedishHits = distinctWords.Count(w => SwedishWords.Contains(w));
                int norwegianHits = distinctWords.Count(w => NorwegianWords.Contains(w));
                return swedishHits > norwegianHits ? "Swedish" : "Norwegian";
            }

            // High-confidence multi-word cues on distinct title words without diacritics
            if (distinctWords.Count(w => SpanishWords.Contains(w)) >= 2)
            {
                return "Spanish";
            }

            if (distinctWords.Count(w => NorwegianWords.Contains(w)) >= 2)
            {
                return "Norwegian";
            }

            if (distinctWords.Count(w => SwedishWords.Contains(w)) >= 2)
            {
                return "Swedish";
            }

            return null;
        }

        private static string NormalizeDefault(string defaultLanguage)
        {
            return string.IsNullOrWhiteSpace(defaultLanguage) ? string.Empty : defaultLanguage.Trim();
        }
    }
}

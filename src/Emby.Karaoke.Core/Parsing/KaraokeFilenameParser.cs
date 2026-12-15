using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Parsing
{
    public static class KaraokeFilenameParser
    {
        private static readonly string[] KnownArchiveExtensions =
        {
            ".zip", ".cdg", ".mp3", ".wav", ".ogg", ".flac", ".m4a",
            ".mp4", ".mkv", ".mpg", ".mpeg", ".mpe", ".m2v",
            ".avi", ".divx", ".xvid",
            ".webm", ".ogv",
            ".mov", ".m4v", ".3gp", ".3g2",
            ".wmv", ".asf",
            ".flv", ".f4v",
            ".ts", ".m2ts", ".mts", ".vob",
            ".rm", ".rmvb"
        };

        private static readonly Regex DiscIdPattern = new Regex(
            @"^[A-Za-z]{1,12}\d[\w-]*$|^[A-Z]{2,8}$",
            RegexOptions.Compiled);

        private static readonly Regex TypoSeparatorPattern = new Regex(
            @"\s+-\.?\s*",
            RegexOptions.Compiled);

        private static readonly Regex MultiSpacePattern = new Regex(
            @"\s{2,}",
            RegexOptions.Compiled);

        private static readonly Regex TrailingBracketDiscPattern = new Regex(
            @"^(?<rest>.+?)\s*\[(?<disc>[^\[\]]+)\]\s*$",
            RegexOptions.Compiled);

        private static readonly Regex TrailingParenDiscPattern = new Regex(
            @"^(?<rest>.+?)\s*\((?<disc>[A-Za-z]{1,12}\d[\w-]*)\)\s*$",
            RegexOptions.Compiled);

        private static readonly Regex TemplateTokenPattern = new Regex(
            @"\{([A-Za-z_][A-Za-z0-9_]*)\}",
            RegexOptions.Compiled);

        private sealed class CompiledTemplate
        {
            public Regex Regex { get; set; }
            public bool UsesFolder { get; set; }
        }

        private static readonly ConcurrentDictionary<string, CompiledTemplate> TemplateCache =
            new ConcurrentDictionary<string, CompiledTemplate>(StringComparer.Ordinal);

        public static ParsedKaraokeName Parse(string filePathOrName, bool normalizeLastNameFirst = true)
        {
            return Parse(filePathOrName, new KaraokeFilenameParseOptions
            {
                NormalizeLastNameFirst = normalizeLastNameFirst
            });
        }

        public static ParsedKaraokeName Parse(string filePathOrName, KaraokeFilenameParseOptions options)
        {
            options ??= new KaraokeFilenameParseOptions();

            if (string.IsNullOrWhiteSpace(filePathOrName))
            {
                return new ParsedKaraokeName
                {
                    Artist = "Unknown Artist",
                    RawArtist = "Unknown Artist",
                    Title = "Unknown Title"
                };
            }

            string fileName = Path.GetFileName(filePathOrName);
            string rawStem = StripKnownExtensions(fileName).Trim();
            string parentFolder = ExtractParentFolderName(filePathOrName);

            string discId = string.Empty;
            string rawArtist = string.Empty;
            string title = string.Empty;
            bool matched = false;

            switch (options.Convention)
            {
                case FilenameNamingConvention.DiscArtistTitle:
                    matched = TryParseDiscArtistTitle(rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.ArtistTitleDisc:
                    matched = TryParseArtistTitleDisc(rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.ArtistTitle:
                    matched = TryParseTwoPart(rawStem, artistFirst: true, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.TitleArtist:
                    matched = TryParseTwoPart(rawStem, artistFirst: false, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.TitleArtistDisc:
                    matched = TryParseTitleArtistDisc(rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.DiscTitleArtist:
                    matched = TryParseDiscTitleArtist(rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.ArtistTitleBracketDisc:
                    matched = TryParseArtistTitleBracketDisc(rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.FolderArtistTitle:
                    matched = TryParseFolderArtistTitle(parentFolder, rawStem, out discId, out rawArtist, out title);
                    break;

                case FilenameNamingConvention.CustomTemplate:
                    matched = TryParseCustomTemplate(
                        options.CustomPattern,
                        parentFolder,
                        rawStem,
                        out discId,
                        out rawArtist,
                        out title);
                    break;

                case FilenameNamingConvention.AutoDetect:
                default:
                    ParseAutoDetect(rawStem, out discId, out rawArtist, out title);
                    matched = true;
                    break;
            }

            if (!matched)
            {
                if (options.FallbackToAutoDetect)
                {
                    ParseAutoDetect(rawStem, out discId, out rawArtist, out title);
                }
                else
                {
                    discId = string.Empty;
                    rawArtist = "Unknown Artist";
                    title = rawStem;
                }
            }

            if (options.ReplaceUnderscoresWithSpaces)
            {
                rawArtist = CleanUnderscores(rawArtist);
                title = CleanUnderscores(title);
            }

            rawArtist = MultiSpacePattern.Replace((rawArtist ?? string.Empty).Trim(), " ").Trim();
            title = MultiSpacePattern.Replace((title ?? string.Empty).Trim(), " ").Trim();
            discId = (discId ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(rawArtist))
            {
                rawArtist = "Unknown Artist";
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                title = options.ReplaceUnderscoresWithSpaces ? CleanUnderscores(rawStem) : rawStem;
            }

            string normalizedArtist = options.NormalizeLastNameFirst
                ? NormalizeArtistName(rawArtist)
                : rawArtist;

            return new ParsedKaraokeName
            {
                DiscId = discId,
                RawArtist = rawArtist,
                Artist = normalizedArtist,
                Title = title
            };
        }

        /// <summary>
        /// Validates a user-supplied custom naming template and returns a human-readable error message if invalid,
        /// or null when valid.
        /// </summary>
        public static string ValidateCustomPattern(string pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return "Custom naming pattern cannot be empty.";
            }

            MatchCollection matches = TemplateTokenPattern.Matches(pattern);
            if (matches.Count == 0)
            {
                return "Custom naming pattern must include at least one token such as {Artist} and {Title}.";
            }

            bool hasTitle = false;
            bool hasArtistOrFolder = false;

            foreach (Match m in matches)
            {
                string canonical = CanonicalizeTokenName(m.Groups[1].Value);
                if (canonical == null)
                {
                    return $"Unknown token '{{{m.Groups[1].Value}}}'. Supported tokens: {{Artist}}, {{Title}}, {{DiscId}}, {{Track}}, {{Ignore}}, {{Folder}}.";
                }

                if (canonical == "title") hasTitle = true;
                if (canonical == "artist" || canonical == "folder") hasArtistOrFolder = true;
            }

            if (!hasTitle)
            {
                return "Custom naming pattern must include {Title}.";
            }

            if (!hasArtistOrFolder)
            {
                return "Custom naming pattern should include {Artist} or {Folder}.";
            }

            CompiledTemplate compiled = GetOrCompileTemplate(pattern);
            return compiled == null ? "Could not compile custom naming pattern." : null;
        }

        private static string PrepareStandardizedStem(string rawStem)
        {
            string baseName = rawStem ?? string.Empty;
            if (!baseName.Contains(" - ") && baseName.Contains("_-_"))
            {
                baseName = baseName.Replace("_-_", " - ").Replace('_', ' ');
            }

            return MultiSpacePattern.Replace(baseName, " ").Trim();
        }

        private static void ParseAutoDetect(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            discId = string.Empty;
            rawArtist = string.Empty;
            title = string.Empty;

            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);

            if (parts.Length >= 3)
            {
                string first = parts[0].Trim();
                string last = parts[parts.Length - 1].Trim();

                // Detect "Artist - Title - DiscId" when first segment is clearly an artist and last segment is a DiscID
                if (!IsLikelyDiscId(first) && IsLikelyDiscId(last))
                {
                    rawArtist = first;
                    discId = last;
                    title = string.Join(" - ", parts, 1, parts.Length - 2).Trim();
                    return;
                }

                // Default archive format: "DiscId - Artist - Title" (preserving extra " - " inside Title)
                discId = first;
                rawArtist = parts[1].Trim();
                title = string.Join(" - ", parts, 2, parts.Length - 2).Trim();
                return;
            }

            if (parts.Length == 2)
            {
                string first = parts[0].Trim();
                string second = parts[1].Trim();

                // Handle typo like "CCHM - Metallica -.And Justice For All"
                Match typoMatch = TypoSeparatorPattern.Match(second);
                if (IsLikelyDiscId(first) && typoMatch.Success)
                {
                    discId = first;
                    rawArtist = second.Substring(0, typoMatch.Index).Trim();
                    title = second.Substring(typoMatch.Index + typoMatch.Length).Trim();
                    return;
                }

                if (IsLikelyDiscId(first))
                {
                    discId = first;
                    rawArtist = "Unknown Artist";
                    title = second;
                    return;
                }

                // Check for "Artist - Title [SC8123-05]" or "Artist - Title (SC8123-05)"
                rawArtist = first;
                ExtractTrailingDiscIfPresent(second, out title, out discId);
                return;
            }

            rawArtist = "Unknown Artist";
            title = baseName;
        }

        private static bool TryParseDiscArtistTitle(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 3)
            {
                discId = parts[0].Trim();
                rawArtist = parts[1].Trim();
                title = string.Join(" - ", parts, 2, parts.Length - 2).Trim();
                return !string.IsNullOrWhiteSpace(rawArtist) && !string.IsNullOrWhiteSpace(title);
            }

            discId = rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseArtistTitleDisc(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 3)
            {
                rawArtist = parts[0].Trim();
                discId = parts[parts.Length - 1].Trim();
                title = string.Join(" - ", parts, 1, parts.Length - 2).Trim();
                return !string.IsNullOrWhiteSpace(rawArtist) && !string.IsNullOrWhiteSpace(title);
            }

            discId = rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseTitleArtistDisc(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 3)
            {
                discId = parts[parts.Length - 1].Trim();
                rawArtist = parts[parts.Length - 2].Trim();
                title = string.Join(" - ", parts, 0, parts.Length - 2).Trim();
                return !string.IsNullOrWhiteSpace(rawArtist) && !string.IsNullOrWhiteSpace(title);
            }

            discId = rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseDiscTitleArtist(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 3)
            {
                discId = parts[0].Trim();
                rawArtist = parts[parts.Length - 1].Trim();
                title = string.Join(" - ", parts, 1, parts.Length - 2).Trim();
                return !string.IsNullOrWhiteSpace(rawArtist) && !string.IsNullOrWhiteSpace(title);
            }

            discId = rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseTwoPart(string rawStem, bool artistFirst, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 2)
            {
                if (artistFirst)
                {
                    rawArtist = parts[0].Trim();
                    title = string.Join(" - ", parts, 1, parts.Length - 1).Trim();
                }
                else
                {
                    rawArtist = parts[parts.Length - 1].Trim();
                    title = string.Join(" - ", parts, 0, parts.Length - 1).Trim();
                }

                return !string.IsNullOrWhiteSpace(rawArtist) && !string.IsNullOrWhiteSpace(title);
            }

            rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseArtistTitleBracketDisc(string rawStem, out string discId, out string rawArtist, out string title)
        {
            string baseName = PrepareStandardizedStem(rawStem);
            Match m = TrailingBracketDiscPattern.Match(baseName);
            if (m.Success)
            {
                string rest = m.Groups["rest"].Value.Trim();
                string bracketDisc = m.Groups["disc"].Value.Trim();
                if (TryParseTwoPart(rest, artistFirst: true, out rawArtist, out title))
                {
                    discId = bracketDisc;
                    return true;
                }
            }

            discId = rawArtist = title = string.Empty;
            return false;
        }

        private static bool TryParseFolderArtistTitle(string parentFolder, string rawStem, out string discId, out string rawArtist, out string title)
        {
            discId = string.Empty;
            rawArtist = string.Empty;
            title = string.Empty;

            if (string.IsNullOrWhiteSpace(parentFolder))
            {
                return false;
            }

            string cleanFolder = MultiSpacePattern.Replace(parentFolder.Trim(), " ").Trim();
            string cleanStem = PrepareStandardizedStem(rawStem);
            if (string.IsNullOrWhiteSpace(cleanFolder) || string.IsNullOrWhiteSpace(cleanStem))
            {
                return false;
            }

            rawArtist = cleanFolder;

            // Support optional leading DiscID inside artist folder: "Queen/SC8123-05 - Bohemian Rhapsody.zip"
            string[] parts = cleanStem.Split(new[] { " - " }, StringSplitOptions.None);
            if (parts.Length >= 2 && IsLikelyDiscId(parts[0].Trim()))
            {
                discId = parts[0].Trim();
                title = string.Join(" - ", parts, 1, parts.Length - 1).Trim();
            }
            else
            {
                ExtractTrailingDiscIfPresent(cleanStem, out title, out discId);
            }

            return !string.IsNullOrWhiteSpace(title);
        }

        private static bool TryParseCustomTemplate(
            string pattern,
            string parentFolder,
            string rawStem,
            out string discId,
            out string rawArtist,
            out string title)
        {
            discId = string.Empty;
            rawArtist = string.Empty;
            title = string.Empty;

            if (string.IsNullOrWhiteSpace(pattern))
            {
                return false;
            }

            CompiledTemplate compiled = GetOrCompileTemplate(pattern);
            if (compiled == null)
            {
                return false;
            }

            string target = compiled.UsesFolder
                ? $"{parentFolder}/{rawStem}"
                : rawStem;

            Match match;
            try
            {
                match = compiled.Regex.Match(target);
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            if (!match.Success)
            {
                return false;
            }

            string capturedArtist = GetGroupValue(match, "artist");
            string capturedFolder = GetGroupValue(match, "folder");
            string capturedTitle = GetGroupValue(match, "title");
            string capturedDisc = GetGroupValue(match, "discid");
            string capturedTrack = GetGroupValue(match, "track");

            rawArtist = !string.IsNullOrWhiteSpace(capturedArtist) ? capturedArtist : capturedFolder;
            title = capturedTitle;

            if (!string.IsNullOrWhiteSpace(capturedDisc) && !string.IsNullOrWhiteSpace(capturedTrack))
            {
                discId = capturedDisc.EndsWith("-" + capturedTrack, StringComparison.OrdinalIgnoreCase)
                    ? capturedDisc
                    : $"{capturedDisc}-{capturedTrack}";
            }
            else
            {
                discId = capturedDisc;
            }

            return !string.IsNullOrWhiteSpace(title);
        }

        private static CompiledTemplate GetOrCompileTemplate(string pattern)
        {
            string key = pattern.Trim();
            if (TemplateCache.TryGetValue(key, out CompiledTemplate cached))
            {
                return cached;
            }

            CompiledTemplate compiled = CompileTemplate(key);
            if (compiled != null)
            {
                TemplateCache[key] = compiled;
            }

            return compiled;
        }

        private static CompiledTemplate CompileTemplate(string pattern)
        {
            string normalized = pattern.Replace('\\', '/').Trim();
            MatchCollection matches = TemplateTokenPattern.Matches(normalized);
            if (matches.Count == 0)
            {
                return null;
            }

            var literals = new List<string>(matches.Count + 1);
            var tokens = new List<string>(matches.Count);
            int cursor = 0;
            bool usesFolder = normalized.IndexOf('/') >= 0;

            foreach (Match m in matches)
            {
                literals.Add(normalized.Substring(cursor, m.Index - cursor));
                string canonical = CanonicalizeTokenName(m.Groups[1].Value);
                if (canonical == null)
                {
                    return null;
                }

                if (canonical == "folder")
                {
                    usesFolder = true;
                }

                tokens.Add(canonical);
                cursor = m.Index + m.Length;
            }

            literals.Add(normalized.Substring(cursor));

            var sb = new StringBuilder();
            sb.Append('^');
            var usedGroupNames = new HashSet<string>(StringComparer.Ordinal);

            for (int i = 0; i < tokens.Count; i++)
            {
                sb.Append(BuildLiteralRegex(literals[i]));

                string token = tokens[i];
                string nextLit = literals[i + 1];
                bool isLastToken = (i == tokens.Count - 1) && string.IsNullOrWhiteSpace(nextLit);
                bool followedBySlash = nextLit.StartsWith("/", StringComparison.Ordinal);
                bool followedByCloseBracket = nextLit.StartsWith("]", StringComparison.Ordinal);
                bool followedByCloseParen = nextLit.StartsWith(")", StringComparison.Ordinal);
                bool followedByTrailingDisc =
                    i + 1 == tokens.Count - 1 &&
                    tokens[i + 1] == "discid" &&
                    string.IsNullOrWhiteSpace(literals[i + 2]);

                string expr;
                if (followedBySlash)
                {
                    expr = "[^/]+";
                }
                else if (followedByCloseBracket)
                {
                    expr = @"[^\[\]]+?";
                }
                else if (followedByCloseParen)
                {
                    expr = @"[^()]+?";
                }
                else if (token == "discid")
                {
                    expr = isLastToken ? @"[^\s/]+" : @"[^\s/]+?";
                }
                else if (token == "track")
                {
                    expr = @"[^\s/._-]+";
                }
                else if (isLastToken || (token == "title" && followedByTrailingDisc))
                {
                    expr = ".+";
                }
                else
                {
                    expr = ".+?";
                }

                if (token == "ignore" || !usedGroupNames.Add(token))
                {
                    sb.Append("(?:").Append(expr).Append(')');
                }
                else
                {
                    sb.Append("(?<").Append(token).Append('>').Append(expr).Append(')');
                }
            }

            sb.Append(BuildLiteralRegex(literals[tokens.Count]));
            sb.Append('$');

            try
            {
                return new CompiledTemplate
                {
                    Regex = new Regex(sb.ToString(), RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100)),
                    UsesFolder = usesFolder
                };
            }
            catch
            {
                return null;
            }
        }

        private static string BuildLiteralRegex(string literal)
        {
            if (string.IsNullOrEmpty(literal))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(literal.Length * 2);
            int i = 0;
            while (i < literal.Length)
            {
                if (char.IsWhiteSpace(literal[i]))
                {
                    while (i < literal.Length && char.IsWhiteSpace(literal[i]))
                    {
                        i++;
                    }

                    sb.Append(@"\s+");
                }
                else
                {
                    sb.Append(Regex.Escape(literal[i].ToString()));
                    i++;
                }
            }

            return sb.ToString();
        }

        private static string CanonicalizeTokenName(string rawToken)
        {
            switch ((rawToken ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "artist":
                case "singer":
                    return "artist";
                case "title":
                case "song":
                    return "title";
                case "discid":
                case "disc":
                case "catalog":
                case "id":
                    return "discid";
                case "track":
                case "tracknum":
                case "tracknumber":
                    return "track";
                case "folder":
                case "parentfolder":
                    return "folder";
                case "ignore":
                case "skip":
                case "brand":
                case "vendor":
                case "extra":
                case "lang":
                case "language":
                case "year":
                    return "ignore";
                default:
                    return null;
            }
        }

        private static string GetGroupValue(Match match, string groupName)
        {
            Group g = match.Groups[groupName];
            return g != null && g.Success ? g.Value.Trim() : string.Empty;
        }

        private static void ExtractTrailingDiscIfPresent(string text, out string cleanTitle, out string discId)
        {
            Match bracket = TrailingBracketDiscPattern.Match(text);
            if (bracket.Success && IsLikelyDiscId(bracket.Groups["disc"].Value.Trim()))
            {
                cleanTitle = bracket.Groups["rest"].Value.Trim();
                discId = bracket.Groups["disc"].Value.Trim();
                return;
            }

            Match paren = TrailingParenDiscPattern.Match(text);
            if (paren.Success)
            {
                cleanTitle = paren.Groups["rest"].Value.Trim();
                discId = paren.Groups["disc"].Value.Trim();
                return;
            }

            cleanTitle = text;
            discId = string.Empty;
        }

        private static string ExtractParentFolderName(string filePathOrName)
        {
            if (string.IsNullOrWhiteSpace(filePathOrName))
            {
                return string.Empty;
            }

            string normalized = filePathOrName.Replace('\\', '/').TrimEnd('/');
            int lastSlash = normalized.LastIndexOf('/');
            if (lastSlash <= 0)
            {
                return string.Empty;
            }

            string dirPart = normalized.Substring(0, lastSlash);
            int prevSlash = dirPart.LastIndexOf('/');
            string parent = prevSlash >= 0 ? dirPart.Substring(prevSlash + 1) : dirPart;

            // Ignore drive letters like "C:" or empty roots
            if (string.IsNullOrWhiteSpace(parent) || parent.EndsWith(":", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            return parent.Trim();
        }

        private static string CleanUnderscores(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace('_', ' ');
        }

        public static string NormalizeArtistName(string rawArtist)
        {
            if (string.IsNullOrWhiteSpace(rawArtist))
            {
                return "Unknown Artist";
            }

            string trimmed = MultiSpacePattern.Replace(rawArtist.Trim(), " ");

            int commaIndex = trimmed.IndexOf(',');
            if (commaIndex <= 0 || commaIndex != trimmed.LastIndexOf(','))
            {
                // Zero commas or multiple commas (e.g. "Crosby, Stills, Nash & Young") -> keep as-is
                return trimmed;
            }

            string left = trimmed.Substring(0, commaIndex).Trim();
            string right = trimmed.Substring(commaIndex + 1).Trim();

            if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right))
            {
                return trimmed;
            }

            // Always flip leading articles: "Hollies, The" -> "The Hollies"
            if (right.Equals("The", StringComparison.OrdinalIgnoreCase) ||
                right.Equals("A", StringComparison.OrdinalIgnoreCase) ||
                right.Equals("An", StringComparison.OrdinalIgnoreCase))
            {
                return $"{right} {left}";
            }

            // Do not flip bands like "Earth, Wind & Fire" or collaborations with '&' / 'and' / 'feat' on the right
            if (right.IndexOf('&') >= 0 ||
                right.IndexOf(" and ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                left.IndexOf('&') >= 0 ||
                left.IndexOf(" and ", StringComparison.OrdinalIgnoreCase) >= 0 ||
                left.IndexOf("feat", StringComparison.OrdinalIgnoreCase) >= 0 ||
                right.IndexOf("feat", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return trimmed;
            }

            // Flip standard "Last, First" (e.g. "Martin, Ricky", "Groban, Josh", "Halen, Van")
            string[] rightWords = right.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] leftWords = left.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (rightWords.Length >= 1 && rightWords.Length <= 2 && leftWords.Length >= 1 && leftWords.Length <= 2)
            {
                return $"{right} {left}";
            }

            return trimmed;
        }

        private static bool IsLikelyDiscId(string token)
        {
            if (string.IsNullOrWhiteSpace(token) || token.Contains(" "))
            {
                return false;
            }

            return DiscIdPattern.IsMatch(token);
        }

        private static string StripKnownExtensions(string fileName)
        {
            string current = fileName;
            bool stripped;
            do
            {
                stripped = false;
                foreach (string ext in KnownArchiveExtensions)
                {
                    if (current.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                    {
                        current = current.Substring(0, current.Length - ext.Length);
                        stripped = true;
                        break;
                    }
                }
            } while (stripped);

            return current;
        }
    }
}

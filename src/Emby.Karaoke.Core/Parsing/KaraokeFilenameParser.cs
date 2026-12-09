using System;
using System.IO;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Models;

namespace Emby.Karaoke.Core.Parsing
{
    public static class KaraokeFilenameParser
    {
        private static readonly string[] KnownArchiveExtensions = { ".zip", ".cdg", ".mp3", ".mp4", ".mkv", ".mpg", ".mpeg", ".avi", ".webm", ".mov", ".m4v", ".wmv" };

        private static readonly Regex DiscIdPattern = new Regex(
            @"^[A-Za-z]{1,12}\d[\w-]*$|^[A-Z]{2,8}$",
            RegexOptions.Compiled);

        private static readonly Regex TypoSeparatorPattern = new Regex(
            @"\s+-\.?\s*",
            RegexOptions.Compiled);

        private static readonly Regex MultiSpacePattern = new Regex(
            @"\s{2,}",
            RegexOptions.Compiled);

        public static ParsedKaraokeName Parse(string filePathOrName, bool normalizeLastNameFirst = true)
        {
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
            string baseName = StripKnownExtensions(fileName).Trim();

            if (!baseName.Contains(" - ") && baseName.Contains("_-_"))
            {
                baseName = baseName.Replace("_-_", " - ").Replace('_', ' ');
            }

            baseName = MultiSpacePattern.Replace(baseName, " ").Trim();

            string discId = string.Empty;
            string rawArtist = string.Empty;
            string title = string.Empty;

            string[] parts = baseName.Split(new[] { " - " }, StringSplitOptions.None);

            if (parts.Length >= 3)
            {
                discId = parts[0].Trim();
                rawArtist = parts[1].Trim();
                title = string.Join(" - ", parts, 2, parts.Length - 2).Trim();
            }
            else if (parts.Length == 2)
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
                }
                else if (IsLikelyDiscId(first))
                {
                    discId = first;
                    rawArtist = "Unknown Artist";
                    title = second;
                }
                else
                {
                    rawArtist = first;
                    title = second;
                }
            }
            else
            {
                rawArtist = "Unknown Artist";
                title = baseName;
            }

            if (string.IsNullOrWhiteSpace(rawArtist))
            {
                rawArtist = "Unknown Artist";
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                title = baseName;
            }

            string normalizedArtist = normalizeLastNameFirst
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

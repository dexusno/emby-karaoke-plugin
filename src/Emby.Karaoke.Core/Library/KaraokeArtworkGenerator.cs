using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Emby.Karaoke.Core.Parsing;

namespace Emby.Karaoke.Core.Library
{
    /// <summary>
    /// Generates crisp, zero-dependency 16:9 PNG vendor artwork cards once per unique CD+G vendor
    /// and deploys them to mirror tracks via zero-byte OS hardlinks (with copy fallback).
    /// Admins can also place custom PNG/JPG artwork in the Artwork directory to override any vendor card.
    /// </summary>
    public static class KaraokeArtworkGenerator
    {
        public const int CardWidth = 480;
        public const int CardHeight = 270;

        private static readonly ConcurrentDictionary<string, object> GenerationLocks =
            new ConcurrentDictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private static readonly uint[] CrcTable = BuildCrcTable();

        // Crisp 5x7 uppercase bitmap font (A-Z, 0-9, +, -, &, ., /, space)
        private static readonly Dictionary<char, byte[]> Font5x7 = BuildFont();

        public static string EnsureVendorCardFile(string artworkDirectory, KaraokeVendorInfo vendor)
        {
            Directory.CreateDirectory(artworkDirectory);

            string safeKey = string.IsNullOrWhiteSpace(vendor?.Key) ? "cdg-karaoke" : vendor.Key;

            // Respect admin custom overrides if a .jpg or .png already exists
            string customJpg = Path.Combine(artworkDirectory, safeKey + ".jpg");
            if (File.Exists(customJpg))
            {
                return customJpg;
            }

            string pngPath = Path.Combine(artworkDirectory, safeKey + ".png");
            if (File.Exists(pngPath))
            {
                return pngPath;
            }

            object gate = GenerationLocks.GetOrAdd(pngPath, _ => new object());
            lock (gate)
            {
                if (File.Exists(pngPath))
                {
                    return pngPath;
                }

                byte[] png = RenderCardPng(
                    vendor?.DisplayName ?? "CD+G Karaoke",
                    vendor?.FormatBadge ?? "CD+G KARAOKE",
                    vendor?.PrimaryRgb ?? 0x0F172A,
                    vendor?.AccentRgb ?? 0x38BDF8);

                string tmp = pngPath + ".tmp";
                File.WriteAllBytes(tmp, png);
                try
                {
                    if (!File.Exists(pngPath))
                    {
                        File.Move(tmp, pngPath);
                    }
                    else
                    {
                        File.Delete(tmp);
                    }
                }
                catch
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }

                return pngPath;
            }
        }

        public static string EnsureArtistFolderCardFile(string artworkDirectory)
        {
            var artistCard = new KaraokeVendorInfo
            {
                Key = "artist-folder",
                DisplayName = "KARAOKE",
                FormatBadge = "ARTIST FOLDER",
                PrimaryRgb = 0x1E1B4B,
                AccentRgb = 0x38BDF8
            };

            return EnsureVendorCardFile(artworkDirectory, artistCard);
        }

        /// <summary>
        /// Links (or copies if cross-device) the shared vendor artwork card to targetPath with zero duplicate disk usage on Linux/Windows.
        /// Returns true if a file was created or updated, false if already up-to-date.
        /// </summary>
        public static bool EnsureLinkedArtwork(string sourceAssetPath, string targetPath)
        {
            if (string.IsNullOrWhiteSpace(sourceAssetPath) || !File.Exists(sourceAssetPath))
            {
                return false;
            }

            if (File.Exists(targetPath))
            {
                try
                {
                    var srcInfo = new FileInfo(sourceAssetPath);
                    var dstInfo = new FileInfo(targetPath);
                    if (srcInfo.Length == dstInfo.Length)
                    {
                        return false;
                    }

                    File.Delete(targetPath);
                }
                catch
                {
                    // Proceed to recreate
                }
            }

            if (TryCreateHardLink(sourceAssetPath, targetPath))
            {
                return true;
            }

            File.Copy(sourceAssetPath, targetPath, overwrite: true);
            return true;
        }

        public static byte[] RenderCardPng(string title, string badgeText, uint primaryRgb, uint accentRgb)
        {
            byte[] rgba = new byte[CardWidth * CardHeight * 4];

            byte pr = (byte)((primaryRgb >> 16) & 0xFF);
            byte pg = (byte)((primaryRgb >> 8) & 0xFF);
            byte pb = (byte)(primaryRgb & 0xFF);

            byte ar = (byte)((accentRgb >> 16) & 0xFF);
            byte ag = (byte)((accentRgb >> 8) & 0xFF);
            byte ab = (byte)(accentRgb & 0xFF);

            // 1. Rich stage gradient background + soft radial spotlight glow
            for (int y = 0; y < CardHeight; y++)
            {
                double ny = y / (double)CardHeight;
                for (int x = 0; x < CardWidth; x++)
                {
                    double nx = x / (double)CardWidth;
                    double dx = nx - 0.5;
                    double dy = ny - 0.38;
                    double dist = Math.Sqrt(dx * dx * 1.4 + dy * dy * 2.2);
                    double glow = Math.Max(0.0, 1.0 - dist * 1.35);
                    glow *= glow;

                    double shade = 0.42 + (1.0 - ny) * 0.48;
                    int r = ClampByte(pr * shade + ar * glow * 0.28 + 8);
                    int g = ClampByte(pg * shade + ag * glow * 0.28 + 10);
                    int b = ClampByte(pb * shade + ab * glow * 0.28 + 14);

                    int idx = (y * CardWidth + x) * 4;
                    rgba[idx] = (byte)r;
                    rgba[idx + 1] = (byte)g;
                    rgba[idx + 2] = (byte)b;
                    rgba[idx + 3] = 255;
                }
            }

            // 2. Sleek top and bottom accent stripes + subtle inner frame
            FillRect(rgba, 0, 0, CardWidth, 6, ar, ag, ab, 255);
            FillRect(rgba, 0, CardHeight - 6, CardWidth, 6, ar, ag, ab, 255);
            DrawRectBorder(rgba, 16, 18, CardWidth - 32, CardHeight - 36, ar, ag, ab, 75);

            // 3. Minimalist stage microphone emblem centered at top
            DrawMicrophoneEmblem(rgba, CardWidth / 2, 62, ar, ag, ab);

            // 4. Vendor Display Name (auto-wrap to 1 or 2 crisp centered lines)
            string cleanTitle = NormalizeText(title);
            List<string> lines = WrapLines(cleanTitle, 16);
            int scale = lines.Count == 1 && cleanTitle.Length <= 11 ? 6 : (lines.Count == 1 && cleanTitle.Length <= 15 ? 5 : 4);
            int lineHeight = 7 * scale;
            int lineGap = scale * 2;
            int totalTextHeight = lines.Count * lineHeight + (lines.Count - 1) * lineGap;
            int startY = 148 - totalTextHeight / 2;

            for (int i = 0; i < lines.Count; i++)
            {
                int y = startY + i * (lineHeight + lineGap);
                DrawCenteredText(rgba, lines[i], CardWidth / 2, y + 2, scale, 0, 0, 0, 140); // soft drop shadow
                DrawCenteredText(rgba, lines[i], CardWidth / 2, y, scale, 248, 250, 252, 255);
            }

            // 5. Bottom pill badge ("CD+G KARAOKE" / "KARAOKE VIDEO" / "ARTIST FOLDER")
            string cleanBadge = NormalizeText(badgeText);
            int badgeScale = 2;
            int badgeTextWidth = MeasureTextWidth(cleanBadge, badgeScale);
            int pillW = Math.Min(CardWidth - 64, badgeTextWidth + 36);
            int pillH = 28;
            int pillX = (CardWidth - pillW) / 2;
            int pillY = CardHeight - 54;

            FillRect(rgba, pillX, pillY, pillW, pillH, ar, ag, ab, 235);
            // Choose dark text on bright accents, light text on dark accents
            double luma = (0.299 * ar + 0.587 * ag + 0.114 * ab);
            byte tr = luma > 135 ? (byte)15 : (byte)250;
            byte tg = luma > 135 ? (byte)23 : (byte)250;
            byte tb = luma > 135 ? (byte)42 : (byte)252;
            DrawCenteredText(rgba, cleanBadge, CardWidth / 2, pillY + 7, badgeScale, tr, tg, tb, 255);

            return EncodePng(rgba, CardWidth, CardHeight);
        }

        private static void DrawMicrophoneEmblem(byte[] rgba, int cx, int cy, byte r, byte g, byte b)
        {
            // Capsule head
            FillCircle(rgba, cx, cy - 10, 11, r, g, b, 240);
            FillRect(rgba, cx - 11, cy - 10, 22, 14, r, g, b, 240);
            FillCircle(rgba, cx, cy + 4, 11, r, g, b, 240);
            // Grille slits
            FillRect(rgba, cx - 8, cy - 10, 16, 2, 15, 23, 42, 160);
            FillRect(rgba, cx - 8, cy - 4, 16, 2, 15, 23, 42, 160);
            FillRect(rgba, cx - 8, cy + 2, 16, 2, 15, 23, 42, 160);
            // U-cradle & stand
            FillRect(rgba, cx - 16, cy + 2, 3, 10, 248, 250, 252, 220);
            FillRect(rgba, cx + 13, cy + 2, 3, 10, 248, 250, 252, 220);
            FillRect(rgba, cx - 16, cy + 12, 32, 3, 248, 250, 252, 220);
            FillRect(rgba, cx - 2, cy + 15, 4, 10, 248, 250, 252, 220);
            FillRect(rgba, cx - 12, cy + 24, 24, 3, 248, 250, 252, 220);
        }

        private static List<string> WrapLines(string text, int maxCharsPerLine)
        {
            if (text.Length <= maxCharsPerLine)
            {
                return new List<string> { text };
            }

            string[] words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var lines = new List<string>();
            var current = new StringBuilder();

            foreach (string w in words)
            {
                if (current.Length == 0)
                {
                    current.Append(w);
                }
                else if (current.Length + 1 + w.Length <= maxCharsPerLine)
                {
                    current.Append(' ').Append(w);
                }
                else
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    current.Append(w);
                    if (lines.Count == 1)
                    {
                        // Keep max 2 clean lines
                        continue;
                    }
                }
            }

            if (current.Length > 0)
            {
                lines.Add(current.ToString());
            }

            if (lines.Count > 2)
            {
                string second = string.Join(" ", lines.GetRange(1, lines.Count - 1));
                if (second.Length > maxCharsPerLine + 2)
                {
                    second = second.Substring(0, maxCharsPerLine + 2).TrimEnd();
                }

                return new List<string> { lines[0], second };
            }

            return lines;
        }

        private static string NormalizeText(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return "KARAOKE";
            }

            string upper = input.Trim().ToUpperInvariant()
                .Replace('Ä', 'A').Replace('Å', 'A').Replace('Æ', 'A')
                .Replace('Ö', 'O').Replace('Ø', 'O')
                .Replace('É', 'E').Replace('Ü', 'U');

            var sb = new StringBuilder(upper.Length);
            foreach (char c in upper)
            {
                sb.Append(Font5x7.ContainsKey(c) ? c : ' ');
            }

            return Regex.Replace(sb.ToString().Trim(), "\\s+", " ");
        }

        private static int MeasureTextWidth(string text, int scale)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            return text.Length * (6 * scale) - scale;
        }

        private static void DrawCenteredText(byte[] rgba, string text, int centerX, int topY, int scale, byte r, byte g, byte b, byte a)
        {
            int width = MeasureTextWidth(text, scale);
            int x = centerX - width / 2;

            foreach (char c in text)
            {
                if (Font5x7.TryGetValue(c, out byte[] rows))
                {
                    for (int row = 0; row < 7; row++)
                    {
                        byte bits = rows[row];
                        for (int col = 0; col < 5; col++)
                        {
                            if ((bits & (1 << (4 - col))) != 0)
                            {
                                FillRect(rgba, x + col * scale, topY + row * scale, scale, scale, r, g, b, a);
                            }
                        }
                    }
                }

                x += 6 * scale;
            }
        }

        private static void FillRect(byte[] rgba, int x, int y, int w, int h, byte r, byte g, byte b, byte a)
        {
            int x0 = Math.Max(0, x);
            int y0 = Math.Max(0, y);
            int x1 = Math.Min(CardWidth, x + w);
            int y1 = Math.Min(CardHeight, y + h);

            for (int py = y0; py < y1; py++)
            {
                for (int px = x0; px < x1; px++)
                {
                    BlendPixel(rgba, px, py, r, g, b, a);
                }
            }
        }

        private static void DrawRectBorder(byte[] rgba, int x, int y, int w, int h, byte r, byte g, byte b, byte a)
        {
            FillRect(rgba, x, y, w, 2, r, g, b, a);
            FillRect(rgba, x, y + h - 2, w, 2, r, g, b, a);
            FillRect(rgba, x, y, 2, h, r, g, b, a);
            FillRect(rgba, x + w - 2, y, 2, h, r, g, b, a);
        }

        private static void FillCircle(byte[] rgba, int cx, int cy, int radius, byte r, byte g, byte b, byte a)
        {
            int r2 = radius * radius;
            for (int dy = -radius; dy <= radius; dy++)
            {
                int py = cy + dy;
                if (py < 0 || py >= CardHeight) continue;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    if (dx * dx + dy * dy <= r2)
                    {
                        int px = cx + dx;
                        if (px >= 0 && px < CardWidth)
                        {
                            BlendPixel(rgba, px, py, r, g, b, a);
                        }
                    }
                }
            }
        }

        private static void BlendPixel(byte[] rgba, int x, int y, byte r, byte g, byte b, byte a)
        {
            int idx = (y * CardWidth + x) * 4;
            if (a == 255)
            {
                rgba[idx] = r;
                rgba[idx + 1] = g;
                rgba[idx + 2] = b;
                rgba[idx + 3] = 255;
                return;
            }

            int inv = 255 - a;
            rgba[idx] = (byte)((r * a + rgba[idx] * inv) / 255);
            rgba[idx + 1] = (byte)((g * a + rgba[idx + 1] * inv) / 255);
            rgba[idx + 2] = (byte)((b * a + rgba[idx + 2] * inv) / 255);
            rgba[idx + 3] = 255;
        }

        private static int ClampByte(double v) => v < 0 ? 0 : (v > 255 ? 255 : (int)v);

        private static byte[] EncodePng(byte[] rgba, int width, int height)
        {
            using var ms = new MemoryStream();
            // PNG signature
            ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);

            // IHDR (RGB 24-bit is ~25% smaller than RGBA since cards are opaque!)
            byte[] ihdr = new byte[13];
            WriteBE32(ihdr, 0, (uint)width);
            WriteBE32(ihdr, 4, (uint)height);
            ihdr[8] = 8; // bit depth
            ihdr[9] = 2; // color type: Truecolor RGB
            WriteChunk(ms, "IHDR", ihdr);

            // Raw scanlines (filter byte 0 + RGB)
            byte[] raw = new byte[height * (1 + width * 3)];
            int dst = 0;
            for (int y = 0; y < height; y++)
            {
                raw[dst++] = 0; // None filter
                int rowSrc = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    raw[dst++] = rgba[rowSrc++];
                    raw[dst++] = rgba[rowSrc++];
                    raw[dst++] = rgba[rowSrc++];
                    rowSrc++; // skip alpha
                }
            }

            // zlib stream (header 0x78 0x9C + deflate + adler32)
            byte[] zlib;
            using (var zms = new MemoryStream())
            {
                zms.WriteByte(0x78);
                zms.WriteByte(0x9C);
                using (var deflate = new DeflateStream(zms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    deflate.Write(raw, 0, raw.Length);
                }

                uint adler = ComputeAdler32(raw);
                byte[] adlerBytes = new byte[4];
                WriteBE32(adlerBytes, 0, adler);
                zms.Write(adlerBytes, 0, 4);
                zlib = zms.ToArray();
            }

            WriteChunk(ms, "IDAT", zlib);
            WriteChunk(ms, "IEND", Array.Empty<byte>());
            return ms.ToArray();
        }

        private static void WriteChunk(Stream stream, string type, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBE32(len, 0, (uint)data.Length);
            stream.Write(len, 0, 4);

            byte[] typeBytes = Encoding.ASCII.GetBytes(type);
            stream.Write(typeBytes, 0, 4);
            if (data.Length > 0)
            {
                stream.Write(data, 0, data.Length);
            }

            uint crc = 0xFFFFFFFF;
            crc = UpdateCrc(crc, typeBytes);
            crc = UpdateCrc(crc, data);
            crc ^= 0xFFFFFFFF;

            byte[] crcBytes = new byte[4];
            WriteBE32(crcBytes, 0, crc);
            stream.Write(crcBytes, 0, 4);
        }

        private static void WriteBE32(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)((val >> 24) & 0xFF);
            buf[offset + 1] = (byte)((val >> 16) & 0xFF);
            buf[offset + 2] = (byte)((val >> 8) & 0xFF);
            buf[offset + 3] = (byte)(val & 0xFF);
        }

        private static uint ComputeAdler32(byte[] data)
        {
            uint s1 = 1, s2 = 0;
            for (int i = 0; i < data.Length; i++)
            {
                s1 = (s1 + data[i]) % 65521;
                s2 = (s2 + s1) % 65521;
            }

            return (s2 << 16) | s1;
        }

        private static uint[] BuildCrcTable()
        {
            uint[] table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                }

                table[n] = c;
            }

            return table;
        }

        private static uint UpdateCrc(uint crc, byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc;
        }

        private static bool TryCreateHardLink(string existingPath, string newLinkPath)
        {
            try
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    return CreateHardLinkW(newLinkPath, existingPath, IntPtr.Zero);
                }

                return UnixLink(existingPath, newLinkPath) == 0;
            }
            catch
            {
                return false;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        [DllImport("libc", EntryPoint = "link", SetLastError = true)]
        private static extern int UnixLink(string oldpath, string newpath);

        private static Dictionary<char, byte[]> BuildFont()
        {
            return new Dictionary<char, byte[]>
            {
                [' '] = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 },
                ['A'] = new byte[] { 0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 },
                ['B'] = new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E },
                ['C'] = new byte[] { 0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E },
                ['D'] = new byte[] { 0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C },
                ['E'] = new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F },
                ['F'] = new byte[] { 0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10 },
                ['G'] = new byte[] { 0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F },
                ['H'] = new byte[] { 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11 },
                ['I'] = new byte[] { 0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E },
                ['J'] = new byte[] { 0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C },
                ['K'] = new byte[] { 0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11 },
                ['L'] = new byte[] { 0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F },
                ['M'] = new byte[] { 0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11 },
                ['N'] = new byte[] { 0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11 },
                ['O'] = new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E },
                ['P'] = new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10 },
                ['Q'] = new byte[] { 0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D },
                ['R'] = new byte[] { 0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11 },
                ['S'] = new byte[] { 0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E },
                ['T'] = new byte[] { 0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04 },
                ['U'] = new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E },
                ['V'] = new byte[] { 0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04 },
                ['W'] = new byte[] { 0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11 },
                ['X'] = new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11 },
                ['Y'] = new byte[] { 0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04 },
                ['Z'] = new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F },
                ['0'] = new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E },
                ['1'] = new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E },
                ['2'] = new byte[] { 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F },
                ['3'] = new byte[] { 0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E },
                ['4'] = new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 },
                ['5'] = new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E },
                ['6'] = new byte[] { 0x0E, 0x10, 0x1E, 0x11, 0x11, 0x11, 0x0E },
                ['7'] = new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 },
                ['8'] = new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E },
                ['9'] = new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x01, 0x0E },
                ['+'] = new byte[] { 0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00 },
                ['-'] = new byte[] { 0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00 },
                ['&'] = new byte[] { 0x0C, 0x12, 0x14, 0x08, 0x15, 0x12, 0x0D },
                ['.'] = new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C },
                ['/'] = new byte[] { 0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10 }
            };
        }
    }
}

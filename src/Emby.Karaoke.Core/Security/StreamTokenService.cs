using System;
using System.Security.Cryptography;
using System.Text;

namespace Emby.Karaoke.Core.Security
{
    public static class StreamTokenService
    {
        public static string GenerateNewSecret()
        {
            byte[] bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return ToLowerHex(bytes);
        }

        public static string ComputeToken(string secret, string trackId)
        {
            if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(trackId))
            {
                return string.Empty;
            }

            byte[] key = Encoding.UTF8.GetBytes(secret);
            byte[] payload = Encoding.UTF8.GetBytes("emby-karaoke-v1:" + trackId.Trim().ToLowerInvariant());

            using var hmac = new HMACSHA256(key);
            byte[] hash = hmac.ComputeHash(payload);
            return ToLowerHex(hash, 16);
        }

        public static bool ValidateToken(string secret, string trackId, string providedToken)
        {
            if (string.IsNullOrWhiteSpace(secret) ||
                string.IsNullOrWhiteSpace(trackId) ||
                string.IsNullOrWhiteSpace(providedToken))
            {
                return false;
            }

            string expected = ComputeToken(secret, trackId);
            return FixedTimeEquals(expected, providedToken.Trim().ToLowerInvariant());
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        private static string ToLowerHex(byte[] bytes, int maxByteCount = -1)
        {
            int count = maxByteCount > 0 && maxByteCount < bytes.Length ? maxByteCount : bytes.Length;
            var sb = new StringBuilder(count * 2);
            for (int i = 0; i < count; i++)
            {
                sb.Append(bytes[i].ToString("x2"));
            }

            return sb.ToString();
        }
    }
}

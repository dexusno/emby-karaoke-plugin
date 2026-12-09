using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;

namespace Emby.Karaoke.Core.Transcoding
{
    public static class FfmpegResolver
    {
        private static readonly ConcurrentDictionary<string, bool> CdgSupportCache =
            new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static string ResolveFfmpegWithCdgSupport(string configuredOverridePath, string embyEncoderPath, Action<string> log = null)
        {
            if (!string.IsNullOrWhiteSpace(configuredOverridePath))
            {
                if (SupportsCdgDemuxer(configuredOverridePath))
                {
                    return configuredOverridePath;
                }

                log?.Invoke($"Configured FFmpeg override '{configuredOverridePath}' does not report 'cdg' demuxer support; checking fallbacks.");
            }

            if (!string.IsNullOrWhiteSpace(embyEncoderPath) && SupportsCdgDemuxer(embyEncoderPath))
            {
                return embyEncoderPath;
            }

            if (!string.IsNullOrWhiteSpace(embyEncoderPath))
            {
                log?.Invoke($"Emby bundled FFmpeg at '{embyEncoderPath}' does not include the 'cdg' demuxer; checking system PATH for ffmpeg.");
            }

            string pathCandidate = FindOnPath("ffmpeg.exe") ?? FindOnPath("ffmpeg");
            if (!string.IsNullOrWhiteSpace(pathCandidate) && SupportsCdgDemuxer(pathCandidate))
            {
                return pathCandidate;
            }

            // Last resort: return whatever caller supplied so errors are clear when invoked
            if (!string.IsNullOrWhiteSpace(configuredOverridePath))
            {
                return configuredOverridePath;
            }

            return !string.IsNullOrWhiteSpace(embyEncoderPath) ? embyEncoderPath : "ffmpeg";
        }

        public static bool SupportsCdgDemuxer(string ffmpegPath)
        {
            if (string.IsNullOrWhiteSpace(ffmpegPath))
            {
                return false;
            }

            return CdgSupportCache.GetOrAdd(ffmpegPath, CheckDemuxers);
        }

        private static bool CheckDemuxers(string ffmpegPath)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = "-hide_banner -demuxers",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                {
                    return false;
                }

                string stdout = proc.StandardOutput.ReadToEnd();
                proc.StandardError.ReadToEnd();
                proc.WaitForExit(10000);

                if (proc.ExitCode != 0)
                {
                    return false;
                }

                using var reader = new StringReader(stdout);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    // Matches lines like " D  cdg             CD Graphics"
                    string trimmed = line.Trim();
                    if (trimmed.StartsWith("D", StringComparison.Ordinal) &&
                        trimmed.IndexOf(" cdg", StringComparison.OrdinalIgnoreCase) >= 0)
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

        private static string FindOnPath(string fileName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
            {
                return null;
            }

            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                try
                {
                    string candidate = Path.Combine(dir.Trim(), fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries
                }
            }

            return null;
        }
    }
}

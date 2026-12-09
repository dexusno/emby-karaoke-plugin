using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Emby.Karaoke.Core.Transcoding
{
    public sealed class FfmpegCapabilitiesInfo
    {
        public string ExecutablePath { get; set; } = string.Empty;
        public bool SupportsCdgDemuxer { get; set; }
        public bool SupportsNvenc { get; set; }
    }

    public static class FfmpegResolver
    {
        private static readonly ConcurrentDictionary<string, FfmpegCapabilitiesInfo> CapabilityCache =
            new ConcurrentDictionary<string, FfmpegCapabilitiesInfo>(StringComparer.OrdinalIgnoreCase);

        public static FfmpegCapabilitiesInfo ResolveBestFfmpeg(
            string configuredOverridePath,
            string embyEncoderPath,
            Action<string> log = null)
        {
            // 1. Explicit admin override always wins if executable exists/works
            if (!string.IsNullOrWhiteSpace(configuredOverridePath))
            {
                var overrideCaps = ProbeCapabilities(configuredOverridePath.Trim());
                if (overrideCaps != null)
                {
                    return overrideCaps;
                }

                log?.Invoke($"Configured FFmpeg override '{configuredOverridePath}' could not be executed; checking fallbacks.");
            }

            // 2. Check Emby's bundled FFmpeg first (prefer sibling 'emby-ffmpeg' wrapper on Linux which sets Emby's environment & working dir!)
            FfmpegCapabilitiesInfo embyCaps = null;
            if (!string.IsNullOrWhiteSpace(embyEncoderPath))
            {
                string trimmedEmby = embyEncoderPath.Trim();
                if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                {
                    string dir = Path.GetDirectoryName(trimmedEmby);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        string wrapper = Path.Combine(dir, "emby-ffmpeg");
                        if (File.Exists(wrapper))
                        {
                            embyCaps = ProbeCapabilities(wrapper);
                        }
                    }
                }

                if (embyCaps == null)
                {
                    embyCaps = ProbeCapabilities(trimmedEmby);
                }

                if (embyCaps != null && embyCaps.SupportsCdgDemuxer)
                {
                    return embyCaps;
                }
            }

            // 3. Check system PATH ffmpeg if it has native cdg demuxer
            string pathCandidate = FindOnPath("ffmpeg.exe") ?? FindOnPath("ffmpeg");
            if (!string.IsNullOrWhiteSpace(pathCandidate))
            {
                var pathCaps = ProbeCapabilities(pathCandidate);
                if (pathCaps != null && pathCaps.SupportsCdgDemuxer)
                {
                    return pathCaps;
                }

                // If neither has cdg, prefer Emby's bundled FFmpeg (which has GPU encoders + our built-in C# CdgDecoder fallback!)
                if (embyCaps != null)
                {
                    return embyCaps;
                }

                if (pathCaps != null)
                {
                    return pathCaps;
                }
            }

            // 4. Emby's bundled FFmpeg + built-in C# CdgDecoder works everywhere with zero external installs!
            if (embyCaps != null)
            {
                return embyCaps;
            }

            return new FfmpegCapabilitiesInfo
            {
                ExecutablePath = !string.IsNullOrWhiteSpace(embyEncoderPath) ? embyEncoderPath : "ffmpeg",
                SupportsCdgDemuxer = false,
                SupportsNvenc = false
            };
        }

        public static string ResolveFfmpegWithCdgSupport(string configuredOverridePath, string embyEncoderPath, Action<string> log = null)
        {
            return ResolveBestFfmpeg(configuredOverridePath, embyEncoderPath, log).ExecutablePath;
        }

        public static bool SupportsCdgDemuxer(string ffmpegPath)
        {
            var caps = ProbeCapabilities(ffmpegPath);
            return caps != null && caps.SupportsCdgDemuxer;
        }

        public static FfmpegCapabilitiesInfo ProbeCapabilities(string ffmpegPath)
        {
            if (string.IsNullOrWhiteSpace(ffmpegPath))
            {
                return null;
            }

            return CapabilityCache.GetOrAdd(ffmpegPath, RunProbe);
        }

        public static void ApplyEmbyFfmpegEnvironment(ProcessStartInfo psi, string ffmpegPath)
        {
            if (psi == null || string.IsNullOrWhiteSpace(ffmpegPath) || RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                return;
            }

            try
            {
                string binDir = Path.GetDirectoryName(ffmpegPath);
                if (string.IsNullOrEmpty(binDir))
                {
                    return;
                }

                // Emby Linux packages place FFmpeg in /opt/emby-server/bin/ffmpeg and shared libs in /opt/emby-server/lib
                string siblingLib = Path.GetFullPath(Path.Combine(binDir, "..", "lib"));
                if (Directory.Exists(siblingLib))
                {
                    string existing = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? string.Empty;
                    if (existing.IndexOf(siblingLib, StringComparison.Ordinal) < 0)
                    {
                        psi.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existing)
                            ? siblingLib
                            : siblingLib + ":" + existing;
                    }
                }
            }
            catch
            {
                // Best-effort environment setup
            }
        }

        private static FfmpegCapabilitiesInfo RunProbe(string ffmpegPath)
        {
            try
            {
                var demuxerOutput = RunQuickQuery(ffmpegPath, "-hide_banner -demuxers");
                if (demuxerOutput == null)
                {
                    return null;
                }

                bool hasCdg = false;
                using (var reader = new StringReader(demuxerOutput))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.StartsWith("D", StringComparison.Ordinal) &&
                            trimmed.IndexOf(" cdg", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            hasCdg = true;
                            break;
                        }
                    }
                }

                string encoderOutput = RunQuickQuery(ffmpegPath, "-hide_banner -encoders") ?? string.Empty;
                bool hasNvenc = encoderOutput.IndexOf("h264_nvenc", StringComparison.OrdinalIgnoreCase) >= 0;

                return new FfmpegCapabilitiesInfo
                {
                    ExecutablePath = ffmpegPath,
                    SupportsCdgDemuxer = hasCdg,
                    SupportsNvenc = hasNvenc
                };
            }
            catch
            {
                return null;
            }
        }

        private static string RunQuickQuery(string ffmpegPath, string args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            ApplyEmbyFfmpegEnvironment(psi, ffmpegPath);

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return null;
            }

            string stdout = proc.StandardOutput.ReadToEnd();
            proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(10000) || proc.ExitCode != 0)
            {
                try { proc.Kill(); } catch { }
                return null;
            }

            return stdout;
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

# Changelog

All notable changes to **Emby Karaoke** are documented in this file.

## [1.1.0] - 2026-12-09
### Added
- **Built-in pure C# Red Book CD+G decoder (`CdgDecoder`)**: Decodes `.cdg` graphics frames directly in memory and pipes raw frames into Emby's own bundled FFmpeg whenever FFmpeg lacks the native `cdg` demuxer—delivering universal zero-setup compatibility across Windows, Linux, Docker, and NAS without bundling OS-specific FFmpeg binaries.
- **Automatic Linux `LD_LIBRARY_PATH` handling** when launching Emby's bundled `/opt/emby-server/bin/ffmpeg`.
- **Automatic GPU hardware encoding (`h264_nvenc`) detection** with seamless fallback to low-priority CPU `libx264` (`-threads 2`, `ProcessPriorityClass.BelowNormal`).
- **Low-CPU defaults**: Exact 2× crisp nearest-neighbor pixel scaling (`600×432` at `15 fps`, `-tune stillimage`), reducing CPU load ~8× (~1–3s per full song, ~4–5 MB cached) and capping default concurrency to 2 simultaneous encodes.
- Added `CdgDecodeMode` and `FfmpegSupportsNvenc` fields to `/emby/Karaoke/Status`.
- Added unit and live FFmpeg pipe integration tests in `CdgDecoderTests`.

## [1.0.2] - 2026-12-09
### Fixed
- Added `[Unauthenticated]` to `/Karaoke/Stream/{TrackId}.mp4` so Emby 4.8–4.10's default authentication filter does not reject `.strm` playback with `401 Unauthorized` (requests remain protected by constant-time HMAC-SHA256 stream tokens).

## [1.0.1] - 2026-12-09
### Fixed
- Replaced global `ValidateMediaLibrary()` with targeted single-library refresh (`IProviderManager.QueueRefresh`) on the Karaoke library ID only, preventing sync from triggering full scans of Movies, TV Shows, Music, and Audiobooks.
- Disabled scan-time remote probing (`EnableRemoteContentProbe = false`), thumbnail extraction (`EnableThumbnailImageExtraction = false`), Screen Grabber, image fetchers, and chapter extraction on auto-created Karaoke libraries.
- Skipped FFmpeg transcoding on HTTP `HEAD` probes for uncached tracks.

## [1.0.0] - 2026-12-09
### Added
- Initial `.NET Standard 2.0` Emby 4.10 plugin (`Emby.Karaoke.dll`) supporting zipped `CDG + MP3`, loose `.cdg + .mp3` pairs, and karaoke video files (`.mp4`, `.mkv`, `.mpg`, `.avi`, etc.).
- Archive filename parser (`DiscID - Artist - Title`, 4+ hyphen titles, `_-_` underscores, `"Last, First"` normalization) and incremental scanner.
- Dedicated `Home Videos` library mirror sync (`.strm` + `.nfo` with `Karaoke` / `CDG` / `Karaoke Video` tags and `karaokeid` unique ID).
- Shared size-capped LRU disk cache, concurrent request deduplication, HMAC-signed stream endpoints, and native Emby `BasePluginSimpleUI` settings.

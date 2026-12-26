# Changelog

All notable changes to **Emby Karaoke** are documented in this file.

## [1.2.11.1] - 2026-12-26
### Fixed
- **Order-Independent ZIP Audio Selection (`KaraokeTranscodeManager`, `KaraokeArchiveScanner`)**:
  - Hardened `ExtractCdgAndAudioFromZip` to prefer the audio file matching the `.cdg` entry's directory and filename stem (then same-directory audio, avoiding `stems/` subdirectories) instead of blindly taking the first audio entry in ZIP order. Ensures multi-track karaoke `.zip` archives (e.g., MFK packages with `stems/*.mp3`) always play the main mixed audio track even if re-zipped in arbitrary entry order.
  - Skipped macOS `__MACOSX/` and `._*` AppleDouble metadata entries during both ZIP validation and extraction.

## [1.2.11] - 2026-12-15
### Added
- **Configurable Filename Naming Conventions & Custom Pattern Templates (`FilenameNamingConvention`, `KaraokeFilenameParser`, `KaraokePluginOptions`)**:
  - Added a **Filename Naming Convention** dropdown in Plugin Settings with 10 ready-to-use modes so archives with any naming scheme work out of the box: `AutoDetect` (default, now also recognizing trailing `Artist - Title - DiscId` and `Artist - Title [DiscId]`/`(DiscId)`), `DiscArtistTitle`, `ArtistTitleDisc`, `ArtistTitle`, `TitleArtist`, `TitleArtistDisc`, `DiscTitleArtist`, `ArtistTitleBracketDisc`, `FolderArtistTitle`, and `CustomTemplate`.
  - Added a **Custom Naming Pattern** token template engine supporting `{Artist}`, `{Title}`, `{DiscId}`, `{Track}`, `{Ignore}`, and `{Folder}` (including folder paths like `{Artist}/{Title}` and custom separators like `{DiscId}_{Artist}_{Title}` or `{Title} by {Artist}`), with safe regex timeout protection and validation.
  - Added **Replace Underscores with Spaces in Artist & Title** (preserving DiscIDs) and **Fallback to Auto-Detect on Unmatched Filenames** toggles.

## [1.2.10] - 2026-12-15
### Performance
- **10x–20x Faster Seekable CD+G Cold-Start Encoding (`CdgDecoder`, `KaraokeTranscodeManager`)**:
  - Replaced FFmpeg's single-threaded 300fps native `cdg` demuxer + `pal8→yuv420p` `swscale` + pre-decimation scaling bottleneck (which took 11–21 seconds per song) with a **direct C# BT.601 planar `YUV420P` renderer** featuring dirty-frame caching and exact 2× (`600×432`) / 1× (`300×216`) zero-`swscale` pixel-art output.
  - Added **GOP-aligned Parallel H.264 Chunk Encoding**: scans the ~1.7 MB `.cdg` subchannel stream once in memory (~10 ms), snapshots exact decoder state on 2-second keyframe boundaries, encodes chunks in parallel across the configured `MaxThreadsPerEncode` budget (`-bf 0 -preset ultrafast`), concatenates the Annex-B H.264 streams, and performs a ~40 ms zero-reencode `-c:v copy -c:a copy -movflags +faststart` remux.
  - Preserves **100% instant TV Fast-Forward, Rewind, timeline scrubbing, HTTP `206 Partial Content`, and bit-identical MP3 audio passthrough** while dropping cold-start transcode times from ~11–21s down to **~1–2 seconds** (with zero `.strm` changes or library re-sync required).
  - Also fixed `BuildFfmpegArguments` fallback filter order (`fps={fps},scale=...` before scaling) and avoided `BelowNormal` priority starvation when encoding within half of available server CPU cores.

## [1.2.9] - 2026-12-11
### Fixed
- **Full Smart TV Fast-Forward, Rewind & Timeline Seeking for CD+G Tracks (`KaraokeStreamService`, `KaraokeTranscodeManager`, `TranscodeOptions`)**:
  - Previously, first-play CD+G streams used an unseekable `empty_moov` fragmented MP4 progressive stream without `Content-Length` or `Accept-Ranges: bytes` (and promoted that same `empty_moov` file into the LRU cache), causing Emby TV clients to treat karaoke songs as live non-seekable streams with Fast-Forward and Rewind disabled.
  - Switched `/emby/Karaoke/Stream/{TrackId}.mp4` to generate and serve complete `+faststart` seekable MP4 files via Emby's static Range-enabled file handler (`SupportsRangeRequests = true`, exact `Content-Length`, `Accept-Ranges: bytes`, HTTP `206 Partial Content`, full `moov` duration & seek table) with 2-second keyframe spacing (`-g {fps*2} -keyint_min {fps}`) so TV remote Fast-Forward, Rewind, and scrubbing work cleanly on first play and every replay.
  - Bumped the transcode cache profile fingerprint (`v3_seek_acopy`) so any previously cached unseekable `empty_moov` MP4s are automatically replaced with seekable `+faststart` MP4s.

## [1.2.8] - 2026-12-10
### Added
- **Expanded Worldwide CD+G Manufacturer Prefix & Brand Catalog (`KaraokeVendorResolver`)**:
  - Expanded built-in recognition to **164 DiscID prefixes** and **114 folder aliases** across 60+ global US, UK, Canadian, European, Scandinavian, Latin, and Asian karaoke brands — including Sound Choice (`SC`/`SCG`/`SCD`/`SCC`), Sunfly (`SF`/`SFD`/`SFY`/`SFKK`/`SFG`/`SFMW`/`FLO`/`GD`), Chartbuster & Digitrax (`CB`/`CBD`/`CBG`/`CBT`/`CBE`/`DTX`), Karaoke Version (`KV`), Zoom (`ZM`/`ZMP`/`ZMT`/`ZP`/`ZOOM`), SBI Karaoke (`SBI`/`SBIA`), Sing To The World (`STTW`/`STW`), Mr Entertainer (`ME`/`MRE`/`MRH`), Stingray / The Karaoke Channel (`SR`/`STR`/`TKC`), Sing King (`SK`), KaraFun (`KFN`), Legends (`LG`/`LEG`/`LGB`), Top Hits Monthly (`THM*`), Pop Hits Monthly & Stellar (`PHM*`/`STE`/`STL`), DK Karaoke (`DK`/`DKK`/`DKG`), All Star Karaoke (`ASK`/`AS`), All Hits (`AH`), Star Disk (`SD`), Vocal Star (`VS`), Music Maestro (`MM`), Mastermix (`MX`), Pioneer (`PI`/`PIO`/`PCDG`), JVC (`JV`/`JVC`), Backstage (`BS`/`BSK`), Radio Starz (`RS`/`RSZ`), Easy Hits / Easy Karaoke (`EZ`/`EZH`/`EK`), Sweet Georgia Brown (`SGB`), Pocket Songs (`PS`/`PK`/`PB`/`JTG`), Party Tyme / Sybersound (`PT`/`PY`/`SYB`), Priddis (`PR`/`PM`), NuTech (`NT`/`NTEPS`/`NTPPS`), Dangerous (`DG`), Karaoke Bay (`KB`), Supercore (`SPC`), Stage Stars (`SS`), NorthStar (`NS`/`NSP`), Hit Trax (`HT`/`HV`), Classic Karaoke (`CK`), Singing Machine (`SM`), Red Karaoke (`RK`), Suomi/Melplay (`SUOMI`/`FINKAR`/`MELPLAY`), Deutsch (`DEUTSCH`), Latin (`ESP`/`LATIN`), OPM/Pinoy (`OPM`/`PINOY`), and Svensk/Norsk/Dansk.
  - **Root-Level Unknown Vendor Auto-Generation:** Automatically generates color-coded 16:9 PNG vendor cards and `<studio>` tags for any unlisted brand organized as `<Vendor>/<Disc>/`, `<Language>/<Vendor>/<Disc>/`, or `Main/<Vendor>/<Disc>/`.
  - **Optional `vendors.json` Override File:** Server admins can drop an optional `vendors.json` file into `<EmbyPluginData>/Emby.Karaoke/` (or `Artwork/`) to map any custom DiscID prefix or folder name to a custom brand name and hex color palette without recompiling.
  - Hardened prefix fallback matching to prevent common English/generic disc prefixes (e.g. `SONG01`, `PROMO01`) from falsely colliding with 2-letter manufacturer codes.
- **Comprehensive Community Documentation (`README.md`)**: Rewrote `README.md` with a full architecture walkthrough ("How It Works"), step-by-step setup guide across Linux/Windows/Docker, complete reference table covering every single option in the plugin settings menu, global vendor prefix table, custom artwork/`vendors.json` guide, and troubleshooting reference.

## [1.2.7.2] - 2026-12-10
### Fixed
- **Fixed Emby 4.10 `ProviderManager.WaitForRefreshQueue` `NullReferenceException`**: Emby 4.10's `ProviderManager.ReportToListeners` throws a `NullReferenceException` when `null` is passed as the `IProgress<double>` argument. Replaced every `WaitForRefreshQueue` and `ValidateChildren` call in `KaraokeLibrarySyncTask` with non-null `Progress<double>` instances so the task never crashes at queue completion and smoothly drives the Dashboard progress bar all the way to 100%.

## [1.2.7.1] - 2026-12-10
### Fixed
- **Eliminated Artist-Name Diacritic & Repeated-Word Language False Positives (`KaraokeLanguageResolver`)**:
  - Restricted text/diacritic language heuristics strictly to the **song title** (never the artist name), so artists with stylistic diacritics or umlauts singing in English (e.g., `MØ - Cold Water`, `MØ - Who Do You Think Of`, `Blue Öyster Cult - (Don't Fear) The Reaper`, `Mötley Crüe`) are no longer misclassified as Norwegian, Swedish, or German.
  - Removed the English homograph `"sin"` from `SpanishWords` and required distinct title word matches so English titles like `Robbie Williams - Sin Sin Sin` and `Miranda Lambert - Sin For A Sin` stay `English` while genuine Spanish tracks (`Oye Como Va`) still match `Spanish`.
- **Smooth Dashboard Progress During Active Emby Refresh Wait (`KaraokeLibrarySyncTask`)**: Wired live `WaitForRefreshQueue` progress callbacks into the 45%–76% band so the Emby Scheduled Task progress bar advances continuously instead of pausing at 45%.

## [1.2.7] - 2026-12-10
### Fixed
- **Fixed Locked Existing Items Blocking New Language Tags & Genres (`IsLocked = 1`)**: Previously, generated `.nfo` files wrote `<lockdata>true</lockdata>`, causing Emby to lock all previously indexed karaoke tracks (`IsLocked = 1`) and ignore subsequent `.nfo` updates (such as the new `Norwegian`, `Swedish`, `Danish`, and `English` language genres and tags introduced in v1.2.6).
  - Changed generated `.nfo` files to `<lockdata>false</lockdata>` (safe because remote metadata fetchers and savers are disabled on the Karaoke library).
  - Added **Direct Batched Emby DB Metadata Reconciliation** to `Sync Karaoke Library`: automatically unlocks all previously locked karaoke tracks and synchronizes `Genres`, `Tags`, `Studios`, `Name`, `SortName`, `Overview`, and `Tagline` in batches of 500 directly via `ILibraryManager.UpdateItems(...)` so language genres, language tags, vendor studios, and setting changes appear immediately across all clients with zero library wipes.
- **Fixed Concurrent Manual Scan Race Condition Missing Newly Added `.strm` Files**: When **••• → Scan Library Files** triggered `Sync Karaoke Library`, Emby's pre-mirror scan ran concurrently with mirror generation and could miss `.strm` files written seconds later. `Sync Karaoke Library` now waits for any active refresh queue to settle before running post-mirror discovery, verifies DB track count against disk, and runs a targeted folder refresh for any still-unindexed tracks before reporting 100%.

## [1.2.6] - 2026-12-10
### Added
- **Universal Automatic Language Detection (`KaraokeLanguageResolver`)**: Detects 20+ languages (`English`, `Norwegian`, `Swedish`, `Danish`, `Finnish`, `German`, `Spanish`, `French`, `Italian`, `Dutch`, `Portuguese`, `Polish`, `Russian`, `Japanese`, `Korean`, `Chinese`, `Tagalog`, etc.) from standard `<Language>/<Vendor>/<Disc>` folders, legacy paths (`Skandinavisk/NORSK01`, `Skandinavisk/Svensk`), DiscID prefixes (`NORSKMPG*`, `SVENSK*`, `DANSK*`), explicit bracket tags (`[NO]`, `[SV]`, `[ES]`), and Unicode/diacritic cues, with a configurable **Default Archive Language** setting (`English` by default).
- **1-Click Language Filtering via Genres & Tags**: Writes each song's detected language into both `<genre>` and `<tag>` in `.nfo` so any Emby client can display only Norwegian, Swedish, Danish, or English tracks via **Karaoke → Genres** or **Filter → Genres / Tags**.
- Documented the recommended universal `<Language>/<Vendor>/<Disc>/` standard folder structure in `README.md`.

## [1.2.5] - 2026-12-10
### Changed
- **End-to-End True 100% Scheduled Task Progress**: `Sync Karaoke Library` now runs and awaits Emby's targeted Karaoke library metadata & vendor artwork refresh (`ValidateChildren` + `WaitForRefreshQueue`, spanning 45%–100% of the progress bar) instead of firing-and-forgetting at 100% before Emby finishes reading `.nfo` titles and `.png` vendor cards. When the scheduled task reaches 100%, every track title and vendor artwork card is genuinely complete in Emby.
- **Improved Refresh Loop Guard**: Replaced the fixed 20-second cooldown with an active refresh counter (`BeginPluginRefresh`/`EndPluginRefresh`) so long initial 27,000+ track refreshes never trigger a redundant second sync when Emby completes.

## [1.2.4] - 2026-12-10
### Added
- **Per-File & Per-Folder Fault-Tolerant Sync (`KaraokeArchiveScanner`, `KaraokeMirrorSync`)**: Isolated exceptions on individual malformed, unreadable, or locked files/folders with capped `[Karaoke]` warning logs so a single bad file in any user's archive never aborts indexing of the remaining viable tracks.
- **Standalone Archive Integrity Verifier (`scripts/verify_karaoke_archive.py`)**: Fast multi-threaded CLI tool that audits `.zip` archives (header, `.cdg` + audio presence, optional `--deep-crc`), loose `.cdg` pairs, native video files via `ffprobe`, zero-byte files, and naming anomalies outside Emby and outputs a full CSV report.

## [1.2.3.1] - 2026-12-10
### Fixed
- **Fixed Linux Case-Sensitive Mixed-Case Artist Folder Crash**: Canonicalized mirror folder casing (`ABBA` and `Abba` now merge cleanly into a single artist folder instead of `distinctFolders` skipping the second casing and throwing `DirectoryNotFoundException` on case-sensitive Linux ext4 filesystems).

## [1.2.3] - 2026-12-10
### Added
- **CD+G Vendor Detection & Zero-Overhead Vendor Artwork Cards** (`KaraokeVendorResolver`, `KaraokeArtworkGenerator`):
  - Identifies 40+ karaoke manufacturers (Sound Choice, Sunfly, Sunfly Gold/Kool/Most Wanted, Karaoke Version, Zoom, Chartbuster, Legends, Top Hits Monthly, Pop Hits Monthly, DK Karaoke, All Hits, Star Disk, Vocal Star, Music Maestro, Pioneer, Backstage, Radio Starz, Easy Hits, Svensk/Norsk/Dansk, plus custom `Main/<Vendor>/` subfolders) from both directory hierarchy and DiscID prefixes.
  - Renders crisp, color-coded 16:9 (`480×270`) PNG vendor cards once in pure C# (zero external dependencies) into `<PluginData>/Artwork/` and hardlinks them per track (plus `folder.png` for Artist folders)—adding < 1 MB total disk space and < 0.5s overhead across 27,000+ songs. Supports dropping custom PNG/JPG overrides in `Artwork/`.
  - Writes the resolved vendor name into `<studio>` and `<tagline>` in every `.nfo` file for Emby filtering and display.
- **Comprehensive Community `README.md`**: Added full archive naming/folder conventions, step-by-step installation across Linux/Windows/Docker, complete Emby library configuration checklist, WAN setup notes, custom artwork guide, and diagnostics reference.

## [1.2.2] - 2026-12-10
### Added
- **High-Speed Parallel Scanning for 27,000+ Song Archives**:
  - Parallelized SMB/NAS directory enumeration in `KaraokeArchiveScanner` (up to 8 concurrent workers) using `DirectoryInfo.GetFiles()` directly, skipping `stat()` calls on non-karaoke extensions and using in-memory per-directory companion audio lookup.
  - Parallelized `.strm` + `.nfo` mirror generation in `KaraokeMirrorSync` with cached directory creation and byte-length fast-path comparison.
  - Added detailed per-phase sync timing logs (`Scan`, `Index`, `Mirror`) to `Sync Karaoke Library`.
- **Artist NFO Metadata**: Populates `<artist>` directly from parsed filenames with zero media probing, plus an optional **Index Karaoke Artists as Emby 'People'** setting (`<actor>`) for clickable/searchable People entries (off by default to keep Movie/TV People clean).
### Changed
- Restored default **Library Folder Layout** to **`ByArtist`** (now safe from Emby multi-version collapsing thanks to v1.2.1's unique track prefix) so Emby's **Folders** tab acts as a clean Artist browser while **Tags** holds source collections (`Main`, `Skandinavisk`, `Video`, etc.) and formats (`Karaoke`, `CDG`, `Karaoke Video`).

## [1.2.1] - 2026-12-10
### Added
- **Automatic 'Scan Library Files' Hook**: Clicking **••• → Scan Library Files** on the Karaoke library (from the Emby home screen or Dashboard) now automatically triggers **Sync Karaoke Library** so newly added songs in your archive are picked up without opening Scheduled Tasks manually.
### Fixed
- **Fixed Emby Multi-Version Song Collapsing Bug**: Prefixed mirror `.strm`/`.nfo` filenames with a unique per-track ID (`k<8hex>_`) so files inside any folder never start with `<ParentFolderName> - ...`. Previously, Emby's built-in multi-version movie/video grouping rule automatically collapsed multiple songs by the same artist (e.g. all 4 *Gyllene Tider* or *Carola* songs, including `.avi` videos) into a single merged item. Emby still displays the clean UTF-8 `Artist - Title` from each `.nfo` file.
### Changed
- **Default Folder Layout → `PreserveSourceFolders`**: Emby's **Folders** view now mirrors your real archive directory structure (`SVENSK01`, `VIDEO`, etc.) by default instead of splitting into one folder per artist (still configurable in Plugin Settings).
- **Expanded Video Container Support**: Added broad native video container support (`.mp4`, `.mkv`, `.mpg`, `.mpeg`, `.mpe`, `.m2v`, `.avi`, `.divx`, `.xvid`, `.webm`, `.ogv`, `.mov`, `.m4v`, `.3gp`, `.3g2`, `.wmv`, `.asf`, `.flv`, `.f4v`, `.ts`, `.m2ts`, `.mts`, `.vob`, `.rm`, `.rmvb`) — all direct-referenced for native Emby playback with zero plugin transcoding.

## [1.2.0] - 2026-12-09
### Added
- **Progressive live fragmented MP4 streaming (`ProgressiveFileStream`)**: Uncached CDG+MP3 songs now start streaming within **~1–2 seconds** (as soon as the first fragmented MP4 chunk is written) instead of waiting for the entire song to finish encoding, while promoting the completed MP4 into the shared LRU cache for 8ms replays and full seeking.
- **Direct MP3 Audio Stream-Copy (`-c:a copy`)**: Transcodes **only the CD+G graphics** and muxes the original MP3/M4A/AAC audio directly without re-encoding—preserving bit-exact audio quality, shrinking output size, and cutting encode time/CPU load by ~25–30%. (Only loose WAV/OGG/FLAC tracks fall back to AAC encoding; native karaoke video files continue to stream directly from disk untouched.)
- **Automatic 'Continue Watching' Suppression**: Clears resume position and marks `HideFromResume` on karaoke items (both CDG+MP3 and native karaoke video files) for all users automatically so songs never clutter Emby's home screen **Continue Watching** row (configurable via **Hide Karaoke from 'Continue Watching'**, enabled by default).
- **Visible Plugin Version in Settings**: Displays the exact loaded plugin version right in the Settings title (`Emby Karaoke Settings (v1.2.0.0)`) and as a read-only **Installed Plugin Version** field at the top of the settings page.
- **Automatic Linux `emby-ffmpeg` wrapper detection**: Prefers `/opt/emby-server/bin/emby-ffmpeg` on Linux (which includes native `cdg` demuxer support and Emby's environment paths).
### Changed
- Disabled `PreferHardwareGpuEncoding` by default to prevent NVENC segmentation faults on older NVIDIA drivers (e.g., 470.x).
- Increased default low-priority thread count per encode to `8` and raised the configurable thread cap in Settings to `32` for high-core servers.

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

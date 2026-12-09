# Emby Karaoke Plugin

An official-SDK, `.NET Standard 2.0` **Emby Server** plugin (built against the Emby **4.10** SDK) that adds native karaoke support for **zipped `CDG + MP3` (`.zip`)**, **loose `.cdg + .mp3` pairs**, and **karaoke video files** (`.mp4`, `.mkv`, `.mpg`, `.avi`, etc.) across **all native Emby clients** (Smart TVs, Emby for Windows, Emby Web, iOS, and Android).

## Key Features

- **Zero External FFmpeg Setup (Cross-Platform):** Includes a built-in pure-C# Red Book **CD+G decoder** (`CdgDecoder`) directly inside the ~100 KB `Emby.Karaoke.dll`. If Emby's bundled FFmpeg omits the `cdg` demuxer, the plugin automatically decodes `.cdg` frames itself and pipes standard video frames + MP3 audio directly into Emby's own bundled FFmpeg (including automatic `LD_LIBRARY_PATH` setup on Linux).
- **Ultra-Low Server Load for Multi-User Servers:**
  - Automatically leverages **NVIDIA NVENC (`h264_nvenc`)** when supported by FFmpeg, with seamless fallback to **`libx264` capped at 2 low-priority threads (`BelowNormal`)**.
  - Defaults to exact 2× sharp pixel scaling (`600×432` @ `15 fps`, `-tune stillimage`) + AAC 192k + `-movflags +faststart` (~1–3s per full song, ~4–5 MB).
  - **Shared LRU Disk Cache** (10 GB default ≈ 2,000+ songs at **0% CPU on replays**), **concurrent request deduplication**, and a **max concurrent encode limit** (default 2).
- **Dedicated `Home Videos` Library Isolation:** Indexes your archive into a dedicated **Home Videos** library named **Karaoke** via a lightweight `.strm` + `.nfo` mirror folder—leaving original files untouched and keeping Movies, TV Shows, Music (including Music Artists), and Audiobooks completely clutter-free. Filtering search results by Emby's built-in **Videos** tab isolates karaoke tracks in one click.
- **Targeted Karaoke-Only Refresh:** Sync refreshes only the Karaoke library ID with remote probing, Screen Grabber, and thumbnail/chapter extraction disabled—never triggering a full scan of your other libraries.
- **Naming Convention Parsing:** Parses `DiscID - Artist - Title` (plus 4+ hyphen song titles, `_-_` underscore separators, and `"Last, First"` artist normalization such as `Hollies, The` → `The Hollies`), ignoring `.kmh`, `.db`, `.nfo`, `.jpg`, `.rar`, and `.txt` auxiliary files.
- **Native Video Passthrough:** Karaoke video files (`.mp4`, `.mkv`, `.mpg`, `.avi`, etc.) are referenced directly so Emby handles native Direct Play or Premiere hardware transcoding with zero duplication.

## Build & Test from Source

Requires the .NET SDK (`.NET 8` / `.NET 9` SDK; plugin targets `netstandard2.0`):

```powershell
dotnet build Emby.Karaoke.sln -c Release
dotnet test Emby.Karaoke.sln -c Release --no-build
```

The single drop-in plugin assembly is produced at:

```text
src/Emby.Karaoke/bin/Release/netstandard2.0/Emby.Karaoke.dll
```

## Install & Setup

1. Copy `Emby.Karaoke.dll` into your Emby Server `plugins` folder (Linux: `/var/lib/emby/plugins/`, Windows: `%AppData%\Emby-Server\programdata\plugins\`), ensure `emby:emby` ownership on Linux, and **restart Emby Server**.
2. Open **Emby Dashboard → Plugins → Emby Karaoke**:
   - Set **Karaoke Archive Folder** (start with a small subfolder first to test before indexing a full archive).
   - Leave **FFmpeg Executable Override** blank to use Emby's bundled FFmpeg automatically.
   - Leave **Public / Server Stream Base URL** blank for local LAN testing; set your public Emby HTTPS domain (e.g., `https://emby.yourdomain.com`) before rolling out to remote WAN users.
   - Click **Save**.
3. Open **Dashboard → Scheduled Tasks → Karaoke → Sync Karaoke Library** and click **Play**.
4. In **Dashboard → Libraries → Karaoke**, turn off *Display in Latest Media* (recommended for large archives so new tracks don't flood users' Home Screens).
5. Check plugin status anytime while signed in as Admin at `/emby/Karaoke/Status`.

See [CHANGELOG.md](CHANGELOG.md) for version history.

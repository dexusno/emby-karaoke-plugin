# Emby Karaoke Plugin

An official-SDK, `.NET Standard 2.0` **Emby Server** plugin (tested against the Emby **4.10** SDK) that adds native karaoke support for **zipped `CDG + MP3` (`.zip`)**, **loose `.cdg + .mp3` pairs**, and **karaoke video files** (`.mp4`, `.mkv`, `.mpg`, `.avi`, etc.) across **all native Emby clients** (Smart TVs, Emby for Windows, Emby Web, iOS, and Android).

## How It Works

- **Dedicated `Home Videos` Library Isolation:** Indexes your karaoke archive into a dedicated Emby **Home Videos** library named **Karaoke** via a lightweight `.strm` + `.nfo` mirror folder—leaving your original archive files untouched and keeping Movies, TV Shows, Music (including Music Artists), and Audiobooks completely clutter-free. Using Emby's built-in **Videos** search filter tab narrows search results straight to karaoke tracks.
- **Naming Convention Parsing:** Parses `DiscID - Artist - Title` (plus 4+ hyphen song titles, `_-_` underscore separators, `"Last, First"` artist normalization such as `Hollies, The` → `The Hollies`, and ignores `.kmh`/`.db`/`.nfo`/`.jpg`/`.rar`/`.txt` auxiliary files).
- **Universal Native Playback:**
  - **Zipped & Loose `CDG + MP3`:** Unzipped on demand and transcoded server-side via FFmpeg (`cdg` + `cdgraphics` → crisp nearest-neighbor 720p H.264 + AAC `.mp4` with `+faststart`) into a **shared, size-capped LRU disk cache** with concurrent request deduplication, a configurable max FFmpeg concurrency cap, HMAC-signed stream tokens, and HTTP `206 Partial Content` Range seeking.
  - **Native Karaoke Videos (`.mp4`, `.mkv`, `.mpg`, `.avi`):** Referenced directly in `.strm` files so Emby handles native Direct Play or Emby Premiere hardware transcoding with zero duplication.

## Build from Source

Requires the .NET SDK (`.NET 8` / `.NET 9` SDK; targets `netstandard2.0`):

```powershell
dotnet test
dotnet build src/Emby.Karaoke/Emby.Karaoke.csproj -c Release
```

The compiled single drop-in plugin assembly is produced at:

```text
src/Emby.Karaoke/bin/Release/netstandard2.0/Emby.Karaoke.dll
```

## Install & Local Test Guide (Recommended: Start With a Small Test Folder First)

1. Copy `Emby.Karaoke.dll` into your Emby Server's `plugins` folder (on Windows typically `%AppData%\Emby-Server\programdata\plugins\`, or your Emby `programdata/plugins/` directory) and **restart Emby Server**.
2. Open **Emby Dashboard → Plugins → Emby Karaoke**:
   - Set **Karaoke Archive Folder** first to a small test folder (e.g., `M:\CDG\Special` + `M:\CDG\Video`, or a temp folder with 5–10 `.zip` and video files) before pointing it at your entire 27,000-track archive.
   - Leave **Public / Server Stream Base URL** blank for local LAN testing (it auto-detects your server's LAN URL). When rolling out to remote WAN users, set this to your public Emby HTTPS URL (e.g., `https://emby.yourdomain.com`).
   - Click **Save**.
3. Open **Emby Dashboard → Scheduled Tasks → Karaoke → Sync Karaoke Library** and click **Run**.
   - The plugin scans the archive, generates the mirror `.strm` + `.nfo` files, auto-creates the **Karaoke** (`Home Videos`) library if enabled, and triggers an Emby scan.
4. Recommended Emby library setting for 60–70 users:
   - In **Dashboard → Libraries → Karaoke** (and User Home Screen settings), disable *Display in Latest Media* so newly synced karaoke tracks don't flood users' Home Screens.
5. Verify status anytime as Admin at `/emby/Karaoke/Status` (shows indexed track count, resolved FFmpeg path, and whether the `cdg` demuxer is available).
   - If Emby's bundled `ffmpeg` does not include the `cdg` demuxer, the plugin automatically checks system `PATH` for `ffmpeg`, or you can set **FFmpeg Executable Override** in plugin settings (e.g., `C:\Apps\Ffmpeg\ffmpeg.exe`).

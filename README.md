# Emby Karaoke Plugin

An official-SDK, `.NET Standard 2.0` **Emby Server** plugin (tested on **Emby Server 4.10+**) that adds native karaoke library indexing and playback for **zipped `CDG + MP3` (`.zip`)**, **loose `.cdg + .mp3` pairs**, and **native karaoke video files** across **all native Emby clients** (Smart TVs, Emby for Windows, Emby Web, iOS, Android, Roku, Apple TV) with zero client modifications.

---

## Features

- **Universal Playback Across All Emby Clients:**
  - **Progressive Live Fragmented MP4 Streaming:** Uncached CD+G tracks start playing in **~1–2 seconds** as soon as the first fragment is written while finishing into the shared LRU disk cache for **~8 ms instant replays**.
  - **Visuals-Only Transcoding (`-c:a copy`):** Only the 300×216 CD+G lyric graphics are encoded (`600×432 @ 15 fps` exact 2× sharp pixel scale by default, `BelowNormal` CPU priority); original MP3/M4A/AAC audio is stream-copied directly with zero audio quality loss.
  - **Native Video Passthrough:** All common karaoke video containers (`.mp4`, `.mkv`, `.mpg`, `.mpeg`, `.mpe`, `.m2v`, `.avi`, `.divx`, `.xvid`, `.webm`, `.ogv`, `.mov`, `.m4v`, `.3gp`, `.3g2`, `.wmv`, `.asf`, `.flv`, `.f4v`, `.ts`, `.m2ts`, `.mts`, `.vob`, `.rm`, `.rmvb`) bypass the plugin stream endpoint completely so Emby plays them directly from disk.
  - **Zero External FFmpeg Required:** Uses Emby's own bundled FFmpeg (including automatic Linux `/opt/emby-server/bin/emby-ffmpeg` detection) and ships a built-in pure-C# Red Book **CD+G decoder (`CdgDecoder`)** as an automatic fallback if FFmpeg lacks the `cdg` demuxer.
- **Built for Large Multi-User Servers (27,000+ Tracks / 60–70+ Users):**
  - **8-Thread Parallel Scanning & Mirror Sync:** Fast parallel NAS/NFS/SMB directory traversal and `.strm`/`.nfo` generation with byte-length fast-path comparison.
  - **Dedicated `Home Videos` Library Isolation:** Keeps Movies, TV Shows, Music (including Music Artists), and Audiobooks 100% clutter-free. Filtering global search by **Videos** isolates karaoke tracks in one click.
  - **Automatic "Continue Watching" Suppression:** Automatically clears playback progress and sets `HideFromResume` on karaoke items for all users so half-sung karaoke tracks never clutter the Emby home screen.
  - **Anti-Collapse Naming:** Prefixes mirror `.strm`/`.nfo` files with a unique track ID so Emby's multi-version movie grouping never collapses multiple songs by the same artist into one item.
  - **CD+G Vendor Artwork Cards & Studio Metadata:** Detects the CD+G manufacturer (Sound Choice, Sunfly, Karaoke Version, Zoom, Chartbuster, Legends, Top Hits Monthly, Pop Hits Monthly, DK, Pioneer, Svensk/Norsk, etc.) from your folder structure and DiscID prefix, writes `<studio>` metadata, and links crisp color-coded 16:9 vendor thumbnail cards using zero-byte OS hardlinks (fully customizable with your own brand images).
  - **Universal Language Detection & 1-Click Language Filtering:** Automatically identifies song languages (`English`, `Norwegian`, `Swedish`, `Danish`, `German`, `Spanish`, `French`, `Japanese`, `Korean`, etc.) from folder paths, DiscID prefixes (`NORSK*`, `NORSKMPG*`, `SVENSK*`, `DANSK*`), bracketed tags (`[NO]`, `[SV]`, `[ES]`), and Unicode script/diacritic cues—writing each track's language into both **`<genre>`** and **`<tag>`** so users can browse **Karaoke → Genres → Norwegian** (or filter **Videos → Filter → Genres / Tags**) in one click.
- **Native `••• → Scan Library Files` Hook & True 100% Progress:** Clicking **Scan Library Files** on your Karaoke library automatically runs **Sync Karaoke Library**, and the scheduled task progress bar waits for Emby's `.nfo` metadata & vendor artwork refresh to complete before reaching 100%.

---

## Archive Structure & Naming Conventions

Your original karaoke archive is **never modified** (read-only access is sufficient). All metadata (DiscID, Artist, Song Title, Vendor) is extracted directly from filenames and folder names—no slow audio/video file probing during scans.

### Supported File Formats
1. **Zipped CD+G + Audio:** `.zip` containing one `.cdg` and one companion audio file (`.mp3`, `.m4a`, `.wav`, `.ogg`, `.flac`).
2. **Loose CD+G + Audio Pairs:** Matching `SongName.cdg` + `SongName.mp3` (case-insensitive) in the same directory.
3. **Native Karaoke Videos:** `.mp4`, `.mkv`, `.mpg`, `.mpeg`, `.avi`, `.webm`, `.mov`, `.m4v`, `.wmv`, `.flv`, `.ts`, `.m2ts`, `.vob`, `.ogv`, `.3gp`, etc.
4. Auxiliary files (`.kmh`, `.db`, `.txt`, `.nfo`, `.jpg`, `.rar`, unpaired `.mp3`) are ignored automatically.

### Recommended File Naming Convention
Use standard karaoke `DiscID - Artist - Title` naming (UTF-8 / Scandinavian characters like `ÆØÅ`, `ÄÖÅ` are fully supported):

```text
SC8501-01 - Queen - Bohemian Rhapsody.zip
SF250-04 - Hollies, The - Long Cool Woman In A Black Dress.zip
SFKK51-01_-_Pink_-_Raise_Your_Glass.zip
CCHM - Green Day - Brain Stew - Jaded.zip
SVENSKV1-02 - Gyllene Tider - Leva Livet.avi
NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg
```

- `"Last, First"` artist names (e.g., `Hollies, The`, `Martin, Ricky`) are automatically normalized to `The Hollies`, `Ricky Martin` while preserving band commas (`Earth, Wind & Fire`, `Crosby, Stills, Nash & Young`).
- Underscore separators (`_-_` / `_`) and multi-hyphen song titles are parsed automatically.

### Recommended Standard Folder Structure (Language + Vendor Detection)
The plugin scans recursively to any depth and works with legacy/mixed archives automatically. For clean, universal **Language** and **Vendor** detection across any Emby setup, use this standard hierarchy:

```text
/media/Karaoke/
├── English/
│   ├── Sound Choice/
│   │   └── SC8501/
│   │       └── SC8501-01 - Queen - Bohemian Rhapsody.zip
│   ├── Sunfly/
│   │   └── SF250/
│   │       └── SF250-04 - ABBA - Dancing Queen.zip
│   └── Video/
│       └── VID01-01 - Baby Huey - Hard Times.mkv
├── Norwegian/
│   ├── NORSK01/
│   │   └── NORSK01-01 - Postgirobygget - Idyll.zip
│   └── Video/
│       └── NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg
├── Swedish/
│   ├── SVENSK01/
│   │   └── SVENSK01-11 - Docenterna - Solglasögon.zip
│   └── Video/
│       └── SVENSKV1-02 - Gyllene Tider - Leva Livet.avi
└── Spanish/
    └── ...
```

**How language detection works even on non-standard archives:**
1. **Folder names:** Any folder matching a language name or ISO code (`Norwegian`, `Norsk`, `NORSK01`, `Swedish`, `Svensk`, `Danish`, `Dansk`, `German`, `Deutsch`, `Spanish`, `French`, etc.).
2. **DiscID prefixes:** Prefixes such as `NORSK*`, `NORSKMPG*`, `SVENSK*`, `DANSK*`, `ESP*`, `OPM*`.
3. **Explicit bracket tags:** Tags in filenames like `[NO]`, `[SV]`, `[DA]`, `[DE]`, `[ES]`, `(Norwegian)`.
4. **Unicode script & diacritic cues:** Automatic detection of Cyrillic, Japanese, Korean, Chinese, Greek, and Nordic/European characters (`æ`, `ø`, `ä`, `ö`, `å`, `ñ`, `ß`, `ü`).
5. **Fallback:** Uses the configurable **Default Archive Language** setting (`English` by default; customizable for non-English primary archives).

> Legacy layouts like `Main/<Vendor>/<Disc>/` and `Skandinavisk/NORSK01/` are also supported automatically with no restructuring required.

---

## Installation Guide

### Step 1: Install the Plugin DLL
Download (or build) the single self-contained **`Emby.Karaoke.dll`** and copy it into your Emby Server `plugins` folder:

- **Linux (Debian/Ubuntu/Proxmox):**
  ```bash
  sudo cp Emby.Karaoke.dll /var/lib/emby/plugins/
  sudo chown emby:emby /var/lib/emby/plugins/Emby.Karaoke.dll
  sudo chmod 644 /var/lib/emby/plugins/Emby.Karaoke.dll
  sudo systemctl restart emby-server
  ```
- **Windows:**
  Copy `Emby.Karaoke.dll` into `%AppData%\Emby-Server\programdata\plugins\` (or `C:\ProgramData\Emby-Server\programdata\plugins\`), then restart Emby Server.
- **Docker / Unraid / Synology:**
  Copy `Emby.Karaoke.dll` into `<emby-config-volume>/plugins/`, ensure matching `PUID:PGID` ownership, and restart the container.

### Step 2: Configure the Plugin
Open **Emby Dashboard → Plugins → Emby Karaoke** (verify the loaded version number at the top):

1. **Karaoke Archive Folder:** Point to your karaoke root folder (e.g., `/media/CDG` on Linux or `M:\CDG` on Windows). *Tip: test on a small 50–100 song subfolder first to verify playback before pointing to a 27,000+ track root.*
2. **Mirror Library Folder (Optional):** Leave blank to automatically use `<EmbyPluginData>/Emby.Karaoke/Library`. This lightweight folder holds `.strm`, `.nfo`, and hardlinked vendor artwork files so your original archive stays untouched.
3. **Emby Library Name:** `Karaoke` (default).
4. **Auto-Create 'Home Videos' Library:** Keep **checked** so the plugin creates the Karaoke library with optimal scan settings automatically.
5. **Public / Server Stream Base URL (IMPORTANT for Remote WAN Users):**
   - For **LAN-only** servers, leave blank (auto-detects your server's LAN URL).
   - For **remote WAN / multi-user servers**, enter your public Emby base URL (e.g., `https://emby.yourdomain.com`) **before** scanning your full archive so `.strm` links play seamlessly both inside and outside your network.
6. **Library Folder Layout:**
   - `ByArtist` *(recommended default)* — Emby's **Folders** tab acts as an Artist browser, while **Tags** holds source collections & formats (`Karaoke`, `CDG`, `Karaoke Video`).
   - `PreserveSourceFolders` — Emby's **Folders** tab mirrors your exact disk directory tree.
   - `ByCategoryAndArtist` — Top-level collection folder → Artist folders.
7. **Hide Karaoke from 'Continue Watching':** Keep **checked** (global for all users).
8. **Generate CD+G Vendor Artwork Cards:** Keep **checked** for instant zero-byte-overhead vendor thumbnails (`Sound Choice`, `Sunfly`, `Karaoke Version`, `Zoom`, etc.) and `<studio>` metadata.
9. **Performance / Encoding Settings (Advanced):**
   - **Max Cache Size (MB):** Default `10240` MB (10 GB ≈ 2,000 cached songs at 0% CPU on replay).
   - **Max Concurrent FFmpeg Encodes:** Default `2` (raise to `4` on high-core servers).
   - **Max CPU Threads per Encode:** Default `8` (configurable `1`–`32`; always runs at `BelowNormal` priority).
   - **CDG Video Width / Height / Frame Rate:** Default `600×432 @ 15 fps` (exact 2× crisp nearest-neighbor pixel scale of native 300×216 CD+G). You can raise Frame Rate to `25`–`30` if desired.
   - **Prefer Hardware GPU Encoding (NVENC):** Default **off** (recommended for stability, especially on older NVIDIA 470.x drivers; progressive CPU x264 starts in ~1–2s).
   - **FFmpeg Executable Override:** Leave **blank** to use Emby's bundled FFmpeg automatically.
10. Click **Save**.

### Step 3: Run the Initial Library Sync
1. Open **Dashboard → Scheduled Tasks → Karaoke → Sync Karaoke Library** and click **Play**.
   - Once the Karaoke library exists, you can also simply click **`••• → Scan Library Files`** directly on the Karaoke library card in Emby to trigger an archive sync automatically!
2. Wait for sync to finish (on 27,000+ tracks, plugin sync takes only seconds; Emby's one-time initial database import takes ~1–3 minutes, while future incremental scans take seconds).

---

## Emby Media Library Configuration Checklist

When **Auto-Create 'Home Videos' Library** is enabled, the plugin configures the Karaoke library automatically with these optimal settings. If you create or edit the library manually (**Dashboard → Libraries → Karaoke**), make sure these settings are applied so large archives stay blazingly fast:

| Setting | Recommended Value | Why |
|---|---|---|
| **Content Type** | **Home videos & photos** | Isolates karaoke completely from Movies, TV Shows, Music, Music Artists, and Audiobooks. |
| **Folder Path** | Plugin's Mirror Folder (e.g. `/var/lib/emby/plugins/Emby.Karaoke/Library`) | **Do NOT point the Emby library directly at your raw `/media/CDG` `.zip` archive**—Emby scans the `.strm`/`.nfo` mirror generated by the plugin. |
| **Enable Photos** | **Off** | Prevents Emby from indexing artwork `.png` files as standalone photos. |
| **Real-time monitoring** | **Off** | Avoids inotify watch exhaustion across thousands of folders; sync refreshes the library directly. |
| **Metadata / Image Fetchers (Screen Grabber, etc.)** | **All Off** | Stops Emby from probing `.strm` URLs or running Screen Grabber over 27,000 tracks during scans. Local `.nfo` and vendor `.png` files still load automatically. |
| **Video Preview Thumbnails / Chapter Images** | **Never / Off** | Eliminates redundant FFmpeg extraction during library scans. |
| **Marker Detection (Intro/Credit)** | **Off** | Not applicable to karaoke tracks. |
| **Save artwork / NFO into media folders** | **Off** | Keeps Emby from overwriting plugin-managed `.nfo` files. |
| **User Access (**Dashboard → Users → [User] → Access**)** | Enable **Karaoke** | Grants users access on their existing normal login—no separate Karaoke account needed. |
| **Hide "Latest Karaoke" on Home Screen *(Optional)*** | Per-user: **User Settings → Home Screen → Karaoke** → uncheck *Display in secondary home screen sections* | Optional if you want to hide the "Latest Karaoke" row on a profile. (**Continue Watching** is already hidden globally for all users by the plugin.) |

### How Searching Works for Users
- Users keep their **single normal Emby login**.
- Searching globally from the sidebar and clicking the **Movies**, **TV Shows**, **Music**, or **Audiobooks** tabs returns **zero karaoke clutter**.
- Clicking the **Videos** search filter tab filters directly to karaoke tracks (assuming no other large Home Videos library is enabled).
- Inside the **Karaoke** library: **Videos** lists all songs A–Z (`Artist - Title`), **Folders** browses by **Artist** (`ByArtist` layout), **Genres** gives 1-click language browsing (**Norwegian**, **Swedish**, **Danish**, **English**, etc.), and **Tags** filters by format (`CDG`, `Karaoke Video`), language, and archive collection.

---

## Customizing Vendor Artwork

By default, the plugin generates sleek color-coded 16:9 PNG cards in `<EmbyPluginData>/Emby.Karaoke/Artwork/` (e.g., `/var/lib/emby/plugins/Emby.Karaoke/Artwork/`) and hardlinks them into the mirror library:
- `sound-choice.png`, `sunfly.png`, `sunfly-gold.png`, `karaoke-version.png`, `zoom.png`, `chartbuster.png`, `legends.png`, `top-hits-monthly.png`, `pop-hits-monthly.png`, `svensk-karaoke.png`, `norsk-karaoke.png`, `karaoke-video.png`, `artist-folder.png`, etc.
- **To use your own custom logo/banner for any vendor:** Simply replace `<vendor-key>.png` (or place `<vendor-key>.jpg`) in the `Artwork/` folder and re-run **Sync Karaoke Library**—the plugin never overwrites existing files in `Artwork/`.

---

## Diagnostics & Troubleshooting

- **Status Endpoint (Admin-only):** Visit `http://<emby-server>:8096/emby/Karaoke/Status` while signed in as an Emby Administrator to view indexed track counts, resolved FFmpeg path, CD+G decode mode (`ffmpeg-native` vs `builtin-csharp-decoder`), and transcode execution count.
- **Remote playback fails over WAN:** Make sure **Public / Server Stream Base URL** is set to your external Emby HTTPS URL (e.g., `https://emby.yourdomain.com`) and re-run **Sync Karaoke Library** so `.strm` files use the public URL instead of the server's LAN IP.
- **Logs & Error Recovery:** During sync, any unreadable/malformed file is isolated, skipped gracefully without aborting the rest of your library, and logged with a `[Karaoke]` warning in Emby's server log (`/var/lib/emby/logs/embyserver.txt`) showing the exact file path and reason so you can fix it and re-scan.
- **Standalone Archive Health Verification (Outside Emby):** Because Emby scans skip deep `.zip` decompression and `ffprobe` checks for maximum speed, run the included standalone verifier anytime to audit all `.zip` archives, loose `.cdg` pairs, and video files in parallel:
  ```bash
  python3 scripts/verify_karaoke_archive.py /media/CDG --workers 16 --report /tmp/karaoke_audit.csv
  # Add --deep-crc for full decompression CRC verification of every zip archive:
  python3 scripts/verify_karaoke_archive.py /media/CDG --workers 16 --deep-crc --report /tmp/karaoke_audit.csv
  ```

---

## Build & Test from Source

Requires the .NET SDK (`.NET 8` / `.NET 9` SDK; plugin assembly targets `netstandard2.0`):

```powershell
dotnet build Emby.Karaoke.sln -c Release
dotnet test Emby.Karaoke.sln -c Release --no-build
```

The single drop-in plugin DLL is compiled to:

```text
src/Emby.Karaoke/bin/Release/netstandard2.0/Emby.Karaoke.dll
```

See [CHANGELOG.md](CHANGELOG.md) for the full release history.

# Emby Karaoke Plugin

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

An official-SDK, `.NET Standard 2.0` **Emby Server** plugin (built and verified on **Emby Server 4.10+**) that brings native karaoke library indexing and playback for **zipped `CD+G + MP3` (`.zip`)**, **loose `.cdg + .mp3` pairs**, and **native karaoke video files** to **every Emby client** (Smart TVs, Emby Web, Windows, macOS, iOS, Android, Roku, Apple TV, Shield) — with zero client modifications and zero clutter in Movies, TV Shows, Music, or Audiobooks.

> **Enjoying Emby Karaoke?** This plugin is completely free and open source. If it brings some fun karaoke nights to your home and you'd like to support me with a small donation, please buy me a coffee!
>
> <a href="https://ko-fi.com/dexusno88316" target="_blank"><img height="42" src="https://storage.ko-fi.com/cdn/kofi2.png?v=3" alt="Buy Me a Coffee at ko-fi.com" /></a>

![Emby Karaoke Library Preview](docs/karaoke-library-preview.png)

---

## Quick Start (Minimum Setup — 5 Minutes)

Just want to get karaoke playing fast without reading the architecture deep dive? Follow these 4 steps — the plugin's defaults handle everything else automatically.

> **Safe with Existing Libraries (Including Existing Home Videos!):**
> Emby Karaoke creates and manages its own dedicated **`Home videos & photos`** library (default name: **`Karaoke`**) pointed strictly at its internal mirror folder.
> - **Already have a Home Videos / Home Movies library?** **Installing this plugin will NOT touch, merge, or break it.** Emby natively supports multiple separate `Home videos & photos` libraries side by side — your existing Home Videos library stays 100% separate and untouched, alongside your Movies, TV Shows, Music, and Audiobooks. *(The only place multiple Home Videos libraries appear together is if you click the **Videos** tab in Emby's global Search bar; inside each library they remain completely isolated.)*
> - **Your original karaoke files are never modified** — they can even be mounted read-only.

### Step 1 — Install the Plugin & Restart Emby
Copy the single **`Emby.Karaoke.dll`** file into your Emby Server `plugins/` folder and restart Emby:
- **Linux (Debian / Ubuntu / Proxmox):** `/var/lib/emby/plugins/Emby.Karaoke.dll` *(owned by `emby:emby`, mode `644`)* → `sudo systemctl restart emby-server`
- **Windows:** `%AppData%\Emby-Server\programdata\plugins\Emby.Karaoke.dll` *(or `C:\ProgramData\Emby-Server\programdata\plugins\`)* → restart Emby Server
- **Docker / Unraid / Synology:** `<emby-config-volume>/plugins/Emby.Karaoke.dll` → restart container

### Step 2 — Point the Plugin at Your Karaoke Folder
1. Open **Emby Dashboard → Plugins → Emby Karaoke**.
2. Set **Karaoke Archive Folder** to the root folder holding your `.zip` CD+G tracks, `.cdg+.mp3` pairs, and/or karaoke video files (e.g., `/media/CDG` or `M:\CDG`).
3. *(Only if remote WAN users play outside your home network)* Set **Public / Server Stream Base URL** to your external Emby URL (e.g., `https://emby.yourdomain.com`). Leave blank for LAN-only use.
4. Leave all other settings at their defaults and click **Save**.

### Step 3 — Run the Initial Library Sync
1. Go to **Emby Dashboard → Scheduled Tasks → Karaoke → Sync Karaoke Library** and click **Play**.
2. Wait until the progress bar reaches **100%** — the plugin automatically creates the optimized **Karaoke** (`Home videos & photos`) library, builds the lightweight mirror, generates 16:9 vendor artwork cards, and finishes all metadata imports before completing.

### Step 4 — Enable User Access & Sing!
Go to **Emby Dashboard → Users → [User] → Access**, enable **Karaoke** (or *Enable access to all libraries*), and open **Karaoke** on any TV, phone, tablet, or browser. To add new songs later, simply click **`••• → Scan Library Files`** on the Karaoke library card!

### What Your Source Folder Can Look Like
Flat folders and existing legacy collections work out of the box (using DiscID prefixes), or organize by `<Language>/<Vendor>/<Disc>/` for automatic language and vendor badges:

```text
/media/CDG/
├── Sound Choice/SC8501/SC8501-01 - Queen - Bohemian Rhapsody.zip
├── Sunfly/SF304/SF304-02 - Adele - Rolling In The Deep.zip
├── Norwegian/NORSK01/NORSK01-01 - Postgirobygget - Idyll.zip
└── Swedish/Video/SVENSKV1-02 - Gyllene Tider - Sommartider.mp4
```

---

## Table of Contents

1. [Quick Start (Minimum Setup — 5 Minutes)](#quick-start-minimum-setup--5-minutes)
2. [How It Works (Architecture Overview)](#how-it-works-architecture-overview)
3. [Key Features](#key-features)
4. [Supported Formats, Naming & Folder Conventions](#supported-formats-naming--folder-conventions)
5. [Automatic Language & CD+G Vendor Detection](#automatic-language--cdg-vendor-detection)
6. [Detailed Installation & Setup Guide](#step-by-step-installation--setup-guide)
7. [Complete Plugin Settings Reference (Every Option Explained)](#complete-plugin-settings-reference-every-option-explained)
8. [Emby Library Configuration Checklist](#emby-library-configuration-checklist)
9. [Browsing, Searching & Filtering Karaoke in Emby](#browsing-searching--filtering-karaoke-in-emby)
10. [Customizing Vendor Artwork & `vendors.json`](#customizing-vendor-artwork--vendorsjson)
11. [Diagnostics, Archive Verification & Troubleshooting](#diagnostics-archive-verification--troubleshooting)
12. [Building & Testing from Source](#building--testing-from-source)

---

## How It Works (Architecture Overview)

Emby Server natively plays video containers (`.mp4`, `.mkv`, `.mpg`, `.avi`, etc.) across all clients, but **Emby cannot natively index or play CD+G karaoke graphics (`.cdg` inside `.zip` archives or loose `.cdg + .mp3` pairs)**. Emby Karaoke bridges that gap cleanly without modifying your original files or requiring custom client apps:

```text
┌───────────────────────────────────────────────────────────────────────────┐
│  Your Original Karaoke Archive (READ-ONLY — never modified)               │
│  e.g. /media/CDG  or  M:\CDG   (.zip CD+G, loose .cdg+.mp3, .mp4/.avi/...)│
└───────────────────────────────────┬───────────────────────────────────────┘
                                    │ 1. 8-Thread Parallel Zero-I/O Scanner
                                    │    (Parses Artist, Title, DiscID,
                                    │     Vendor, Language from path/filename)
                                    ▼
┌───────────────────────────────────────────────────────────────────────────┐
│  Lightweight Emby Mirror Folder (e.g. /var/lib/emby/plugins/Emby.Karaoke) │
│  ├── karaoke-index.json          (Fast TrackID -> SourcePath lookup)      │
│  ├── Artwork/<vendor>.png        (480x270 PNG cards, generated once)      │
│  └── Library/<Artist>/                                                    │
│      ├── folder.png              (Hardlinked artist folder card)          │
│      ├── k<id>_Artist - Title [DiscID].strm  (URL for CD+G / path for vid)│
│      ├── k<id>_Artist - Title [DiscID].nfo   (Title, Genres, Tags, Studio)│
│      └── k<id>_Artist - Title [DiscID].png   (0-byte OS hardlink to card) │
└──────────────────┬───────────────────────────────────┬────────────────────┘
                   │ 2. Dedicated Emby "Home Videos"   │ 3. User clicks Play
                   │    Library + Direct DB Metadata   │
                   ▼                                   ▼
       ┌────────────────────────┐      ┌─────────────────────────────────────┐
       │ Emby Clients           │      │ Playback Routing                    │
       │ (TV / Web / Phone)     │      │                                     │
       │                        │      │ • Native Video (.mp4/.mkv/.avi/.mpg)│
       │ • Clean A-Z Song List  │      │   .strm -> direct file path on disk │
       │ • Folders = Artists    │      │   (ZERO plugin transcoding!)        │
       │ • Genres = Languages   │      │                                     │
       │ • Vendor Badges        │      │ • CD+G + MP3 (.zip or loose pair)   │
       │ • Hidden from Continue │      │   .strm -> HMAC-signed local/public │
       │   Watching globally    │      │   /emby/Karaoke/Stream/<id>.mp4     │
       └────────────────────────┘      │   -> Progressive live fMP4 stream   │
                                       │      starts in ~1–2s, encodes ONLY  │
                                       │      CD+G visuals + copies original │
                                       │      MP3 audio (-c:a copy), saves   │
                                       │      to shared LRU cache (~8ms next │
                                       │      play!)                         │
                                       └─────────────────────────────────────┘
```

### Step-by-Step Lifecycle Inside Emby
1. **Archive Scanning (Zero Media Probing):** During **Sync Karaoke Library**, up to 8 parallel workers scan your configured archive folder. Every piece of metadata — **Artist**, **Song Title**, **DiscID**, **CD+G Vendor/Studio**, and **Language** — is extracted directly from directory names and filenames without opening audio files or running `ffprobe`. A 28,000-track NAS archive scans in ~4 seconds over 10 GbE NFS.
2. **Mirror Synchronization & Anti-Collapse Naming:** For every track, the plugin maintains three tiny files inside its lightweight Mirror Library folder:
   - **`.strm`:** For **native karaoke videos**, contains the direct filesystem path so Emby plays/streams the original file straight from disk with zero plugin overhead. For **CD+G tracks**, contains an HMAC-SHA256-signed URL pointing to the plugin's built-in HTTP streaming endpoint (`/emby/Karaoke/Stream/{trackId}.mp4?token=...`).
   - **`.nfo`:** Provides clean UTF-8 `<title>` (`Artist - Title`), `<sorttitle>`, `<studio>` (CD+G vendor), `<genre>` (`Karaoke` + detected language), `<tag>` (`Karaoke`, `CDG`/`Karaoke Video`, language, collection), `<plot>`, `<tagline>`, and `<lockdata>false</lockdata>`.
   - **`.png`:** Zero-byte OS hardlink pointing to the shared 16:9 vendor artwork card generated once in `<PluginData>/Artwork/`.
   - Every mirror filename starts with a unique 8-character track prefix (`k<8hex>_`) so Emby's built-in Multi-Version Movie grouping rule never collapses multiple songs by the same artist into one merged entry, while Emby displays the clean `Artist - Title` from the `.nfo`.
3. **Dedicated `Home Videos` Library + Direct DB Reconciliation:** Emby indexes the mirror folder as a dedicated **Home Videos** library (`Karaoke`), completely isolated from Movies, TV Shows, Music, Music Artists, and Audiobooks. After mirror discovery, the plugin reconciles metadata directly in Emby's database in batches of 500 so language genres, tags, vendor studios, and settings updates apply immediately without wiping the library.
4. **Progressive Live CD+G Playback & Shared LRU Cache:**
   - When any user plays a **cached** CD+G track, the plugin serves the finished MP4 straight from disk with HTTP Range seeking (~8 ms response, 0% CPU).
   - When a user plays an **uncached** CD+G track, the plugin extracts `.cdg` + audio to a temporary working folder and spawns a single **low-priority (`BelowNormal`)** FFmpeg job that **only encodes the 300×216 CD+G lyric graphics** (`600×432 @ 15 fps` exact 2× sharp pixel scale by default) while **stream-copying the original MP3/M4A/AAC audio untouched (`-c:a copy`)**.
   - Using fragmented MP4 (`-movflags frag_keyframe+empty_moov+default_base_moof`) and `ProgressiveFileStream`, playback starts on the client in **~1–2 seconds** while encoding finishes in the background (typically 3–5 seconds total for a full song). If two users request the same uncached song simultaneously, they share one single encode job.
   - Completed MP4s are promoted into the shared **LRU (Least Recently Used) disk cache**, automatically evicting the oldest-used tracks whenever the configured MB limit is reached.
   - If FFmpeg on your host does not include the native `cdg` demuxer, the plugin automatically engages its built-in **pure-C# Red Book CD+G decoder (`CdgDecoder`)** and pipes raw RGB24 frames to Emby's bundled FFmpeg — no external FFmpeg installation needed.
5. **Global "Continue Watching" Suppression:** A server-side hook on `IUserDataManager.UserDataSaved` automatically resets `PlaybackPositionTicks = 0` and sets `HideFromResume = true` for all karaoke items (both CD+G and native videos) across every user account so partially sung songs never clutter anyone's Emby home screen.

---

## Key Features

- **Plays on All Native Emby Clients:** Smart TVs, Web, Windows, iOS, Android, Roku, Apple TV — single normal user login, zero client modifications.
- **Instant-Feel Progressive Streaming + LRU Cache:** ~1–2 second start on first play, ~8 ms instant start on replay, `-c:a copy` bit-exact MP3 audio passthrough, `BelowNormal` CPU priority so Movies/TV streaming never stutters.
- **Native Karaoke Video Passthrough:** 25+ video formats play straight from disk via Emby's native engine.
- **Zero-Dependency Bundled FFmpeg + Built-in Pure-C# CD+G Decoder:** Works out of the box on Linux, Windows, Docker, Unraid, and NAS servers.
- **Scales Effortlessly to 28,000+ Tracks & 70+ Users:** 8-thread parallel scanner, 8-thread parallel mirror sync, fault-tolerant per-file error isolation, and direct batched Emby DB metadata sync.
- **160+ Built-in Global CD+G Vendor Prefixes + Dynamic PNG Cards:** Automatic manufacturer recognition, zero-byte hardlinked 16:9 vendor thumbnails, custom `vendors.json` prefix mapping, and custom `.png`/`.jpg` logo override support.
- **Universal Automatic Language Detection:** Detects 20+ languages and writes them to both **Genres** and **Tags** for 1-click language browsing on any client.
- **Native `••• → Scan Library Files` Integration:** Clicking **Scan Library Files** on the Karaoke library card automatically triggers **Sync Karaoke Library**, with a true end-to-end progress bar that waits until all Emby metadata and artwork are ready before hitting 100%.

---

## Supported Formats, Naming & Folder Conventions

Your original karaoke archive is **never altered** (mount it read-only if desired).

### Supported Media Formats
| Category | Supported Extensions | How Emby Plays It |
|---|---|---|
| **Zipped CD+G + Audio** | `.zip` containing one `.cdg` + one audio file (`.mp3`, `.m4a`, `.wav`, `.ogg`, `.flac`) | Progressive live fMP4 via plugin stream endpoint + LRU cache (`-c:a copy` for MP3/M4A/AAC) |
| **Loose CD+G + Audio Pairs** | Matching `TrackName.cdg` + `TrackName.mp3` (or `.m4a`/`.wav`/`.ogg`/`.flac`, case-insensitive) in the same folder | Progressive live fMP4 via plugin stream endpoint + LRU cache |
| **Native Karaoke Videos** | `.mp4`, `.mkv`, `.mpg`, `.mpeg`, `.mpe`, `.m2v`, `.avi`, `.divx`, `.xvid`, `.webm`, `.ogv`, `.mov`, `.m4v`, `.3gp`, `.3g2`, `.wmv`, `.asf`, `.flv`, `.f4v`, `.ts`, `.m2ts`, `.mts`, `.vob`, `.rm`, `.rmvb` | Direct filesystem path in `.strm` (bypasses plugin transcoding completely) |
| **Auxiliary / Ignored Files** | `.kmh`, `.nfo`, `.jpg`, `.png`, `.txt`, `.db`, `.rar`, unpaired `.mp3`, etc. | Automatically ignored without warnings |

### Recommended File Naming Convention
Standard karaoke `DiscID - Artist - Title` naming works best (full UTF-8 including Scandinavian `ÆØÅ`/`ÄÖÅ` and international scripts supported):

```text
SC8501-01 - Queen - Bohemian Rhapsody.zip
SF250-04 - Hollies, The - Long Cool Woman In A Black Dress.zip
SFKK51-01_-_Pink_-_Raise_Your_Glass.zip
CCHM - Green Day - Brain Stew - Jaded.zip
SVENSKV1-02 - Gyllene Tider - Leva Livet.avi
NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg
STTW042-03 - Coldplay - Yellow.zip
```

- `"Last, First"` artist names (`Hollies, The`, `Martin, Ricky`) automatically normalize to `The Hollies`, `Ricky Martin` while preserving genuine comma band names (`Earth, Wind & Fire`, `Crosby, Stills, Nash & Young`).
- Underscore delimiters (`_-_` / `_`) and multi-hyphen song titles are parsed cleanly.
- 2-segment files (`Artist - Title.zip`) without a DiscID are also supported.

### Recommended Universal Folder Hierarchy
The plugin scans recursively to any depth and handles messy or legacy collections automatically. For the cleanest automatic **Language** and **Vendor** detection on any new archive, use `<Language>/<Vendor>/<Disc>/`:

```text
/media/Karaoke/
├── English/
│   ├── Sound Choice/
│   │   └── SC8501/
│   │       └── SC8501-01 - Queen - Bohemian Rhapsody.zip
│   ├── Sunfly/
│   │   └── SF250/
│   │       └── SF250-04 - ABBA - Dancing Queen.zip
│   ├── My Custom Indie Brand/          <-- Auto-generates a branded PNG card & <studio>!
│   │   └── MCB01-01 - Artist - Song.zip
│   └── Video/
│       └── VID01-01 - Baby Huey - Hard Times.mkv
├── Norwegian/
│   ├── NORSK01/
│   │   └── NORSK01-01 - Postgirobygget - Idyll.zip
│   └── Video/
│       └── NORSKMPG-01 - Bjørn Eidsvåg - Skyfri Himmel.mpg
├── Swedish/
│   └── SVENSK01/
│       └── SVENSK01-11 - Docenterna - Solglasögon.zip
└── Spanish/
    └── ...
```

> **Also supported automatically:** Root-level `<Vendor>/<Disc>/` (without a language wrapper), legacy `Main/<Vendor>/<Disc>/`, `Skandinavisk/NORSK01/`, and completely flat folders (using DiscID prefixes).

---

## Automatic Language & CD+G Vendor Detection

All detection runs purely on paths and filenames during scanning (**zero audio/ID3 reading or zip extraction**).

### How Languages Are Detected (Priority Order)
1. **Folder names:** Any folder segment matching a language name, alias, or ISO code (`Norwegian`, `Norsk`, `NORSK01`, `Swedish`, `Svensk`, `Danish`, `Dansk`, `Finnish`, `Suomi`, `German`, `Deutsch`, `Spanish`, `Español`, `French`, `Français`, `Italian`, `Dutch`, `Portuguese`, `Polish`, `Russian`, `Japanese`, `Korean`, `Chinese`, `Tagalog`, `OPM`, `Greek`, `Turkish`, etc.).
2. **DiscID language prefixes:** `NORSK*`, `NORSKMPG*`, `SVENSK*`, `SVENSKV*`, `DANSK*`, `SUOMI*`, `DEUTSCH*`, `ESP*`, `OPM*`.
3. **Explicit bracketed tags in filenames:** e.g. `[NO]`, `[SV]`, `[DA]`, `[DE]`, `(French)`, `(Spanish)`.
4. **Song-title script & diacritic/word cues:** Unambiguous Unicode scripts (Japanese, Korean, Chinese, Cyrillic, Greek) and diacritic/distinct-word cues on the **song title only** — artist names are intentionally ignored so artists with stylistic diacritics or umlauts singing in English (e.g. `MØ`, `Blue Öyster Cult`, `Mötley Crüe`, `Motörhead`, `Björk`) are never misclassified.
5. **Fallback:** Uses your **Default Archive Language** setting (`English` by default).

### How CD+G Vendors & Artwork Cards Are Resolved (Priority Order)
1. **Optional `vendors.json` override** (highest priority — your own custom DiscID prefix or folder rules).
2. **Built-in folder aliases (114 brand folder names)** anywhere in the track's path.
3. **Built-in worldwide DiscID prefix catalog (164 prefixes across 60+ brands):**

| Brand / Manufacturer | Built-in DiscID Prefixes |
|---|---|
| **Sound Choice** | `SC`, `SCG`, `SCD`, `SCC`, `SCB`, `SCP`, `SCS` |
| **Sunfly Family** | `SF`, `SFD`, `SFY`, `SFH`, `SFP`, `SFS`, `SFW`, `SFC`, `FLO`, `SFKK` *(Kool)*, `SFG`/`GD` *(Gold)*, `SFMW` *(Most Wanted)* |
| **Chartbuster / Digitrax** | `CB`, `CBD`, `CBG`, `CBT`, `CBE` *(Essential)*, `DTX` *(Digitrax)* |
| **Karaoke Version** | `KV`, `KVN` |
| **Zoom Karaoke** | `ZM`, `ZOOM`, `ZMP`, `ZMT`, `ZP`, `ZPA`, `ZMGY`, `ZMVS`, `ZMJB`, `ZMH`, `ZMAS`, `ZMCS` |
| **SBI Karaoke** | `SBI`, `SBIA`, `SBIAA` |
| **Sing To The World** | `STTW`, `STW` |
| **Mr Entertainer** | `ME`, `MRE`, `MRH` |
| **Stingray / The Karaoke Channel** | `SR`, `STR`, `TKC` |
| **Sing King** | `SK`, `SKG` |
| **KaraFun** | `KFN`, `KF` |
| **Top Hits Monthly / Pop Hits Monthly / Stellar** | `THM`, `THR`, `THMF`, `THME`, `THMH`, `THP`, `THMP`, `PH`, `PHM`, `PHU`, `PHC`, `PHR`, `STE`, `STL` |
| **Legends / Legends Broadway** | `LG`, `LEG`, `LGB` |
| **DK Karaoke (Daiichi Kosho)** | `DK`, `DKK`, `DKG` |
| **Pocket Songs** | `PS`, `PK`, `PB`, `HSPK`, `JTG`, `JTK` |
| **Party Tyme / Sybersound** | `PT`, `PY`, `PTK`, `SYB` |
| **Sweet Georgia Brown** | `SGB` |
| **Pioneer / JVC** | `PI`, `PIO`, `PCDG`, `PKL`, `JV`, `JVC` |
| **Music Maestro / Mastermix** | `MM`, `MMK`, `MX`, `MMX` |
| **Vocal Star / Star Disk / Star Quest** | `VS`, `VSK`, `SD`, `SDC`, `SDD`, `SQ` |
| **All Hits / All Star Karaoke** | `AH`, `AHT`, `ASK`, `AS` |
| **Priddis / NuTech / Backstage** | `PR`, `PM`, `PRG`, `NT`, `NTK`, `NTEPS`, `NTPPS`, `BS`, `BSK` |
| **Radio Starz / Easy Hits / Easy Karaoke** | `RS`, `RSZ`, `EZ`, `EZH`, `EZSP`, `EK` |
| **Dangerous / Karaoke Bay / Supercore / Stage Stars** | `DG`, `DGP`, `KB`, `KBA`, `SPC`, `SS` |
| **More Classic & Indie Brands** | `CCHM`, `ET` *(Essential Top Ten)*, `TU` *(Top Tunes)*, `TT` *(Tip Top)*, `BL`/`LS` *(Bassline Legends)*, `MH` *(Megahits)*, `MHK` *(Monster Hits)*, `SAV` *(SAV P)*, `SO` *(Standing Ovation)*, `DIS`/`DKS` *(Disney)*, `NS`/`NSP` *(NorthStar)*, `HT`/`HV` *(Hit Trax)*, `CK`/`CKC` *(Classic Karaoke)*, `SM`/`SMG` *(Singing Machine)*, `RK` *(Red Karaoke)*, `AMS` *(Ameri-Sing)*, `BSP` *(Bright Spark)*, `DRD` *(Druid Tracks)*, plus folder support for `Lucky Voice`, `Pro Hits`, `Pro Trax`, `Proburn`, `Retro Classics`, `Rising Star`, `Select-A-Track`, `TriceraSoft` |
| **Scandinavian & International** | `NORSK`, `NORSKMPG`, `SVENSK`, `SVENSKV`, `DANSK`, `SUOMI`, `FINKAR`, `MELPLAY`, `DEUTSCH`, `ESP`, `LATIN`, `OPM`, `PINOY` |

4. **Dynamic Unknown-Vendor Auto-Generation:** If your archive contains a vendor not in the table above inside `<Vendor>/<Disc>/`, `<Language>/<Vendor>/<Disc>/`, or `Main/<Vendor>/<Disc>/`, the plugin automatically uses that folder's name, assigns a consistent color theme via stable hash, dynamically renders a 16:9 PNG card with that brand name, and sets `<studio>` — no configuration required!
5. **Clean Generic Fallback:** Unrecognized flat files cleanly receive a **`CD+G Karaoke`** or **`Karaoke Video`** card.

---

## Step-by-Step Installation & Setup Guide

### Step 1: Copy `Emby.Karaoke.dll` into Emby's Plugins Folder
Download (or build) the single self-contained **`Emby.Karaoke.dll`** and install it for your OS:

- **Linux (Debian / Ubuntu / Proxmox):**
  ```bash
  sudo cp Emby.Karaoke.dll /var/lib/emby/plugins/
  sudo chown emby:emby /var/lib/emby/plugins/Emby.Karaoke.dll
  sudo chmod 644 /var/lib/emby/plugins/Emby.Karaoke.dll
  sudo systemctl restart emby-server
  ```
- **Windows:**
  Copy `Emby.Karaoke.dll` into `%AppData%\Emby-Server\programdata\plugins\` (or `C:\ProgramData\Emby-Server\programdata\plugins\`), then restart Emby Server.
- **Docker / Unraid / Synology:**
  Copy `Emby.Karaoke.dll` into `<emby-config-volume>/plugins/`, verify ownership matches `PUID:PGID`, and restart the container.

### Step 2: Configure Plugin Settings
1. Open **Emby Dashboard → Plugins → Emby Karaoke** (confirm the loaded version at the top of the settings page).
2. Set **Karaoke Archive Folder** to the root of your karaoke collection (e.g., `/media/CDG` or `M:\CDG`).
   > *Tip for first-time setup:* Start with a small 50–100 song subfolder first to verify playback and client sync in seconds, then change **Karaoke Archive Folder** to your full 25,000+ track root and re-sync.
3. **Important for Remote WAN Users:** If users stream from outside your LAN (e.g., over HTTPS/reverse proxy), fill in **Public / Server Stream Base URL** (for example `https://emby.yourdomain.com`) **before** syncing your full archive so generated `.strm` links work everywhere. Leave blank for LAN-only servers.
4. Review the defaults (recommended for almost all servers: `ByArtist` layout, `Auto-Create 'Home Videos' Library` ON, `Hide Karaoke from 'Continue Watching'` ON, `Generate CD+G Vendor Artwork Cards` ON) and click **Save**.

### Step 3: Run Your First Library Sync
1. Open **Emby Dashboard → Scheduled Tasks → Karaoke → Sync Karaoke Library** and click **Play**.
2. The task scans your archive, generates the mirror and vendor cards, auto-creates the optimized **Karaoke** Home Videos library (if it doesn't exist yet), and waits until Emby finishes importing all titles, vendor cards, genres, and tags before reaching **100%**.
3. On subsequent updates whenever you add/remove songs in your archive, you can either run **Sync Karaoke Library** again, wait for the daily 04:00 schedule, or simply click **`••• → Scan Library Files`** right on the **Karaoke** library card in Emby (the plugin intercepts it and syncs your archive automatically!).

### Step 4: Grant User Access
Open **Dashboard → Users → [User] → Access** and enable the **Karaoke** library for each user (or select *Enable access to all libraries*). Every user keeps their single normal Emby login.

---

## Complete Plugin Settings Reference (Every Option Explained)

Every option in **Dashboard → Plugins → Emby Karaoke**, in the exact order shown in Emby:

### General & Library Settings
| Setting | Default | Description & When to Change It |
|---|---|---|
| **Installed Plugin Version** | *(Read-only)* | Displays the exact assembly version currently loaded by Emby Server (e.g., `v1.2.8.0`) so you can verify upgrades after a restart. |
| **Karaoke Archive Folder** | *(Empty — required)* | Root directory containing your original karaoke files (`.zip`, `.cdg+.mp3`, videos). Scanned recursively; original files are never modified. |
| **Mirror Library Folder (Optional)** | *(Empty → `<PluginData>/Library`)* | Lightweight directory where `.strm`, `.nfo`, and hardlinked `.png` files are written for Emby to scan. Leave blank unless you want the mirror on a different local SSD/volume (keep it on fast local storage, not a slow SMB/NFS share). |
| **Emby Library Name** | `Karaoke` | Display name of the Emby **Home Videos** library auto-created and managed by the plugin. |
| **Auto-Create 'Home Videos' Library** | `On` | Automatically creates the Karaoke Home Videos library pointed at your Mirror Library Folder with all slow scrapers/screen-grabbers disabled. Turn off only if you prefer creating the library manually. |
| **Public / Server Stream Base URL (Optional)** | *(Empty → auto LAN URL)* | Base URL written into CD+G `.strm` links (e.g., `https://emby.yourdomain.com`). **Required if remote WAN users play CD+G tracks** behind a reverse proxy or port forward. Leave blank to auto-detect your server's LAN IP/port. *(Changing this requires re-running Sync Karaoke Library.)* |
| **Library Folder Layout** | `ByArtist` | Controls how Emby's **Folders** view inside the Karaoke library is organized:<br>• **`ByArtist`** *(recommended)*: One folder per artist (`Folders` = Artist browser; `Tags` = collections/formats).<br>• **`ByCategoryAndArtist`**: Top-level collection folder → Artist folders.<br>• **`PreserveSourceFolders`**: Mirrors your exact physical archive folder tree. |

### Metadata, Naming, Language & Artwork Settings
| Setting | Default | Description & When to Change It |
|---|---|---|
| **Filename Naming Convention** | `AutoDetect` | Defines how artist, title, and DiscID are parsed from filenames:<br>• **`AutoDetect`** *(recommended)*: Automatically handles `DiscID - Artist - Title`, `Artist - Title`, `Artist - Title - DiscID`, `Artist - Title [DiscID]`/`(DiscID)`, and `_-_`.<br>• **Built-in presets:** `DiscArtistTitle`, `ArtistTitleDisc`, `ArtistTitle`, `TitleArtist`, `TitleArtistDisc`, `DiscTitleArtist`, `ArtistTitleBracketDisc`, `FolderArtistTitle` (`Artist/Title.zip`).<br>• **`CustomTemplate`**: Uses your custom token pattern below. |
| **Custom Naming Pattern (for CustomTemplate)** | *(Empty)* | Token template used when **Filename Naming Convention** is `CustomTemplate`. Supported tokens: `{Artist}`, `{Title}`, `{DiscId}`, `{Track}`, `{Ignore}`, `{Folder}`. Examples: `{Artist} - {Title} ({DiscId})`, `{DiscId}_{Artist}_{Title}`, `{Track}. {Artist} - {Title}`, `{Title} by {Artist}`, `{Artist}/{Title}`. |
| **Replace Underscores with Spaces in Artist & Title** | `Off` | Converts `_` into spaces inside parsed Artist and Title fields while keeping DiscIDs intact (helpful for archives like `The_Beatles - Hey_Jude.zip`). |
| **Fallback to Auto-Detect on Unmatched Filenames** *(Advanced)* | `On` | If an individual file doesn't match your chosen preset or custom template, falls back to `AutoDetect` instead of labeling it `Unknown Artist`. |
| **Normalize 'Last, First' Artist Names** | `On` | Converts inverted names like `Hollies, The` → `The Hollies` and `Martin, Ricky` → `Ricky Martin` while preserving comma band names (`Earth, Wind & Fire`, `Crosby, Stills, Nash & Young`). |
| **Append '[Karaoke]' to Track Titles** | `Off` | Appends ` [Karaoke]` to every song's `<title>` so karaoke tracks stand out unmistakably even in unfiltered global Top Results. Turn on if you want explicit text badges in search results. |
| **Default Archive Language** | `English` | Fallback language written to `<genre>` and `<tag>` when a track's folder, DiscID prefix, bracket tag, or song title doesn't specify another language. Change to your archive's primary language (e.g., `German`, `Spanish`, `Norwegian`), or leave blank to omit fallback language tags. |
| **Hide Karaoke from 'Continue Watching'** | `On` | Globally clears playback progress and sets `HideFromResume = true` whenever any user plays a karaoke track (both CD+G and video) so karaoke never clutters the home screen **Continue Watching** row. |
| **Generate CD+G Vendor Artwork Cards** | `On` | Renders crisp 16:9 color-coded vendor PNG cards once per unique manufacturer into `<PluginData>/Artwork/` and hardlinks them to every matching track (plus `artist-folder.png` for artist folders) with zero duplicate disk overhead. Also writes `<studio>` metadata. |
| **Index Karaoke Artists as Emby 'People' *(Advanced)*** | `Off` | Writes each track's artist as an `<actor>` entry so artists appear in Emby's global People search. Keep **Off** if you want Movie/TV People search completely free of karaoke singers. |

### Archive Scanning & Format Filters
| Setting | Default | Description & When to Change It |
|---|---|---|
| **Include Zipped CDG+MP3 (.zip)** | `On` | Indexes `.zip` karaoke archives containing `.cdg` + audio. |
| **Include Loose CDG+MP3 Pairs (.cdg)** | `On` | Indexes loose `.cdg` files paired with a matching `.mp3`/`.m4a`/`.wav`/`.ogg`/`.flac` in the same folder. |
| **Include Karaoke Video Files** | `On` | Indexes native karaoke video files (`.mp4`, `.mkv`, `.mpg`, `.avi`, `.webm`, `.mov`, etc.) for direct Emby playback with zero plugin transcoding. |
| **Validate Zip Contents During Scan *(Advanced)*** | `Off` | Opens every `.zip` archive during library sync to verify it actually contains both a `.cdg` and audio entry. **Keep Off for fast scans** over NAS/SMB/NFS shares — use the standalone `scripts/verify_karaoke_archive.py` tool for periodic archive health audits instead. |

### Transcoding, Caching & Performance Settings
| Setting | Default | Description & When to Change It |
|---|---|---|
| **Transcode Cache Folder (Optional) *(Advanced)*** | *(Empty → `<EmbyCache>/karaoke-transcode`)* | Shared LRU cache folder storing completed CD+G MP4 encodes so replays start in ~8 ms at 0% CPU. Point to a fast local SSD/NVMe directory if desired. |
| **Max Cache Size (MB)** | `10240` *(10 GB; range `256`–`512000`)* | Maximum disk space allowed for cached CD+G MP4 videos before the least-recently-used songs are evicted automatically. `10 GB` caches ~2,000 songs. |
| **Max Concurrent FFmpeg Encodes** | `2` *(range `1`–`16`)* | Caps simultaneous on-demand CD+G transcodes across all users to protect server CPU. Increase to `3`–`4` on high-core servers with many simultaneous karaoke users. |
| **Max CPU Threads per Encode *(Advanced)*** | `8` *(range `1`–`32`)* | Limits CPU threads per low-priority (`BelowNormal`) x264 encode so karaoke never lags Movies/TV transcoding. `4`–`8` is ideal for ~1–2s progressive startup. |
| **Prefer Hardware GPU Encoding (NVENC) *(Advanced)*** | `Off` | Tries NVIDIA `h264_nvenc` before CPU `libx264`. Keep **Off** unless you've verified NVENC stability on your driver — older NVIDIA drivers (e.g., 470.x) can segfault on FFmpeg NVENC, whereas CPU x264 at 600×432@15fps already starts in ~1–2s with tiny CPU load. |
| **FFmpeg Executable Override (Optional) *(Advanced)*** | *(Empty → Emby bundled FFmpeg)* | Leave blank to automatically use Emby's bundled FFmpeg (`/opt/emby-server/bin/emby-ffmpeg` on Linux, or Emby's managed encoder path on Windows/Docker). Set only if you explicitly want a custom FFmpeg binary. |
| **CDG Video Width (px) *(Advanced)*** | `600` *(range `300`–`1920`)* | Output width for encoded CD+G graphics. `600` is an exact 2× integer scale of native `300×216` CD+G (razor-sharp lyrics with ~8× less CPU than 720p). |
| **CDG Video Height (px) *(Advanced)*** | `432` *(range `216`–`1080`)* | Output height for encoded CD+G graphics (`432` = exact 2× integer scale of native `300×216` CD+G). |
| **CDG Frame Rate (fps) *(Advanced)*** | `15` *(range `10`–`60`)* | Output frame rate for CD+G video. Native CD+G graphics update slowly, so `15 fps` looks crisp while minimizing CPU and startup time; raise to `25`–`30` if you prefer higher framerate output. |
| **Fallback Audio Bitrate (kbps) *(Advanced)*** | `192` *(range `96`–`320`)* | MP3, M4A, and AAC karaoke tracks are **stream-copied untouched (`-c:a copy`)** with zero re-encoding. This AAC bitrate is used only when converting loose WAV, OGG, or FLAC audio pairs. |
| **x264 Preset *(Advanced)*** | `ultrafast` | FFmpeg x264 speed preset (`ultrafast` recommended for fastest ~1–2s progressive startup; `superfast` or `veryfast` for slightly smaller cached files). |
| **CDG Sync Offset (seconds) *(Advanced)*** | `0.0` | Optional global lyric timing offset passed to FFmpeg `-itsoffset` (positive delays lyrics, negative advances lyrics; e.g., `0.25` or `-0.25`). |

---

## Emby Library Configuration Checklist

When **Auto-Create 'Home Videos' Library** is enabled, the plugin configures all of these automatically. If you create or edit the library manually (**Dashboard → Libraries → Karaoke**), apply these exact settings for maximum scan speed:

| Emby Library Setting | Recommended Value | Why |
|---|---|---|
| **Content Type** | **Home videos & photos** | Completely isolates karaoke from Movies, TV Shows, Music, Music Artists, and Audiobooks — and stays 100% separate from any existing **Home videos & photos** library you already have (Emby supports multiple independent Home Videos libraries). |
| **Folder Path** | Plugin's Mirror Folder (e.g., `/var/lib/emby/plugins/Emby.Karaoke/Library`) | **Never** point Emby directly at your raw `/media/CDG` `.zip` archive — Emby scans the `.strm`/`.nfo` mirror. |
| **Enable Photos** | **Off** | Stops Emby from showing vendor `.png` cards as standalone photos. |
| **Real-time monitoring** | **Off** | Prevents Linux `inotify` watch exhaustion across thousands of artist folders; the plugin triggers refreshes directly. |
| **Metadata / Image Fetchers (Screen Grabber, etc.)** | **All Off** | Prevents Emby from probing 28,000 `.strm` URLs during scans. Local `.nfo` metadata and vendor `.png` artwork still load automatically. |
| **Video Preview Thumbnails / Chapter Images** | **Never / Off** | Eliminates slow FFmpeg thumbnail extraction during scans. |
| **Marker Detection (Intro/Credit)** | **Off** | Not applicable to karaoke tracks. |
| **Metadata Savers / Save local metadata** | **Off** | Prevents Emby from overwriting plugin-managed `.nfo` files. |
| **Hide "Latest Karaoke" on Home Screen *(Optional)*** | Per-user: **User Settings → Home Screen → Karaoke** → uncheck *Display in secondary home screen sections* | Optional if a user wants to hide the "Latest Karaoke" shelf. (**Continue Watching** is already hidden globally by the plugin.) |

---

## Browsing, Searching & Filtering Karaoke in Emby

- **Clean Global Search:** Searching from Emby's global search bar and clicking **Movies**, **TV Shows**, **Music**, or **Audiobooks** shows **zero karaoke clutter**. Clicking the **Videos** search tab isolates karaoke tracks cleanly.
- **Inside the Karaoke Library:**
  - **Videos:** Full A–Z list of every song (`Artist - Title`) with color-coded vendor thumbnails.
  - **Folders:** Browse cleanly by **Artist** (with default `ByArtist` layout).
  - **Genres:** 1-click **Language** browser (**English**, **Norwegian**, **Swedish**, **Danish**, **Spanish**, **German**, etc.). *(Note: Emby's Home Videos Filter drawer does not have a standalone "Language" dropdown, which is why the plugin writes detected languages to both **Genres** and **Tags**.)*
  - **Tags:** Filter by language, format (`CDG`, `Karaoke Video`), or archive collection (`Main`, `Skandinavisk`, etc.).
  - **Filter Icon (inside Videos):** Filter by **Genres** (language), **Tags**, or **Studios** (CD+G vendor like `Sound Choice`, `Sunfly`, `Zoom Karaoke`).

---

## Customizing Vendor Artwork & `vendors.json`

### Replace Any Generated Card With Your Own Logo
Generated 16:9 PNG cards live in `<EmbyPluginData>/Emby.Karaoke/Artwork/` (for example `/var/lib/emby/plugins/Emby.Karaoke/Artwork/`):
- `sound-choice.png`, `sunfly.png`, `sunfly-gold.png`, `karaoke-version.png`, `zoom.png`, `chartbuster.png`, `sbi-karaoke.png`, `sing-to-the-world.png`, `mr-entertainer.png`, `svensk-karaoke.png`, `norsk-karaoke.png`, `karaoke-video.png`, `artist-folder.png`, etc.
- To replace any card with your own graphic, simply overwrite `<vendor-slug>.png` (or place `<vendor-slug>.jpg`) in the `Artwork/` folder and re-run **Sync Karaoke Library**. Existing files in `Artwork/` are never overwritten.

### Add Custom DiscID Prefixes or Folder Rules (`vendors.json`)
If your collection includes regional or niche brands whose DiscID prefixes aren't in the 160+ built-in mappings, create an optional **`vendors.json`** file inside `<EmbyPluginData>/Emby.Karaoke/vendors.json` (or inside `Artwork/vendors.json`):

```json
{
  "MYB": {
    "DisplayName": "My Boutique Karaoke",
    "PrimaryRgb": "#0B2545",
    "AccentRgb": "#F59E0B"
  },
  "LOC": "Local Studio Karaoke",
  "Custom Folder Name": "Custom Brand Display Name"
}
```

- Keys match **either** a folder name **or** a DiscID alphabetic prefix (case-insensitive) and take top priority over built-in rules.
- Hex colors (`PrimaryRgb`, `AccentRgb`) are optional — omit them (simple `"PREFIX": "Display Name"` form) to auto-pick a matching stage color palette.
- Re-run **Sync Karaoke Library** after editing `vendors.json` to regenerate cards and update `<studio>` in Emby immediately.

---

## Diagnostics, Archive Verification & Troubleshooting

- **Admin Status Endpoint:** While logged in as an Emby Administrator, open `http://<emby-server>:8096/emby/Karaoke/Status` to inspect indexed track count, resolved FFmpeg path, active CD+G mode (`ffmpeg-native` vs `builtin-csharp-decoder`), and transcode counts.
- **Remote WAN playback fails on CD+G tracks:** Verify **Public / Server Stream Base URL** is set to your external Emby HTTPS URL (e.g., `https://emby.yourdomain.com`) and re-run **Sync Karaoke Library** so `.strm` URLs point externally rather than to your LAN IP.
- **Skipping malformed files safely:** Individual corrupt/locked files never abort a library sync. Check Emby's server log (`/var/lib/emby/logs/embyserver.txt`) for `[Karaoke]` lines showing any skipped file paths and exact error messages.
- **Standalone Archive Health Verifier (Outside Emby):** Audit every `.zip` archive, loose `.cdg` pair, and video file across your archive in parallel without slowing down Emby scans:
  ```bash
  python3 scripts/verify_karaoke_archive.py /media/CDG --workers 16 --report /tmp/karaoke_audit.csv

  # Full CRC decompression check of every .zip entry:
  python3 scripts/verify_karaoke_archive.py /media/CDG --workers 16 --deep-crc --report /tmp/karaoke_audit.csv
  ```

---

## Building & Testing from Source

Requires the `.NET 8` or `.NET 9` SDK (the plugin assembly targets `netstandard2.0` with zero external runtime dependencies):

```powershell
dotnet build Emby.Karaoke.sln -c Release
dotnet test Emby.Karaoke.sln -c Release --no-build
```

The single self-contained drop-in plugin DLL is built to:

```text
src/Emby.Karaoke/bin/Release/netstandard2.0/Emby.Karaoke.dll
```

See [CHANGELOG.md](CHANGELOG.md) for the complete version history.

---

## Disclaimer & Maintenance Scope

This is an independent, community-developed third-party plugin provided **"as is"**, without warranty of any kind, express or implied. **Use at your own risk.** Neither the author nor contributors can be held liable for any server issues, playback problems, library changes, or data loss resulting from installing or using this plugin. As with any third-party Emby plugin, always back up your Emby configuration and database first, and test with a small sample folder before scanning a large archive.

- **Maintenance & Updates:** Future updates will primarily be limited to **Emby compatibility updates and bug fixes**, as we consider the feature set complete with everything practical while maintaining full compatibility across all standard Emby clients.
- **No Media Included:** This plugin does not include, host, or provide any karaoke songs or media — it only indexes and plays your own local karaoke files.
- **License:** Released under the [MIT License](LICENSE).
- **Support the Project:** Emby Karaoke is free and open source. If it adds fun to your home nights and you'd like to show your appreciation, you can [buy me a coffee on Ko-fi](https://ko-fi.com/dexusno88316).

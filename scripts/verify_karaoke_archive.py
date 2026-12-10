#!/usr/bin/env python3
"""
Standalone Karaoke Archive Health & Integrity Verifier (runs outside Emby).

Audits zipped CDG+MP3 archives, loose .cdg pairs, and native karaoke video files
in parallel to catch defects skipped during fast Emby scans:
  - Corrupt or truncated .zip archives (and optional full CRC check via --deep-crc)
  - Zip archives missing a .cdg file, missing an audio file, or containing 0-byte entries
  - Loose .cdg files missing a matching companion audio file
  - Native video files with corrupt containers or unreadable streams (via ffprobe)
  - Zero-byte files and naming-convention anomalies (missing Artist or Title)

Example:
  python3 verify_karaoke_archive.py /media/CDG --workers 16 --report /tmp/karaoke_audit.csv
"""

import argparse
import csv
import os
import re
import shutil
import subprocess
import sys
import time
import zipfile
from collections import Counter
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

VIDEO_EXTS = {
    ".mp4", ".mkv", ".mpg", ".mpeg", ".mpe", ".m2v",
    ".avi", ".divx", ".xvid", ".webm", ".ogv",
    ".mov", ".m4v", ".3gp", ".3g2", ".wmv", ".asf",
    ".flv", ".f4v", ".ts", ".m2ts", ".mts", ".vob",
    ".rm", ".rmvb",
}
AUDIO_EXTS = {".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac"}
IGNORED_EXTS = {".kmh", ".db", ".txt", ".nfo", ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".rar", ".ini", ".sfv", ".m3u"}


def find_ffprobe(override: str | None) -> str | None:
    if override and os.path.isfile(override):
        return override
    for cand in ("/opt/emby-server/bin/ffprobe", shutil.which("ffprobe")):
        if cand and os.path.isfile(cand):
            return cand
    return None


def probe_video(ffprobe_path: str | None, path: str) -> tuple[bool, str]:
    if not ffprobe_path:
        return True, ""
    env = os.environ.copy()
    if ffprobe_path.startswith("/opt/emby-server/bin/"):
        lib_dir = "/opt/emby-server/lib"
        if os.path.isdir(lib_dir):
            env["LD_LIBRARY_PATH"] = f"{lib_dir}:{env.get('LD_LIBRARY_PATH', '')}".rstrip(":")
    try:
        proc = subprocess.run(
            [
                ffprobe_path,
                "-v", "error",
                "-show_entries", "stream=codec_type,codec_name",
                "-of", "csv=p=0",
                path,
            ],
            capture_output=True,
            text=True,
            timeout=20,
            env=env,
        )
        if proc.returncode != 0:
            err = (proc.stderr or f"exit {proc.returncode}").strip().splitlines()[0]
            return False, f"ffprobe failed: {err}"
        streams = [line.strip() for line in proc.stdout.splitlines() if line.strip()]
        has_video = any(s.startswith("video") for s in streams)
        has_audio = any(s.startswith("audio") for s in streams)
        if not has_video:
            return False, "video file has no readable video stream"
        if not has_audio:
            return False, "video file has no readable audio stream"
        return True, ""
    except subprocess.TimeoutExpired:
        return False, "ffprobe timed out (>20s)"
    except Exception as exc:
        return False, f"ffprobe error: {exc}"


def check_naming(filename: str) -> str | None:
    stem = Path(filename).stem
    if stem.lower().endswith(".zip"):
        stem = stem[:-4]
    normalized = stem.replace("_-_", " - ")
    parts = [p.strip() for p in re.split(r"\s+-\s+", normalized) if p.strip()]
    if len(parts) < 2:
        return "naming warning: expected 'DiscID - Artist - Title' or 'Artist - Title'"
    return None


def verify_file(
    path: str,
    dir_files_lower: set[str],
    ffprobe_path: str | None,
    deep_crc: bool,
) -> tuple[str, list[tuple[str, str, str]]]:
    """
    Returns (category_key, list of (severity, issue_code, detail)).
    """
    issues: list[tuple[str, str, str]] = []
    ext = os.path.splitext(path)[1].lower()
    name = os.path.basename(path)

    if ext in IGNORED_EXTS or not ext:
        return "ignored", issues

    try:
        size = os.path.getsize(path)
    except OSError as exc:
        issues.append(("ERROR", "UNREADABLE", str(exc)))
        return "error", issues

    if size == 0:
        issues.append(("ERROR", "ZERO_BYTES", "file is 0 bytes"))
        return "zero", issues

    if ext == ".zip":
        name_warn = check_naming(name)
        if name_warn:
            issues.append(("WARN", "NAMING", name_warn))
        try:
            with zipfile.ZipFile(path, "r") as zf:
                infos = zf.infolist()
                has_cdg = False
                has_audio = False
                cdg_size = 0
                audio_size = 0
                for info in infos:
                    if info.is_dir():
                        continue
                    e_ext = os.path.splitext(info.filename)[1].lower()
                    if e_ext == ".cdg":
                        has_cdg = True
                        cdg_size = max(cdg_size, info.file_size)
                    elif e_ext in AUDIO_EXTS:
                        has_audio = True
                        audio_size = max(audio_size, info.file_size)

                if not has_cdg:
                    issues.append(("ERROR", "ZIP_NO_CDG", "zip archive contains no .cdg file"))
                elif cdg_size < 24:
                    issues.append(("ERROR", "ZIP_EMPTY_CDG", f".cdg entry too small ({cdg_size} bytes)"))

                if not has_audio:
                    issues.append(("ERROR", "ZIP_NO_AUDIO", "zip archive contains no audio (.mp3/.m4a/.wav/.ogg/.flac)"))
                elif audio_size < 1024:
                    issues.append(("ERROR", "ZIP_EMPTY_AUDIO", f"audio entry too small ({audio_size} bytes)"))

                if deep_crc and not issues:
                    bad = zf.testzip()
                    if bad is not None:
                        issues.append(("ERROR", "ZIP_CRC_FAIL", f"CRC failure on entry '{bad}'"))
        except zipfile.BadZipFile as exc:
            issues.append(("ERROR", "CORRUPT_ZIP", f"corrupt zip archive: {exc}"))
        except Exception as exc:
            issues.append(("ERROR", "ZIP_READ_ERROR", str(exc)))
        return "zip", issues

    if ext == ".cdg":
        stem_lower = os.path.splitext(name)[0].lower()
        found_audio = any((stem_lower + aext) in dir_files_lower for aext in AUDIO_EXTS)
        if not found_audio:
            issues.append(("ERROR", "ORPHAN_CDG", "loose .cdg has no matching companion audio file"))
        name_warn = check_naming(name)
        if name_warn:
            issues.append(("WARN", "NAMING", name_warn))
        return "loose_cdg", issues

    if ext in VIDEO_EXTS:
        name_warn = check_naming(name)
        if name_warn:
            issues.append(("WARN", "NAMING", name_warn))
        ok, err = probe_video(ffprobe_path, path)
        if not ok:
            issues.append(("ERROR", "CORRUPT_VIDEO", err))
        return "video", issues

    if ext in AUDIO_EXTS:
        stem_lower = os.path.splitext(name)[0].lower()
        if (stem_lower + ".cdg") not in dir_files_lower:
            issues.append(("WARN", "ORPHAN_AUDIO", "standalone audio file with no matching .cdg (ignored by plugin)"))
        return "audio_only", issues

    return "other", issues


def main() -> int:
    parser = argparse.ArgumentParser(description="Audit a karaoke archive (CDG+MP3 zips, loose CDGs, and video files) outside Emby.")
    parser.add_argument("root", help="Root folder of karaoke archive (e.g. /media/CDG)")
    parser.add_argument("--workers", type=int, default=16, help="Parallel worker threads (default: 16)")
    parser.add_argument("--deep-crc", action="store_true", help="Decompress and verify full CRC of every zip archive (slower, thorough)")
    parser.add_argument("--ffprobe", default=None, help="Optional path to ffprobe binary")
    parser.add_argument("--skip-ffprobe", action="store_true", help="Skip ffprobe checks on video files")
    parser.add_argument("--report", default="karaoke_audit_report.csv", help="Path to write CSV report of errors/warnings")
    args = parser.parse_args()

    if not os.path.isdir(args.root):
        print(f"ERROR: Directory not found: {args.root}", file=sys.stderr)
        return 2

    ffprobe_path = None if args.skip_ffprobe else find_ffprobe(args.ffprobe)
    print(f"Scanning archive: {args.root}")
    print(f"Workers: {args.workers} | Deep CRC: {args.deep_crc} | ffprobe: {ffprobe_path or 'disabled'}")

    start = time.time()
    work_items: list[tuple[str, set[str]]] = []
    for dirpath, _dirnames, filenames in os.walk(args.root):
        lower_set = {f.lower() for f in filenames}
        for f in filenames:
            work_items.append((os.path.join(dirpath, f), lower_set))

    walk_sec = time.time() - start
    print(f"Discovered {len(work_items):,} files in {walk_sec:.2f}s. Verifying...")

    counts = Counter()
    issue_counts = Counter()
    findings: list[tuple[str, str, str, str]] = []

    done = 0
    total = len(work_items)
    verify_start = time.time()

    with ThreadPoolExecutor(max_workers=max(1, args.workers)) as pool:
        futures = {
            pool.submit(verify_file, p, lower_set, ffprobe_path, args.deep_crc): p
            for p, lower_set in work_items
        }
        for fut in as_completed(futures):
            path = futures[fut]
            done += 1
            try:
                cat, issues = fut.result()
                counts[cat] += 1
                for sev, code, detail in issues:
                    issue_counts[(sev, code)] += 1
                    findings.append((sev, code, path, detail))
            except Exception as exc:
                issue_counts[("ERROR", "EXCEPTION")] += 1
                findings.append(("ERROR", "EXCEPTION", path, str(exc)))

            if done % 2500 == 0 or done == total:
                elapsed = time.time() - verify_start
                rate = done / max(0.01, elapsed)
                print(f"  Progress: {done:,}/{total:,} ({done * 100.0 / max(1, total):.1f}%) - {rate:,.0f} files/s")

    total_sec = time.time() - start
    findings.sort(key=lambda r: (0 if r[0] == "ERROR" else 1, r[1], r[2]))

    with open(args.report, "w", newline="", encoding="utf-8") as fh:
        writer = csv.writer(fh)
        writer.writerow(["Severity", "Code", "FilePath", "Detail"])
        writer.writerows(findings)

    err_total = sum(v for (sev, _), v in issue_counts.items() if sev == "ERROR")
    warn_total = sum(v for (sev, _), v in issue_counts.items() if sev == "WARN")

    print("\n=== AUDIT SUMMARY ===")
    print(f"Total time      : {total_sec:.2f}s")
    print(f"Zip CDG+MP3     : {counts['zip']:,}")
    print(f"Loose CDG       : {counts['loose_cdg']:,}")
    print(f"Karaoke Videos  : {counts['video']:,}")
    print(f"Orphan Audio    : {counts['audio_only']:,}")
    print(f"Ignored/Other   : {counts['ignored'] + counts['other']:,}")
    print(f"ERRORS          : {err_total:,}")
    print(f"WARNINGS        : {warn_total:,}")
    if issue_counts:
        print("\nIssue Breakdown:")
        for (sev, code), cnt in sorted(issue_counts.items()):
            print(f"  [{sev}] {code:18s}: {cnt:,}")
    print(f"\nFull CSV report written to: {os.path.abspath(args.report)}")
    return 1 if err_total > 0 else 0


if __name__ == "__main__":
    raise SystemExit(main())

<div align="center">

<img src="assets/aoidos-logo.svg" alt="Aoidos Logo" width="84" height="84" />

# Aoidos

**A native, minimalist, ultra-lightweight desktop music player — built for music and freedom.**

*No browser. No Electron. No WebView. Platform-independent by design — starting with YouTube Music, architected for multiple and free music sources.*

</div>

---

## Why *Aoidos*?

In Ancient Greece, the **aoidoi** (*ἀοιδός*) were wandering poet-singers who carried songs freely from city to city, sharing music directly with people without being bound to a single hall, court, or patron. Music lived in motion — pure, calm, and weightless.

**Aoidos** is built on that same philosophy of **music and freedom**:

- **Freedom of resources:** listening to music on your PC shouldn't cost hundreds of megabytes of RAM or keep an entire browser engine running in the background.
- **Freedom of platform:** Aoidos is **not locked to a single streaming service or paid subscription**. Its core is designed around pluggable music providers — starting with YouTube Music as the first working integration, with local libraries and free/open music sources planned so anyone can listen freely.
- **Freedom of focus:** a serene, architectural native interface that respects your screen, your CPU/RAM, and your attention while you work, study, or game.

---

## The Idea

Modern desktop music apps either force you into a browser tab or bundle an entire Chromium/Electron runtime that eats 500 MB–1.5 GB of RAM just to play audio.

**Aoidos** takes a different route — a ground-up native desktop player engineered for quiet beauty, speed, and longevity:

- **Calm, architectural design:** deep mineral slate surfaces, soft complementary accents, crisp lines, and zero visual clutter.
- **Always-visible synced lyrics & album focus:** prominent HD album/single artwork with live line-by-line synced lyrics right beside your feed — plus an **Economy Mode** that keeps artwork static to save CPU/GPU.
- **Collapsible navigation:** text-only sidebar when expanded, pure icon rail when collapsed.
- **Instant local audio cache & preloading:** played and upcoming tracks are cached locally so replays and next tracks start in ~40 ms with zero redundant network calls.
- **Pluggable music sources:** connect the source you use today (starting with 1-click YouTube Music sign-in) without tying the app's identity to any single provider.

---

## Resource Footprint (Estimated Comparison)

Typical Windows 11 footprint while playing a single track on YouTube Music (Aoidos measured locally; browser/wrapper figures are typical observed averages):

| Client | RAM (Standalone) | RAM (Extra Tab) | CPU (Playback) | Processes |
| :--- | :---: | :---: | :---: | :---: |
| **Aoidos (System Tray)** | **~90 MB** | **~90 MB** | **~0.2–0.5%** | **1** |
| **Aoidos (Window Open)** | **~130 MB** | **~130 MB** | **~0.4–0.8%** | **1** |
| Electron / PWA Wrapper | ~420–650 MB | — | ~1.5–4.0% | 6–8 |
| Mozilla Firefox | ~450–780 MB | ~180–310 MB | ~1.5–4.0% | 6–9 |
| Microsoft Edge | ~480–820 MB | ~190–330 MB | ~1.5–4.5% | 8–12 |
| Google Chrome | ~550–950 MB | ~220–380 MB | ~2.0–5.0% | 10–15+ |
| Opera GX | ~600–1,050 MB | ~240–400 MB | ~2.0–5.5% | 12–18+ |

> **~75–85% less RAM** and **4×–6× lower CPU** compared to keeping a browser open for music — with local audio caching reducing repeat playback network usage to zero.

---

## Scope & Roadmap

### Core
- [x] **Native Desktop Shell (`.NET 8` + Avalonia UI):** zero Chromium/WebView in the main app, GPU-accelerated Skia rendering, custom borderless window, collapsible text/icon sidebar
- [x] **Always-Visible Synced Lyrics & Queue Panel:** prominent HD album artwork, clickable lyrics to seek via [LRCLIB](https://lrclib.net), and live playback queue
- [x] **Modular Provider Architecture (`IMusicSourceProvider`):** switchable between **YouTube Music** (1-click disposable sign-in helper, 0 MB browser RAM), **Local Offline Library** (`FLAC/MP3/M4A/WAV/Opus` folders), and **Audius** (free, open, zero-account streaming)
- [x] **Native Windows Audio Playback & Local Disk Cache:** audio-only decoding via Windows Media Foundation (`NAudio`) with persistent local caching and background preloading
- [x] **OS Media Integration:** global Windows hardware media keys (`Play/Pause`, `Next`, `Previous`, `Stop`) and **System Tray** icon with background playback & quick controls
- [x] **Minimalist Floating Mini-Player:** always-on-top compact player with live synced lyric ticker and quick transport controls
- [x] **Audio Normalization & Lightweight 5-Band Equalizer:** real-time DSP (`BiQuadFilter` peaking EQ + smooth loudness normalization & soft limiter) with curated presets
- [x] **Cross-Platform GitHub Releases:** automated GitHub Actions CI/CD workflow (`.github/workflows/release.yml`) for **Windows (`win-x64`)**, **Linux (`linux-x64`)**, and **macOS (`osx-arm64`)**

---

## Architecture

| Layer | Technology | Role |
| :--- | :--- | :--- |
| **Runtime & Language** | C# / .NET 8 (LTS) | Fast, modern, cross-platform foundation |
| **Native UI** | Avalonia UI (Skia GPU) | Silky native rendering — zero Electron, zero embedded browser |
| **Music Providers** | Pluggable Provider Core | Decoupled catalog layer (YouTube Music InnerTube first; local & free sources next) |
| **Disposable Auth Helper** | Ephemeral `Aoidos.AuthHelper` | Runs *only* during 1-click sign-in, encrypts session locally (DPAPI), and exits immediately |
| **Audio Playback** | Windows Media Foundation (`NAudio`) + on-demand `yt-dlp` | Native audio-only decoding with persistent local disk cache & background preloader |
| **Synced Lyrics** | [LRCLIB](https://lrclib.net) | Free, open real-time line-by-line synced lyrics |

### Project Structure
```text
Aoidos/
├── assets/                 # Official SVG logo & multi-resolution Windows ICO
├── scripts/
│   └── publish-win.ps1     # Builds portable Windows x64 Aoidos.exe + GitHub Release ZIP
├── src/
│   ├── Aoidos.Core/        # Domain models, provider abstractions, InnerTube client, LRCLIB & DPAPI auth store
│   ├── Aoidos.Audio/       # Native Windows audio engine, persistent local cache & background queue preloader
│   ├── Aoidos.AuthHelper/  # Disposable 1-click sign-in utility (exits immediately after capturing session)
│   └── Aoidos.Desktop/     # Avalonia UI views, Mineral Slate theme & MVVM view models (outputs Aoidos.exe)
├── docs/
│   └── DESIGN-SPEC.md      # Visual identity, color system, typography & layout blueprint
└── Aoidos.sln
```

### Building from Source
Requires **.NET 8 SDK**.

```bash
git clone https://github.com/IanShinju/Aoidos.git
cd Aoidos
dotnet run -c Release --project src/Aoidos.Desktop/Aoidos.Desktop.csproj
```

### Building a Portable Windows Release (`.exe` + `.zip`)
Generate a standalone Windows x64 package (`Aoidos.exe` + embedded icon + disposable sign-in helper) ready for GitHub Releases:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/publish-win.ps1
```

Pass `-CreateDesktopShortcut` to also create an **Aoidos** shortcut on your Desktop.

---

## Privacy & Disclaimer

- **Local-first credentials:** Aoidos communicates directly from your machine to your chosen music provider. Session tokens are encrypted locally (Windows DPAPI) and are never sent to any third-party backend.
- **Independent open-source project:** Aoidos is an independent project with no affiliation, endorsement, or sponsorship from Google LLC, YouTube, or any other streaming platform. All trademarks belong to their respective owners.

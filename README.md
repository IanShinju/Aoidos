<div align="center">

# Aoidos

**A native, minimalist, ultra-lightweight desktop client for YouTube Music.**

*No browser. No Electron. No WebView. Just your music — calm, fast, and free.*

</div>

---

## Why *Aoidos*?

In Ancient Greece, the **aoidoi** (*ἀοιδός*) were wandering poet-singers who carried songs freely from city to city, sharing music directly with people without depending on grand halls, courts, or intermediaries. Music lived in motion — pure and weightless.

**Aoidos** is built on that same philosophy of **music and freedom**:

- **Freedom of resources:** listening to music on your PC shouldn't cost hundreds of megabytes of RAM or keep an entire browser engine running in the background.
- **Freedom of focus:** combining truly native desktop performance with a calm, serene interface that stays out of your way while you work, study, or game.
- **Freedom of access:** an open-source client where anyone can sign in with their own YouTube / YouTube Premium account and enjoy the service they already use, the way a native desktop app should feel.

---

## The Idea

If you use **YouTube Premium / YouTube Music** on desktop, you're usually stuck between two heavy options: keeping a browser tab open or running a Chromium/Electron wrapper that consumes just as much RAM and CPU.

**Aoidos** is a ground-up native alternative designed for visual clarity, quiet elegance, and minimal system footprint:

- **Calm, architectural design:** deep mineral slate surfaces, soft complementary accents, crisp lines, and zero visual noise.
- **Always-visible synced lyrics & album focus:** prominent album/single artwork with live line-by-line synced lyrics right beside your feed — plus a **Static Cover Only** option that hides YouTube music videos and animated canvas loops to save CPU/GPU.
- **Your real YouTube Music library:** personalized recommendations, playlists, most played, listening history, and instant search powered directly by the InnerTube API.

---

## Scope & Features

### Core (In Progress)
- [x] **Native Desktop Shell (`.NET 8` + Avalonia UI):** zero Chromium/WebView, GPU-accelerated rendering, custom borderless window, collapsible sidebar (text-only expanded / icon-only rail collapsed)
- [x] **Always-Visible Synced Lyrics & Queue Panel:** prominent album artwork, **Static Cover Only** toggle, clickable lyrics to seek, and live playback queue
- [x] **YouTube Music Account Connection (InnerTube API):** local encrypted session storage (Windows DPAPI) loading your Home feed, playlists, liked songs, history, search, and real album covers
- [ ] **Native Audio Engine (`libmpv`):** direct high-quality audio stream playback (Opus/AAC on Premium) without video decoding overhead
- [ ] **OS Media Integration:** hardware media keys, Windows SMTC overlay, and system tray support
- [ ] **Live Synced Lyrics Integration:** hybrid YouTube Music timed lyrics + [LRCLIB](https://lrclib.net)

### Roadmap & Polish
- [ ] **Playlist management** (like/unlike sync, add/remove tracks)
- [ ] **Minimalist floating mini-player**
- [ ] **Audio normalization & lightweight equalizer**
- [ ] **Cross-platform GitHub Releases** (Windows, Linux, macOS)

---

## Architecture

| Layer | Technology | Role |
| :--- | :--- | :--- |
| **Runtime & Language** | C# / .NET 8 (LTS) | Fast, modern, cross-platform foundation |
| **Native UI** | Avalonia UI (Skia GPU) | Silky native rendering, zero Electron, zero WebView |
| **YouTube Music API** | InnerTube (`WEB_REMIX`) | Direct JSON client for Home, playlists, liked tracks, history & search |
| **Audio Playback** | `libmpv` *(Phase 3)* | Lightweight native audio-only stream decoding |
| **Synced Lyrics** | YouTube Music + LRCLIB | Real-time line-by-line lyrics display |

### Project Structure
```text
Aoidos/
├── src/
│   ├── Aoidos.Core/        # Domain models, InnerTube API client, local encrypted auth & lyrics contracts
│   ├── Aoidos.Audio/       # Native audio engine abstraction & playback queue manager
│   └── Aoidos.Desktop/     # Avalonia UI views, calm Mineral Slate theme & MVVM view models
├── docs/
│   └── DESIGN-SPEC.md      # Visual identity, color system, typography & layout blueprint
└── Aoidos.sln
```

### Building from Source
Requires **.NET 8 SDK**.

```bash
git clone https://github.com/<your-username>/Aoidos.git
cd Aoidos
dotnet run -c Release --project src/Aoidos.Desktop/Aoidos.Desktop.csproj
```

---

## Privacy & Disclaimer

- **Local-first credentials:** Aoidos talks directly from your machine to YouTube's servers. Your session cookies are encrypted locally (Windows DPAPI) and are never sent to any third-party backend.
- **Independent open-source project:** Aoidos is not affiliated with, endorsed, or sponsored by Google LLC or YouTube. All trademarks belong to their respective owners.

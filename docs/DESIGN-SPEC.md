# Aoidos — Phase 1 UX/UI Design System & Application Blueprint

> **Product:** Aoidos — Native, ultra-lightweight YouTube Music desktop client (C# / .NET 8 + Avalonia UI / Skia GPU).  
> **Philosophy:** *Música e liberdade.* Zero Chromium, zero WebView, zero visual noise. Serene mineral-slate surfaces, complementary warm sand & muted sage accents, crisp architectural corners (`2–6px`), always-visible synced lyrics, and silky GPU-cheap motion targeting **50–120 MB RAM**.  
> **Status:** Phase 1 Implementation-Ready Spec (`Aoidos.Core`, `Aoidos.Audio`, `Aoidos.Desktop`).

---

## 1. Aesthetic Direction & Visual Identity

### 1.1 Design Pillars
1. **Mineral Slate Calm (Zero Harsh Black, Zero Pure-White Glare):**
   - Surfaces step quietly across deep mineral slate-charcoal tiers (`#0C0E11` → `#161B22` → `#1D232C`), separated by subtle `1px` architectural hairlines (`#1E242D`) rather than heavy shadows or glowing borders.
   - Pure `#FFFFFF` is **never** used anywhere in the UI. Primary copy uses soft chalk-slate (`#E4E7EC`) and active lyrics use soft alabaster (`#EEF0F4`) for sustained eye comfort.
2. **Simple, Complementary Serene Accents (Warm Sand + Muted Sage Mist):**
   - **Primary Accent — Soft Warm Sand (`#D4A574`):** Grounded, acoustic warmth for active navigation bars, seekbar progress, primary Play/Pause button fill, and focus rings. High contrast without neon saturation.
   - **Complementary Secondary Accent — Muted Sage Mist (`#7FA89B`):** Cool botanical balance paired directly against Warm Sand for active Like/Vibe states, volume fill, calm status dots, and secondary cues.
   - **Adaptive Ambient Tint (`DynamicAmbientColor`):** A single lightweight `RadialGradientBrush` at the top of the center viewport (`~7%` peak opacity fading to `0%`) gently echoes the active track without overpowering the serene palette.
3. **Architectural Crisp Geometry (No Bubbly Corners):**
   - Subtle, deliberate radii strictly bounded to **`2px`–`4px`** across all UI chrome (buttons, cards, search box, chips, Play FAB, nav items) and max **`6px`** reserved exclusively for large album/playlist artwork (`≥120px`). Zero `999px` pill bloat on interactive buttons or inputs.
4. **Unmistakable Full-Time Playback Legibility:**
   - Bottom dock controls use dedicated tokens (`ColorPlayFabBg`, `ColorPlayFabIcon`, `ColorControlIcon`, `ColorSliderTrack`, `ColorSliderFill`, `ColorSliderThumb`) ensuring every icon and slider is immediately legible at rest (`≥7:1` contrast) with zero white-on-white inversions or invisible tracks.
5. **Calm, Vibin Custom Iconography & Adaptive Sidebar:**
   - **100% vector `StreamGeometry` icons** (`Icons.axaml`, 24×24 viewbox, `1.5px` strokes, clean open geometry).
   - **Like / Save Icon ("Chill Vibe Wave"):** Replaces the generic heart with a calm minimalist **audio-aura / crescent soundwave mark** (a relaxed curved wave + subtle harmonic dot). Resting: `#C4CCD8` outline; Active: `#7FA89B` Muted Sage Mist fill with gentle settle.
   - **Top Played Icon ("Resonance Peaks"):** Replaces the aggressive flame with a calm **3-bar balanced frequency / acoustic wave crest** (clean architectural vertical strokes with a gentle top arc) symbolizing most-listened rhythm.
   - **Collapsible Sidebar (`Expanded = Text-Only`, `Collapsed = Icon-Only`):**
     - **Expanded (`216px`):** Editorial text-only navigation links (`Início`, `Mais Ouvidas`, `Biblioteca`) and text-only playlist rows for maximum visual calm—no redundant icons beside labels.
     - **Collapsed (`56px`):** Centered icon-only rail displaying minimalist `18×18` glyphs (`Início`, `Resonance Peaks`, `Biblioteca`, pinned `Chill Vibe` collection, and compact `28×28` `RadiusSm` playlist monograms) with hover tooltips.
6. **Native Zero-Bloat Discipline:**
   - Windows 11 `Mica` / `AcrylicBlur` optional backdrop with solid `#0C0E11` fallback; **zero** `BlurEffect` on scrolling containers.
   - **PT-BR UI Copy** (`Início`, `Mais Ouvidas`, `Biblioteca`, `Ouvir novamente`, `Playlists recomendadas`, `Mixes para você`, `Letras`, `Fila`) with clean English C# symbols.

---

## 2. Design Tokens (Avalonia `Tokens.axaml` Ready)

All keys below map 1-to-1 to `src/Aoidos.Desktop/Themes/Tokens.axaml`.

### 2.1 Color Palette & Brushes

| Category | Resource Key (`Color` / `Brush`) | Hex / ARGB | Usage |
| :--- | :--- | :--- | :--- |
| **Mineral Canvas & Surfaces** | `ColorCanvasBg` / `BrushCanvasBg` | `#0C0E11` | Root window background & custom titlebar |
| | `ColorSidebarBg` / `BrushSidebarBg` | `#0F1216` | Collapsible left navigation rail |
| | `ColorViewportBg` / `BrushViewportBg` | `#11151A` | Center scrollable content viewport |
| | `ColorLyricsBg` / `BrushLyricsBg` | `#0E1115` | Right always-visible lyrics / queue panel |
| | `ColorDockBg` / `BrushDockBg` | `#13171D` | Persistent bottom playback dock (slightly lifted) |
| | `ColorCardBg` / `BrushCardBg` | `#161B22` | Cards, search input, segmented controls |
| | `ColorCardHoverBg` / `BrushCardHoverBg` | `#1D232C` | Card, track row, and nav hover fill |
| | `ColorCardPressedBg` / `BrushCardPressedBg` | `#242B36` | Active pressed surface |
| | `ColorOverlayBg` / `BrushOverlayBg` | `#1B212A` | Tooltips, flyouts, floating badges |
| **Architectural Hairlines** | `ColorBorderSubtle` / `BrushBorderSubtle` | `#1E242D` | Primary 1px pane dividers & dock top edge |
| | `ColorBorderDefault` / `BrushBorderDefault` | `#2A323F` | Search input, cards, outline buttons, chips |
| | `ColorBorderHover` / `BrushBorderHover` | `#3B4657` | Hovered inputs & interactive frames |
| | `ColorBorderFocus` / `BrushBorderFocus` | `#D4A574` | Soft Warm Sand keyboard focus ring |
| **Text Hierarchy (No Pure White)** | `ColorTextPrimary` / `BrushTextPrimary` | `#E4E7EC` | Page headers, track titles, active nav (`14.2:1` on dock) |
| | `ColorTextSecondary` / `BrushTextSecondary` | `#9CA5B3` | Artist names, nav labels, subtitles (`6.8:1` on card) |
| | `ColorTextMuted` / `BrushTextMuted` | `#758090` | Timestamps, overlines, placeholders, counts (`4.5:1` AA) |
| | `ColorTextDisabled` / `BrushTextDisabled` | `#464E5C` | Disabled controls & inactive states |
| **Lyrics Hierarchy** | `ColorLyricActive` / `BrushLyricActive` | `#EEF0F4` | Active synced line (calm high-contrast alabaster) |
| | `ColorLyricUpcoming` / `BrushLyricUpcoming` | `#8E98A8` | Upcoming lines (serene readability) |
| | `ColorLyricPast` / `BrushLyricPast` | `#586170` | Past lines (softly receded) |
| **Complementary Brand Accents** | `ColorAccent` / `BrushAccent` | `#D4A574` | **Soft Warm Sand** — primary accent, active nav bar, focus |
| | `ColorAccentHover` / `BrushAccentHover` | `#E0B88D` | Lifted warm sand hover |
| | `ColorAccentPressed` / `BrushAccentPressed` | `#BC8D5D` | Grounded warm sand pressed |
| | `ColorAccentSoftBg` / `BrushAccentSoftBg` | `#20D4A574` | 12.5% warm sand tint (active nav wash, lyric highlight) |
| | `ColorAccentGlow` / `BrushAccentGlow` | `#33D4A574` | 20% warm sand subtle highlight |
| | `ColorOnAccent` / `BrushOnAccent` | `#0C0E11` | Deep mineral ink on warm sand buttons (`8.4:1` AAA) |
| | `ColorSecondaryAccent` / `BrushSecondaryAccent` | `#7FA89B` | **Muted Sage Mist** — complementary calm secondary accent |
| | `ColorSecondarySoftBg` / `BrushSecondarySoftBg` | `#207FA89B` | 12.5% sage mist wash for subtle active badges |
| | `ColorLikeActive` / `BrushLikeActive` | `#7FA89B` | Active chill Like/Vibe icon (`7.0:1` on dock) |
| | `ColorSuccess` / `BrushSuccess` | `#7FA89B` | Calm sage RAM telemetry dot & synced status |
| | `ColorDangerHover` / `BrushDangerHover` | `#B85D63` | Muted rose-clay window close button hover |
| **Playback Dock & Sliders** | `ColorPlayFabBg` / `BrushPlayFabBg` | `#D4A574` | Primary Play/Pause button background (Warm Sand) |
| | `ColorPlayFabBgHover` / `BrushPlayFabBgHover` | `#E0B88D` | Play/Pause hover fill |
| | `ColorPlayFabBgPressed` / `BrushPlayFabBgPressed` | `#BC8D5D` | Play/Pause pressed fill |
| | `ColorPlayFabIcon` / `BrushPlayFabIcon` | `#0C0E11` | Play/Pause glyph (`8.4:1` AAA — never white-on-white) |
| | `ColorControlIcon` / `BrushControlIcon` | `#C4CCD8` | Resting transport & utility icons (`10.9:1` on dock) |
| | `ColorControlIconHover` / `BrushControlIconHover` | `#E4E7EC` | Hovered transport & utility icons |
| | `ColorControlIconActive` / `BrushControlIconActive` | `#D4A574` | Active Shuffle / Repeat / Lyrics / Queue icons |
| | `ColorSliderTrack` / `BrushSliderTrack` | `#2F3846` | Always-visible seekbar & volume background rail |
| | `ColorSliderFill` / `BrushSliderFill` | `#D4A574` | Seekbar elapsed fill (Warm Sand) |
| | `ColorSliderFillVolume` / `BrushSliderFillVolume` | `#7FA89B` | Volume level fill at rest (Muted Sage Mist → `#D4A574` hover) |
| | `ColorSliderThumb` / `BrushSliderThumb` | `#E4E7EC` | Always-visible seek & volume thumb (`1.5px` `#0C0E11` ring) |

> **Lyrics Edge Fades (`Tokens.axaml`):** Update `BrushLyricsFadeTop` and `BrushLyricsFadeBottom` gradient stops to `#FF0E1115` → `#000E1115` to match `ColorLyricsBg`.

### 2.2 Corner Radii (`CornerRadius` — Sharp Architectural System)

| Token Key | Value | Usage |
| :--- | :--- | :--- |
| `RadiusXs` | `2` | Seekbar/volume tracks, active `2px` nav bar, mini badges, inline tags |
| `RadiusSm` | `3` | Nav items, icon buttons, filter chips, segmented tabs, 28–44px thumbnails, tooltips |
| `RadiusMd` | `4` | Cards, Quick Pick rows, search input, Play/Pause FAB, secondary buttons, 52–84px covers |
| `RadiusLg` | `6` | Large editorial artwork (`≥120px`), playlist detail hero cover (strict maximum radius) |
| `RadiusPill` | `4` | *Legacy alias mapped to `4`* so zero oversized bubbly pills appear on inputs or buttons |
| `RadiusDot` | `999` | Strictly reserved for `≤10px` micro-elements (6px status dot, 10px slider thumb) |

### 2.3 Spacing Scale (4px Base Grid)

| Token Key | Value | Usage |
| :--- | :--- | :--- |
| `Space1` | `4` | Tight icon-text gaps, metadata stacks |
| `Space2` | `8` | Compact item gaps, toolbar button spacing |
| `Space3` | `12` | Card internal padding, track row horizontal padding |
| `Space4` | `16` | Card grids gap, panel inner padding |
| `Space5` | `20` | Compact viewport padding |
| `Space6` | `24` | Major pane horizontal margin |
| `Space7` | `28` | Primary content viewport left/right padding |
| `Space8` | `32` | Vertical rhythm between Home feed sections |

### 2.4 Typography Scale (`Inter`)

| Role | Size | Weight | LineHeight | Tracking | Usage |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `FontDisplay` | `26px` | `SemiBold` (600) | `32px` | `-0.02em` | Greeting (`Boa noite`), Playlist/View Hero Title |
| `FontSectionTitle` | `18px` | `SemiBold` (600) | `24px` | `-0.015em` | Home section headers (`Ouvir novamente`, etc.) |
| `FontLyricActive` | `19.5px` | `Bold` (700) | `27px` | `-0.01em` | Current active lyric line |
| `FontLyricInactive` | `16.5px` | `Medium` (500) | `24px` | `0` | Past & upcoming lyric lines |
| `FontCardTitle` | `14px` | `SemiBold` (600) | `19px` | `0` | Track title, playlist card title, player title |
| `FontBody` | `13.5px` | `Medium` (500) | `18px` | `0` | Sidebar navigation items, search input |
| `FontSubtitle` | `12.5px` | `Regular` (400) | `17px` | `0` | Artist names, playlist descriptions, row metadata |
| `FontCaption` | `11px` | `Medium` (500) | `14px` | `+0.03em` | Timestamps (`01:42`), section overlines, RAM/source badges |

---

## 3. Spatial Shell Layout

### 3.1 Window Configuration
- **Default Size:** `Width="1360"`, `Height="840"`, `WindowStartupLocation="CenterScreen"`
- **Minimum Size:** `MinWidth="960"`, `MinHeight="640"`
- **Custom Borderless Chrome:**
  - `ExtendClientAreaToDecorationsHint="True"`
  - `ExtendClientAreaChromeHints="NoChrome"`
  - `ExtendClientAreaTitleBarHeightHint="52"`
  - `TransparencyLevelHint="Mica, AcrylicBlur, None"`
  - `Background="{DynamicResource BrushCanvasBg}"`
  - Empty titlebar regions handle `PointerPressed` → `BeginMoveDrag(e)` and double-click → toggle `Normal`/`Maximized`.

### 3.2 Shell Wireframe & Grid Geometry

```text
┌─────────────────────────────────────────────────────────────────────────────────────────────────┐
│ [~Aoidos  < >]              ( 🔍 Buscar músicas, artistas, álbuns...  / )     [ ● Ian ] ─ □ ✕  │ 52px
├──────────────────┬──────────────────────────────────────────────────────────┬───────────────────┤
│  ● Início        │  [Soft Dynamic Ambient Glow from Current Track Art]      │ [Art] Track Title │
│    Mais Ouvidas  │                                                          │       Artist      │
│    Biblioteca    │  Boa noite                      [Tudo] [Foco] [Relaxar]  │ [Letras | Fila]   │
│  ──────────────  │                                                          │───────────────────│
│  SUAS PLAYLISTS +│  Ouvir novamente                                         │  past line soft   │
│  [♥] Curtidas    │  ┌────────────────────┐  ┌────────────────────┐          │  past line soft   │
│  [■] Foco Notur. │  │[Art] Track 1   3:42│  │[Art] Track 2   4:10│          │ ▌ACTIVE LYRIC     │
│  [■] Synthwave   │  └────────────────────┘  └────────────────────┘          │ ▌BRIGHT & BOLD    │
│  [■] Acústico    │  ┌────────────────────┐  ┌────────────────────┐          │  upcoming calm    │
│  [■] Gym Drive   │  │[Art] Track 3   2:58│  │[Art] Track 4   3:25│          │  upcoming calm    │
│  [■] Descobertas │  └────────────────────┘  └────────────────────┘          │  upcoming calm    │
│                  │                                                          │                   │
│                  │  Playlists recomendadas                                  │                   │
│                  │  ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐             │                   │
│                  │  │  Art  ▶│ │  Art   │ │  Art   │ │  Art   │             │                   │
│                  │  │ Title  │ │ Title  │ │ Title  │ │ Title  │             │───────────────────│
│                  │  └────────┘ └────────┘ └────────┘ └────────┘             │ ● LRCLIB • Sync   │
├──────────────────┴──────────────────────────────────────────────────────────┴───────────────────┤
│ [52px Art] Track Title      ♡  │    🔀  ⏮  [ ▶ ]  ⏭  🔁     │  🎤  ☰  🔊 ━━━●━  [● 68 MB Opus] │ 84px
│            Artist Name         │ 01:24 ━━━━━●━━━━━━━━ 03:56 │                                   │
└─────────────────────────────────────────────────────────────────────────────────────────────────┘
       228px                                  * (Min 460px)                         336px / 0px
```

### 3.3 Zone Specifications

#### A. Custom Titlebar (`Row 0`, `Height="52"`, bg `#090A0D`, bottom hairline `1px #1A1E27`)
- **`Grid ColumnDefinitions="228, *, 228"`** — symmetric outer columns keep the search bar strictly centered.
- **Left (`228px`, `Padding="16,0,8,0"`):**
  - Brand mark: 20×20 custom vector lyre-wave icon (`#E8A855`) + `"Aoidos"` (`14.5px SemiBold`, `#F3F5F8`, `LetterSpacing="0.03em"`).
  - Compact Back/Forward navigation buttons (`28×28`, `CornerRadius="6"`, muted `#646D7E`, `#F3F5F8` on hover when enabled).
- **Center (`*`):**
  - Centered Pill Search Bar (`MaxWidth="440"`, `Height="34"`, `CornerRadius="999"`, bg `#151820`, border `1px #252A38`, focus border `#E8A855`):
    - Left: 15×15 search icon (`#646D7E`)
    - Input: `"Buscar músicas, artistas, álbuns..."`
    - Right: Clear `×` button when query non-empty; otherwise subtle `/` shortcut chip (`#1D212C`, `10.5px`).
  - Typing navigates smoothly to `SearchView`; clearing returns to previous view.
- **Right (`228px`, right-aligned):**
  - Account / Status Chip (`Height="28"`, `CornerRadius="999"`, bg `#151820`, border `#252A38`, `Margin="0,0,8,0"`): 18×18 gold-tinted initial avatar (`I`) + `"Ian"` + subtle `"Local"`/`"Premium"` dot. (Phase 2 connects Google OAuth/InnerTube here.)
  - Custom Window Controls (`38×34` each, `CornerRadius="6"`): Minimize, Maximize/Restore, Close (`#D94853` hover bg + white icon).

#### B. Collapsible Left Navigation Sidebar (`Row 1, Col 0`, `Width="216"` expanded / `56` collapsed, bg `#0F1216`, right hairline `1px #1E242D`)
- **Collapse Toggle (`Height="32"`, top row or titlebar left):** Crisp `28×28` sidebar-toggle button (`RadiusSm`), transitions width smoothly (`220ms CubicEaseOut`).
- **Expanded Mode (`Width="216"`, Text-Only Editorial Calm):**
  - Primary nav (`Início`, `Mais Ouvidas`, `Biblioteca`) displays **text-only** (no leading icons) for clean editorial serenity: `Height="36"`, `CornerRadius="3"`, `Padding="14,0"`, `13.5px Medium`.
  - **Active State:** Background `#20D4A574` (soft sand wash) or `#1D232C`, crisp `2×16px` vertical indicator bar (`#D4A574`, `RadiusXs`) on left edge, text `#E4E7EC`.
  - **Playlists Header:** `"SUAS PLAYLISTS"` (`10.5px SemiBold`, uppercase, `#758090`, `LetterSpacing="0.08em"`) + subtle `+` button (`24×24`, `RadiusSm`).
  - **Playlist Rows:** Clean text-only list (`Height="38"`, `CornerRadius="3"`, `Padding="14,0"`): Title (`13px Medium`, ellipsis) + subtle count (`"24"`, `11px #758090`). Pinned first item: **Músicas Curtidas** with subtle `#7FA89B` dot accent.
- **Collapsed Mode (`Width="56"`, Icon-Only Compact Rail):**
  - Primary nav renders centered `18×18` minimalist vector icons only (`Início`, `Resonance Peaks` for `Mais Ouvidas`, `Biblioteca`), `36×36` hit target, `CornerRadius="3"`, with native tooltip showing the PT-BR label.
  - Playlists section renders the pinned `Chill Vibe` icon (`#7FA89B`) + compact `28×28` `CoverArtControl` (`RadiusSm`) monogram tiles with tooltips.

#### C. Center Content Viewport (`Row 1, Col 1`, `Width="*"`, `MinWidth="460"`, bg `#0F1116`)
- **Layer 0 (Ambient Glow):** `Border Height="260" VerticalAlignment="Top" IsHitTestVisible="False"` filled with a `RadialGradientBrush` (`Center="35%,0%"`, `RadiusX="0.75"`, `RadiusY="1.0"`): stop 0 = `DynamicAmbientColor` at `10%` alpha (`#1A......`), stop 1 = `Transparent`.
- **Layer 1 (Active View):** `TransitioningContentControl` hosting the active view (`HomeView`, `TopPlayedView`, `LibraryView`, `SearchView`, `PlaylistDetailView`) with `180ms CrossFade`. Each view uses a single vertical `ScrollViewer` with `Padding="28,22,28,32"` and a slim auto-hiding `6px` rounded scrollbar.

#### D. Right Always-Visible Lyrics & Queue Panel (`Row 1, Col 2`, `Width="336"` open / `0` collapsed, bg `#0C0E12`, left hairline `1px #1A1E27`)
- **Open by default on startup** so lyrics are genuinely always visible without hiding behind a modal or fullscreen switch.
- **Top Header (`Padding="16,14,16,12"`, bottom hairline `1px #1A1E27`):**
  - Compact Current Track strip: `40×40` `CoverArtControl` (`CornerRadius="8"`) + Title (`13.5px SemiBold`, ellipsis) + Artist (`12px #A0A8B8`).
  - Segmented Switcher (`Height="30"`, `CornerRadius="8"`, bg `#151820`, `Padding="3"`): two equal tabs **`Letras`** | **`Fila`** (active pill `#222736`, text `#F3F5F8`).
- **Lyrics Mode (`Letras`):**
  - `ScrollViewer` with `Padding="20,24,20,48"` and top/bottom soft edge fade overlays (`28px` height `LinearGradientBrush` from `#0C0E12` to `Transparent`, `IsHitTestVisible="False"`).
  - Each `LyricLine` is a clickable button (`SeekToLineCommand`) with `Padding="10,6"`, `CornerRadius="8"`, `Margin="0,3"`:
    - **Active line:** `19.5px Bold`, `#FAFBFD`, `Scale(1.03)` anchored `0%,50%`, subtle `3px` warm gold left accent bar (`#E8A855`), soft background glow `#12E8A855`.
    - **Past line:** `16.5px Medium`, `#525A69`, `Opacity="0.68"`.
    - **Upcoming line:** `16.5px Medium`, `#8B94A6`, `Opacity="0.88"`.
    - **Hover (any line):** `Opacity="1.0"`, bg `#12FFFFFF`, cursor `Hand` — invites click-to-seek.
    - **Instrumental line (`IsInstrumental == true`):** subtle `•  •  •` centered/left indicator.
  - **Auto-Scroll Intelligence:** Automatically scrolls the active line to ~35% from top of the viewport on line change. If the user manually scrolls (`PointerWheelChanged`), pauses auto-scroll for 5s and reveals a sleek floating pill `"Voltar à letra"` at the bottom of the lyrics scroll area.
  - **Footer (`Height="34"`, top hairline `1px #1A1E27`, `Padding="16,0"`):**
    - Left: subtle source pill (`● Sincronizado • LRCLIB` or `YouTube Music`, `11px #646D7E`).
    - Right: font-size toggle or sync indicator icon.
- **Queue Mode (`Fila`):**
  - `"Tocando agora"` single highlighted track card + `"A seguir"` virtualized list of queued tracks (click to jump, clear/shuffle queue action).

#### E. Persistent Bottom Player Dock (`Row 2`, `Height="84"`, bg `#13171D`, top hairline `1px #1E242D`)
- **`Grid ColumnDefinitions="1*, 1.45*, 1*"`**, `Padding="16,0"`.
- **Left (`Now Playing`):**
  - `52×52` `CoverArtControl` (`CornerRadius="4"`, `1px #2A323F` hairline).
  - Track info stack (`Margin="12,0,10,0"`, `MaxWidth="210"`): Title (`14px SemiBold`, `#E4E7EC`, ellipsis) + Artist (`12.5px #9CA5B3`, ellipsis).
  - Calm Vibe / Like button (`32×32`, `CornerRadius="3"`, custom soundwave-aura glyph: resting `#C4CCD8` → active `#7FA89B` Muted Sage Mist with gentle scale settle).
- **Center (`Transport & Seekbar`):**
  - **Row 0 (Transport controls, centered, `Spacing="12"`):**
    - Shuffle (`30×30`, `CornerRadius="3"`; resting `#C4CCD8`, active `#D4A574` + `2px` underline/dot)
    - Previous (`32×32`, `CornerRadius="3"`; resting `#C4CCD8`, hover `#E4E7EC`)
    - **Play / Pause Primary Button** (`38×38`, `CornerRadius="4"`, bg `BrushPlayFabBg` `#D4A574`, hover `#E0B88D`, pressed `#BC8D5D`, explicit icon foreground `BrushPlayFabIcon` `#0C0E11` — guaranteed `8.4:1` contrast, never white-on-white)
    - Next (`32×32`, `CornerRadius="3"`; resting `#C4CCD8`, hover `#E4E7EC`)
    - Repeat (`30×30`, `CornerRadius="3"`; Off / All / One; resting `#C4CCD8`, active `#D4A574`)
  - **Row 1 (Always-Legible Slim Seekbar, `MaxWidth="540"`, `Margin="0,5,0,0"`):**
    - Elapsed time (`Width="38"`, right-aligned, `11px #9CA5B3`, tabular nums)
    - Custom `SlimSeekSlider` (`Height="16"` hit target, `4px` track `BrushSliderTrack` `#2F3846` `CornerRadius="2"`, active fill `BrushSliderFill` `#D4A574`, **always-visible** `10×10` `BrushSliderThumb` `#E4E7EC` thumb with `1.5px` `#0C0E11` border ring scaling smoothly to `12×12` on hover/drag)
    - Total time (`Width="38"`, left-aligned, `11px #9CA5B3`, tabular nums)
- **Right (`Utilities & Lightweight Badge`):**
  - Lyrics Toggle (`32×32`, `CornerRadius="3"`, resting `#C4CCD8`, active `#20D4A574` bg + `#D4A574` icon)
  - Queue Toggle (`32×32`, `CornerRadius="3"`, resting `#C4CCD8`, active when right pane is on `Fila`)
  - Mute button (`28×28`, `CornerRadius="3"`, `#C4CCD8`) + Always-Legible Volume Slider (`Width="88"`, `4px` track `#2F3846`, fill `BrushSliderFillVolume` `#7FA89B` → `#D4A574` on hover, always-visible `10×10` `#E4E7EC` thumb)
  - **Native Efficiency Badge (`Height="24"`, `CornerRadius="3"`, bg `#161B22`, border `#2A323F`, `Padding="8,0"`, `Margin="8,0,0,0"`):**
    - `6×6` `#7FA89B` sage dot + live RAM readout (`64 MB`) + subtle divider + quality tag (`Opus 256k`) in `10.5px #9CA5B3`. Updated once every 3s via `Environment.WorkingSet`.

---

## 4. Core Views & Component Inventory

### 4.1 Home View (`HomeView.axaml` — `Início`)
1. **Header & Mood Chips:**
   - Time-aware greeting (`"Bom dia"`, `"Boa tarde"`, `"Boa noite"`) in `FontDisplay`.
   - Horizontal wrap/row of calm filter pills (`Tudo`, `Foco`, `Relaxar`, `Energia`, `Noite`) — `Height="30"`, `CornerRadius="999"`, bg `#151820`, active bg `#F3F5F8` with `#090A0D` text. Clicking filters the feed cleanly.
2. **Section 1 — `Ouvir novamente` (Quick Picks Grid):**
   - `UniformGrid Columns="2"` (8 compact tracks = 4 rows × 2 columns, `Spacing="10"`).
   - **QuickPickCard (`Height="58"`, `CornerRadius="8"`, bg `#14171F`, hover `#1D212C`):**
     - `44×44` `CoverArtControl` (`CornerRadius="6"`) with hover dark scrim (`#88000000`) + centered crisp play/pause glyph.
     - Title (`13.5px SemiBold`; turns `#E8A855` when currently playing) + Artist • Album (`12px #A0A8B8`).
     - Right side: Hover-revealed Heart icon + tabular duration (`03:42`).
3. **Section 2 — `Playlists recomendadas` (Horizontal Editorial Cards):**
   - Horizontal `ScrollViewer` (`HorizontalScrollBarVisibility="Auto"`) with `Spacing="16"`.
   - **EditorialPlaylistCard (`Width="172"`, `Padding="12"`, `CornerRadius="14"`, bg `#14171F`, hover `#1D212C`, border `1px #1A1E27` → hover `#2C3242`):**
     - `148×148` `CoverArtControl` (`CornerRadius="10"`).
     - **Hover Play FAB:** `38×38` circular `#E8A855` button anchored bottom-right (`Margin="0,0,8,8"`) with `Opacity 0→1` and `TranslateY(8→0)` on card hover.
     - Title (`14px SemiBold`, 1 line ellipsis) + Subtitle (`12px #8B94A6`, 2 lines max).
4. **Section 3 — `Mais ouvidas` (Ranked Compact List):**
   - Top 5 tracks on Home with `"Ver tudo →"` subtle link navigating to `TopPlayedView`.
   - Each **TrackRow (`Height="52"`, `CornerRadius="8"`, `Padding="10,0"`):**
     - Rank column (`Width="28"`, `"01"`, `"02"` in muted tabular font; swaps to Play icon on hover or gold indicator when playing).
     - `38×38` `CoverArtControl` (`CornerRadius="6"`).
     - Title + Artist stack (`*`).
     - Play count caption (`"148 plays"`, `12px #646D7E`, `Width="84"`).
     - Heart toggle (`30×30`) + Duration (`Width="44"`, right-aligned).
5. **Section 4 — `Mixes para você` (Personal Mixes):**
   - Horizontal row of `196px`-wide cards with distinct mood-tinted covers (*Supermix*, *Foco Profundo*, *Replay Recente*, *Descoberta Noturna*) and hover Play FAB.

### 4.2 Secondary Views
- **`TopPlayedView` (`Mais Ouvidas`):** Header banner with `"Tocar tudo"` (`#E8A855` gold pill) + `"Aleatório"` (outlined pill), followed by full ranked track list.
- **`LibraryView` (`Biblioteca`):** Segmented filter bar (`Playlists` | `Músicas Curtidas` | `Histórico`), rendering either a `WrapPanel` of `EditorialPlaylistCard`s or a virtualized list of `TrackRow`s.
- **`SearchView` (`Busca`):** Instant live filtering across tracks & playlists. Shows **"Melhor resultado"** (wide hero card `Height="116"` with 84×84 art + Play button) next to top matching tracks, plus a matching playlists strip. Empty state displays calm prompt & quick suggestion chips.
- **`PlaylistDetailView`:** Artwork-tinted header (`164×164` cover + `"PLAYLIST"` overline + Display title + description + track count/total length + `Tocar` & `Aleatório` buttons), followed by full interactive `TrackRow` list.

### 4.3 `CoverArtControl` (Zero-Network Phase 1 Polish)
To ensure Phase 1 looks like a flagship desktop product with zero broken images before Phase 2 adds InnerTube image caching:
- Custom lightweight Avalonia `UserControl` accepting `ImageUrl`, `StartHex`, `EndHex`, `Monogram`, and `CornerRadius`.
- When `ImageUrl` is null/empty, renders a rich diagonal `LinearGradientBrush` (`StartHex` → `EndHex`) with a subtle translucent geometric ring/wave accent (`12%` white `Path`) and optional crisp monogram/icon (`Músicas Curtidas` renders a soft vector heart).
- In Phase 2, simply binds async-decoded `Bitmap` over the gradient placeholder with a `200ms` fade-in.

---

## 5. Motion & Micro-Interaction Spec (GPU-Cheap Avalonia Transitions)

All transitions strictly target Skia-cheap properties (`Opacity`, `RenderTransform`, `Background`, `BorderBrush`, `Foreground`). **Zero idle animation loops.**

| Interaction | Target Property | From → To | Duration | Easing |
| :--- | :--- | :--- | :--- | :--- |
| Button / Nav hover | `Background`, `Foreground` | Surface → Hover | `150ms` | `CubicEaseOut` |
| Card / Track row hover | `Background`, `BorderBrush` | `#14171F` → `#1D212C` | `180ms` | `CubicEaseOut` |
| Card Play FAB reveal | `Opacity` + `RenderTransform` | `0` → `1`, `translateY(8px)` → `0` | `200ms` | `CubicEaseOut` |
| Play/Pause primary button | `RenderTransform` | `scale(1)` → `1.06` hover / `0.94` press | `140ms` | `CubicEaseOut` |
| Heart / Like toggle | `RenderTransform`, `Foreground` | `scale(1)` → `1.18` → `1`, `#8B94A6` → `#F06A7B` | `200ms` | `CubicEaseOut` |
| View navigation switch | `TransitioningContentControl` | `CrossFade` | `180ms` | `CubicEaseOut` |
| Lyrics panel collapse/expand | `Width` (`336` ↔ `0`), `Opacity` | Smooth side glide | `240ms` | `CubicEaseOut` |
| Synced lyric active focus | `Opacity`, `Foreground`, `RenderTransform` | `0.85` → `1.0`, `scale(1.0)` → `1.03` (`0%,50%`) | `260ms` | `CubicEaseOut` |
| Lyrics auto-scroll | `ScrollViewer.Offset.Y` | Current → active line target (`~35%` viewport height) | `260ms` | `CubicEaseOut` (one-shot interpolation) |
| Seekbar thumb reveal | `Opacity`, `RenderTransform` | `0` → `1`, `scale(0.7)` → `1.0` | `140ms` | `CubicEaseOut` |
| Dynamic ambient tint | `SolidColorBrush.Color` / Gradient | Prev track accent → Next track accent | `420ms` | `CubicEaseOut` |

### Key AXAML Implementation Patterns

**Hover-Revealed Play FAB on Cards:**
```xml
<Style Selector="Button.playlist-card Border.play-fab">
  <Setter Property="Opacity" Value="0" />
  <Setter Property="RenderTransform" Value="translateY(8px)" />
  <Setter Property="Transitions">
    <Transitions>
      <DoubleTransition Property="Opacity" Duration="0:0:0.20" Easing="CubicEaseOut" />
      <TransformOperationsTransition Property="RenderTransform" Duration="0:0:0.22" Easing="CubicEaseOut" />
    </Transitions>
  </Setter>
</Style>
<Style Selector="Button.playlist-card:pointerover Border.play-fab">
  <Setter Property="Opacity" Value="1" />
  <Setter Property="RenderTransform" Value="translateY(0px)" />
</Style>
```

**Synced Lyric Line Focus:**
```xml
<Style Selector="Button.lyric-line">
  <Setter Property="RenderTransformOrigin" Value="0%,50%" />
  <Setter Property="RenderTransform" Value="scale(1)" />
  <Setter Property="Opacity" Value="0.86" />
  <Setter Property="Foreground" Value="{DynamicResource BrushLyricUpcoming}" />
  <Setter Property="Transitions">
    <Transitions>
      <DoubleTransition Property="Opacity" Duration="0:0:0.26" Easing="CubicEaseOut" />
      <TransformOperationsTransition Property="RenderTransform" Duration="0:0:0.28" Easing="CubicEaseOut" />
      <BrushTransition Property="Foreground" Duration="0:0:0.26" Easing="CubicEaseOut" />
    </Transitions>
  </Setter>
</Style>
<Style Selector="Button.lyric-line.past">
  <Setter Property="Opacity" Value="0.62" />
  <Setter Property="Foreground" Value="{DynamicResource BrushLyricPast}" />
</Style>
<Style Selector="Button.lyric-line.active">
  <Setter Property="Opacity" Value="1.0" />
  <Setter Property="FontSize" Value="19.5" />
  <Setter Property="FontWeight" Value="Bold" />
  <Setter Property="Foreground" Value="{DynamicResource BrushLyricActive}" />
  <Setter Property="RenderTransform" Value="scale(1.03)" />
</Style>
```

### Runtime CPU/RAM Discipline
- **Playback tick:** Runs at `100ms` (10 Hz) **only when `IsPlaying == true`**, paused immediately on `Pause()` or end of track.
- **Lyric lookup:** O(log n) binary search on sorted `LyricLine.Timestamp` — only notifies UI when `ActiveLineIndex` actually changes.
- **RAM telemetry:** Lightweight `DispatcherTimer` every `3000ms` reading `Environment.WorkingSet / (1024 * 1024)`.
- **No continuous background animations:** Zero idle CPU wakeups when music is paused.

---

## 6. Phase 1 MVVM Architecture & Exact File Map

### 6.1 NuGet Packages (`Aoidos.Desktop.csproj`)
Add to `src/Aoidos.Desktop/Aoidos.Desktop.csproj` (`OutputType="WinExe"` for clean Windows launch without console window):
- `Avalonia` (`11.2.5` or latest 11.2.x)
- `Avalonia.Desktop` (`11.2.5`)
- `Avalonia.Themes.Fluent` (`11.2.5`)
- `Avalonia.Fonts.Inter` (`11.2.5`)
- `Avalonia.Diagnostics` (`11.2.5`, `Condition="'$(Configuration)' == 'Debug'"`)
- `CommunityToolkit.Mvvm` (`8.4.0` or `8.3.2`)

*(Keep `Aoidos.Core` and `Aoidos.Audio` pure .NET 8 with zero UI dependencies.)*

### 6.2 Project & File Blueprint

```text
src/
├── Aoidos.Core/
│   ├── Models/
│   │   ├── Track.cs                  # Id, Title, Artist, Album, Duration, PlayCount, IsLiked, MoodTag,
│   │   │                             # ArtworkUrl, AccentHex, CoverStartHex, CoverEndHex, Monogram, QualityLabel
│   │   ├── Playlist.cs               # Id, Title, Subtitle, Description, Category, Tracks, IsLikedCollection,
│   │   │                             # AccentHex, CoverStartHex, CoverEndHex, Monogram
│   │   ├── HomeSection.cs            # Id, Title, Subtitle, HomeSectionLayout enum, Tracks, Playlists
│   │   ├── LyricLine.cs              # Timestamp (TimeSpan), Text, IsInstrumental
│   │   ├── LyricsResult.cs           # TrackId, Source ("LRCLIB" | "YouTube Music"), IsSynced, IReadOnlyList<LyricLine>
│   │   ├── PlaybackState.cs          # RepeatMode enum (Off, All, One), PlaybackSnapshot record
│   │   └── SearchResult.cs           # Query, TopTrack, Tracks, Playlists
│   ├── Interfaces/
│   │   ├── IYtMusicClient.cs         # GetHomeFeedAsync, GetPlaylistsAsync, GetPlaylistByIdAsync,
│   │   │                             # GetMostPlayedAsync, GetLikedTracksAsync, SearchAsync, ToggleLikeAsync
│   │   ├── IAudioEngine.cs           # StateChanged, PositionChanged, TrackEnded; LoadAndPlayAsync,
│   │   │                             # PlayAsync, PauseAsync, TogglePlayPauseAsync, SeekAsync, SetVolume, SetMuted
│   │   └── ILyricsProvider.cs        # GetLyricsAsync(Track track, CancellationToken ct)
│   └── Services/
│       ├── MockYtMusicClient.cs      # Curated catalog (14 tracks, 6 playlists, 4 Home sections, mood filtering, search)
│       └── MockLyricsProvider.cs     # Realistically timed synced lyrics (8–16 lines per track) for live testing
│
├── Aoidos.Audio/
│   ├── Engines/
│   │   └── MockAudioEngine.cs        # Stopwatch-accurate playback clock (100ms tick while playing only),
│   │                                 # smooth play/pause/seek/volume/mute + TrackEnded event (Phase 3 swaps in libmpv)
│   └── Queue/
│       └── PlaybackQueueManager.cs   # CurrentTrack, Queue, QueueIndex, Shuffle, RepeatMode,
│                                     # PlayTrackAsync, PlayPlaylistAsync, NextAsync, PreviousAsync, QueueChanged
│
└── Aoidos.Desktop/
    ├── Program.cs                    # BuildAvaloniaApp().UsePlatformDetect().WithInterFont().LogToTrace()
    ├── App.axaml / App.axaml.cs      # FluentTheme Dark + Tokens + Icons + Controls; creates services & MainWindow
    ├── Themes/
    │   ├── Tokens.axaml              # All colors, brushes, radii, spacing, font sizes from Section 2
    │   └── Icons.axaml               # Clean 24x24 StreamGeometry icons (brand, nav, transport, lyrics, queue, heart, window)
    ├── Styles/
    │   └── Controls.axaml            # NavButton, PlaylistCard, QuickPickCard, TrackRow, PillInput, SlimSlider,
    │                                 # LyricLine, PrimaryPlayButton, WindowCaptionButton, ThinScrollBar
    ├── Controls/
    │   └── CoverArtControl.axaml/.cs # Gradient + subtle motif/monogram fallback & future async Bitmap slot
    ├── Converters/
    │   ├── TimeSpanToStringConverter.cs   # mm:ss formatting
    │   ├── HexToBrushConverter.cs         # Converts AccentHex/CoverStartHex strings to cached SolidColorBrush
    │   ├── EqualityToBoolConverter.cs     # Active nav/tab/track matching
    │   └── RankFormatConverter.cs         # 1 -> "01"
    ├── ViewModels/
    │   ├── ViewModelBase.cs          # Inherits ObservableObject
    │   ├── MainWindowViewModel.cs    # ActiveNav, CurrentViewModel, SearchQuery, IsLyricsPanelOpen (default true),
    │   │                             # DynamicAmbientHex, GreetingText, SidebarPlaylists, MemoryUsageLabel, Navigation commands
    │   ├── PlayerBarViewModel.cs     # CurrentTrack, IsPlaying, PositionSeconds, DurationSeconds, IsSeeking guard,
    │   │                             # Volume, IsMuted, IsShuffle, RepeatMode, TogglePlayPause/Next/Prev/Like/Seek commands
    │   ├── LyricsPanelViewModel.cs   # ActiveRightTab (Lyrics|Queue), LyricLineViewModels (IsActive, IsPast),
    │   │                             # ActiveLineIndex, LyricsSourceBadge, SeekToLineCommand, UpNextQueue
    │   ├── HomeViewModel.cs          # SelectedMood, MoodChips, QuickPicks, RecommendedPlaylists, MostPlayed, PersonalMixes
    │   ├── TopPlayedViewModel.cs     # Full ranked track list + PlayAll / ShuffleAll
    │   ├── LibraryViewModel.cs       # ActiveLibraryTab (Playlists|Liked|History) + filtered items
    │   ├── SearchViewModel.cs        # Instant query results (TopTrack, Tracks, Playlists)
    │   └── PlaylistDetailViewModel.cs# Selected Playlist hero + Track list + PlayAll / ShuffleAll
    └── Views/
        ├── MainWindow.axaml/.cs      # Custom titlebar, drag/maximize handlers, 3-col shell + PlayerBar dock
        ├── SidebarView.axaml/.cs     # Nav rail + scrollable user playlists
        ├── PlayerBarView.axaml/.cs   # Persistent 84px playback dock + seekbar drag/click wiring
        ├── LyricsPanelView.axaml/.cs # Collapsible 336px synced lyrics & queue pane + smooth active-line auto-scroll
        ├── HomeView.axaml/.cs        # Greeting, moods, Quick Picks 2-col grid, Playlists, Most Played, Mixes
        ├── TopPlayedView.axaml/.cs   # Full Mais Ouvidas view
        ├── LibraryView.axaml/.cs     # Biblioteca view
        ├── SearchView.axaml/.cs      # Busca view
        └── PlaylistDetailView.axaml/.cs # Playlist detail view
```

### 6.3 Key Contracts (Exact C# Signatures)

```csharp
namespace Aoidos.Core.Interfaces;

public interface IYtMusicClient
{
    Task<IReadOnlyList<HomeSection>> GetHomeFeedAsync(string? moodFilter = null, CancellationToken ct = default);
    Task<IReadOnlyList<Playlist>> GetUserPlaylistsAsync(CancellationToken ct = default);
    Task<Playlist?> GetPlaylistByIdAsync(string playlistId, CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetMostPlayedAsync(CancellationToken ct = default);
    Task<IReadOnlyList<Track>> GetLikedTracksAsync(CancellationToken ct = default);
    Task<SearchResult> SearchAsync(string query, CancellationToken ct = default);
    Task<bool> ToggleLikeAsync(string trackId, CancellationToken ct = default);
}

public interface IAudioEngine : IDisposable
{
    Track? CurrentTrack { get; }
    bool IsPlaying { get; }
    TimeSpan Position { get; }
    TimeSpan Duration { get; }
    double Volume { get; } // 0.0 - 1.0
    bool IsMuted { get; }

    event Action<Track?>? TrackChanged;
    event Action<bool>? PlaybackStateChanged;
    event Action<TimeSpan>? PositionChanged;
    event Action? TrackEnded;

    Task LoadAndPlayAsync(Track track, CancellationToken ct = default);
    Task PlayAsync(CancellationToken ct = default);
    Task PauseAsync(CancellationToken ct = default);
    Task TogglePlayPauseAsync(CancellationToken ct = default);
    Task SeekAsync(TimeSpan position, CancellationToken ct = default);
    void SetVolume(double volume);
    void SetMuted(bool muted);
}

public interface ILyricsProvider
{
    Task<LyricsResult?> GetLyricsAsync(Track track, CancellationToken ct = default);
}
```

### 6.4 Phase 1 Acceptance Checklist
- [ ] `dotnet build Aoidos.sln` compiles cleanly with zero errors/warnings.
- [ ] Launches into custom borderless dark obsidian shell (`1360×840`), window drag & min/max/close buttons work smoothly.
- [ ] First track is preloaded (or playable in 1 click) with live `MockAudioEngine` advancing seekbar + highlighting synced lyrics line-by-line in real time.
- [ ] Clicking any lyric line seeks playback immediately and updates active line emphasis.
- [ ] Lyrics panel collapses/expands smoothly (`336px ↔ 0px`) via the player dock toggle; switching between `Letras` and `Fila` works seamlessly.
- [ ] Navigation across `Início`, `Mais Ouvidas`, `Biblioteca`, `Playlists`, and live titlebar `Busca` works with `180ms` crossfade.
- [ ] Card hover Play FAB reveals smoothly, album ambient glow shifts per track, and live RAM telemetry pill displays actual process memory.

<p align="center">
  <img src="reffloat-icon.svg" alt="RefFloat Icon" width="72" height="72" />
</p>

# RefFloat

A lightweight, native Windows always-on-top multi-board infinite canvas reference viewer built for illustrators and digital artists on **.NET 10 WPF**.

RefFloat keeps your reference sheets floating smoothly above Krita, Photoshop, CSP, or Blender with minimal UI chrome, Krita-style color picking, smart alignment guides, and automatic memory management.

---

## Download (Windows 10 / 11 x64)

- Download **`RefFloat.exe`** from the [**Latest Release**](../../releases/latest).
- **Requirements**: Windows 10/11 (x64) with [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (framework-dependent single-file binary, ~2.5 MB).
- **Verify SHA-256** (`v1.0.0`):
  ```text
  EDAA6E1F4C8A6DE65DFCFE8ED1D7F01F8C95593CD88D9618E7F3C7AD182BF08A
  ```
- **Privacy & Network Behavior**: RefFloat stores all workspace boards and cached PNGs locally under `%TEMP%\RefFloat\cache`. It performs **no telemetry** and only makes outbound HTTP requests when you explicitly drag a remote `<img>` URL from a web browser onto the canvas.

---

## Key Features

### Multi-Board Infinite Canvas & Auto-Hiding UI
- **Independent Boards**: Each thumbnail card at the bottom represents a separate infinite canvas board (`Board 1`, `Board 2`, …) with its own camera pan/zoom and image layout. Double-click the board title in the top bar (or press `F2`) to rename it.
- **Uncluttered Auto-Hiding Chrome**: The top floating toolbar slides in only when hovering near the top edge, and the bottom board strip slides in only when hovering near the bottom edge (collapsing completely when idle so the canvas owns 100% of the viewport below the 38px header).
- **Cursor-Anchored Zoom & Smooth Pan**: Scroll wheel zooms cleanly (`0.05×`–`10×`) around the cursor over an adaptive dot grid; drag empty canvas, middle-drag, or hold `Space` to pan anywhere.

### Krita-Style Hold-`Ctrl` Zoom Eyedropper
- **Zero-Click Activation**: Hold **`Ctrl`** while hovering over RefFloat (even while Krita or another painting app has focus) to open a crisp **`9×9` nearest-neighbor pixel zoom loupe** with a high-contrast center target reticle and live `#RRGGBB` readout.
- **Auto-Copy to Clipboard**: Left-click while holding `Ctrl` (or toggle permanent Eyedropper mode with **`I`**) to sample the pixel and immediately copy uppercase `#RRGGBB` hex to your clipboard. Inverse-rotates and honors horizontal flips for pixel-accurate sampling.
- **Touchpad Pinch Safe**: Includes a short hold guard and post-wheel suppression so two-finger Precision Touchpad pinch-zooming never triggers the color picker accidentally.

### Arrangement, Smart Snapping & Rotation
- **Smart Snapping (`S`)**: Automatically snaps moving images' **Left / Center / Right** and **Top / Center / Bottom** edges (including flush alignment) to sibling images with `1px` screen-space dashed guides, falling back to the `28px` world grid. Guidelines appear only once you start dragging (`≥ 3px`). Hold `Ctrl` mid-drag to move freely.
- **Multi-Select & Marquee**: Hold **`Shift` + drag** empty canvas for marquee selection, **`Shift + Click`** to toggle items, or **`Ctrl + A`** to select all and move, flip, rotate, or delete groups together.
- **Image Transform & Rotation**: Corner handles lock aspect ratio during resize; **`Alt + Drag`** any corner handle rotates smoothly around center (`15°` magnetic snap when Snap is enabled), or use **`Q` / `E`** (`±90°`), **`Shift+Q` / `Shift+E`** (`±15°`), and **`Shift+R`** (reset `0°`).
- **Undo / Redo (`Ctrl + Z` / `Ctrl + Y`)**: Per-board metadata undo/redo stack (up to 40 steps covering drop/paste, move, resize, rotate, flip, and delete).

### Drag-In, Outbound PNG Transfer & Always-on-Top Lock
- **Drag In or Paste**: Drop local files (`PNG`, `JPG`, `WebP`, `GIF`, `BMP`, `TIFF`), browser images (`CF_HTML` / URLs / base64 data URIs), or paste (`Ctrl + V`) straight from clipboard.
- **Drag Out to Other Apps**: **`Alt + Drag`** an image (or drag its top-right export handle) to drop a normalized PNG directly into Krita, folders, or other Windows apps.
- **Click-Through Lock Mode (`Ctrl + Alt + T`)**: Makes the main canvas mouse-transparent over your painting area while keeping a tiny `28×28` clickable padlock badge floating in the top-right corner so you can unlock anytime with a single click or hotkey.
- **Lightweight Memory Management**:
  - Caps ingested assets cleanly (`4096px` max dimension, `1280px` board decode width, `96px` JPEG board covers).
  - Unloads off-board bitmaps when switching boards and swaps far off-screen items to thumbnails on large (`> 16`-item) boards.
  - Minimizing sends RefFloat to the Windows System Tray, unloads decoded bitmaps, and trims the OS working set; closing (`×`) flushes workspace state cleanly, prunes orphaned cache files, and exits completely.

---

## Shortcuts & Controls

| Action | Shortcut / Gesture |
| --- | --- |
| Pan Canvas | Drag empty area / Middle-drag / `Space` + Drag / `P` |
| Zoom Canvas | Mouse Wheel (or Touchpad Pinch) |
| Fit Board to View | `R` / `0` / Double-click empty canvas |
| Eyedropper (`#RRGGBB` + Zoom Loupe) | Hold **`Ctrl`** + Hover & Click, or toggle **`I`** |
| Multi-Select Marquee / Toggle / All | **`Shift`** + Drag empty canvas / **`Shift`** + Click / `Ctrl + A` |
| Free Move (Bypass Snap) | Hold `Ctrl` *while* dragging an image |
| Toggle Smart Snapping | `S` |
| Undo / Redo | `Ctrl + Z` / `Ctrl + Y` (or `Ctrl + Shift + Z`) |
| Flip Horizontal | `H` |
| Rotate ±90° / ±15° / Reset | `Q` / `E` · `Shift + Q` / `Shift + E` · `Shift + R` (or `Alt + Corner Drag`) |
| Transfer PNG Out to App/Folder | `Alt + Drag` image (or use top-right handle) |
| Paste / Copy Selected Image | `Ctrl + V` / `Ctrl + C` |
| Delete Selected | `Del` |
| New / Next / Prev / Rename Board | `Ctrl + N` / `Ctrl + Right` / `Ctrl + Left` / `F2` |
| Toggle Bottom Strip / Always-on-Top | `B` / `T` |
| Lock Click-Through Mode | `Ctrl + Alt + T` (or click floating lock icon) |

---

## Build & Test from Source

Requires [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) on Windows 10/11:

```powershell
# Run all unit tests (xUnit)
dotnet test RefFloat.Tests/RefFloat.Tests.csproj --verbosity minimal

# Publish single-file Windows x64 binary
dotnet publish RefFloat/RefFloat.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o ./release
```

---

## Project Structure

```text
RefFloat/
├── LICENSE
├── README.md
├── reffloat-icon.svg
├── RefFloat/
│   ├── RefFloat.csproj          # .NET 10 WPF + System Tray app (SixLabors.ImageSharp)
│   ├── App.xaml(.cs)            # Dark monochrome studio styles, ContextMenus, lifecycle
│   ├── MainWindow.xaml(.cs)     # Infinite canvas, loupe preview, marquee, auto-hiding chrome
│   ├── LockBadgeWindow.cs       # Independent clickable padlock overlay in click-through mode
│   ├── Models/CanvasModels.cs   # BoardSession & CanvasImageItem observable models
│   └── Services/
│       ├── ColorSampler.cs      # Direct BGRA/PBGRA sampling, rotation math & 9x9 loupe buffer
│       ├── ImageDropParser.cs   # CF_HTML, URL, Google imgres unwrap, data URI & FileDrop parser
│       ├── SnapEngine.cs        # Edge/center object snapping & 28px grid fallback
│       ├── TempSessionStore.cs  # Persistent temp cache, boards.json atomic saves & cache GC
│       ├── TrayIconService.cs   # Windows Notification Area tray integration
│       ├── UndoHistory.cs       # Per-board metadata undo/redo stacks
│       └── Win32Helper.cs       # DWM modern chrome, WS_EX_TRANSPARENT, hotkey & RAM trim
└── RefFloat.Tests/              # xUnit tests covering ColorSampler, DropParser, SnapEngine, Store, Undo
```

---

## License

Licensed under the [MIT License](LICENSE).

# Plutonium — EPUB Reader

![Plutonium logo](assets/plutonium_logo.png)

Plutonium is a calm, personal EPUB reader for **Windows 10/11**, built with
**C# + .NET 8 + WinUI 3 (Windows App SDK)**. Book content is rendered in a
**WebView2** control, with reading positions, highlights, notes, bookmarks and
statistics saved per book.

> **DRM-free only.** Plutonium reads standard, unprotected EPUB files. It does
> not support Adobe DRM or any other protected EPUBs — if you open one, you'll
> get a friendly message instead of a crash.
>
> **Windows 10/11 only.** (64-bit.)

## Download

Grab the latest build from the
[GitHub Releases](https://github.com/ab2024103-cmd/epubreader/releases) page:

- **`Plutonium-Setup.msi`** — installer. Installs to *Program Files*, adds
  Start Menu + desktop shortcuts, an uninstall entry in *Apps & features*, and
  registers Plutonium as a handler for `.epub` files ("Open with Plutonium"
  in the right-click menu, double-click to open).
- **`Plutonium-portable-win-x64.zip`** — portable build. Unzip anywhere and run
  `plutonium.exe`. No installation needed. Everything (including the Windows
  App SDK and WebView2 components Plutonium needs) is bundled in the folder.
- **`SHA256SUMS.txt`** — checksums for verifying your download.

Both builds are self-contained, so no separate .NET or Windows App SDK runtime
install is required. (The Microsoft Edge WebView2 *runtime* ships with Windows
11 and most Windows 10 PCs; if it's missing Plutonium will tell you.)

## Features

**Opening books**

- File picker (button or `Ctrl+O`), drag & drop onto the window,
  "Open with Plutonium" from Explorer's right-click menu, and
  `plutonium.exe "C:\path\book.epub"` from the command line
- EPUB 2 and EPUB 3 (nav-document and NCX tables of contents)
- **Tabs** — open several books in one window: title tab per book, `+` to add,
  `✕` or middle-click to close, `Ctrl+W` to close the current tab; switching
  tabs restores each book's exact reading position
- Recent files (last 10) on the home screen; corrupted/unreadable files and
  DRM-protected files get a friendly message, never a crash

**Reading**

- Three themes — **Dark**, **Light**, **Sepia** (`Ctrl+D` cycles), saved as your
  preference, with matching highlight colours per theme
- Text zoom (80–200%, `Ctrl+=`/`Ctrl+−` or toolbar `A+`/`A−`), line-spacing
  presets (tight/normal/relaxed), margin control, and single-page /
  double-page (two-column) layout
- Cover art shown when a book opens (toggleable in Settings)
- Click any embedded image for a lightbox: scroll to zoom, drag to pan, `Esc` to close
- Resizable window; sidebar and reading area reflow on resize
- Table-of-contents sidebar (`Ctrl+B`), jump-to-page box, previous/next chapter
  buttons, progress bar + "Page X of Y" + chapter name in the status bar
- Mouse wheel turns pages; scrolling past the end of a chapter moves to the
  next one (and back at the start)

**Annotation & study**

- Highlight selected text in **yellow, green, blue or pink** (toolbar swatches,
  the floating bar that appears on selection, or `Ctrl+H` for the last colour)
- Click a highlight to view/edit its **note** and colour; highlights and notes
  persist per book and you can **search within them**
- **Bookmarks**: `Ctrl+Shift+B` toggles a bookmark on the current page; the
  ★ Marks panel lists them with jump-to
- **Full-text search** across the whole book (plain text, no regex) with
  snippet results that jump to the match
- **Reading statistics** per book: time spent reading, furthest page reached,
  sessions, highlight/bookmark counts — shown in the Stats panel and persisted
  across sessions
- Auto-save: position saved on tab switch, on close, and every 30 seconds

**Settings** (`Ctrl+,`): default theme, font size, line spacing, margins,
column layout, show-cover-on-open, and a "clear all reading data" reset.
Keyboard shortcuts are documented in the help overlay (`Ctrl+/`) and in the
settings panel.

## Keyboard shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+O` | Open an EPUB file |
| `Ctrl+W` | Close the current tab |
| `Ctrl+D` | Cycle theme (Dark → Light → Sepia) |
| `Ctrl+F` | Focus search (plain-text, whole book) |
| `Ctrl+B` | Show / hide the sidebar |
| `Ctrl+,` | Open settings |
| `Ctrl+/` | Keyboard shortcut help |
| `Ctrl+Right` / `Ctrl+Left` | Next / previous chapter |
| `→` `↓` `PageDown` `Space` | Next page |
| `←` `↑` `PageUp` | Previous page |
| `Home` / `End` | Start / end of chapter |
| `Ctrl+Shift+B` | Bookmark / un-bookmark this page |
| `Ctrl+H` | Highlight the current selection |
| `Ctrl+=` / `Ctrl+−` | Increase / decrease text size |

## Troubleshooting

**Plutonium doesn't start at all** (double-clicking does nothing): the
process is dying before the window opens. Recent builds ship the VC++
runtime app-locally and write diagnostics to
`%APPDATA%\Plutonium\Logs\` (`startup.log` shows how far startup got;
`crash.log` has full exception details). If a previous session crashed,
Plutonium shows a dialog on the next launch with **Copy crash details**
and **Open log folder** buttons. Also make sure the free
[Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
is installed — without it, book pages can't be displayed (Plutonium
warns about this on the home screen).

## Where your data lives

Plutonium keeps everything under `%APPDATA%\Plutonium`:

- `settings.json` — preferences and the recent-files list
- `books\<id>.json` — per book: position, highlights, notes, bookmarks, stats

Deleting that folder (or using *Clear all reading data* in Settings) resets
Plutonium completely.

## Building from source

You'll need Windows 10/11 (64-bit), the .NET 8 SDK, and (for the installer)
the WiX Toolset. Visual Studio 2022 with the *Windows application development*
workload and the Windows 11 SDK works too — just open `Plutonium.sln`, pick the
**x64** platform, and press F5.

From the command line:

```powershell
# Build & run
dotnet build Plutonium.sln -c Release -r win-x64
dotnet run --project src\Plutonium\Plutonium.csproj -r win-x64

# Run the core-library tests (plain .NET 8, no Windows APIs)
dotnet test tests\Plutonium.Core.Tests\Plutonium.Core.Tests.csproj

# Publish the portable (self-contained) build
dotnet publish src\Plutonium\Plutonium.csproj -c Release -r win-x64 --self-contained true -o artifacts\publish\plutonium

# IMPORTANT: also copy the MSVC runtime dlls next to Plutonium.exe
# (vcruntime140.dll, msvcp140.dll, vcruntime140_1.dll, concrt140.dll from
# "C:\Program Files\Microsoft Visual Studio\2022\...\VC\Redist\MSVC\...\x64\Microsoft.VC143.CRT").
# 'dotnet publish' does not include them, and without them Plutonium fails
# to start on PCs that don't have the VC++ Redistributable installed.
# CI (.github/workflows/build.yml) does this copy automatically.

# Build the .msi installer (WiX 6; authoring schema is the v4 wxs namespace)
dotnet tool install --global wix --version 6.0.2
wix extension add -g WixToolset.UI.wixext/6.0.2
Copy-Item artifacts\publish\plutonium\* installer\publish\ -Recurse
wix build installer\Plutonium.wxs -o artifacts\Plutonium-Setup.msi -ext WixToolset.UI.wixext
```

Opening a book from the command line:

```powershell
.\plutonium.exe "C:\books\my-book.epub"
```

> Note on publishing: the publish is intentionally **not** trimmed/single-file.
> WinUI 3's XAML and Windows App SDK runtime need their files beside the exe,
> so the portable download is a zip containing `plutonium.exe` plus its
> runtime files — unzip and run, nothing to install.

## Project layout

```
src/
  Plutonium.Core/          Platform-neutral logic (.NET 8, unit-tested):
                           EPUB2/3 parser, theme palettes, JSON storage,
                           plain-text search, chapter HTML renderer + reader JS
  Plutonium/               WinUI 3 app (WindowsAppSDK):
                           MainWindow (toolbar/tabs/sidebar/WebView2),
                           settings & help dialogs, book/tab management
tests/
  Plutonium.Core.Tests/    xUnit tests incl. synthetic EPUB fixtures
installer/
  Plutonium.wxs            WiX installer: Program Files install, shortcuts,
                           .epub file association under HKCR
.github/workflows/
  build.yml                CI: test → build → publish → .msi → artifacts;
                           on a v* tag, also creates a GitHub Release
assets/
  plutonium_logo.png       Logo (open book + atom orbital rings, #60A5FA)
```

## Releases

CI (`.github/workflows/build.yml`) runs on every push to `main` and uploads
`Plutonium-Setup.msi`, `Plutonium-portable-win-x64.zip` and `SHA256SUMS.txt` as
workflow artifacts. Push a tag like `v1.0.0` to also publish a GitHub Release
with those files attached (the installer version is stamped from the tag
automatically).

## Notes

- Personal-use project — no accounts, no sync, no tracking; your books and
  notes never leave your PC.
- Only DRM-free EPUBs are supported, by design.

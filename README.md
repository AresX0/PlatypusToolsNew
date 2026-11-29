# 🦆 PlatypusTools

A comprehensive Windows system utility combining file management, media conversion, system cleanup, security tools, metadata editing, and 3D model creation into a single WPF application.

## ✨ Features

### 📁 File Management
- Duplicate file scanner with hash comparison
- Empty folder cleanup
- File renaming with pattern matching
- Folder hider (hide/unhide folders)

### 🎬 Multimedia
- **Image Converter** - Convert between formats including SVG output
- **Image Resizer** - Batch resize images
- **ICO Converter** - Create Windows icons
- **Batch Watermark** - Add watermarks to images
- **3D Model Editor** - Create and edit 3D models:
  - Convert SVG files to 3D printable STL/OBJ formats
  - Create basic shapes (Cube, Cylinder, Sphere, Pyramid, Cone)
  - Create 3D extruded text
  - Interactive viewport with mouse controls
  - Automatic image tracing for embedded raster SVGs
- **Video Converter** - Convert video formats with FFmpeg
- **Export Queue** - Encode queued media using the selected preset. Output
  extensions must match the preset; image sequences use a numbered pattern such
  as `frames_%06d.png`. Existing outputs are replaced after encoding succeeds;
  failed or cancelled encodes leave existing files intact. A file-move error
  can leave an image sequence partially updated, and older frames not generated
  by the new export are not deleted. Hardware presets require a compatible GPU
  and driver. Stop cancels an active export or a pending scheduled start.
- **Screen Recorder** - Record your screen to video:
  - Multiple codecs: H.264, H.265, VP9
  - Configurable frame rate (15-60 FPS)
  - System audio capture (record what you hear)
  - Global hotkeys (Ctrl+Shift+R/S)
  - 3-second countdown delay option
- **Audio Library** - Manage and tag audio files
  - 22 GPU-accelerated visualizer modes
  - Screensaver with all visualizer modes
  - **Platypus Remote** - Control from your phone:
    - Scan QR code to connect instantly
    - Install as PWA on iOS/Android
    - Real-time playback control via SignalR
    - Browse library and manage queue
    - Stream audio to your phone

    The embedded remote server only serves media from configured audio or media
    library folders. Paths that traverse symbolic links or other filesystem
    reparse points are rejected; add the actual folder to a library if needed.
    Remote vault access requires a stable authenticated identity. Only the
    identity that unlocked the vault can use it until it is locked again.

    The embedded remote server requires authentication. With no identity
    provider enabled, start the server, open **Settings → Remote Control →
    Secure Direct Pairing**, and generate a code for the browser or Remote
    Desktop client. Share it through a trusted channel: it expires after two
    minutes and can be used once. Pairing sessions last at most eight hours;
    **Revoke Sessions** ends pairing and Entra sessions. Verify self-signed
    certificate fingerprints through a separate trusted channel.

    Cloudflare tunnels verify the local HTTPS server certificate. After
    upgrading, restart the tunnel from PlatypusTools to regenerate its
    configuration. If the server certificate is renewed, restart the tunnel
    so it reloads the updated public certificate.

    Encrypted clipboard sync requires HTTPS with a Windows-trusted certificate,
    or a SHA-256 certificate fingerprint verified through a separate trusted
    channel for a self-signed peer. Plugin registry downloads require an HTTPS
    URL and a SHA-256 value; the registry itself must also be trusted.

### 🔧 System Tools
- Disk cleanup and space analyzer
- Startup manager
- Privacy cleaner
- System audit
- **Windows Update Repair** - Diagnose and fix Windows Update issues:
  - DISM health checks and repairs
  - SFC system file scan
  - Windows Update service restart
  - Component store cleanup
  - Modern troubleshooter integration (Windows 10/11)

### 🔒 Security
- Forensics analyzer with HTML export
- File shredder
- **Secure Browser** - A disposable, containerized research browser using a Tor gateway.
  Docker Desktop must be running in Linux-container mode with Compose available.
  Preparing the browser downloads and builds container images; starting it creates
  a local authenticated viewer. Stop or wipe the session to remove its temporary
  browser profile and downloads; bookmarks are retained. This reduces exposure but
  is not a guarantee of anonymity or protection against hostile sites.
- **AI Agent Defense** - Offline traffic and exposure analysis, hunting queries,
  and reviewable defense templates informed by linked public reports. Scores and
  thresholds are local heuristics, not source-prescribed detections. Generated
  policies and scripts must be reviewed before use. The optional posture check
  separately requests read-only Graph permissions and requires manual verification.
- **Policy Inspector** - Browse Global Secure Access JSON profiles and decode
  AppLocker or WDAC XML from a selected workspace or policy folder. These actions
  do not apply or deploy policies.
- **Intune app deployment** - Preview a `.intunewin` package and explicitly
  confirm creation of a new, unassigned Win32 app. A separate assignment preview
  resolves existing apps and groups from a JSON manifest, including symbolic
  group-to-ID mappings. Select only the ready rows to add; conflicting or existing
  assignments are not replaced. Uninstall assignments remove apps from targeted
  devices. Preview uses read-only Graph permissions; confirmed writes require app
  management permission and may require separate administrator consent. If an
  operation is interrupted or fails, inspect the tenant for partially created
  apps or assignments before retrying.

Remote vault access enforces configured TOTP. Windows Hello cannot be completed
through remote access, so configurations requiring it are rejected remotely;
unlock those vaults locally instead.

### 📋 Metadata
- Read and edit file metadata with ExifTool

## 📋 Prerequisites

PlatypusTools requires the following external tools to be installed on your system:

### Required Tools
- **FFmpeg** - Video/audio conversion and processing
  - The MSI bundles FFmpeg, ffprobe, and ffplay in `Tools\ffmpeg`.
  - Normal HLS playlists remain supported; the obsolete `hls+http(s)` URL syntax
    is no longer available in the security-updated FFmpeg bundle.
  - Download: https://ffmpeg.org/download.html
  - Windows: https://www.gyan.dev/ffmpeg/builds/
  - For other installations, add them to PATH or place them in the `Tools` folder.
  - Release maintainers: read the [FFmpeg build and source guide](scripts/ffmpeg/README.md).

- **ExifTool** - Metadata reading and writing
  - Download: https://exiftool.org/
  - Windows: https://exiftool.org/index.html#download
  - Add to PATH or place in `Tools/` folder

### Optional Tools
- **Docker Desktop with Compose** - Required only for Secure Browser
  - Download: https://www.docker.com/products/docker-desktop/
  - Use Linux containers and confirm the engine is running before preparing a session.

- **fpcalc** (AcoustID) - Acoustic fingerprinting for music recognition
  - Download: https://acoustid.org/fingerprinter
  - Windows: https://acoustid.org/fingerprinter
  - Used for audio library features

- **WebView2 Runtime** - For help and documentation display
  - Download: https://developer.microsoft.com/en-us/microsoft-edge/webview2/

**Note:** PlatypusTools will detect missing prerequisites on startup and provide download links if needed.

## �🚀 Installation

1. **Clone or download** this repository:
```powershell
git clone https://github.com/AresX0/PlatypusTools.git
```

2. **Install dependencies** (optional):
   - Download FFmpeg and extract to `Tools/` folder
   - Download ExifTool and extract to `Tools/` folder

3. **Run the application**:
```powershell
# Right-click and "Run with PowerShell"
# Or from terminal:
powershell -ExecutionPolicy Bypass -File PlatypusTools.ps1
```

**Releases:** Download packaged releases (zip or installer) from the GitHub Releases page. Release assets should include `PlatypusTools_Help.html` (or a release ZIP that contains it). When installing manually, place `PlatypusTools_Help.html` into `C:\ProgramFiles\PlatypusUtils\` so the app can open it via File → Help.

---

## 🔨 Building Releases

> **⚠️ IMPORTANT: Use ONLY the build script for releases**

```powershell
cd C:\Projects\PlatypusToolsNew
.\Build-Release.ps1
```

This script handles everything:
- Auto-increments version number
- Updates all version files
- Cleans and rebuilds everything
- Outputs MSI to `releases\PlatypusToolsSetup-vX.Y.Z.msi`

See [.github/copilot-instructions.md](.github/copilot-instructions.md) for detailed build rules.

---

See `PlatypusTools_Help.html` for full user documentation.

---

## 🎨 Open Source Attribution

PlatypusTools incorporates the following open source projects:

### Audio Visualization
- **projectM** - Open source music visualizer
  - Repository: https://github.com/projectM-visualizer/projectm
  - License: LGPL v2
  - Used for real-time audio spectrum and waveform visualization

### External Tools
- **FFmpeg** - Multimedia framework
  - Website: https://ffmpeg.org/
  - License: LGPL or GPL depending on the build; Gyan static builds use GPLv3
  - Usage: Video conversion, audio processing, format detection

- **ExifTool** - Metadata extraction and writing tool
  - Website: https://exiftool.org/
  - License: Perl Artistic License
  - Usage: Read/write metadata tags in media files

- **fpcalc** - Acoustic fingerprinter (by AcoustID)
  - Website: https://acoustid.org/
  - License: LGPL v2
  - Usage: Music recognition and duplicate detection

### .NET Libraries
- **MVVM Toolkit** - MVVM pattern implementation
  - License: MIT
  - Usage: ViewModel and data binding

- **SharpCompress** - Archive manipulation
  - License: MIT
  - Usage: ZIP, 7z, RAR extraction and creation

- **TagLibSharp** - Audio metadata library
  - License: LGPL v2
  - Usage: Audio tag reading and writing

For complete license information, see individual tool documentation and the LICENSE files in this repository.
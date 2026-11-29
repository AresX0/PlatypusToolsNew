# FFmpeg release build: required reading

The MSI bundles `ffmpeg.exe`, `ffprobe.exe`, and `ffplay.exe`. Do not replace
them with an arbitrary download: releases must retain the previous build's
capabilities except as explicitly approved below, and provide the complete
corresponding source for the exact executables, including linked libraries and
build materials.

## Build recipe

The files in this directory configure
[media-autobuild_suite](https://github.com/m-ab-s/media-autobuild_suite) for a
static GPLv3 Windows build. The recipe starts from the previous FFmpeg 8.0.1
configuration, updates FFmpeg to a security-maintained release, and enables
SVT-AV1 for the video export presets. Verify previous audio, video, filter,
protocol, device, and hardware-acceleration capabilities before shipping, with
only the approved legacy HLS exception described below.
The suite, FFmpeg, and SVT-AV1 revisions used by this recipe are:

| Component | Revision |
|-----------|----------|
| media-autobuild_suite | `a4a2b8eed0dc71ca43f612eee374e129965c0b6d` |
| FFmpeg 9.0.3 | `76c070aa057b590b75343e848f8b98b03c496572` |
| SVT-AV1 3.1.2 | `b33dcc56cc64fcb3b3569094af8ab1d0d81ab4c1` |
| NVIDIA codec headers 13.0.19.1 | `88fee5c37318c991a8762d423530f91681e32e3a` |
| SDL | `f0ba99fe51d116c88a200d0a5764fda5c6849e19` |

SVT-AV1 is pinned to the tested encoder revision. The NVIDIA headers are
pinned to SDK 13.0 to preserve the previous build's minimum Windows driver
requirement of 570.0; newer SDK 13.1 headers would require driver 610.0.
SDL is pinned to the revision tested with the suite; the next fetched revision
failed to compile.
Other dependencies are fetched by the suite; their exact revisions and
sources must be retained for each build. The FFmpeg 9.0.3 maintenance release includes security fixes
backported from newer FFmpeg, including fixes for the
[MACE6 decoder](https://ubuntu.com/security/CVE-2026-66039) and the
[DVB subtitle parser](https://ubuntu.com/security/CVE-2026-70628). It also
contains the upstream [Opus EOF fix](https://github.com/FFmpeg/FFmpeg/commit/618fc15e65f57c9ce25d4562f4b516129815608c)
by mux47.

The 9.0.3 maintenance branch also cherry-picks the upstream fixes cited for
CVE-2026-135706, -135709, -135722, -135723, -135725, -135734, -135736,
-135737, -135738, -135739, -135740, -135742, and -135743. Those fixes appear
in the [9.0.3 changelog](https://github.com/FFmpeg/FFmpeg/blob/76c070aa057b590b75343e848f8b98b03c496572/Changelog)
and the maintenance-branch commit messages identify their upstream commits.
Some advisories describe versions before 9.1 as affected without accounting
for this later maintenance release; verify the exact source and backports
rather than relying on the version number alone. Check for newer advisories
before every release.

The AOM AV1 encoder source must also include upstream commits
[`243f8ae84b`](https://aomedia.googlesource.com/aom/+/243f8ae84b) and
[`a93ba0ffaa`](https://aomedia.googlesource.com/aom/+/a93ba0ffaa), cited for
CVE-2026-56208 through CVE-2026-56211. Confirm they are ancestors of the
archived AOM revision; the suite fetches this dependency without a fixed pin.

`ffmpeg_extra.sh` installs the Windows libva package for the existing VAAPI
capabilities. It applies `ffmpeg-zmq-loopback.patch` to bind the `zmq` and
`azmq` filters to loopback by default rather than all interfaces
([CVE-2026-135733](https://access.redhat.com/security/cve/cve-2026-135733)).
Remote command sockets remain available through an explicit bind address;
protect them with network access controls because the filters do not
authenticate clients. `ffmpeg-legacy-codecs.patch` restores the previously
bundled `v308`, `v408`, and `v410` encoders and decoders and the experimental
Sonic decoder removed upstream. It reverses the relevant portions of upstream
commits
[`0438966d`](https://github.com/FFmpeg/FFmpeg/commit/0438966d84deb34394df1929a53ab79fee5cc8d4)
and [`ca1d2536`](https://github.com/FFmpeg/FFmpeg/commit/ca1d253621d4643b7b9ba13ded6dfc68c329fda5),
appends their codec IDs without changing existing FFmpeg 9 IDs, handles Sonic
allocation failure, and keeps v410 decoding active for short frames. The
corresponding descriptors must remain sorted by ID: FFmpeg uses binary search
to find them, and an out-of-order descriptor can crash unrelated encoders.
The maintained raw-video pixel-format support remains available too. These
legacy codecs no longer receive upstream maintenance; review their security
and compatibility before updating or redistributing them. Preserve both
patches with the source materials. The hook forces FFmpeg to rebuild on later
suite runs so patch or dependency changes cannot be skipped, and marks a patch
failure as a compilation failure. Keep the `.sh` and `.patch` files in LF
format.

`media-suite-exit-status.patch` makes the suite's batch file preserve the
compiler's exit status. Without it, the final `color` command can return 1
in a non-interactive shell even after a successful build, masking both
success and failure.

The commands below produce a new build, not necessarily a byte-identical copy
of an earlier release: unpinned dependency revisions, MSYS2 packages, and
toolchains may have changed. For an older release, use its archived source,
package manifest, local changes, and revision inventory to restore and pin
the exact inputs before rebuilding; check the resulting binaries and
capabilities rather than assuming they match.

The previous bundled build was checked against the application's 23 distinct
named export-preset encoders; `libsvtav1` was the only one absent. The
replacement must also pass the baseline-capability comparison below.

The static LAME package requires libmpg123 and its Windows system-library
dependency. The additional linker options in `ffmpeg_options.txt` ensure
FFmpeg's direct LAME check and the final link can resolve these dependencies.
Keep the matching libmpg123 source and license in the release materials.

For encoder options, see the [SVT-AV1 FFmpeg guide for the pinned revision](https://github.com/AOMediaCodec/SVT-AV1/blob/b33dcc56cc64fcb3b3569094af8ab1d0d81ab4c1/Docs/Ffmpeg.md)
and the [codec wiki](https://codecs.wiki/docs/encoders/SVT-AV1). Encoder option
ranges can differ from the latest upstream documentation. The build tests
both 8-bit and 10-bit SVT-AV1; existing application presets are not changed.
The [SVT-AV1 FFmpeg plugin directory](https://github.com/AOMediaCodec/SVT-AV1/tree/main/ffmpeg_plugin)
contains backports for older FFmpeg releases, not a patch set for 9.0.3.
This recipe enables FFmpeg's existing `libsvtav1` wrapper; do not apply those
older patches to it without independently verifying compatibility.
`ffmpeg -h encoder=libsvtav1` is useful for inspection, but some builds return
exit code zero even when that encoder is unavailable. Use the capability
comparison and an actual encode below rather than relying on its exit code.

Use a 64-bit Windows machine, an NTFS drive, a short path without spaces, and
at least 18 GB of free space. The build downloads and compiles many libraries
and can take several hours. It installs its MSYS2 toolchain in the chosen
build directory rather than changing the system installation. The recipe uses
three build threads and retains sources; adjust `cores` if necessary, but do
not enable source deletion.

From the repository root, choose a **new** build directory:

```powershell
$BuildRoot = 'F:\FFmpegBuild'
if (Test-Path -LiteralPath $BuildRoot) { throw 'Choose a new build directory.' }
git clone https://github.com/m-ab-s/media-autobuild_suite.git $BuildRoot
if ($LASTEXITCODE -ne 0) { throw 'Unable to clone the build suite.' }
git -C $BuildRoot checkout --detach a4a2b8eed0dc71ca43f612eee374e129965c0b6d
if ($LASTEXITCODE -ne 0) { throw 'Unable to select the build suite revision.' }
$SuitePatch = (Resolve-Path 'scripts\ffmpeg\media-suite-exit-status.patch').Path
git -C $BuildRoot apply $SuitePatch
if ($LASTEXITCODE -ne 0) { throw 'Unable to apply the suite exit-status patch.' }
Copy-Item -LiteralPath `
    'scripts\ffmpeg\media-autobuild_suite.ini', `
    'scripts\ffmpeg\ffmpeg_options.txt', `
    'scripts\ffmpeg\mpv_options.txt', `
    'scripts\ffmpeg\ffmpeg_extra.sh', `
    'scripts\ffmpeg\ffmpeg-zmq-loopback.patch', `
    'scripts\ffmpeg\ffmpeg-legacy-codecs.patch', `
    'scripts\ffmpeg\media-suite-exit-status.patch', `
    'scripts\ffmpeg\media-suite_deps_extra.sh' `
    -Destination (Join-Path $BuildRoot 'build')
$env:CI = '1'
$env:GIT_TERMINAL_PROMPT = '0'
& $env:ComSpec /d /c "call `"$BuildRoot\media-autobuild_suite.bat`""
if ($LASTEXITCODE -ne 0) { throw 'FFmpeg build failed.' }
if (Test-Path -LiteralPath (Join-Path $BuildRoot 'build\compilation_failed')) {
    throw 'The build suite reported a compilation failure.'
}
```

Confirm all three executables exist in `local64\bin-video`. Check the suite's
logs for errors even if the batch file returns success.

Verify the two AOM security fixes in the source used by the build:

```powershell
foreach ($fix in '243f8ae84b', 'a93ba0ffaa') {
    git -C (Join-Path $BuildRoot 'build\aom-git') merge-base --is-ancestor $fix HEAD
    if ($LASTEXITCODE -ne 0) { throw "AOM security fix $fix is missing." }
}
```

Both MSIs install the executables in `Tools\ffmpeg`. The video editor prefers
the bundled FFmpeg unless an explicit executable path is supplied; ffprobe
prefers an explicitly supplied tools folder, then local tools, then `PATH`.
The export queue also prefers the bundle. Other services retain their existing
search order and can fall back to the bundled tools. Keep this directory layout
when packaging.

## Verify compatibility before packaging

Keep the previous released `ffmpeg.exe` as the baseline. This comparison checks
encoders, decoders, filters, formats, devices, protocols, pixel and sample
formats, channel layouts, bitstream filters, hardware accelerators, and
dispositions. It also checks the encoders named in the application's export
presets. A missing capability or required encoder makes the command fail,
except for an explicitly approved exception when its switch is supplied.

The approved FFmpeg 9.0.3 upgrade removes the obsolete `hls+http(s)` input URL
protocol, whose old implementation is affected by
[CVE-2026-90816](https://access.redhat.com/security/cve/cve-2026-90816).
Normal HLS playlists remain supported through the maintained HLS demuxer.
The switch below permits **only** that missing protocol; all other missing
capabilities still fail the comparison. Omit the switch to require every
baseline capability.

```powershell
$PresetFile = 'PlatypusTools.Core\Services\Video\ExportPresets.cs'
$presetSource = Get-Content -Raw -LiteralPath $PresetFile
$requiredEncoders = @(
    [regex]::Matches($presetSource, '(?:VideoCodec|AudioCodec)\s*=\s*"([^"]+)"') |
        ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
)
if ($requiredEncoders.Count -eq 0) { throw 'No export encoders were found.' }
.\scripts\ffmpeg\Compare-Capabilities.ps1 `
    -Baseline 'C:\path\to\previous\ffmpeg.exe' `
    -Candidate (Join-Path $BuildRoot 'local64\bin-video\ffmpeg.exe') `
    -RequiredEncoder $requiredEncoders `
    -AllowMissingLegacyHlsProtocol
```

Capability listings are not a substitute for execution. Run the software codec
smoke tests against the newly built executables. First run FFmpeg's own
descriptor-order regression test in the suite's UCRT64 environment:

```powershell
$env:MSYSTEM = 'UCRT64'
$env:CHERE_INVOKING = 'yes'
$env:PATH = "$(Join-Path $BuildRoot 'msys64\ucrt64\bin');$(Join-Path $BuildRoot 'msys64\usr\bin');$env:PATH"
$bash = Join-Path $BuildRoot 'msys64\usr\bin\bash.exe'
& $bash -lc 'cd /build/ffmpeg-git/build-static-64bit && make -j3 fate-codec_desc'
if ($LASTEXITCODE -ne 0) { throw 'FFmpeg codec descriptor validation failed.' }

.\scripts\ffmpeg\Test-ReleaseBuild.ps1 `
    -BinDirectory (Join-Path $BuildRoot 'local64\bin-video')
```

The script encodes and decodes representative video, audio, still-image, and
GIF samples, checks their streams with `ffprobe`, renders a text overlay,
plays an HLS playlist,
checks the actual ZeroMQ filter listener addresses (TCP port 5555 must be
unused), and fails if decoding valid Opus samples reports the end-of-file
parser regression. It round-trips the restored legacy video codecs and checks
their explicit decoders against the raw-video decoder, including short v410
frames. It also decodes the synthetic Sonic fixture and compares its audio
hash with the previous build. It runs copies of the
three executables in a clean directory with only Windows system paths on
`PATH`, so a missing runtime DLL cannot be hidden by the build environment,
and plays a video with FFplay's dummy display driver. It also checks the RIFF
structure and frame count of an animated WebP; FFmpeg's native decoder may not
decode animated WebP, so also check playback in a compatible viewer. Test
hardware encoders on matching hardware when available, and report any that
cannot be tested.

For example, on a machine with a supported AMD adapter, verify actual AMF
encoding and probe its output (listing the encoder does not prove it works):

```powershell
$ffmpeg = Join-Path $BuildRoot 'local64\bin-video\ffmpeg.exe'
$ffprobe = Join-Path $BuildRoot 'local64\bin-video\ffprobe.exe'
$sample = Join-Path ([IO.Path]::GetTempPath()) "ffmpeg-amf-$([guid]::NewGuid()).mp4"
try {
    & $ffmpeg -hide_banner -v error -y -f lavfi `
        -i 'testsrc2=size=1280x720:rate=25:duration=1' `
        -pix_fmt nv12 -c:v h264_amf -quality speed $sample
    if ($LASTEXITCODE -ne 0) { throw 'AMD AMF encoding failed.' }
    & $ffprobe -v error -show_entries stream=codec_type,codec_name -of default=nw=1 $sample
    if ($LASTEXITCODE -ne 0) { throw 'AMD AMF output probe failed.' }
}
finally {
    if (Test-Path -LiteralPath $sample) { Remove-Item -LiteralPath $sample -Force }
}
```

## Preserve source and release

For every binary build, retain the exact FFmpeg and linked-library sources,
local modifications and patches, suite scripts, configuration, library
versions, and instructions necessary to regenerate the executables. MSYS2
binary packages used for linked libraries also require their matching source
packages and patches. Record hashes for the executables and source archives.
Do not upload the MSYS2 keyring, credentials, local private keys, machine-specific
configuration, or unrelated files. Public test keys distributed in upstream
source trees are not local credentials; verify such fixtures against their
original upstream source archive before including them.

After the build finishes, capture the exact installed UCRT64 package versions
and their signed MSYS2 source packages in a **new directory outside the build
root**. First check whether the isolated environment removed or changed any
UCRT64 packages during the build:

```powershell
$history = Join-Path $BuildRoot 'msys64\var\log\pacman.log'
if (-not (Test-Path -LiteralPath $history -PathType Leaf)) {
    throw 'The package installation history is missing.'
}
$changedPackages = @(Select-String -LiteralPath $history -Pattern `
    '\[ALPM\]\s+(removed|upgraded|downgraded)\s+mingw-w64-ucrt-x86_64-')
if ($changedPackages.Count -gt 0) {
    $changedPackages | ForEach-Object { Write-Host $_.Line }
    throw 'Review earlier package versions and retain the source and notices for any linked dependencies before release.'
}
```

The installed-package capture below cannot establish which earlier versions
were linked. If the check reports changes, inspect the build logs and cached
packages and separately preserve every needed earlier source package and
license notice before continuing.

```powershell
$SourceDir = 'F:\FFmpegReleaseSources'
.\scripts\ffmpeg\Capture-MsysSources.ps1 `
    -BuildRoot $BuildRoot -Destination $SourceDir
```

The script downloads each distinct matching source package and signature,
verifies signatures with the isolated MSYS2 keyring, checks the build recipe,
manifest, and referenced source files, and writes a package manifest and
SHA-256 hashes. It stops on missing packages or referenced files, bad
signatures, invalid archives, or an existing destination. A partially
populated directory after an error is not verified. Also inspect any
version-controlled sources to confirm that the required commits and
submodules are present; a recipe by itself is not corresponding source.
If an unused submodule was initialized after compilation to complete the
source archive, record that fact rather than implying it was part of the build.
Create `post-build-submodule-notes.txt` in the source directory naming those
submodules and why they were initialized, or write `None` if there were none.

The MSYS2 packages alone are **not** the complete FFmpeg source. Separately
preserve the suite checkout and the exact sources, revisions, patches,
generated configuration, and build scripts for FFmpeg and every library
built by the suite. Check the build logs and installed library metadata
against that inventory. Preserve local changes as well as upstream commits.
Verify that all archives can be extracted and that their hashes match; record
the hashes of all three executable files. Do not archive the whole isolated
build root: its `msys64\etc\pacman.d\gnupg` directory contains a private
keyring.

Record the revisions and tracked modifications of retained Git checkouts, and
save the installed package metadata. The build-tree archive below also
contains non-Git source archives and working-tree changes; this inventory does
not replace checking them.

```powershell
$diffDirectory = Join-Path $SourceDir 'suite-diffs'
New-Item -ItemType Directory -Path $diffDirectory | Out-Null
$revisions = @(
    foreach ($directory in Get-ChildItem -LiteralPath (Join-Path $BuildRoot 'build') -Directory) {
        if (-not (Test-Path -LiteralPath (Join-Path $directory.FullName '.git'))) { continue }
        $revision = & git -C $directory.FullName rev-parse --verify HEAD
        if ($LASTEXITCODE -ne 0) { throw "Cannot identify $($directory.Name)." }
        $origin = & git -C $directory.FullName remote get-url origin
        if ($LASTEXITCODE -ne 0 -or $origin -match '://[^/]*@') {
            throw "Cannot safely record the origin for $($directory.Name)."
        }
        $changes = @(& git -C $directory.FullName status --porcelain --untracked-files=no)
        if ($LASTEXITCODE -ne 0) { throw "Cannot inspect $($directory.Name)." }
        $submodules = @(& git -C $directory.FullName submodule status --recursive)
        if ($LASTEXITCODE -ne 0 -or ($submodules -match '^-')) {
            throw "Submodule sources are unavailable for $($directory.Name)."
        }
        $patch = ''
        if ($changes.Count -gt 0) {
            $patch = "$($directory.Name).patch"
            & git -C $directory.FullName diff --binary HEAD "--output=$(Join-Path $diffDirectory $patch)"
            if ($LASTEXITCODE -ne 0) { throw "Cannot save changes for $($directory.Name)." }
        }
        [pscustomobject]@{
            Directory = $directory.Name
            Revision = $revision
            Origin = $origin
            TrackedChanges = $changes -join '; '
            Submodules = $submodules -join '; '
            Patch = $patch
        }
    }
)
if ($revisions.Count -eq 0) { throw 'No source checkouts found.' }
$revisions | Export-Csv -NoTypeInformation -Encoding UTF8 `
    -LiteralPath (Join-Path $SourceDir 'suite-source-revisions.csv')
Copy-Item -LiteralPath (Join-Path $BuildRoot 'local64\lib\pkgconfig') `
    -Destination (Join-Path $SourceDir 'pkgconfig') -Recurse
Copy-Item -LiteralPath 'scripts\ffmpeg' `
    -Destination (Join-Path $SourceDir 'platypus-ffmpeg-build') -Recurse
```

After auditing the retained `build` tree for credentials and unrelated
machine-specific data, the following creates two split archives. The first
contains the retained build tree and suite files; the second contains the
verified MSYS2 sources, manifest, and a Git bundle of the suite. Audit nested
Git configurations and any logs before including them. If anything must be
excluded or sanitized, first make an audited copy and verify it still contains
all corresponding source and build materials; do not change the original
inputs. Generated diagnostic logs may contain local profile paths. Record any
redactions or exclusions in `source-audit-notes.txt`; do not redact source,
build recipes, or configuration settings needed for a rebuild. Replace
machine-local paths in generated configuration with documented placeholders
without changing its compiler options.
The command excludes nested Git internals: the source snapshot, public origins,
revisions, submodules, and tracked-change patches are retained separately.
It also omits HarfBuzz's optional performance text corpus, which is not used
when its benchmark option is disabled. Verify that option for the actual build
and review any other excluded material before release. This step can require
substantial disk space.

```powershell
$SevenZip = Join-Path $BuildRoot 'msys64\ucrt64\bin\7z.exe'
# Set this to the audited copy if one was needed; retain the same relative paths.
$ArchiveBuildRoot = $BuildRoot
if (-not (Test-Path -LiteralPath (Join-Path $SourceDir 'post-build-submodule-notes.txt') -PathType Leaf)) {
    throw 'Record any post-build submodule initialization before archiving.'
}
if (-not (Test-Path -LiteralPath (Join-Path $SourceDir 'source-audit-notes.txt') -PathType Leaf)) {
    throw 'Record source-audit redactions or exclusions before archiving.'
}
$reparsePoints = @(Get-ChildItem -LiteralPath (Join-Path $ArchiveBuildRoot 'build') `
    -Recurse -Force -Attributes ReparsePoint)
if ($reparsePoints.Count -gt 0) {
    throw 'Audit build-tree links before archiving so they cannot include private or unrelated files.'
}
$harfbuzzOptions = Join-Path $ArchiveBuildRoot 'build\harfbuzz-git\build-64bit\meson-info\intro-buildoptions.json'
if (Test-Path -LiteralPath $harfbuzzOptions -PathType Leaf) {
    $benchmark = @(Get-Content -Raw -LiteralPath $harfbuzzOptions | ConvertFrom-Json |
        Where-Object { $_.name -eq 'benchmark' })
    if ($benchmark.Count -ne 1 -or $benchmark[0].value -ne 'disabled') {
        throw 'Review HarfBuzz benchmark source requirements before excluding its performance corpus.'
    }
} else {
    # The suite may remove Meson metadata after building; its setup log records the option.
    $harfbuzzLog = Join-Path $BuildRoot 'build\harfbuzz-git\build-64bit\ab-suite.meson.log'
    if (-not (Test-Path -LiteralPath $harfbuzzLog -PathType Leaf)) {
        throw 'The HarfBuzz build options and setup log are unavailable.'
    }
    $lines = @(Get-Content -LiteralPath $harfbuzzLog)
    $setup = @($lines | Where-Object { $_ -match '^meson setup\b' })
    $summary = @($lines | Where-Object { $_ -match '^\s*benchmark\s*:\s*disabled\s*$' })
    if ($setup.Count -ne 1 -or $setup[0] -notmatch '(?:^|\s)-Dbenchmark=disabled(?:\s|$)' -or
        $summary.Count -ne 1) {
        throw 'Review HarfBuzz benchmark source requirements before excluding its performance corpus.'
    }
}
$isShallow = & git -C $BuildRoot rev-parse --is-shallow-repository
if ($LASTEXITCODE -ne 0 -or $isShallow -ne 'false') {
    throw 'The suite checkout must have complete history before bundling; unshallow it first.'
}
git -C $BuildRoot bundle create (Join-Path $SourceDir 'build-suite.bundle') --all
if ($LASTEXITCODE -ne 0) { throw 'Unable to bundle the build suite.' }
git -C $BuildRoot bundle verify (Join-Path $SourceDir 'build-suite.bundle')
if ($LASTEXITCODE -ne 0) { throw 'Build suite bundle verification failed.' }

Push-Location $ArchiveBuildRoot
try {
    & $SevenZip a -t7z -mx=3 -mmt=3 -v1900m `
        (Join-Path $SourceDir 'FFmpeg-build-tree.7z') `
        'build\*' 'doc\*' '.github\*' '.gitattributes' '.gitignore' `
        'LICENSE' 'README.md' 'media-autobuild_suite.bat' `
        '-xr!.git' '-x!build\harfbuzz-git\perf\texts\*'
    if ($LASTEXITCODE -ne 0) { throw 'Build-source archive failed.' }
}
finally { Pop-Location }

Push-Location $SourceDir
try {
    & $SevenZip a -t7z -mx=0 -v1900m `
        (Join-Path $SourceDir 'FFmpeg-msys2-sources.7z') `
        'msys2-sources\*' 'installed-ucrt-packages.csv' `
        'SHA256SUMS.txt' 'suite-source-revisions.csv' 'suite-diffs' `
        'post-build-submodule-notes.txt' 'source-audit-notes.txt' `
        'pkgconfig\*' 'platypus-ffmpeg-build\*' 'build-suite.bundle'
    if ($LASTEXITCODE -ne 0) { throw 'MSYS2-source archive failed.' }
}
finally { Pop-Location }

foreach ($firstVolume in 'FFmpeg-build-tree.7z.001', 'FFmpeg-msys2-sources.7z.001') {
    & $SevenZip t (Join-Path $SourceDir $firstVolume)
    if ($LASTEXITCODE -ne 0) { throw "Archive verification failed: $firstVolume" }
}
$volumes = @(Get-ChildItem -LiteralPath $SourceDir -File -Filter 'FFmpeg-*.7z.*' | Sort-Object Name)
if ($volumes.Count -lt 2) { throw 'Missing source archive volumes.' }
$hashLines = foreach ($file in $volumes) {
    "$((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($file.Name)"
}
$binaryHashLines = foreach ($name in 'ffmpeg.exe', 'ffprobe.exe', 'ffplay.exe') {
    $file = Join-Path $BuildRoot "local64\bin-video\$name"
    "$((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant())  $name"
}
@($binaryHashLines + $hashLines) |
    Set-Content -Encoding ASCII -LiteralPath (Join-Path $SourceDir 'release-SHA256SUMS.txt')
```

Upload every numbered volume and `release-SHA256SUMS.txt`. Extract each set by
opening its `.001` file with all other volumes in the same directory. Verify
the suite bundle independently by cloning it into a fresh directory, checking
that its `HEAD` is the recorded suite revision, and running `git fsck --full`.

After compatibility and source completeness are verified, copy the three
executables to `Tools\ffmpeg` along with the GPLv3 license text as
`LICENSE.txt`. The installers include the source-location notice from this
directory and a ZIP of third-party license notices. Generate the ZIP only
after the build completes:

```powershell
New-Item -ItemType Directory -Force -Path 'Tools\ffmpeg' | Out-Null
.\scripts\ffmpeg\Collect-LicenseNotices.ps1 `
    -BuildRoot $BuildRoot -Destination 'Tools\ffmpeg\THIRD_PARTY_NOTICES.zip'
```

The collector includes MSYS2 package notices and recognizable notices from
the suite source directories. It fails if a built source directory has no
recognizable notice; investigate and include its actual license before
releasing. Review the resulting ZIP against the linked-library inventory;
automated filename matching cannot prove that every required attribution was
found.

Build the approved release using the repository's
`Build-Release.ps1`. Add both installer hashes to the checksum file before
uploading (replace the version with the one actually built):

```powershell
$ReleaseVersion = '<built version>'
foreach ($edition in 'Full', 'Media') {
    $name = "PlatypusTools${edition}Setup-v$ReleaseVersion.msi"
    $file = Join-Path 'releases' $name
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing $name." }
    "$((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant())  $name" |
        Add-Content -Encoding ASCII -LiteralPath (Join-Path $SourceDir 'release-SHA256SUMS.txt')
}
```

After approval, upload both MSIs and every corresponding source volume to a
draft GitHub release, verify their sizes and hashes, and only then publish it.
The generic `scripts\Download-FFmpeg.ps1` downloads a
third-party build and does not establish its corresponding-source
availability; it is not by itself a release verification step.

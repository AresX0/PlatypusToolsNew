[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $BuildRoot,

    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'

function Get-PackageField {
    param([string] $Text, [string] $Field)

    $match = [regex]::Match($Text, "(?m)^%$Field%`r?`n([^`r`n]+)")
    if (-not $match.Success) {
        throw "Package metadata is missing %$Field%."
    }
    return $match.Groups[1].Value
}

function Assert-SourcePackage {
    param([string] $Archive, [string[]] $Entries)

    $manifests = @($Entries | Where-Object { $_ -match '(^|/)\.SRCINFO$' })
    if ($manifests.Count -ne 1 -or
        -not ($Entries -match '(^|/)PKGBUILD$')) {
        throw "Source package is missing its manifest or build recipe: $Archive"
    }

    $manifestLines = @(& tar.exe -xOf $Archive $manifests[0])
    if ($LASTEXITCODE -ne 0) {
        throw "Cannot read source manifest: $Archive"
    }
    foreach ($line in $manifestLines) {
        if ($line -notmatch '^\s*source(?:_[A-Za-z0-9_]+)?\s*=\s*(.+?)\s*$') {
            continue
        }
        $reference = $Matches[1]
        if ($reference -match '^([^:]+)::') {
            $sourceName = $Matches[1]
        }
        else {
            $location = ($reference -split '[?#]', 2)[0].TrimEnd('/')
            $sourceName = ($location -split '/')[-1]
        }
        $escapedName = [regex]::Escape($sourceName)
        $present = @($Entries | Where-Object {
            $_ -match "(^|/)$escapedName(/|$)"
        }).Count -gt 0
        if (-not $present -and $sourceName.EndsWith('.git')) {
            $escapedName = [regex]::Escape($sourceName.Substring(0, $sourceName.Length - 4))
            $present = @($Entries | Where-Object {
                $_ -match "(^|/)$escapedName(/|$)"
            }).Count -gt 0
        }
        if (-not $present) {
            throw "Source '$reference' is missing from $Archive."
        }
    }
}

$root = (Resolve-Path -LiteralPath $BuildRoot).Path.TrimEnd('\')
$output = [IO.Path]::GetFullPath($Destination).TrimEnd('\')
if ($output.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or
    $output.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The destination must be outside the isolated build root.'
}
if (Test-Path -LiteralPath $output) {
    throw "Destination already exists: $output"
}

$packageDatabase = Join-Path $root 'msys64\var\lib\pacman\local'
$keyring = Join-Path $root 'msys64\etc\pacman.d\gnupg'
$gpg = Join-Path $root 'msys64\usr\bin\gpg.exe'
$cygpath = Join-Path $root 'msys64\usr\bin\cygpath.exe'
foreach ($required in @($packageDatabase, $keyring, $gpg, $cygpath,
        (Join-Path $root 'local64\bin-video\ffmpeg.exe'),
        (Join-Path $root 'local64\bin-video\ffplay.exe'),
        (Join-Path $root 'local64\bin-video\ffprobe.exe'))) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Required completed-build input not found: $required"
    }
}

$keyringPath = & $cygpath -u $keyring
if ($LASTEXITCODE -ne 0 -or -not $keyringPath) {
    throw 'Could not resolve the isolated MSYS2 keyring.'
}

$packages = @(
    foreach ($directory in Get-ChildItem -LiteralPath $packageDatabase -Directory) {
        if ($directory.Name -notlike 'mingw-w64-ucrt-x86_64-*') { continue }
        $description = Join-Path $directory.FullName 'desc'
        if (-not (Test-Path -LiteralPath $description)) {
            throw "Incomplete package record: $($directory.FullName)"
        }
        $metadata = Get-Content -Raw -LiteralPath $description
        $name = Get-PackageField $metadata 'NAME'
        $base = Get-PackageField $metadata 'BASE'
        $version = Get-PackageField $metadata 'VERSION'
        $archiveVersion = $version -replace '^\d+:', ''
        if ($base -notmatch '^[A-Za-z0-9+_.-]+$' -or
            $archiveVersion -notmatch '^[A-Za-z0-9+_.~\-]+$') {
            throw "Unexpected source package name or version: $base $version"
        }
        [pscustomobject]@{
            Package = $name
            Version = $version
            SourceArchive = "$base-$archiveVersion.src.tar.zst"
        }
    }
)
if ($packages.Count -eq 0) {
    throw 'No UCRT64 packages were found in the build environment.'
}

$sourceDirectory = Join-Path $output 'msys2-sources'
New-Item -ItemType Directory -Path $sourceDirectory | Out-Null
$packages | Sort-Object Package | Export-Csv -NoTypeInformation -Encoding UTF8 `
    -LiteralPath (Join-Path $output 'installed-ucrt-packages.csv')

$archives = @($packages.SourceArchive | Sort-Object -Unique)
foreach ($archiveName in $archives) {
    $archive = Join-Path $sourceDirectory $archiveName
    $url = "https://repo.msys2.org/mingw/sources/$archiveName"
    Write-Host "Capturing $archiveName"
    foreach ($suffix in @('', '.sig')) {
        & curl.exe --fail --location --retry 2 --silent --show-error `
            --output "$archive$suffix" "$url$suffix"
        if ($LASTEXITCODE -ne 0) {
            throw "Source download failed: $url$suffix"
        }
    }
    & $gpg --homedir $keyringPath --batch --quiet --verify "$archive.sig" $archive
    if ($LASTEXITCODE -ne 0) {
        throw "Source signature verification failed: $archiveName"
    }
    $entries = @(& tar.exe -tf $archive)
    if ($LASTEXITCODE -ne 0 -or $entries.Count -lt 3) {
        throw "Source package is invalid: $archiveName"
    }
    Assert-SourcePackage $archive $entries
}

$hashes = foreach ($file in Get-ChildItem -LiteralPath $sourceDirectory -File | Sort-Object Name) {
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  msys2-sources\$($file.Name)"
}
$hashes | Set-Content -Encoding ASCII -LiteralPath (Join-Path $output 'SHA256SUMS.txt')
Write-Host "Captured $($archives.Count) signed source packages for $($packages.Count) installed UCRT64 packages in $output."

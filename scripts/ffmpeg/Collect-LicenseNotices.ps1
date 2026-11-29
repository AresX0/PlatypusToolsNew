[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $BuildRoot,

    [Parameter(Mandatory)]
    [string] $Destination
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $BuildRoot).Path.TrimEnd('\')
$output = [IO.Path]::GetFullPath($Destination)
if ($output.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The destination must be outside the isolated build root.'
}
if (Test-Path -LiteralPath $output) {
    throw "Destination already exists: $output"
}
if (-not (Test-Path -LiteralPath (Split-Path -Parent $output) -PathType Container)) {
    throw 'The destination directory does not exist.'
}
if ([IO.Path]::GetExtension($output) -ne '.zip') {
    throw 'The destination must be a ZIP file.'
}

$sourceDirectory = Join-Path $root 'build'
$packageNotices = Join-Path $root 'msys64\ucrt64\share\licenses'
foreach ($required in @($sourceDirectory, $packageNotices,
        (Join-Path $root 'local64\bin-video\ffmpeg.exe'),
        (Join-Path $root 'local64\bin-video\ffplay.exe'),
        (Join-Path $root 'local64\bin-video\ffprobe.exe'))) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "Required completed-build input not found: $required"
    }
}
if (@(Get-ChildItem -LiteralPath $packageNotices -Recurse -File).Count -eq 0) {
    throw 'The installed MSYS2 package-notice directory is empty.'
}

$scratch = Join-Path ([IO.Path]::GetTempPath()) "PlatypusFFmpegNotices-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $scratch | Out-Null
try {
    Copy-Item -LiteralPath $packageNotices -Destination (Join-Path $scratch 'MSYS2') -Recurse
    $missing = [System.Collections.Generic.List[string]]::new()
    $collected = 0
    foreach ($directory in Get-ChildItem -LiteralPath $sourceDirectory -Directory) {
        $files = @(
            foreach ($relative in @('', 'license', 'licenses', 'doc', 'docs', 'doc\licenses', 'docs\licenses')) {
                $location = if ($relative) { Join-Path $directory.FullName $relative } else { $directory.FullName }
                if (-not (Test-Path -LiteralPath $location -PathType Container)) { continue }
                Get-ChildItem -LiteralPath $location -File | Where-Object {
                    $relative -match '(^|\\)licen[sc]es?$' -or
                        $_.Name -match '^(LICENSE|LICENCE|COPYING|COPYRIGHT|NOTICE|PATENTS?|AUTHORS|FTL|UNLICENSE|GPL)(?:$|[._-])'
                }
            }
        )
        if ($directory.Name -eq 'AviSynthPlus-git') {
            foreach ($relative in @(
                'distrib\gpl.txt',
                'distrib\docs\english\source\avisynthdoc\license.rst',
                'distrib\docs\english\source\avisynthdoc\FilterSDK\SDKLicense.rst'
            )) {
                $files += Get-Item -LiteralPath (Join-Path $directory.FullName $relative)
            }
        }
        if ($directory.Name -eq 'ffnvcodec-git') {
            $headers = @(Get-ChildItem -LiteralPath (Join-Path $directory.FullName 'include\ffnvcodec') -Filter '*.h' -File)
            if ($headers.Count -eq 0) { throw 'No NVIDIA codec headers were found for their per-file license notices.' }
            foreach ($header in $headers) {
                $openingComment = [regex]::Match((Get-Content -LiteralPath $header.FullName -Raw), '(?s)\A/\*.*?\*/')
                if (-not $openingComment.Success -or $openingComment.Value -notmatch '(?i)copyright' -or
                    $openingComment.Value -notmatch '(?i)permission is hereby granted') {
                    throw "Unrecognized NVIDIA codec-header license notice: $($header.FullName)"
                }
            }
            $files += $headers
        }
        if ($files.Count -eq 0) {
            if (Test-Path -LiteralPath (Join-Path $directory.FullName 'build_successful64bit')) {
                $missing.Add($directory.Name)
            }
            continue
        }
        foreach ($file in $files) {
            $relativeFile = $file.FullName.Substring($directory.FullName.Length).TrimStart('\')
            $target = Join-Path (Join-Path $scratch "suite\$($directory.Name)") $relativeFile
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target -Force
            $collected++
        }
    }
    if ($missing.Count -gt 0) {
        throw "No recognizable license notice was found for built sources: $($missing -join ', '). Review those sources before release."
    }
    if ($collected -eq 0) {
        throw 'No suite-source license notices were found.'
    }
    @(
        'This archive contains license notices from the isolated FFmpeg build environment'
        'and retained suite sources. Some components may not be linked into the shipped'
        'executables. See SOURCE.txt for the corresponding source and build materials.'
    ) | Set-Content -Encoding ASCII -LiteralPath (Join-Path $scratch 'README.txt')
    Compress-Archive -Path (Join-Path $scratch '*') -DestinationPath $output -CompressionLevel Optimal
    Write-Host "Collected $collected suite notices and the installed MSYS2 package notices in $output."
}
finally {
    Remove-Item -LiteralPath $scratch -Recurse -Force
}

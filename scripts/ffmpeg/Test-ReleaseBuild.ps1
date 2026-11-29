[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $BinDirectory
)

$ErrorActionPreference = 'Stop'
$ffmpeg = Join-Path $BinDirectory 'ffmpeg.exe'
$ffprobe = Join-Path $BinDirectory 'ffprobe.exe'
$ffplay = Join-Path $BinDirectory 'ffplay.exe'
foreach ($executable in @($ffmpeg, $ffprobe, $ffplay)) {
    if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
        throw "Executable not found: $executable"
    }
}

$cases = @(
    @{ Name = 'h264-aac.mp4'; Video = 'h264'; Audio = 'aac'
       Args = @('-c:v', 'libx264', '-preset', 'ultrafast', '-c:a', 'aac') },
    @{ Name = 'hevc-aac.mp4'; Video = 'hevc'; Audio = 'aac'
       Args = @('-c:v', 'libx265', '-preset', 'ultrafast', '-x265-params', 'pools=1:log-level=error', '-c:a', 'aac') },
    @{ Name = 'vp9-opus.webm'; Video = 'vp9'; Audio = 'opus'
       Args = @('-c:v', 'libvpx-vp9', '-deadline', 'realtime', '-cpu-used', '8', '-c:a', 'libopus') },
    @{ Name = 'aom-av1-opus.webm'; Video = 'av1'; Audio = 'opus'
       Args = @('-c:v', 'libaom-av1', '-cpu-used', '8', '-c:a', 'libopus') },
    @{ Name = 'prores-pcm.mov'; Video = 'prores'; Audio = 'pcm_s24le'
       Args = @('-c:v', 'prores_ks', '-profile:v', '3', '-c:a', 'pcm_s24le') },
    @{ Name = 'dnxhr-pcm.mxf'; Video = 'dnxhd'; Audio = 'pcm_s16le'
       Args = @('-c:v', 'dnxhd', '-profile:v', 'dnxhr_hq', '-s', '320x180', '-r', '25', '-c:a', 'pcm_s16le') },
    @{ Name = 'ffv1-flac.mkv'; Video = 'ffv1'; Audio = 'flac'
       Args = @('-c:v', 'ffv1', '-c:a', 'flac') },
    @{ Name = 'animation.gif'; Video = 'gif'; Audio = ''
       Args = @('-an', '-c:v', 'gif') },
    @{ Name = 'frame.webp'; Video = 'webp'; Audio = ''
       Args = @('-an', '-frames:v', '1', '-c:v', 'libwebp') },
    @{ Name = 'frame.png'; Video = 'png'; Audio = ''
       Args = @('-an', '-frames:v', '1', '-c:v', 'png') },
    @{ Name = 'frame.jpg'; Video = 'mjpeg'; Audio = ''
       Args = @('-an', '-frames:v', '1', '-c:v', 'mjpeg') },
    @{ Name = 'frame.exr'; Video = 'exr'; Audio = ''
       Args = @('-an', '-frames:v', '1', '-c:v', 'exr') },
    @{ Name = 'audio.mp3'; Video = ''; Audio = 'mp3'
       Args = @('-vn', '-c:a', 'libmp3lame') },
    @{ Name = 'audio.ogg'; Video = ''; Audio = 'vorbis'
       Args = @('-vn', '-c:a', 'libvorbis') },
    @{ Name = 'audio.wav'; Video = ''; Audio = 'pcm_s16le'
       Args = @('-vn', '-c:a', 'pcm_s16le') },
    @{ Name = 'svt-av1-opus.webm'; Video = 'av1'; Audio = 'opus'
       Args = @('-c:v', 'libsvtav1', '-preset', '6', '-crf', '35', '-svtav1-params', 'lp=2', '-c:a', 'libopus') },
    @{ Name = 'svt-av1-10bit-opus.webm'; Video = 'av1'; Audio = 'opus'; PixelFormat = 'yuv420p10le'
       Args = @('-c:v', 'libsvtav1', '-preset', '8', '-crf', '35', '-svtav1-params', 'lp=2',
                '-pix_fmt', 'yuv420p10le', '-c:a', 'libopus') }
)

$scratch = Join-Path ([IO.Path]::GetTempPath()) "PlatypusFFmpegSmoke-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $scratch | Out-Null
$savedPath = $env:PATH
try {
    Copy-Item -LiteralPath $ffmpeg, $ffprobe, $ffplay -Destination $scratch
    $ffmpeg = Join-Path $scratch 'ffmpeg.exe'
    $ffprobe = Join-Path $scratch 'ffprobe.exe'
    $ffplay = Join-Path $scratch 'ffplay.exe'
    $env:PATH = "$(Join-Path $env:SystemRoot 'System32');$env:SystemRoot"

    & $ffplay -version | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'ffplay -version failed.' }

    foreach ($filter in 'zmq', 'azmq') {
        $help = @(& $ffmpeg -hide_banner -h "filter=$filter") -join "`n"
        $loopbackDefaults = @([regex]::Matches($help,
            '(?m)^\s+(?:bind_address|b)\s+<string>[^\r\n]*\(default "tcp://127\.0\.0\.1:5555"\)'))
        if ($LASTEXITCODE -ne 0 -or $loopbackDefaults.Count -ne 2) {
            throw "$filter does not use loopback for both default bind-address options."
        }

        $existing = @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 5555)
        if ($existing.Count -gt 0) {
            throw 'Cannot test ZeroMQ defaults while TCP port 5555 is in use.'
        }
        $sourceInput = if ($filter -eq 'zmq') { 'testsrc2=size=128x72:rate=5' } else { 'sine=frequency=1000' }
        $filterOption = if ($filter -eq 'zmq') { '-vf' } else { '-af' }
        $errorLog = Join-Path $scratch "$filter-listener.log"
        $process = Start-Process -FilePath $ffmpeg -PassThru -WindowStyle Hidden `
            -RedirectStandardError $errorLog -ArgumentList @(
                '-hide_banner', '-v', 'error', '-re', '-f', 'lavfi', '-i', $sourceInput,
                $filterOption, $filter, '-t', '30', '-f', 'null', '-'
            )
        try {
            $deadline = [DateTime]::UtcNow.AddSeconds(15)
            $listener = @()
            do {
                if ($process.HasExited) {
                    throw "$filter exited before opening its command socket: $(Get-Content -Raw -LiteralPath $errorLog)"
                }
                $listener = @(Get-NetTCPConnection -State Listen |
                    Where-Object { $_.LocalPort -eq 5555 -and $_.OwningProcess -eq $process.Id })
                if ($listener.Count -eq 0) { Start-Sleep -Milliseconds 250 }
            } while ($listener.Count -eq 0 -and [DateTime]::UtcNow -lt $deadline)
            if ($listener.Count -ne 1 -or $listener[0].LocalAddress -ne '127.0.0.1') {
                throw "$filter did not bind its default command socket exclusively to IPv4 loopback."
            }
        }
        finally {
            if (-not $process.HasExited) {
                Stop-Process -Id $process.Id
                $process.WaitForExit()
            }
            $process.Dispose()
        }
        Write-Host "Passed $filter loopback default"
    }

    $frameArgs = @('-hide_banner', '-v', 'error', '-f', 'lavfi',
        '-i', 'color=c=black:s=128x72:rate=5', '-frames:v', '1')
    $plainFrame = @(& $ffmpeg @frameArgs -f md5 -)
    if ($LASTEXITCODE -ne 0) { throw 'Reference frame generation failed.' }
    $textFrame = @(& $ffmpeg @frameArgs `
        -vf 'drawtext=font=Arial:fontcolor=white:fontsize=24:x=8:y=8:text=Platypus' -f md5 -)
    if ($LASTEXITCODE -ne 0 -or $plainFrame.Count -ne 1 -or $textFrame.Count -ne 1 -or
        $plainFrame[0] -notmatch '^MD5=[0-9a-f]{32}$' -or
        $textFrame[0] -notmatch '^MD5=[0-9a-f]{32}$' -or $plainFrame[0] -eq $textFrame[0]) {
        throw 'Text overlay rendering failed.'
    }
    Write-Host 'Passed text overlay rendering'

    $animatedWebp = Join-Path $scratch 'animation.webp'
    & $ffmpeg -hide_banner -v error -y -f lavfi -i 'testsrc2=size=128x72:rate=25:duration=0.2' `
        -an -c:v libwebp -loop 0 $animatedWebp
    if ($LASTEXITCODE -ne 0) { throw 'Animated WebP encoding failed.' }
    $bytes = [IO.File]::ReadAllBytes($animatedWebp)
    if ($bytes.Length -lt 12 -or
        [Text.Encoding]::ASCII.GetString($bytes, 0, 4) -ne 'RIFF' -or
        [Text.Encoding]::ASCII.GetString($bytes, 8, 4) -ne 'WEBP' -or
        [BitConverter]::ToUInt32($bytes, 4) -ne $bytes.Length - 8) {
        throw 'Animated WebP has an invalid RIFF header.'
    }
    $offset = 12L
    $animationHeader = $false
    $frames = 0
    while ($offset -lt $bytes.Length) {
        if ($offset + 8 -gt $bytes.Length) { throw 'Animated WebP has a truncated chunk header.' }
        $tag = [Text.Encoding]::ASCII.GetString($bytes, [int]$offset, 4)
        $length = [BitConverter]::ToUInt32($bytes, [int]($offset + 4))
        if ($offset + 8 + $length -gt $bytes.Length) { throw 'Animated WebP has a truncated chunk.' }
        if ($tag -eq 'ANIM') { $animationHeader = $true }
        if ($tag -eq 'ANMF') { $frames++ }
        $offset += 8 + $length + ($length % 2)
    }
    if ($offset -ne $bytes.Length -or -not $animationHeader -or $frames -lt 2) {
        throw 'Animated WebP is missing its animation header or multiple frames.'
    }
    Write-Host "Passed animated WebP structure ($frames frames)"

    foreach ($case in $cases) {
        $output = Join-Path $scratch $case.Name
        $arguments = @(
            '-hide_banner', '-v', 'error', '-y',
            '-f', 'lavfi', '-i', 'testsrc2=size=128x72:rate=25',
            '-f', 'lavfi', '-i', 'sine=frequency=1000:sample_rate=48000',
            '-t', '0.2', '-threads', '2'
        ) + $case.Args + @($output)
        & $ffmpeg @arguments
        $encodingExitCode = $LASTEXITCODE
        if ($encodingExitCode -ne 0 -or -not (Test-Path -LiteralPath $output -PathType Leaf)) {
            throw "Encoding failed: $($case.Name) (exit code $encodingExitCode)"
        }

        $json = & $ffprobe -v error -show_entries stream=codec_type,codec_name,pix_fmt -of json $output
        if ($LASTEXITCODE -ne 0) { throw "Probe failed: $($case.Name)" }
        $streams = @((($json -join "`n") | ConvertFrom-Json).streams)
        foreach ($type in @('video', 'audio')) {
            $expected = if ($type -eq 'video') { $case.Video } else { $case.Audio }
            $actual = @($streams | Where-Object { $_.codec_type -eq $type } | ForEach-Object { $_.codec_name })
            if (($expected -and ($actual.Count -ne 1 -or $actual[0] -ne $expected)) -or
                (-not $expected -and $actual.Count -ne 0)) {
                throw "Unexpected $type stream in $($case.Name): expected '$expected', got '$($actual -join ',')'."
            }
        }
        if ($case.PixelFormat) {
            $video = @($streams | Where-Object { $_.codec_type -eq 'video' })
            if ($video.Count -ne 1 -or $video[0].pix_fmt -ne $case.PixelFormat) {
                throw "Unexpected pixel format in $($case.Name): expected '$($case.PixelFormat)'."
            }
        }

        $decodeErrors = Join-Path $scratch "$($case.Name).decode.log"
        $savedErrorActionPreference = $ErrorActionPreference
        try {
            $ErrorActionPreference = 'Continue'
            & $ffmpeg -hide_banner -v error -i $output -f null - 2> $decodeErrors
            $decodeExitCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $savedErrorActionPreference
        }
        if ($decodeExitCode -ne 0) {
            throw "Decoding failed: $($case.Name). $(Get-Content -Raw -LiteralPath $decodeErrors)"
        }
        if ($case.Audio -eq 'opus' -and
            (Select-String -Quiet -SimpleMatch -Path $decodeErrors -Pattern 'Error parsing Opus packet header')) {
            throw "Opus EOF parser regression detected: $($case.Name)"
        }
        if ($case.Name -eq 'h264-aac.mp4') {
            $playbackErrors = Join-Path $scratch 'ffplay.log'
            $savedVideoDriver = $env:SDL_VIDEODRIVER
            $savedAudioDriver = $env:SDL_AUDIODRIVER
            try {
                $env:SDL_VIDEODRIVER = 'dummy'
                $env:SDL_AUDIODRIVER = 'dummy'
                $ErrorActionPreference = 'Continue'
                & $ffplay -hide_banner -v error -autoexit -an -nostats $output 2> $playbackErrors
                $playbackExitCode = $LASTEXITCODE
            }
            finally {
                $ErrorActionPreference = $savedErrorActionPreference
                $env:SDL_VIDEODRIVER = $savedVideoDriver
                $env:SDL_AUDIODRIVER = $savedAudioDriver
            }
            $playbackErrorText = Get-Content -Raw -LiteralPath $playbackErrors
            if ($playbackExitCode -ne 0 -or $playbackErrorText) {
                throw "FFplay playback failed: $playbackErrorText"
            }
            Write-Host 'Passed FFplay video playback'
        }
        Write-Host "Passed $($case.Name)"
    }

    $legacyVideoCases = @(
        @{ Codec = 'v308'; PixelFormat = 'yuv444p'; Height = 72 },
        @{ Codec = 'v408'; PixelFormat = 'yuva444p'; Height = 72 },
        @{ Codec = 'v410'; PixelFormat = 'yuv444p10le'; Height = 72 },
        @{ Codec = 'v410'; PixelFormat = 'yuv444p10le'; Height = 2 }
    )
    foreach ($case in $legacyVideoCases) {
        $output = Join-Path $scratch "$($case.Codec)-$($case.Height).mov"
        & $ffmpeg -hide_banner -v error -y -f lavfi `
            -i "testsrc2=size=128x$($case.Height):rate=5:duration=0.4" `
            -an -c:v $case.Codec $output
        if ($LASTEXITCODE -ne 0) { throw "Legacy encoding failed: $($case.Codec)." }

        $tag = @(& $ffprobe -v error -select_streams v:0 -show_entries stream=codec_tag_string `
            -of default=nw=1:nk=1 $output)
        if ($LASTEXITCODE -ne 0 -or $tag.Count -ne 1 -or $tag[0] -ne $case.Codec) {
            throw "Unexpected legacy video tag: $($case.Codec)."
        }

        $reference = @(& $ffmpeg -hide_banner -v error -i $output -map 0:v:0 `
            -pix_fmt $case.PixelFormat -f framemd5 - | Where-Object { $_ -match '^0,' })
        if ($LASTEXITCODE -ne 0) { throw "Automatic decoding failed: $($case.Codec)." }
        $explicit = @(& $ffmpeg -hide_banner -v error -c:v $case.Codec -i $output -map 0:v:0 `
            -pix_fmt $case.PixelFormat -f framemd5 - | Where-Object { $_ -match '^0,' })
        if ($LASTEXITCODE -ne 0 -or $reference.Count -ne 2 -or $explicit.Count -ne 2 -or
            ($reference -join "`n") -ne ($explicit -join "`n")) {
            throw "Explicit decoding differs from the raw-video decoder: $($case.Codec), height $($case.Height)."
        }
        Write-Host "Passed $($case.Codec) encoding and decoding (height $($case.Height))"
    }

    $sonicFixture = Join-Path $PSScriptRoot 'test-data\sonic.avi'
    if (-not (Test-Path -LiteralPath $sonicFixture -PathType Leaf)) {
        throw 'Sonic compatibility fixture is missing.'
    }
    $sonicHash = @(& $ffmpeg -hide_banner -v error -strict experimental `
        -i $sonicFixture -map 0:a:0 -f md5 -)
    if ($LASTEXITCODE -ne 0 -or $sonicHash.Count -ne 1 -or
        $sonicHash[0] -ne 'MD5=4b46a692fad6c6430e5e6832e8d1bb8d') {
        throw 'Sonic decoding differs from the previous FFmpeg build.'
    }
    Write-Host 'Passed Sonic decoding against the previous build'

    $playlist = Join-Path $scratch 'normal-hls.m3u8'
    & $ffmpeg -hide_banner -v error -y -i (Join-Path $scratch 'h264-aac.mp4') `
        -c copy -f hls -hls_time 0.1 -hls_list_size 0 $playlist
    if ($LASTEXITCODE -ne 0) { throw 'HLS playlist creation failed.' }
    & $ffmpeg -hide_banner -v error -i $playlist -f null -
    if ($LASTEXITCODE -ne 0) { throw 'Normal HLS playlist playback failed.' }
    Write-Host 'Passed normal HLS playlist playback'

    Write-Host "All $($cases.Count) software codec tests passed."
}
finally {
    $env:PATH = $savedPath
    Remove-Item -LiteralPath $scratch -Recurse -Force
}

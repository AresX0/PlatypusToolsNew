param(
    [Parameter(Mandatory = $true)]
    [string]$Baseline,

    [Parameter(Mandatory = $true)]
    [string]$Candidate,

    [string[]]$RequiredEncoder = @(),

    [switch]$AllowMissingLegacyHlsProtocol
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Get-FFmpegOutput {
    param([string]$Executable, [string]$Option)

    if (-not (Test-Path -LiteralPath $Executable -PathType Leaf)) {
        throw "FFmpeg executable not found: $Executable"
    }

    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = (Resolve-Path -LiteralPath $Executable).ProviderPath
    $startInfo.Arguments = "-hide_banner -$Option"
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    $process = [System.Diagnostics.Process]::new()
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) {
            throw "Could not start $Executable"
        }
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $output = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) {
            throw "$Executable -$Option failed ($($process.ExitCode)): $errors"
        }
        return $output
    }
    finally {
        $process.Dispose()
    }
}

function Get-FFmpegCapabilities {
    param([string]$Executable, [string]$Option)

    $names = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $section = ''
    foreach ($line in ((Get-FFmpegOutput $Executable $Option) -split "`r?`n")) {
        switch ($Option) {
            { $_ -in 'encoders', 'decoders' } {
                if ($line -match '^\s*([VAS][A-Z.]{5})\s+([A-Za-z0-9_-]+)\s+') {
                    $flags = $Matches[1]
                    $name = $Matches[2]
                    [void]$names.Add($name)
                    foreach ($flag in $flags.ToCharArray()) {
                        if ($flag -ne '.') { [void]$names.Add("${flag}:$name") }
                    }
                }
            }
            'filters' {
                if ($line -match '^\s*([T.][S.](?:[A-Z.])?)\s+([A-Za-z0-9_-]+)\s+\S+->\S+') {
                    $flags = $Matches[1]
                    $name = $Matches[2]
                    [void]$names.Add($name)
                    foreach ($flag in $flags.ToCharArray()) {
                        if ($flag -ne '.') { [void]$names.Add("${flag}:$name") }
                    }
                }
            }
            { $_ -in 'formats', 'devices' } {
                if ($line -match '^\s*([D ])([E ])([d ]?)\s+([A-Za-z0-9_,-]+)\s+') {
                    $demux = $Matches[1] -eq 'D'
                    $mux = $Matches[2] -eq 'E'
                    foreach ($name in $Matches[4].Split(',')) {
                        if ($demux) { [void]$names.Add("input:$name") }
                        if ($mux) { [void]$names.Add("output:$name") }
                    }
                }
            }
            'protocols' {
                if ($line -match '^(Input|Output):\s*$') {
                    $section = $Matches[1].ToLowerInvariant()
                }
                elseif ($section -and $line -match '^\s+([A-Za-z0-9_-]+)\s*$') {
                    [void]$names.Add("${section}:$($Matches[1])")
                }
            }
            'pix_fmts' {
                if ($line -match '^([I.][O.][H.][P.][B.])\s+([A-Za-z0-9_-]+)\s+') {
                    $flags = $Matches[1]
                    $name = $Matches[2]
                    [void]$names.Add($name)
                    foreach ($flag in $flags.ToCharArray()) {
                        if ($flag -ne '.') { [void]$names.Add("${flag}:$name") }
                    }
                }
            }
            'sample_fmts' {
                if ($line -match '^([A-Za-z0-9_-]+)\s+\d+\s*$') {
                    [void]$names.Add($Matches[1])
                }
            }
            'layouts' {
                if ($line -eq 'Individual channels:') { $section = 'channel' }
                elseif ($line -eq 'Standard channel layouts:') { $section = 'layout' }
                elseif ($section -and $line -match '^(\S+)\s+\S+' -and $Matches[1] -ne 'NAME') {
                    [void]$names.Add("${section}:$($Matches[1])")
                }
            }
            { $_ -in 'bsfs', 'hwaccels', 'dispositions' } {
                if ($line -match '^\s*([A-Za-z0-9_-]+)\s*$') {
                    [void]$names.Add($Matches[1])
                }
            }
        }
    }
    if ($names.Count -eq 0) {
        throw "Could not parse -$Option output from $Executable"
    }
    return ,$names
}

$options = @(
    'encoders', 'decoders', 'filters', 'formats', 'devices', 'protocols',
    'pix_fmts', 'sample_fmts', 'layouts', 'bsfs', 'hwaccels', 'dispositions'
)
$missingCount = 0
foreach ($option in $options) {
    $before = Get-FFmpegCapabilities $Baseline $option
    $after = Get-FFmpegCapabilities $Candidate $option
    $missing = @($before | Where-Object { -not $after.Contains($_) } | Sort-Object)
    if ($option -eq 'protocols' -and $AllowMissingLegacyHlsProtocol -and $missing -contains 'input:hls') {
        Write-Host 'protocols: approved exception for the obsolete input:hls URL protocol'
        $missing = @($missing | Where-Object { $_ -ne 'input:hls' })
    }
    Write-Host "${option}: baseline=$($before.Count), candidate=$($after.Count), missing=$($missing.Count)"
    if ($missing.Count -gt 0) {
        $missing | ForEach-Object { Write-Host "  $_" }
        $missingCount += $missing.Count
    }
    if ($option -eq 'encoders' -and $RequiredEncoder.Count -gt 0) {
        $missingRequired = @($RequiredEncoder | Sort-Object -Unique | Where-Object { -not $after.Contains($_) })
        Write-Host "required encoders: missing=$($missingRequired.Count)"
        if ($missingRequired.Count -gt 0) {
            $missingRequired | ForEach-Object { Write-Host "  $_" }
            $missingCount += $missingRequired.Count
        }
    }
}
if ($missingCount -gt 0) {
    throw "Candidate is missing $missingCount baseline or required capabilities or flags."
}
Write-Host 'All compared baseline capabilities are present, apart from any approved exception reported above.'

# Regenerate the README animation on Windows with .NET 8 and FFmpeg.
# This renders an original mock editor offscreen. No desktop or API access.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$frames = Join-Path $PSScriptRoot 'pointer-demo'
$out = Join-Path $root 'docs\pointer-mode.gif'
$ffmpeg = (Get-Command ffmpeg -CommandType Application -ErrorAction Stop).Source
dotnet run --project (Join-Path $root 'test\PointerDemo') -c Release -- $frames
if ($LASTEXITCODE) { throw 'Could not render the pointer demo.' }
$palette = '[0:v]split[a][b];[a]palettegen=reserve_transparent=1[p];[b][p]paletteuse=dither=none:diff_mode=rectangle'
& $ffmpeg -hide_banner -loglevel error -y -framerate 20 -i (Join-Path $frames 'frame-%03d.png') -filter_complex $palette -loop 0 $out
if ($LASTEXITCODE) { throw 'Could not encode the GIF.' }
Get-Item -LiteralPath $out | Select-Object FullName,Length

param([switch] $Zip)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
python -X utf8 (Join-Path $root 'ocr\build.py') --verify
if ($LASTEXITCODE -ne 0) { throw '请运行 python -X utf8 .\ocr\build.py 准备混合识别模型。' }
$out = Join-Path $root '便携版'
$offline = Join-Path $root 'localmt\dist\offline'
if (!(Test-Path -LiteralPath (Join-Path $offline 'translate.exe'))) {
    throw '请按 localmt\README.md 构建离线组件。'
}
foreach ($path in $offline,(Join-Path $out 'offline')) {
    if (Test-Path -LiteralPath (Join-Path $path 'runtime\cudnn64_9.dll')) {
        throw '请使用干净的构建目录，旧版离线组件中含有本版本不需要的 cuDNN 文件。'
    }
}
dotnet publish (Join-Path $root 'src\PingYi.csproj') -c Release -r win-x64 --self-contained true -o $out
if ($LASTEXITCODE -ne 0) { throw '屏译发布失败。' }
$dest = Join-Path $out 'offline'
New-Item -ItemType Directory -Path $dest -Force | Out-Null
Get-ChildItem -LiteralPath $offline | Copy-Item -Destination $dest -Recurse -Force
foreach ($name in '使用说明.txt','LICENSE','notices') {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $out -Force -Recurse
}
if ($Zip) {
    $zipfile = Join-Path $root '屏译-Windows-x64.zip'
    Compress-Archive -LiteralPath $out -DestinationPath $zipfile -CompressionLevel Optimal -Force
}
Get-ChildItem -LiteralPath $out | Select-Object Name,Length

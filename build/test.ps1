$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    dotnet run --project test\PointerTest -c Release
    if ($LASTEXITCODE) {throw 'Pointer test failed.'}
    dotnet run --project test\PointerSessionTest -c Release
    if ($LASTEXITCODE) {throw 'Pointer session test failed.'}
    dotnet run --project test\CacheTest -c Release
    if ($LASTEXITCODE) {throw 'Persistent translation cache test failed.'}
    dotnet run --project test\HotkeyTest -c Release
    if ($LASTEXITCODE) {throw 'Hotkey test failed.'}
    dotnet run --project test\OcrTest -c Release
    if ($LASTEXITCODE) {throw 'OCR test failed.'}
    dotnet run --project test\AutoDetectorTest -c Release
    if ($LASTEXITCODE) {throw 'Mixed text detection test failed.'}
    dotnet run --project test\AutoOcrTest -c Release -- --stress
    if ($LASTEXITCODE) {throw 'Mixed OCR test failed.'}
    dotnet run --project test\DynamicTest -c Release
    if ($LASTEXITCODE) {throw 'Dynamic OCR test failed.'}
    dotnet run --project test\OrientationTest -c Release -- --tiny
    if ($LASTEXITCODE) {throw 'Orientation test failed.'}
    dotnet run --project test\TinyTest -c Release
    if ($LASTEXITCODE) {throw 'Small label OCR test failed.'}
    dotnet run --project test\CaptionTest -c Release
    if ($LASTEXITCODE) {throw 'Caption test failed.'}
    foreach ($name in 'DesktopTest','AppTest') {
        dotnet build "test\$name" -c Debug -p:NoWarn=WFAC010 -v:q
        if ($LASTEXITCODE) {throw "$name build failed."}
        $bin = Join-Path $root "test\$name\bin\Debug\net8.0-windows10.0.19041.0"
        $offline = Join-Path $bin 'offline'
        if (!(Test-Path -LiteralPath $offline)) {
            New-Item -Path $offline -ItemType Junction -Target (Resolve-Path -LiteralPath 'localmt\dist\offline').Path | Out-Null
        }
        & (Join-Path $bin "$name.exe")
        if ($LASTEXITCODE) {throw "$name failed."}
    }
    dotnet run --project test\ReleaseTest -c Release
    if ($LASTEXITCODE) {throw 'Cross-process test failed.'}
} finally {Pop-Location}

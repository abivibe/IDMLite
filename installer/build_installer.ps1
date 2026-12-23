# Build IDMLite Single-File Custom WPF Installer (with Embedded Silent Inno Setup Payload)

param([switch]$ReuseExistingPayload)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir
$issPath = Join-Path $rootDir "installer\setup.iss"
$outDir = Join-Path $rootDir "installer\output"
$payloadExe = Join-Path $outDir "IDMLite_Payload_v1.0.4.1.exe"
$innoOutExe = Join-Path $outDir "IDMLite_Setup_v1.0.4.1.exe"
$stubOutDir = Join-Path $outDir "setup_stub"
$dotnet = Join-Path $rootDir "installer\toolchain\dotnet\dotnet.exe"
if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = "dotnet" }

if (-not (Test-Path $outDir)) {
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
}

# 1. Compile Inno Setup payload (runs silently inside the custom WPF setup UI)
if (-not ($ReuseExistingPayload -and (Test-Path -LiteralPath $payloadExe))) {
    $dist = Join-Path $scriptDir 'dist_app'
    if (!(Test-Path -LiteralPath (Join-Path $dist 'idmlite_app.dll'))) {
        throw 'Missing Rust library. Run scripts/build.ps1 before packaging.'
    }
    foreach ($asset in @('extension\capture.js','extension_firefox\capture.js','RUST-THIRD-PARTY-NOTICES.txt')) {
        if (!(Test-Path -LiteralPath (Join-Path $dist $asset))) { throw "Missing Rust release asset: $asset" }
    }
    if ((& (Join-Path $dist 'idm_social_engine.exe') --version) -ne 'IDMLite Rust 1.0.4.1') {
        throw 'Unexpected social engine version.'
    }
    if ((Get-Item -LiteralPath (Join-Path $dist 'IDMLite.exe')).VersionInfo.FileVersion -ne '1.0.4.1') {
        throw 'Unexpected staged application version. Run scripts/build.ps1 before packaging.'
    }
    $isccCandidates = @(
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 7\ISCC.exe",
        "C:\Program Files\Inno Setup 7\ISCC.exe",
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Get-Command iscc.exe -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
    )
    $isccPath = $isccCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $isccPath) {
        Write-Host "[ERROR] Inno Setup Compiler (ISCC.exe) not found." -ForegroundColor Red
        Exit 1
    }

    Write-Host "=============================================" -ForegroundColor Cyan
    Write-Host "  Step 1/3: Compiling Inno Setup Payload" -ForegroundColor Cyan
    Write-Host "=============================================" -ForegroundColor Cyan
    Write-Host "Using compiler: $isccPath" -ForegroundColor Gray

    Push-Location "$rootDir\installer"
    try {
        & $isccPath "$issPath"
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed: $LASTEXITCODE" }
    } finally { Pop-Location }

    if (-not (Test-Path -LiteralPath $innoOutExe)) {
        throw "Inno Setup did not produce $innoOutExe"
    }
    Move-Item -LiteralPath $innoOutExe -Destination $payloadExe -Force
} else {
    Write-Host "Reusing existing Inno Setup payload: $payloadExe" -ForegroundColor Yellow
}

# 2. Publish Custom Obsidian-Emerald WPF Setup Launcher as self-contained single-file EXE
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host "  Step 2/3: Publishing Custom WPF Setup UI" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan
if (Test-Path -LiteralPath $stubOutDir) { Remove-Item -LiteralPath $stubOutDir -Recurse -Force }
& $dotnet publish (Join-Path $rootDir "setup_ui\SetupLauncher.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None -p:DebugSymbols=false `
    -o $stubOutDir
if ($LASTEXITCODE -ne 0) { throw "Custom Setup UI publish failed: $LASTEXITCODE" }

$stubExe = Join-Path $stubOutDir "IDMLiteSetup.exe"
if (-not (Test-Path -LiteralPath $stubExe)) {
    throw "Custom Setup UI stub not found at $stubExe"
}

# 3. Embed Inno Setup payload as appended binary trailer (0 RAM overhead, 100% single-file EXE)
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host "  Step 3/3: Bundling Single-File Setup EXE" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan

$finalSetup = $innoOutExe
if (Test-Path -LiteralPath $finalSetup) { Remove-Item -LiteralPath $finalSetup -Force }

$outStream = [IO.File]::Create($finalSetup)
try {
    $stubStream = [IO.File]::OpenRead($stubExe)
    try { $stubStream.CopyTo($outStream) } finally { $stubStream.Dispose() }

    $payloadOffset = [int64]$outStream.Position
    $payloadStream = [IO.File]::OpenRead($payloadExe)
    try {
        $payloadLength = [int64]$payloadStream.Length
        $payloadStream.CopyTo($outStream)
    } finally { $payloadStream.Dispose() }

    $bw = New-Object IO.BinaryWriter($outStream, [Text.Encoding]::ASCII, $true)
    try {
        $bw.Write($payloadOffset)
        $bw.Write($payloadLength)
        $bw.Write([Text.Encoding]::ASCII.GetBytes("IDMLITE_PAYLD_V1"))
        $bw.Flush()
    } finally { $bw.Dispose() }
} finally {
    $outStream.Dispose()
}

if (Test-Path -LiteralPath $finalSetup) {
    $rootSetup = Join-Path $rootDir 'IDMLite_Setup_v1.0.4.1.exe'
    Copy-Item -LiteralPath $finalSetup -Destination $rootSetup -Force
    $hash = (Get-FileHash -LiteralPath $rootSetup -Algorithm SHA256).Hash
    "$hash  IDMLite_Setup_v1.0.4.1.exe" | Set-Content -LiteralPath "$rootSetup.sha256" -Encoding ascii
    $size = (Get-Item -LiteralPath $finalSetup).Length
    $sizeMb = [Math]::Round($size / (1024 * 1024), 2)
    Write-Host "`n[SUCCESS] Single-file Custom WPF Installer created!" -ForegroundColor Green
    Write-Host "Package: $finalSetup ($sizeMb MB)" -ForegroundColor Green
    Write-Host "SHA-256: $hash" -ForegroundColor Gray
} else {
    Write-Host "`n[ERROR] Final setup executable was not generated." -ForegroundColor Red
    Exit 1
}

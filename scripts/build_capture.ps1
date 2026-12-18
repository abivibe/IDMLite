$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$wasm = Join-Path $root 'idmlite_app/target/capture.wasm'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $wasm) | Out-Null
rustc --edition 2024 --target wasm32-unknown-unknown --crate-type cdylib -C opt-level=z -C panic=abort -C strip=symbols (Join-Path $root 'idmlite_app/capture.rs') -o $wasm
if ($LASTEXITCODE -ne 0) { throw 'Rust capture build failed. Install wasm32-unknown-unknown with rustup.' }
$bytes = [IO.File]::ReadAllBytes($wasm) -join ','
$js = "// Generated from idmlite_app/capture.rs by scripts/build_capture.ps1`nglobalThis.idmCapture = new WebAssembly.Instance(new WebAssembly.Module(new Uint8Array([$bytes]))).exports;`n"
[IO.File]::WriteAllText((Join-Path $root 'extension/capture.js'), $js)

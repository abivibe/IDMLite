param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $PSScriptRoot '../idmlite_app/Cargo.toml'
$metadata = cargo metadata --manifest-path $manifest --locked --offline --filter-platform x86_64-pc-windows-msvc --format-version 1
if ($LASTEXITCODE -ne 0) { throw 'Rust dependency inventory failed' }
$packages = ($metadata | ConvertFrom-Json).packages
$notices = New-Object Text.StringBuilder
foreach ($pkg in $packages) {
    if (!$pkg.source) { continue }
    [void]$notices.AppendLine("=== $($pkg.name) $($pkg.version) / $($pkg.license) ===")
    [void]$notices.AppendLine($pkg.repository)
    [void]$notices.AppendLine("https://crates.io/crates/$($pkg.name)/$($pkg.version)")
    $folder = Split-Path -Parent $pkg.manifest_path
    foreach ($file in (Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^(LICENSE|LICENCE|NOTICE|COPYING|COPYRIGHT)' })) {
        [void]$notices.AppendLine([IO.File]::ReadAllText($file.FullName))
    }
    [void]$notices.AppendLine()
}
[IO.File]::WriteAllText((Join-Path $Destination 'RUST-THIRD-PARTY-NOTICES.txt'), $notices.ToString())

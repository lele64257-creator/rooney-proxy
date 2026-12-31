$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$package=Join-Path $PSScriptRoot 'package'
New-Item -Force -ItemType Directory $package | Out-Null
$lockText=[System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Cargo.lock')).Replace("`r`n", "`n")
$hasher=[System.Security.Cryptography.SHA256]::Create()
try { $lockHash=([System.BitConverter]::ToString($hasher.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($lockText)))).Replace('-', '').ToLower() }
finally { $hasher.Dispose() }
if (!(Select-String -Path assets/THIRD-PARTY-NOTICES.txt -SimpleMatch "Cargo.lock SHA256: $lockHash")) { throw 'Regenerate third-party notices for this Cargo.lock first' }
Copy-Item assets/Rooney.ico,assets/Slint-LICENSE.md,assets/THIRD-PARTY-NOTICES.txt "$package/"
if ((Get-FileHash assets/fonts/NotoSansSC.ttf).Hash.ToLower() -ne 'a3041811a78c361b1de50f953c805e0244951c21c5bd412f7232ef0d899af0da') { throw 'Bundled Chinese font checksum mismatch' }
Copy-Item assets/fonts/OFL.txt "$package/NotoSansSC-OFL.txt"
function Verified($url,$name,$sha) {
  $path=Join-Path $package $name
  if (!(Test-Path $path) -or (Get-FileHash $path).Hash.ToLower() -ne $sha) { Invoke-WebRequest $url -OutFile $path }
  if ((Get-FileHash $path).Hash.ToLower() -ne $sha) { throw "Checksum mismatch: $name" }
}
Verified 'https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-compatible-v1.19.36.zip' 'Mihomo.zip' 'db4f54de11ebc2e8dcfeb1fe5bee722a4cdcafe66c5f79fc652a55ad98911609'
Verified 'https://codeload.github.com/MetaCubeX/mihomo/zip/refs/tags/v1.19.36' 'Mihomo-source.zip' 'fad45cd58fb5f1633daada332d7441a2f8235f7ae0183261ca80acadd2297f1c'
Expand-Archive "$package/Mihomo.zip" target/core-test -Force
$core=Join-Path $PSScriptRoot 'target/core-test/mihomo-windows-amd64-compatible.exe'
if ((Get-FileHash $core).Hash.ToLower() -ne 'b52a72e207ada0074425e75e7bdf8c0cfdf30d5db507a6d9bc52acd7efa1a74b') { throw 'Mihomo executable checksum mismatch' }
$env:MIHOMO=$core
cargo test --locked
if ($LASTEXITCODE -ne 0) { throw 'Rust or Mihomo configuration tests failed' }
cargo build --release --locked
if ($LASTEXITCODE -ne 0) { throw 'Rust build failed' }
python check-runtime.py target/release/rooney-proxy-native.exe
if ($LASTEXITCODE -ne 0) { throw 'Standalone runtime dependency check failed' }
Copy-Item target/release/rooney-proxy-native.exe "$package/RooneyProxyNative.exe"
Expand-Archive "$package/Mihomo-source.zip" target/core-source -Force
Copy-Item target/core-source/mihomo-1.19.36/LICENSE "$package/Mihomo-LICENSE.txt"
Copy-Item README.md "$package/README.txt"
Copy-Item LICENSE "$package/LICENSE.txt"
New-Item -Force -ItemType Directory ../dist | Out-Null
$nsis='C:\Program Files (x86)\NSIS\makensis.exe'
if (!(Test-Path $nsis)) { throw 'Install NSIS first, then rerun native/build.ps1' }
& $nsis /WX /INPUTCHARSET UTF8 installer/client.nsi
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
Get-FileHash ../dist/RooneyProxyNative-Setup-4.9.0-rust.2.exe -Algorithm SHA256 | Format-List

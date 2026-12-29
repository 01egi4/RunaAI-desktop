param([string]$Output = "artifacts/tinyasr")
$ErrorActionPreference = 'Stop'
$root = Join-Path ([System.IO.Path]::GetTempPath()) ("runa-tinyasr-" + [Guid]::NewGuid())
$pin = 'c2e03f26442ab2e4b9e14c3919a85eede2f86d84'
$destination = New-Item -ItemType Directory -Force $Output
try {
    git clone --filter=blob:none --no-checkout https://github.com/dkaraush/tinyasr.git $root
    if ($LASTEXITCODE) { throw 'TinyASR clone failed' }
    git -C $root sparse-checkout init --cone
    if ($LASTEXITCODE) { throw 'TinyASR sparse checkout setup failed' }
    git -C $root sparse-checkout set src include
    if ($LASTEXITCODE) { throw 'TinyASR sparse checkout failed' }
    git -C $root checkout --detach $pin
    if ($LASTEXITCODE) { throw 'Pinned TinyASR checkout failed' }
    if ((git -C $root rev-parse HEAD) -ne $pin) { throw 'TinyASR revision mismatch' }
    if ((Get-Content (Join-Path $root LICENSE) -Raw) -notmatch 'Apache License') { throw 'TinyASR licence mismatch' }
    Push-Location $root
    try {
        cargo rustc --release --features c-api --lib --crate-type cdylib
        if ($LASTEXITCODE) { throw 'TinyASR build failed' }
    } finally { Pop-Location }
    Copy-Item (Join-Path $root 'target/release/tinyasr.dll') $destination.FullName
    Copy-Item (Join-Path $root 'LICENSE') (Join-Path $destination.FullName 'TinyASR-LICENSE.txt')
    Invoke-WebRequest 'https://raw.githubusercontent.com/snakers4/silero-vad/446da2ad95fc90d67a3b12e12ea3f5410b9b3ec4/LICENSE' -OutFile (Join-Path $destination.FullName 'Silero-VAD-LICENSE.txt')
    @"
TinyASR runtime and quantized model pack: Apache-2.0, Telegram / dkaraush.
Source: https://github.com/dkaraush/tinyasr/tree/$pin
Models: https://huggingface.co/TelegramMessenger/TinyASR
Silero voice activity detection: MIT, https://github.com/snakers4/silero-vad
Training corpus YODAS v3: https://huggingface.co/datasets/espnet/yodas3 (CC BY 3.0).
"@ | Set-Content -Encoding utf8 (Join-Path $destination.FullName 'TinyASR-NOTICES.txt')
} finally { if (Test-Path $root) { Remove-Item -Recurse -Force $root } }

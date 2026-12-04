# Downloads what the Windows build needs but git doesn't keep, into windows\deps (each file checked
# against its SHA-256):
#   deps\model\          SenseVoice-Small (model.int8.onnx, tokens.txt) and its test recordings
#   deps\llama\          llama.cpp's own Windows build (Vulkan, with the CPU backends), for correction
#   deps\test-model.gguf a tiny Qwen for the correction tests (-TestModel only)
param([switch] $TestModel)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-Location $PSScriptRoot
$deps = Join-Path $PSScriptRoot 'deps'
New-Item -ItemType Directory -Force $deps | Out-Null

function Fetch([string] $url, [string] $path, [string] $sha256) {
    if ((Test-Path $path) -and ((Get-FileHash $path -Algorithm SHA256).Hash -eq $sha256)) { return }
    Write-Host "downloading $url"
    New-Item -ItemType Directory -Force (Split-Path -Parent $path) | Out-Null
    Invoke-WebRequest -Uri $url -OutFile "$path.part"
    $hash = (Get-FileHash "$path.part" -Algorithm SHA256).Hash
    if ($sha256 -and $hash -ne $sha256) { Remove-Item "$path.part"; throw "checksum mismatch for $url ($hash)" }
    Move-Item -Force "$path.part" $path
}

# SenseVoice-Small, pinned to one revision of sherpa-onnx's export (the same model the Mac app bundles).
$hf = 'https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07'
Fetch "$hf/model.int8.onnx" "$deps\model\model.int8.onnx" 'C71F0CE00BEC95B07744E116345E33D8CBBE08CEF896382CF907BF4B51A2CD51'
Fetch "$hf/tokens.txt" "$deps\model\tokens.txt" 'F449EB28DC567533D7FA59BE34E2ABCA8784F771850C78A47FB731A31429A1DC'
Fetch "$hf/LICENSE" "$deps\model\LICENSE" ''
foreach ($wav in 'en', 'ja', 'ko', 'yue', 'zh') {
    Fetch "$hf/test_wavs/$wav.wav" "$deps\model\test_wavs\$wav.wav" ''
}

# llama.cpp's Windows release: llama.dll, ggml*.dll (Vulkan and every CPU variant; it picks the best at run time).
$llamaBuild = 'b12977'   # = v1.1.1, the version the Mac builds; the first with Qwen4
$zip = "$deps\llama-$llamaBuild-bin-win-vulkan-x64.zip"
Fetch "https://github.com/ggml-org/llama.cpp/releases/download/$llamaBuild/llama-$llamaBuild-bin-win-vulkan-x64.zip" $zip `
    '7EB25D19B6279242EADCD6BCA45A1FFB2660B7DE7FE074014AE6E2DC739C511F'
if (-not (Test-Path "$deps\llama\BUILD") -or (Get-Content "$deps\llama\BUILD") -ne $llamaBuild) {
    if (Test-Path "$deps\llama") { Remove-Item -Recurse -Force "$deps\llama" }
    $unpacked = "$deps\llama-unpacked"
    if (Test-Path $unpacked) { Remove-Item -Recurse -Force $unpacked }
    Expand-Archive $zip $unpacked
    New-Item -ItemType Directory -Force "$deps\llama" | Out-Null
    # Only the libraries; not the tools.
    Get-ChildItem $unpacked -Recurse -File | Where-Object { $_.Extension -eq '.dll' -and $_.Name -notmatch '-impl\.dll$' -and $_.Name -notmatch '^(mtmd|llama-common)\.dll$' } |
        Copy-Item -Destination "$deps\llama"
    Get-ChildItem $unpacked -Recurse -File -Filter 'LICENSE*' | Copy-Item -Destination "$deps\llama"
    Remove-Item -Recurse -Force $unpacked
    Set-Content "$deps\llama\BUILD" $llamaBuild
}

if ($TestModel) {
    Fetch 'https://huggingface.co/unsloth/Qwen3.5-0.8B-GGUF/resolve/6ab461498e2023f6e3c1baea90a8f0fe38ab64d0/Qwen3.5-0.8B-Q4_K_M.gguf' `
        "$deps\test-model.gguf" 'BD258782E35F7F458F8ACED1ADC053E6E92E89BC735BA3BE89D38A06121DC517'
}
Write-Host 'dependencies ready'

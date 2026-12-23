# Готовит необязательные наборы помощника для установки без сети: модель Qwen3-VL 4B и голос Whisper.
# Запускается один раз на компьютере с интернетом. Нужно около 4 ГБ на диске.
#   ./scripts/prepare-ai.ps1 -Out D:\VisitAI
# Папки из -Out перенесите на рабочий компьютер и установите: «Помощник → Модели…» → «Установить из папки…».
param([Parameter(Mandatory)][string]$Out, [ValidateSet('all', 'model', 'speech')][string]$Kind = 'all')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$hf = 'https://huggingface.co'
$unsloth = "$hf/unsloth/Qwen3-VL-4B-Instruct-GGUF/resolve/00c00da0690c4b14b5539b02c4ea5d7c9102b35e"
$whisper = "$hf/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1"

function Get-Checked([string]$Url, [string]$File, [string]$Sha) {
    New-Item -ItemType Directory -Force (Split-Path $File) | Out-Null
    if ((Test-Path $File) -and (Get-FileHash $File -Algorithm SHA256).Hash -eq $Sha) { return }
    Write-Host "Скачиваю $(Split-Path $File -Leaf)…"
    Invoke-WebRequest $Url -OutFile $File -UseBasicParsing
    $got = (Get-FileHash $File -Algorithm SHA256).Hash
    if ($got -ne $Sha) { Remove-Item $File; throw "Контрольная сумма не совпала: $File. Ожидалась $Sha, получена $got." }
}

function Write-Manifest([string]$Folder, $Manifest) {
    $root = (Resolve-Path $Folder).Path.TrimEnd('\', '/')
    $Manifest.Files = @(Get-ChildItem $root -Recurse -File | Where-Object Name -ne 'visit-ai.json' | ForEach-Object {
        [ordered]@{ Path = $_.FullName.Substring($root.Length + 1).Replace('\', '/'); Size = $_.Length; Sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    })
    [IO.File]::WriteAllText((Join-Path $root 'visit-ai.json'), ($Manifest | ConvertTo-Json -Depth 5))
    Write-Host "Готово: $root"
}

if ($Kind -ne 'speech') {
    $p = Join-Path $Out 'Qwen3-VL-4B'
    $zip = Join-Path $Out 'llama-b7200-bin-win-vulkan-x64.zip'
    Get-Checked 'https://github.com/ggml-org/llama.cpp/releases/download/b7200/llama-b7200-bin-win-vulkan-x64.zip' $zip '633f138f8751616376652cf5a183615486f5f3681410b516bb3d2d6d36ed08c6'
    Get-Checked "$unsloth/Qwen3-VL-4B-Instruct-UD-Q4_K_XL.gguf" (Join-Path $p 'models/Qwen3-VL-4B-Instruct-UD-Q4_K_XL.gguf') 'a5563711a524defc06d67438a497ce4ba9a0fb126f28456a9f207e2ad104eb75'
    Get-Checked "$unsloth/mmproj-F16.gguf" (Join-Path $p 'models/mmproj-F16.gguf') '1b9f4e92f0fbda14d7d7b58baed86039b8a980fe503d9d6a9393f25c0028f1fc'
    $all = Join-Path $Out 'llama-unpacked'
    if (Test-Path $all) { Remove-Item $all -Recurse -Force }
    Expand-Archive $zip $all
    # Из движка нужен только сервер и его библиотеки.
    New-Item -ItemType Directory -Force (Join-Path $p 'engine') | Out-Null
    Get-ChildItem $all -Recurse -File | Where-Object { $_.Name -eq 'llama-server.exe' -or $_.Name -eq 'llama-server-impl.dll' -or $_.Name -like 'LICENSE*' -or ($_.Extension -eq '.dll' -and $_.Name -notlike '*-impl.dll') } | Copy-Item -Destination (Join-Path $p 'engine') -Force
    Remove-Item $all -Recurse -Force
    Invoke-WebRequest 'https://raw.githubusercontent.com/ggml-org/llama.cpp/b7200/LICENSE' -OutFile (Join-Path $p 'LICENSE-llama.cpp.txt') -UseBasicParsing
    Invoke-WebRequest 'https://raw.githubusercontent.com/QwenLM/Qwen3-VL/main/LICENSE' -OutFile (Join-Path $p 'LICENSE-Qwen3-VL.txt') -UseBasicParsing
    Write-Manifest $p ([ordered]@{
        Id = 'qwen3-vl-4b-instruct-ud-q4kxl'; Kind = 'Model'; Title = 'Qwen3-VL-4B-Instruct UD-Q4_K_XL'; Version = '00c00da0690c'
        EngineKind = 'Llama'; EngineVersion = 'b7200 Vulkan'; Engine = 'engine/llama-server.exe'
        Model = 'models/Qwen3-VL-4B-Instruct-UD-Q4_K_XL.gguf'; Vision = 'models/mmproj-F16.gguf'
        ModelLicense = 'Apache-2.0'; EngineLicense = 'MIT'; CommercialUse = $true
        Source = 'huggingface.co/unsloth/Qwen3-VL-4B-Instruct-GGUF, github.com/ggml-org/llama.cpp'
        LicenseFiles = @('LICENSE-Qwen3-VL.txt', 'LICENSE-llama.cpp.txt'); Files = @()
    })
}

if ($Kind -ne 'model') {
    $p = Join-Path $Out 'Whisper-small'
    Get-Checked "$whisper/ggml-small-q5_1.bin" (Join-Path $p 'models/ggml-small-q5_1.bin') 'ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb'
    Invoke-WebRequest 'https://raw.githubusercontent.com/openai/whisper/main/LICENSE' -OutFile (Join-Path $p 'LICENSE-Whisper.txt') -UseBasicParsing
    Write-Manifest $p ([ordered]@{
        Id = 'whisper-small-q5_1'; Kind = 'Speech'; Title = 'Whisper small'; Version = 'ggml-small-q5_1.bin'
        EngineKind = 'Whisper'; EngineVersion = '1.9.6'; Engine = ''; Model = 'models/ggml-small-q5_1.bin'
        ModelLicense = 'MIT'; EngineLicense = 'MIT'; CommercialUse = $true
        Source = 'huggingface.co/ggerganov/whisper.cpp'; LicenseFiles = @('LICENSE-Whisper.txt'); Files = @()
    })
}

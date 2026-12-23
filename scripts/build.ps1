# Полная сборка выпуска из чистого каталога: тесты, автономная публикация win-x64, установщик, проверка состава и архив.
# Требуются .NET SDK 10 и, для установщика, Inno Setup 7 (ISCC.exe в PATH или параметр -Iscc).
#   ./scripts/build.ps1                  выпуск целиком, результат в artifacts/
#   ./scripts/build.ps1 -SkipInstaller   без установщика и архива
param([string]$Iscc = "ISCC.exe", [switch]$SkipInstaller)
$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $root
[Environment]::CurrentDirectory = $root

function Invoke-Checked([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Команда завершилась с кодом ${LASTEXITCODE}: $Exe $Arguments" }
}
# Тексты для пользователя: с меткой UTF-8 и концами строк Windows, чтобы их правильно показал любой Блокнот.
function Copy-Text([string]$From, [string]$To) {
    $text = [IO.File]::ReadAllText("$root/$From").Replace("`r`n", "`n").Replace("`n", "`r`n")
    [IO.File]::WriteAllText("$root/$To", $text, (New-Object Text.UTF8Encoding $true))
}
function Step([string]$Text) { Write-Host "`n=== $Text ===" }

Step "Чистый каталог"
$version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
$name = "VISIT_Project_Pro_$version"
$zip = "artifacts/$name.zip"
$old = @($zip, "artifacts/publish", "artifacts/installer", "artifacts/release") + @(Get-ChildItem src, tests, tools -Directory | ForEach-Object { "$($_.FullName)/bin"; "$($_.FullName)/obj" })
$old | Where-Object { Test-Path $_ } | ForEach-Object { Remove-Item $_ -Recurse -Force }

Step "Сборка и тесты"
Invoke-Checked dotnet @("--info")
Invoke-Checked dotnet @("restore", "VisitProjectPro.slnx", "--locked-mode")
Invoke-Checked dotnet @("build", "VisitProjectPro.slnx", "--configuration", "Release", "--no-restore")
Invoke-Checked dotnet @("test", "VisitProjectPro.slnx", "--configuration", "Release", "--no-build")

Step "Публикация"
$publish = "artifacts/publish/win-x64"
Invoke-Checked dotnet @("publish", "./src/Visit.Desktop/Visit.Desktop.csproj", "--configuration", "Release", "--runtime", "win-x64", "--self-contained", "true", "--no-restore", "--output", "./$publish")
# Каталог поставщика делается из его прайс-листа и в репозиторий не входит:
#   dotnet run --project tools/Visit.Tool -c Release -- goods <прайс.xlsx> artifacts/goods/INTANT.visitgoods
$goods = "artifacts/goods/INTANT.visitgoods"
if (Test-Path $goods) { New-Item -ItemType Directory -Force "$publish/Suppliers" | Out-Null; Copy-Item $goods "$publish/Suppliers/" }
else { Write-Host "Каталога поставщика нет ($goods). Выпуск собирается без него: прайс-лист загрузит пользователь." }
if ($SkipInstaller) { Write-Host "Готово: $publish"; return }

Step "Установщик"
Invoke-Checked $Iscc @("installer/VisitProjectPro.iss")
$setup = "artifacts/installer/VISIT_Project_Pro_Setup_x64.exe"
if (-not (Test-Path $setup)) { throw "Установщик не создан: $setup" }

Step "Папка выпуска"
$release = "artifacts/release/$name"
$checks = "$release/Проекты для проверки"
New-Item -ItemType Directory -Force "$checks/Замер быстродействия" | Out-Null
Copy-Item $setup $release
Copy-Text "docs/USER_GUIDE.md" "$release/Руководство.txt"
Copy-Text "docs/release/Прочитайте.txt" "$release/Прочитайте.txt"
Copy-Text "docs/release/ПРОВЕРКА_WINDOWS.md" "$release/Проверка в Windows.txt"
Copy-Item samples/* $checks -Recurse -Exclude assets, installer, "Нагрузка*.visit"
Copy-Item scripts/selfcheck.cmd $checks
Copy-Item "samples/Нагрузка*.visit", scripts/benchmark.cmd "$checks/Замер быстродействия"

# Исходники: файлы git и новые, ещё не записанные в него, а в распакованном архиве — всё, кроме результатов сборки.
$files = if (Test-Path .git) { & git -c core.quotepath=off ls-files --cached --others --exclude-standard; if ($LASTEXITCODE -ne 0) { throw "git ls-files" } }
         else { Get-ChildItem -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($root.Length + 1).Replace('\', '/') } | Where-Object { $_ -notmatch '^artifacts/|(^|/)(bin|obj|\.vs)/' } }
# Снимки и протоколы прежних проверок остаются в папке проекта: в них пути сборки, и весят они больше кода.
# Удалённый, но ещё не записанный в git файл числится в списке, хотя на диске его нет.
foreach ($f in $files | Where-Object { $_ -notlike "docs/evidence/*" -and (Test-Path -LiteralPath $_) }) {
    $to = "$release/Исходники/$f"
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    Copy-Item -LiteralPath $f $to
}
foreach ($f in "VisitProjectPro.slnx", "src/Visit.Core/Model.cs", "docs/PROGRESS.md") { if (-not (Test-Path "$release/Исходники/$f")) { throw "В выпуске нет исходников: $f" } }

Step "Проверка состава"
$tool = "tools/Visit.Tool/bin/Release/net10.0/visit-tool.dll"
Invoke-Checked dotnet @($tool, "check-release", $publish, $release, ".")
Invoke-Checked dotnet @($tool, "listing", $publish, "$release/Состав установленной программы.txt")
Invoke-Checked dotnet @($tool, "listing", $release, "$release/Перечень файлов.txt")

Step "Архив"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory("$root/$release", "$root/$zip", [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
foreach ($f in $setup, $zip) { Write-Host ("{0}  {1}  {2}" -f (Get-FileHash $f -Algorithm SHA256).Hash.ToLowerInvariant(), (Get-Item $f).Length, $f) }

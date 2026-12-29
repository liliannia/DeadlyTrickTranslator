param(
    [string]$Version = "1.0.3-alpha"
)

# 编译 DeadlyTrickTranslator 并生成模组包目录 + zip
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root "DeadlyTrickTranslator\DeadlyTrickTranslator.csproj"
$dll = Join-Path $root "DeadlyTrickTranslator\bin\Release\DeadlyTrickTranslator.dll"
$pkgName = "DeadlyTrickTranslator_模组包_v$Version"
$pkg = Join-Path $root $pkgName
$zip = Join-Path $root ($pkgName + ".zip")

Push-Location (Split-Path -Parent $proj)
try { dotnet build -c Release } finally { Pop-Location }
if (-not (Test-Path -LiteralPath $dll)) { throw "编译失败：未生成 $dll" }

if (Test-Path -LiteralPath $pkg) { Remove-Item -LiteralPath $pkg -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $pkg "payload\BepInEx\core"), (Join-Path $pkg "payload\plugins\DeadlyTrickTranslator"), (Join-Path $pkg "payload\config\DeadlyTrickTranslator") | Out-Null

Copy-Item -Recurse -Force (Join-Path $root "bepinex_pkg\BepInEx\core\*") (Join-Path $pkg "payload\BepInEx\core")
foreach ($f in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version")) {
    Copy-Item -Force (Join-Path $root "bepinex_pkg\$f") (Join-Path $pkg "payload\$f")
}
Copy-Item -Force $dll (Join-Path $pkg "payload\plugins\DeadlyTrickTranslator\DeadlyTrickTranslator.dll")
Set-Content -Path (Join-Path $pkg "payload\plugins\DeadlyTrickTranslator\version.txt") -Value $Version -Encoding ASCII

# 复用已有默认配置/脚本/README（若存在模板则复制）
$template = Join-Path $root "pack_template"
if (Test-Path -LiteralPath $template) {
    Copy-Item -Recurse -Force (Join-Path $template "*") $pkg
}

if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $pkg "*") -DestinationPath $zip -Force
Write-Host "已生成：$zip"

param(
    [string]$GameDir = ""
)

# Deadly Trick Translator 模组 - 一键安装脚本
# 说明：只往游戏目录新增 BepInEx 框架与模组文件，不修改游戏任何原文件。
$ErrorActionPreference = "Stop"

function Write-Step([string]$msg) { Write-Host "[安装] $msg" -ForegroundColor Cyan }
function Write-Ok([string]$msg)   { Write-Host "[成功] $msg" -ForegroundColor Green }
function Write-Warn([string]$msg) { Write-Host "[提示] $msg" -ForegroundColor Yellow }
function Write-Err([string]$msg)  { Write-Host "[错误] $msg" -ForegroundColor Red }

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$payload = Join-Path $scriptDir "payload"
$modName = "DeadlyTrickTranslator"

if (-not (Test-Path -LiteralPath $payload)) {
    Write-Err "找不到 payload 文件夹，请把本脚本放在完整的模组包目录内运行。"
    exit 1
}

# 1. 定位游戏目录
if ([string]::IsNullOrWhiteSpace($GameDir)) {
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\Deadly Trick",
        "C:\Program Files\Steam\steamapps\common\Deadly Trick"
    )
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath (Join-Path $c "DeadlyTrick.exe")) { $GameDir = $c; break }
    }
}
if ([string]::IsNullOrWhiteSpace($GameDir) -or -not (Test-Path -LiteralPath (Join-Path $GameDir "DeadlyTrick.exe"))) {
    Write-Err "未找到 Deadly Trick 游戏目录。请用参数指定，例如："
    Write-Host '  powershell -ExecutionPolicy Bypass -File .\安装.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Deadly Trick"'
    exit 1
}
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
Write-Step "游戏目录：$GameDir"

# 2. 检查游戏是否正在运行
$running = Get-Process -Name "DeadlyTrick" -ErrorAction SilentlyContinue
if ($running) {
    Write-Err "检测到游戏正在运行，请先退出游戏后再安装。"
    exit 1
}

# 3. 检查写入权限；权限不足时自动以管理员身份重运行
function Test-Writable([string]$dir) {
    try {
        $probe = Join-Path $dir (".dttr_probe_" + [Guid]::NewGuid().ToString("N"))
        [System.IO.File]::WriteAllText($probe, "probe")
        Remove-Item -LiteralPath $probe -Force
        return $true
    } catch { return $false }
}

if (-not (Test-Writable $GameDir)) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) {
        Write-Warn "当前权限无法写入游戏目录，正在请求以管理员身份重新运行……"
        $args2 = "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -GameDir `"$GameDir`""
        Start-Process -FilePath "powershell.exe" -ArgumentList $args2 -Verb RunAs -Wait
        exit 0
    }
    Write-Err "即使以管理员身份也无法写入 $GameDir 。请检查目录权限或安全软件拦截。"
    exit 1
}

# 4. 复制文件（已存在的文件不覆盖，保留用户已有配置）
function Copy-Tree([string]$srcDir, [string]$dstDir) {
    if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Path $dstDir -Force | Out-Null }
    Get-ChildItem -LiteralPath $srcDir -Recurse -Force | ForEach-Object {
        if ($_.PSIsContainer) { return }
        $rel = $_.FullName.Substring($srcDir.Length).TrimStart('\')
        $target = Join-Path $dstDir $rel
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        if (-not (Test-Path -LiteralPath $target)) {
            Copy-Item -LiteralPath $_.FullName -Destination $target -Force
            Write-Step "新增 $rel"
        }
    }
}

Write-Step "安装 BepInEx 框架……"
Copy-Tree (Join-Path $payload "BepInEx\core") (Join-Path $GameDir "BepInEx\core")

foreach ($f in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version")) {
    $src = Join-Path $payload $f
    $dst = Join-Path $GameDir $f
    if ((Test-Path -LiteralPath $src) -and -not (Test-Path -LiteralPath $dst)) {
        Copy-Item -LiteralPath $src -Destination $dst -Force
        Write-Step "新增 $f"
    }
}

Write-Step "安装翻译模组……"
function Copy-TreeOverwrite([string]$srcDir, [string]$dstDir) {
    if (-not (Test-Path -LiteralPath $dstDir)) { New-Item -ItemType Directory -Path $dstDir -Force | Out-Null }
    Get-ChildItem -LiteralPath $srcDir -Recurse -Force | ForEach-Object {
        if ($_.PSIsContainer) { return }
        $rel = $_.FullName.Substring($srcDir.Length).TrimStart('\')
        $target = Join-Path $dstDir $rel
        $parent = Split-Path -Parent $target
        if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        try {
            Copy-Item -LiteralPath $_.FullName -Destination $target -Force -ErrorAction Stop
            Write-Step "更新 $rel"
        } catch {
            Write-Warn "无法更新 $rel（游戏可能正在运行，请退出游戏后重试）"
        }
    }
}
Copy-TreeOverwrite (Join-Path $payload "plugins\$modName") (Join-Path $GameDir "BepInEx\plugins\$modName")

Write-Step "写入默认配置与词典（已有配置不会被覆盖）……"
Copy-Tree (Join-Path $payload "config\$modName") (Join-Path $GameDir "BepInEx\config\$modName")

# 5. 校验
$dll = Join-Path $GameDir "BepInEx\plugins\$modName\$modName.dll"
$proxy = Join-Path $GameDir "winhttp.dll"
if ((Test-Path -LiteralPath $dll) -and (Test-Path -LiteralPath $proxy)) {
    Write-Ok "安装完成。"
    Write-Host ""
    Write-Host "配置文件位置："
    Write-Host "  $(Join-Path $GameDir "BepInEx\config\$modName")"
    Write-Host ""
    Write-Host "下一步：正常启动游戏，按 F9 打开控制面板配置翻译 / LLM / STT，F8 为翻译总开关。"
    if (Test-Path -LiteralPath (Join-Path $GameDir "BepInEx\plugins\DeadlyTrickAI\DeadlyTrickAI.dll")) {
        Write-Warn "检测到旧的 DeadlyTrickAI 模组仍在：请卸载它，或至少关闭它的翻译模块（F8），避免重复翻译。"
    }
} else {
    Write-Err "安装校验失败：缺少关键文件，请重新运行安装脚本。"
    exit 1
}

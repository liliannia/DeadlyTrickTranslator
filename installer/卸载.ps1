param(
    [string]$GameDir = ""
)

# Deadly Trick Translator 模组 - 卸载脚本
# 说明：仅删除翻译模组自身文件；如无其它插件再清理 BepInEx 框架。配置会先备份到「文档」目录。
$ErrorActionPreference = "Stop"

function Write-Step([string]$msg) { Write-Host "[卸载] $msg" -ForegroundColor Cyan }
function Write-Ok([string]$msg)   { Write-Host "[成功] $msg" -ForegroundColor Green }
function Write-Warn([string]$msg) { Write-Host "[提示] $msg" -ForegroundColor Yellow }
function Write-Err([string]$msg)  { Write-Host "[错误] $msg" -ForegroundColor Red }

$modName = "DeadlyTrickTranslator"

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
    Write-Err "未找到 Deadly Trick 游戏目录，请用参数 -GameDir 指定。"
    exit 1
}
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path

$running = Get-Process -Name "DeadlyTrick" -ErrorAction SilentlyContinue
if ($running) {
    Write-Err "检测到游戏正在运行，请先退出游戏后再卸载。"
    exit 1
}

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
    Write-Err "即使以管理员身份也无法写入 $GameDir 。"
    exit 1
}

# 1. 备份配置
$cfgDir = Join-Path $GameDir "BepInEx\config\$modName"
$backupRoot = Join-Path ([Environment]::GetFolderPath("MyDocuments")) "DeadlyTrickTranslator_配置备份"
if (Test-Path -LiteralPath $cfgDir) {
    try {
        $stamp = Get-Date -Format "yyyyMMdd_HHmmss"
        $backupDir = Join-Path $backupRoot $stamp
        New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
        Copy-Item -Path (Join-Path $cfgDir "*") -Destination $backupDir -Recurse -Force
        Write-Ok "配置已备份到：$backupDir"
    } catch {
        Write-Warn "配置备份失败（不影响卸载）：$($_.Exception.Message)"
    }
}

# 2. 删除插件
$pluginDir = Join-Path $GameDir "BepInEx\plugins\$modName"
if (Test-Path -LiteralPath $pluginDir) {
    Remove-Item -LiteralPath $pluginDir -Recurse -Force
    Write-Step "已移除插件目录 BepInEx\plugins\$modName"
}
if (Test-Path -LiteralPath $cfgDir) {
    Remove-Item -LiteralPath $cfgDir -Recurse -Force
    Write-Step "已移除配置目录 BepInEx\config\$modName"
}

# 3. 如果 BepInEx/plugins 下没有其它插件，再移除 BepInEx 框架本体
$pluginsDir = Join-Path $GameDir "BepInEx\plugins"
$otherPlugins = @()
if (Test-Path -LiteralPath $pluginsDir) {
    $otherPlugins = Get-ChildItem -LiteralPath $pluginsDir -Force | Where-Object { $_.Name -ne $modName }
}
if ($otherPlugins.Count -eq 0) {
    $bepDir = Join-Path $GameDir "BepInEx"
    if (Test-Path -LiteralPath $bepDir) {
        Remove-Item -LiteralPath $bepDir -Recurse -Force
        Write-Step "已移除 BepInEx 框架目录"
    }
    foreach ($f in @("winhttp.dll", "doorstop_config.ini", ".doorstop_version")) {
        $p = Join-Path $GameDir $f
        if (Test-Path -LiteralPath $p) {
            Remove-Item -LiteralPath $p -Force
            Write-Step "已移除 $f"
        }
    }
} else {
    Write-Warn "检测到其它 BepInEx 插件，已保留 BepInEx 框架目录。"
}

Write-Ok "卸载完成。"
Write-Host "如需重新安装，再次运行安装脚本即可；配置备份位于：$backupRoot"

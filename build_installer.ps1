$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root "installer\Installer.cs"
$manifest = Join-Path $root "installer\app.manifest"
$out = Join-Path $root "installer\安装.exe"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fx = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
& $csc /nologo /target:exe /platform:anycpu /optimize+ /utf8output `
  /win32manifest:$manifest `
  /r:"$fx\System.dll" `
  /r:"$fx\System.Core.dll" `
  /r:"$fx\System.IO.Compression.dll" `
  /r:"$fx\System.IO.Compression.FileSystem.dll" `
  /out:$out $src
if (-not (Test-Path -LiteralPath $out)) { throw "编译安装程序失败" }
Copy-Item -Force $out (Join-Path $root "pack_template\安装.exe")
Write-Host ("已生成安装程序: " + $out)

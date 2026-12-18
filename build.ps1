# 一键回窝 —— 编译脚本（PowerShell 5.1）
# 用法：powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
if ([string]::IsNullOrEmpty($root)) { $root = (Get-Location).Path }
Set-Location $root

$cscDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $cscDir "csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) { throw "找不到 csc.exe：$cscDir" }

$src = Join-Path $root "yjhw.cs"
if (-not (Test-Path $src)) { throw "找不到源文件：$src" }

$dist = Join-Path $root "dist"
if (-not (Test-Path $dist)) { New-Item -ItemType Directory -Path $dist | Out-Null }

$out = Join-Path $dist "一键回窝.exe"

$refs = @(
    "System.Windows.Forms.dll",
    "System.Drawing.dll",
    "System.Web.Extensions.dll",
    "System.Management.dll"
)
$refArgs = @()
foreach ($r in $refs) { $refArgs += "/r:$r" }

$cscArgs = @("/nologo", "/target:winexe", "/codepage:65001", "/out:$out")
$cscArgs += $refArgs
$cscArgs += $src

Write-Host "编译 $src -> $out"
& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "编译失败，csc 退出码 $LASTEXITCODE" }
if (-not (Test-Path $out)) { throw "编译产物不存在：$out" }
Write-Host "完成：$out"
# 编译安装程序（.ps1 支持中文，改成 PowerShell 避开 bat 的编码限制）
$ErrorActionPreference = 'Stop'

$CSC  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$Here = $PSScriptRoot
$Root = Split-Path $Here -Parent
$Src  = Join-Path $Here 'Installer.cs'
$TmpOut = Join-Path $Here 'Installer.exe'                      # 英文名先编译
$FinalOut = Join-Path $Here 'Claude安全启动器-安装程序.exe'      # 再改中文名
$MainExe = Join-Path $Root 'Claude 安全启动器.exe'
$Readme  = Join-Path $Here '使用说明.txt'
$Icon    = Join-Path $Root 'app.ico'

if (-not (Test-Path $CSC))    { throw "找不到 csc.exe：$CSC" }
if (-not (Test-Path $Src))    { throw "找不到 Installer.cs" }
if (-not (Test-Path $MainExe)){ throw "找不到主程序，先跑 gui2\build.bat" }
if (-not (Test-Path $Readme)) { throw "找不到 使用说明.txt" }

Write-Host '编译安装程序 ...' -ForegroundColor Cyan

# csc 的 /resource:path,name 参数里路径不能带空格（PowerShell 会拆开）
# 所以先把主程序复制成无空格的名字
$tmpMain = Join-Path $Here '_main.bin'
Copy-Item $MainExe $tmpMain -Force

try {
    & $CSC /nologo /target:winexe /win32icon:"$Icon" /out:"$TmpOut" `
        /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
        /resource:"$tmpMain",main_exe `
        /resource:"$Readme",readme_txt `
        /resource:"$Icon",app_ico `
        "$Src"
}
finally {
    Remove-Item $tmpMain -Force -ErrorAction SilentlyContinue
}

if ($LASTEXITCODE -ne 0) { throw "编译失败（exit $LASTEXITCODE）" }

if (Test-Path $FinalOut) { Remove-Item $FinalOut -Force -ErrorAction SilentlyContinue }
Move-Item $TmpOut $FinalOut -Force

$size = [math]::Round((Get-Item $FinalOut).Length / 1MB, 2)
Write-Host "`n安装程序已生成：$FinalOut" -ForegroundColor Green
Write-Host "大小：$size MB"

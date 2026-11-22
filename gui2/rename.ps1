# 编译后把 exe 改成中文名（bat 里写中文路径会乱码，所以单独用 PowerShell 做）
$root = Split-Path $PSScriptRoot -Parent
$src  = Join-Path $root 'ClaudeSafeLauncher.exe'
$dst  = Join-Path $root 'Claude 安全启动器.exe'

if (Test-Path -LiteralPath $src) {
    if (Test-Path -LiteralPath $dst) {
        try { Remove-Item -LiteralPath $dst -Force } catch {
            Write-Output ('WARN: 旧文件占用，无法覆盖: ' + $_.Exception.Message)
            exit 0
        }
    }
    Move-Item -LiteralPath $src -Destination $dst -Force
    Write-Output ('已生成: Claude 安全启动器.exe')
} else {
    Write-Output '未找到编译产物（可能没编译成功）'
}

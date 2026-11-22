# 恢复网络（断网自救专用）
#
# 什么时候用：配置 Claude 环境后网页打不开、或 Pi（我）失联时，双击桌面「恢复网络.bat」
# 作用：关 TUN → 重开系统代理 → 重启 Clash Verge → 若 Clash 起不来则直接关掉系统代理保证能直连
# 不需要网络，全本地执行，约 40 秒

param(
    [switch]$Force,
    [switch]$Help
)

if ($Help) {
    Write-Host 'recover-network.ps1 —— 恢复日常网络（关 TUN、开系统代理、重启 Clash）'
    Write-Host '  -Force   确实要执行'
    exit 0
}

if (-not $Force) {
    Write-Host '[拒绝执行] 这个脚本会重启 Clash Verge 并改网络设置。'
    Write-Host '确认要执行请加 -Force。'
    exit 1
}

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
# Python 子进程统一走 UTF-8（否则中文输出变乱码）
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'

# 固定用系统 curl：PATH 里可能排着 git-bash 的 ucrt64 curl，在 TUN + fake-ip 下会解析失败
$Curl = "$env:SystemRoot\System32\curl.exe"
$BASE = "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev"
function Find-ClashExe {
    $cands = New-Object System.Collections.ArrayList
    $p = Get-Process clash-verge -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Path -ErrorAction SilentlyContinue
    if ($p) { [void]$cands.Add($p) }
    foreach ($d in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:LOCALAPPDATA + '\Programs')) {
        if ($d) { [void]$cands.Add((Join-Path $d 'Clash Verge\clash-verge.exe')) }
    }
    [void]$cands.Add('D:\Program Files\Clash Verge\clash-verge.exe')
    [void]$cands.Add('E:\Program Files\Clash Verge\clash-verge.exe')
    foreach ($c in $cands) { if ($c -and (Test-Path -LiteralPath $c)) { return $c } }
    return ''
}

$EXE    = Find-ClashExe
$MIHOMO_TMP = ''
if (-not (Test-Path $EXE)) {
    foreach ($p in @("$env:ProgramFiles\Clash Verge\clash-verge.exe", "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe")) {
        if (Test-Path $p) { $EXE = $p; break }
    }
}
$LOG = "$env:USERPROFILE\.guardian\recover-$(Get-Date -Format 'yyyyMMdd-HHmmss').log"
New-Item -ItemType Directory -Force -Path (Split-Path $LOG) | Out-Null
Start-Transcript -Path $LOG | Out-Null

# ── 自动探测 Clash Verge 安装位置（不同机器装在不同盘） ──

function Say($m) { Write-Host "`n==> $m" -ForegroundColor Cyan }
function Ok($m)  { Write-Host "  [OK] $m" -ForegroundColor Green }
function Bad($m) { Write-Host "  [!!] $m" -ForegroundColor Red }

Write-Host '=========================================' -ForegroundColor Cyan
Write-Host '     恢复网络（日常上网模式）' -ForegroundColor Cyan
Write-Host '=========================================' -ForegroundColor Cyan
Write-Host ''
Write-Host " Clash Verge 路径：$EXE" -ForegroundColor Gray

Say '1/6 关闭 Clash Verge（界面 + 内核）'
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 8
Ok '已关闭'

Say '2/6 恢复开关（关 TUN / 开系统代理 / 关 DNS 接管）'
if (Test-Path "$BASE\verge.yaml") {
    (Get-Content "$BASE\verge.yaml" -Raw) `
        -replace '(?m)^enable_tun_mode:.*$', 'enable_tun_mode: false' `
        -replace '(?m)^enable_system_proxy:.*$', 'enable_system_proxy: true' `
        -replace '(?m)^enable_dns_settings:.*$', 'enable_dns_settings: false' |
        Set-Content "$BASE\verge.yaml" -Encoding UTF8
    Ok 'TUN=关 / 系统代理=开 / DNS接管=关'
    Write-Host '  （config.yaml 的 tun 段和 dns_config.yaml 保持原样，不修改）' -ForegroundColor DarkGray
}
# 【铁律】不碰 config.yaml：tun.device / stack / strict-route 都由 Clash Verge 管理。
# 之前脚本把 strict-route 改成 true，会在 Windows 上用 WFP 挡住 mihomo 自己的出站，
# 造成「TUN 建了但全部超时」。关 TUN 只需改上面 verge.yaml 的 enable_tun_mode。

# 关键：规则也要恢复，否则系统代理依然把全部流量送去住宅（2026-11-21 踩过）
$HERE = $PSScriptRoot
if (Test-Path "$HERE\set-rules.py") {
    $rulesOut = & python -X utf8 "$HERE\set-rules.py" domain 2>&1 | Out-String
    Write-Host $rulesOut -ForegroundColor DarkGray
    if ($LASTEXITCODE -eq 0) { Ok '规则已恢复为日常模式（Claude/OpenAI 仍走住宅，其余走机场/直连）' } else { Bad '规则恢复失败（请手动检查 rules 增强文件）' }
} else {
    Bad "找不到 set-rules.py：$HERE"
}

Say '3/6 启动 Clash Verge'
if (Test-Path $EXE) {
    Start-Process $EXE -WindowStyle Minimized
    Ok '已尝试启动（轮询等待端口）'
} else {
    Bad "找不到 Clash Verge：$EXE"
}

Say '4/6 检查代理端口 7897'
$portOk = $false
for ($i = 0; $i -lt 20; $i++) {
    if (Test-NetConnection -ComputerName 127.0.0.1 -Port 7897 -InformationLevel Quiet -WarningAction SilentlyContinue) { $portOk = $true; break }
    Start-Sleep -Seconds 2
}
if ($portOk) { Ok '端口 7897 正常' } else { Bad '端口 7897 未监听（Clash 可能没起来）' }

Say '5/6 兜底：如果 Clash 起不来，直接关掉 Windows 系统代理'
if (-not $portOk) {
    $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings'
    Set-ItemProperty -Path $k -Name ProxyEnable -Value 0 -Type DWord
    Bad '已关闭系统代理 → 现在应该能直连上网（只是没有代理）'
} else {
    $pe = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings').ProxyEnable
    if ($pe -eq 1) { Ok '系统代理已开启（走 Clash）' } else { Bad '系统代理未开启，已强制开启' ; Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 1 -Type DWord }
}

# ---------- 5.5 恢复网卡 IPv6 ----------
Say '5.5/6 恢复网卡 IPv6'
try {
    $adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' }
    $n = 0
    $denied = 0
    foreach ($a in $adapters) {
        $b = Get-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
        if (-not $b -or $b.Enabled) { continue }
        try {
            Enable-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction Stop
            $n++
        } catch { $denied++ }
    }
    if ($n -gt 0) { Ok ("IPv6 已恢复（{0} 个网卡）" -f $n) }
    elseif ($denied -gt 0) { Warn ("无法恢复 IPv6（需要管理员权限，{0} 个网卡被拒绝）" -f $denied) }
    else { Ok 'IPv6 本来就开着' }
} catch { Warn '恢复 IPv6 时出错' }

Say '6/6 连通性验证'
$cn = & $Curl -s -o NUL -w "%{http_code}" --max-time 12 https://www.baidu.com
Write-Host "  百度（直连）：$cn" -ForegroundColor Gray
$gg = & $Curl -x http://127.0.0.1:7897 -s -o NUL -w "%{http_code}" --max-time 15 https://www.gstatic.com/generate_204
Write-Host "  代理通道：$gg" -ForegroundColor Gray
if ($cn -eq '200') { Ok '国内直连正常' } else { Bad '国内直连异常，请检查网络' }

Write-Host ''
Write-Host ' 完成。日志：' -ForegroundColor Gray
Write-Host " $LOG" -ForegroundColor Gray
Write-Host ''
Write-Host ' 如果仍然打不开网页，再执行一次本脚本；' -ForegroundColor Yellow
Write-Host ' 或在「设置 → 网络和 Internet → 代理」里把「使用代理服务器」关掉。' -ForegroundColor Yellow
Write-Host ''
Stop-Transcript | Out-Null

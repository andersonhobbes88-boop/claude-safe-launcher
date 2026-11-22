# 一键出口：切换到 TUN + 全局住宅
#
# 基准：2026-11-22 02:03 实测通过的配置（已快照到 ~\.guardian\WORKING-20261122-020324）
#
# ┌─────────────────────────────────────────────────────────────────────────┐
# │ 铁律（都是踩坑换来的，不要"优化"它）                                      │
# ├─────────────────────────────────────────────────────────────────────────┤
# │ 1. 只改 verge.yaml 的三个开关                                            │
# │    enable_tun_mode / enable_system_proxy / enable_dns_settings            │
# │                                                                         │
# │ 2. config.yaml 的 tun 段【一个字节都不碰】                                │
# │    device: Mihomo / mtu: 1500 / stack: gvisor / strict-route: false       │
# │    都是 Clash Verge 自己管理的。之前脚本强行把 strict-route 改成 true，    │
# │    会在 Windows 上用 WFP 挡住 mihomo 自己的出站 → TUN 网卡建起来了        │
# │    但所有连接超时（这个坑排查了十几轮）                                    │
# │                                                                         │
# │ 3. dns_config.yaml 【一个字节都不碰】                                     │
# │    工作配置：default-nameserver / proxy-server-nameserver = 8.8.8.8, 1.1.1.1 │
# │    nameserver = DoH #US-Relay（就近解析）                                 │
# │    把前两项换成国内 DNS 会解析不到节点域名 → 所有节点 Error → 全超时       │
# └─────────────────────────────────────────────────────────────────────────┘
#
# 用法：双击 bat，或 GUI 调用（GUI 会传 -SkipVerify，校验交给 GUI 做）

param(
    [switch]$Force,
    [switch]$Help
)

if ($Help) {
    Write-Host 'switch-tun.ps1 —— 把 Clash 切成 TUN + 全局住宅（会短暂断网）'
    Write-Host ''
    Write-Host '  -Force   确实要执行'
    Write-Host '  -Help    只看说明，不做任何改动'
    exit 0
}

if (-not $Force) {
    Write-Host '[拒绝执行] 这个脚本会把网络切成全局住宅模式，并重启 Clash Verge。'
    Write-Host '确认要执行请加 -Force：'
    Write-Host '  powershell -ExecutionPolicy Bypass -File switch-tun.ps1 -Force'
    exit 1
}

param([switch]$SkipVerify)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'

$BASE   = "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev"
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
$MIHOMO = Join-Path (Split-Path -Parent $EXE) 'verge-mihomo.exe'
$HERE   = $PSScriptRoot
# 住宅 IP 从当前 Clash 配置里读 —— 不写死：
#   ① 别人换住宅节点时不用改脚本
#   ② 源码里不放真实 IP（会被编译、被分发）
$IP = ''
try {
    $py = Get-Command python -ErrorAction SilentlyContinue
    if ($py) {
        $chk = (& $py.Source -X utf8 (Join-Path $HERE 'provision.py') check 2>$null | Out-String)
        if ($chk) {
            $obj = $chk | ConvertFrom-Json
            if ($obj.residential -and $obj.residential.server) { $IP = $obj.residential.server }
        }
    }
} catch { }
$OUT    = "$env:USERPROFILE\.guardian\switch-result.txt"
$MERGED = "$BASE\verify-merged.yaml"

# ── 自动探测 Clash Verge 安装位置（不同机器装在不同盘） ──

function Say($m) { Write-Host "`n==> $m" -ForegroundColor Cyan }

# ── 网卡 IPv6 开关（防泄漏）──
# Clash 挂掉时系统会走 IPv6 直连，出口是真实家宽地址 —— 等于代理白做。
# 关 IPv6 需要管理员权限；没有权限时要明确警告，不能静默失败。
function Set-IPv6Binding {
    param([switch]$Enable)

    $adapters = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.Status -eq 'Up' }
    $changed = 0
    $denied = 0

    foreach ($a in $adapters) {
        $b = Get-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
        if (-not $b) { continue }
        if ($Enable -and $b.Enabled) { continue }
        if ((-not $Enable) -and (-not $b.Enabled)) { continue }
        try {
            if ($Enable) {
                Enable-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction Stop
            } else {
                Disable-NetAdapterBinding -Name $a.Name -ComponentID ms_tcpip6 -ErrorAction Stop
            }
            $changed++
        } catch {
            $denied++
        }
    }

    return @{ Changed = $changed; Denied = $denied; Total = @($adapters).Count }
}

# 检查是否有公网 IPv6 地址（有 = 泄漏风险）
function Get-PublicIPv6Count {
    try {
        $a = Get-NetIPAddress -AddressFamily IPv6 -ErrorAction SilentlyContinue |
             Where-Object { $_.IPAddress -notlike 'fe80*' -and $_.IPAddress -ne '::1' }
        return @($a).Count
    } catch { return 0 }
}

function Ok($m)  { Write-Host "  [OK] $m" -ForegroundColor Green }
function Bad($m) { Write-Host "  [!!] $m" -ForegroundColor Red }

function Rollback($why) {
    Bad "回滚：$why"
    Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 8
    # 只改 verge.yaml。config.yaml / dns_config.yaml 一律不动。
    (Get-Content "$BASE\verge.yaml" -Raw) `
        -replace '(?m)^enable_tun_mode:.*$', 'enable_tun_mode: false' `
        -replace '(?m)^enable_system_proxy:.*$', 'enable_system_proxy: true' |
        Set-Content "$BASE\verge.yaml" -Encoding UTF8
    if (Test-Path "$HERE\set-rules.py") {
        & python -X utf8 "$HERE\set-rules.py" domain 2>&1 | Out-Null
    }
    if (Test-Path $EXE) { Start-Process $EXE }
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Seconds 2
        if (Test-NetConnection 127.0.0.1 -Port 7897 -InformationLevel Quiet -WarningAction SilentlyContinue) { break }
    }
    $port = Test-NetConnection 127.0.0.1 -Port 7897 -InformationLevel Quiet -WarningAction SilentlyContinue
    if (-not $port) {
        Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 0 -Type DWord
        Bad '已关闭系统代理，保证能直连上网'
    } else { Ok '已回到日常模式' }
    "FAIL|$why" | Set-Content $OUT -Encoding UTF8
    Write-Host ''
    Write-Host ' 按任意键关闭 ...' -ForegroundColor DarkGray
    exit 3
}

Write-Host '=== 切换到 TUN + 全局住宅 ===' -ForegroundColor Cyan
Write-Host '  原则：只改开关和规则，不动 config.yaml / dns_config.yaml' -ForegroundColor DarkGray

# ---------- 1. 离线验证 ----------
Say '1/5 离线验证配置（不启动、不断网）'
Push-Location $HERE
& python -X utf8 "$HERE\merge-verify.py" 2>&1 | Out-Null
Pop-Location
if (-not (Test-Path $MERGED)) { Bad '未生成合并配置'; "FAIL|nomerge" | Set-Content $OUT -Encoding UTF8; exit 2 }

$testOut = & $MIHOMO -t -d $BASE -f $MERGED 2>&1 | Out-String
if ($testOut -notmatch 'test is successful') {
    Bad '配置验证未通过，未做任何改动'
    Write-Host $testOut -ForegroundColor DarkGray
    Remove-Item $MERGED -Force -ErrorAction SilentlyContinue
    "FAIL|validate" | Set-Content $OUT -Encoding UTF8
    Write-Host ''
    Write-Host ' 按任意键关闭 ...' -ForegroundColor DarkGray
    exit 2
}
Ok '配置验证通过'
Remove-Item $MERGED -Force -ErrorAction SilentlyContinue

# ---------- 1.5 关网卡 IPv6（防泄漏，必须在切之前做） ----------
Say '1.5/5 关闭网卡 IPv6（防 Clash 挂掉时走 IPv6 直连）'
$v6 = Set-IPv6Binding
if ($v6.Changed -gt 0) {
    Ok ("IPv6 已关闭（{0} 个网卡）" -f $v6.Changed)
} elseif ($v6.Denied -gt 0) {
    Warn ("无法关闭 IPv6（需要管理员权限，{0} 个网卡被拒绝）" -f $v6.Denied)
} else {
    Ok 'IPv6 本来就是关闭的'
}
$pub6 = Get-PublicIPv6Count
if ($pub6 -gt 0) {
    Warn ("!! 检测到 {0} 个公网 IPv6 地址 —— Clash 异常退出时会走 IPv6 直连，暴露真实地址" -f $pub6)
    Warn '   手动关闭：网络适配器 → 属性 → 取消勾选「Internet 协议版本 6 (TCP/IPv6)」'
}

# ---------- 2. 停 Clash ----------
Say '2/5 停止 Clash Verge'
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 8
Ok '已停止'

# ---------- 3. 写开关 + 规则 ----------
Say '3/5 写开关（只改 verge.yaml）+ 全局规则'
(Get-Content "$BASE\verge.yaml" -Raw) `
    -replace '(?m)^enable_tun_mode:.*$', 'enable_tun_mode: true' `
    -replace '(?m)^enable_system_proxy:.*$', 'enable_system_proxy: false' |
    Set-Content "$BASE\verge.yaml" -Encoding UTF8
Ok 'TUN=开 / 系统代理=关（DNS 由 merge 增强提供，与界面「DNS 覆写」开关无关）'

$rulesOut = & python -X utf8 "$HERE\set-rules.py" global 2>&1 | Out-String
Write-Host $rulesOut -ForegroundColor DarkGray
if ($LASTEXITCODE -ne 0) { Rollback '写入全局规则失败' }
Ok '规则=全部走住宅'

Write-Host '  （config.yaml 的 tun 段和 dns_config.yaml 保持原样，未修改）' -ForegroundColor DarkGray

# ---------- 4. 启动 ----------
Say '4/5 启动 Clash Verge'
if (-not (Test-Path $EXE)) { Rollback '找不到 clash-verge.exe' }

# 不抢焦点：最小化启动，然后立刻强制收起（不要等校验完才收）
Start-Process $EXE -WindowStyle Minimized
try {
    Add-Type -Name U32 -Namespace Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
'@ -ErrorAction SilentlyContinue
} catch { }
for ($k = 1; $k -le 8; $k++) {
    Start-Sleep -Milliseconds 700
    $procs = Get-Process clash-verge -ErrorAction SilentlyContinue
    if (-not $procs) { continue }
    $done = $true
    foreach ($p2 in $procs) {
        try {
            if ($p2.MainWindowHandle -ne 0) {
                [Native.U32]::ShowWindow($p2.MainWindowHandle, 6) | Out-Null   # 6 = SW_MINIMIZE
            } else { $done = $false }
        } catch { $done = $false }
    }
    if ($done) { break }
}
Ok 'Clash 已启动（窗口已最小化，不抢焦点）'
$portOk = $false
for ($i = 0; $i -lt 20; $i++) {
    Start-Sleep -Seconds 2
    if (Test-NetConnection 127.0.0.1 -Port 7897 -InformationLevel Quiet -WarningAction SilentlyContinue) { $portOk = $true; break }
}
if (-not $portOk) { Rollback '端口 7897 未监听' }
Ok '端口 7897 已监听'

# ---------- 5. TUN 网卡 + 出口校验 ----------
Say '5/5 等 TUN 网卡建立（实测需要 10~20 秒）'
$tun = $null
for ($i = 1; $i -le 20; $i++) {
    $tun = Get-NetAdapter -ErrorAction SilentlyContinue |
        Where-Object { $_.InterfaceDescription -match 'TUN|Mihomo|WinTun|Wintun' -and $_.Status -eq 'Up' }
    if ($tun) { break }
    Write-Host ("  第 {0}/20 秒：还没出现 ..." -f $i) -ForegroundColor DarkGray
    Start-Sleep -Seconds 1
}
if ($tun) { Ok ("TUN：" + ($tun.Name -join ',') + " / " + ($tun.InterfaceDescription -join ',')) }
else { Rollback 'TUN 网卡 20 秒内未建立' }

if ($SkipVerify) {
    Ok '跳过出口校验（由调用方校验）'
    "OK|skipverify" | Set-Content $OUT -Encoding UTF8
    Write-Host ''
    Write-Host '=== 切换完成（未做出口校验）===' -ForegroundColor Green
    exit 0
}

Say '校验出口（最多 2 次 × 25 秒）'
$exitIp = ''
for ($i = 1; $i -le 2; $i++) {
    Write-Host ("  第 {0} 次（最多等 25 秒，链式代理首次握手慢）..." -f $i) -ForegroundColor Gray
    $trace = curl.exe -s --max-time 25 https://www.cloudflare.com/cdn-cgi/trace 2>$null
    $line = ($trace | Select-String '^ip=').Line
    if ($line) { $exitIp = ($line -replace '^ip=', '').Trim() }
    Write-Host ("      -> {0}" -f $exitIp) -ForegroundColor DarkGray
    if ($IP -and $exitIp -eq $IP) { break }
    if ($i -lt 2) { Start-Sleep -Seconds 3 }
}

$dnsIp = ''
try { $dnsIp = (Resolve-DnsName www.google.com -Type A -ErrorAction SilentlyContinue | Select-Object -First 1).IPAddress } catch {}
Write-Host "  DNS www.google.com -> $dnsIp" -ForegroundColor Gray

if (-not $IP) {
    Warn "配置里还没有住宅节点，跳过出口比对（请先在软件「配置 → 住宅代理」里填好）"
} elseif ($exitIp -eq $IP) {
    Ok "出口 = $IP"
    if ($dnsIp -like '198.18.*') { Ok "DNS fake-ip（$dnsIp）" } else { Bad "DNS 非 fake-ip（$dnsIp）" }
    "OK|$exitIp|$dnsIp" | Set-Content $OUT -Encoding UTF8
    Write-Host ''
    Write-Host '=== 切换完成：TUN + 全局住宅 ===' -ForegroundColor Green
    Write-Host ' 恢复：双击桌面「恢复网络.bat」' -ForegroundColor Yellow
} else {
    Rollback "出口仍是 $exitIp"
}

Write-Host ''
Write-Host ' 按任意键关闭 ...' -ForegroundColor DarkGray

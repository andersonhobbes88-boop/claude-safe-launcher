#!/bin/bash
# 恢复日常网络（对应 Windows 版的 recover-network.ps1）
#
# 顺序很重要：
#   1. 先确认 Claude 已关闭 —— 关不掉就中止，宁可停在住宅出口，
#      也不让 Claude 用机场 IP 发请求
#   2. 再切回日常（TUN 关 / 系统代理开 / 规则 domain）
#   3. 验证直连和代理都能用
#
# 用法：bash recover-network.sh [--force]
#   --force  跳过「Claude 仍在运行」的检查

set -uo pipefail

FORCE=0
[ "${1:-}" = "--force" ] && FORCE=1

HERE="$(cd "$(dirname "$0")" && pwd)"
PY="$HERE/.venv/bin/python"
[ -x "$PY" ] || PY=python3

BASE="$HOME/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev"
APP="/Applications/Clash Verge.app"
LOG="$HOME/Library/Logs/ClaudeSafeLauncher"
mkdir -p "$LOG"
LOGF="$LOG/recover-$(date +%Y%m%d).log"

say() { printf '\n==> %s\n' "$*"  | tee -a "$LOGF"; }
ok()  { printf '  [OK] %s\n' "$*" | tee -a "$LOGF"; }
bad() { printf '  [!!] %s\n' "$*" | tee -a "$LOGF"; }

# ── 1) Claude 必须在关闭状态 ──
say "检查 Claude 是否仍在运行"
if pgrep -f "Claude.app/Contents/MacOS/Claude" >/dev/null 2>&1; then
  if [ "$FORCE" -eq 1 ]; then
    bad "Claude 仍在运行，按 --force 强制关闭"
    osascript -e 'quit app "Claude"' >/dev/null 2>&1
    sleep 5
    pgrep -f "Claude.app/Contents/MacOS/Claude" >/dev/null 2>&1 && pkill -f "Claude.app/Contents/MacOS/Claude"
    sleep 1
  else
    bad "Claude 仍在运行 —— 中止恢复"
    echo "FAIL|claude-running|请先关闭 Claude，或加 --force"
    exit 4
  fi
fi
ok "Claude 未运行"

# ── 2) 切回日常规则 ──
say "规则切换为 domain（只有 Claude 系走住宅，其余走机场分流）"
"$PY" "$HERE/set-rules.py" domain 2>&1 | tee -a "$LOGF" || bad "set-rules 失败（继续）"
ok "规则已切换"

# ── 3) 改开关 ──
say "写入 Clash 开关（TUN 关 / 系统代理开）"
"$PY" - "$BASE" <<'PYEOF'
import re, os, sys
p = os.path.join(sys.argv[1], "verge.yaml")
s = open(p, encoding="utf-8").read()
s = re.sub(r'^enable_tun_mode:.*$',     'enable_tun_mode: false',    s, flags=re.M)
s = re.sub(r'^enable_system_proxy:.*$', 'enable_system_proxy: true', s, flags=re.M)
s = re.sub(r'^enable_dns_settings:.*$', 'enable_dns_settings: false', s, flags=re.M)
open(p, "w", encoding="utf-8").write(s)
print("  TUN=关 / 系统代理=开 / DNS设置=关")
PYEOF
ok "开关已写入"

# ── 4) 重启 Clash ──
say "恢复网卡 IPv6"
V6_SERVICES=$(networksetup -listallnetworkservices 2>/dev/null | grep -v '^\*' | grep -v '^An asterisk')
while IFS= read -r _svc; do
  [ -z "$_svc" ] && continue
  networksetup -setv6automatic "$_svc" 2>/dev/null && ok "已恢复：$_svc" || true
done < <(printf '%s\n' "$V6_SERVICES")

say "重启 Clash Verge"
osascript -e 'quit app "Clash Verge"' >/dev/null 2>&1
for _ in $(seq 1 20); do pgrep -x clash-verge >/dev/null 2>&1 || break; sleep 1; done
pkill -9 -x clash-verge 2>/dev/null
sleep 3
open -j -a "$APP"
for i in $(seq 1 20); do
  sleep 2
  nc -z -w 2 127.0.0.1 7897 2>/dev/null && break
done
nc -z -w 2 127.0.0.1 7897 2>/dev/null && ok "端口 7897 已监听" || bad "端口未监听"

# 收起 Clash 窗口（同步执行，可靠）。
# open -j 已经让它后台启动，但 Clash Verge 会主动把窗口亮出来，
# 所以启动后 3 秒内连收 3 次，确保窗口一出现就被压下去。
for _i in 1 2 3; do
  sleep 1
  /usr/bin/osascript -e 'tell application "System Events" to if exists process "Clash Verge" then set visible of process "Clash Verge" to false' >/dev/null 2>&1
done
/usr/bin/osascript -e 'tell application "System Events" to if exists process "Claude 安全启动器" then set frontmost of process "Claude 安全启动器" to true' >/dev/null 2>&1



# ── 5) 验证 ──
say "验证"
sleep 3
DIRECT=$(curl -s --noproxy '*' -o /dev/null -w '%{http_code}' --max-time 12 https://www.baidu.com 2>/dev/null)
VIA_PROXY=$(curl -s -x http://127.0.0.1:7897 -o /dev/null -w '%{http_code}' --max-time 12 https://www.baidu.com 2>/dev/null)
PROXY_ON=$(scutil --proxy | awk '/HTTPEnable/{print $3}')
TUN="$([ -n "$(ifconfig utun1024 2>/dev/null)" ] && echo yes || echo no)"

echo "  直连百度   : $DIRECT"
echo "  代理百度   : $VIA_PROXY"
echo "  系统代理   : $PROXY_ON"
echo "  TUN        : $TUN"

if [ "$DIRECT" = "200" ] && [ "$VIA_PROXY" = "200" ] && [ "$PROXY_ON" = "1" ]; then
  ok "日常网络已恢复"

# 兜底：主手段是 `open -j`（启动即隐藏），正常情况 Clash 根本不会露脸。
# 这里只保留 3 次兜底，防止某些版本忽略 -j。

  echo "OK|daily|direct=$DIRECT proxy=$VIA_PROXY"
  exit 0
else
  bad "恢复后验证未全过，请检查 Clash Verge 界面"
  echo "FAIL|verify|direct=$DIRECT proxy=$VIA_PROXY sysproxy=$PROXY_ON"
  exit 5
fi

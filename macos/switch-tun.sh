#!/bin/bash
# 切换整机到「全球住宅 IP」出口（对应 Windows 版的 switch-tun.ps1）
#
# 铁律（踩坑换来的，不要"优化"）：
#   1. 只改 verge.yaml 的三个开关：enable_tun_mode / enable_system_proxy / enable_dns_settings
#   2. config.yaml 的 tun 段不要动（除了 stack 必须是 gvisor/system/mixed）
#      strict-route: true 会挡住 mihomo 自己的出站 → TUN 建起来但全超时
#   3. 改完必须真退出 Clash 再启动，它不是热加载配置的
#   4. 出口 IP 从配置读，不写死
#
# 用法：bash switch-tun.sh --force
# 输出：OK|global|<出口IP>   或   FAIL|<阶段>|<详情>

set -uo pipefail

RESULT_FILE="/tmp/claude-launcher-switch.result"
rm -f "$RESULT_FILE"

# ── 0) 参数保护 ──
if [ "${1:-}" != "--force" ]; then
  echo "[拒绝执行] 这一步会切换整机网络。确认请加 --force"
  exit 1
fi

HERE="$(cd "$(dirname "$0")" && pwd)"
PY="$HERE/.venv/bin/python"
[ -x "$PY" ] || PY=python3

BASE="$HOME/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev"
APP="/Applications/Clash Verge.app"
LOG="$HOME/Library/Logs/ClaudeSafeLauncher"
mkdir -p "$LOG"
LOGF="$LOG/switch-$(date +%Y%m%d).log"

say()  { printf '\n[%s] ==> %s\n' "$(date +%H:%M:%S)" "$*" | tee -a "$LOGF"; }
ok()   { printf '  [%s] [OK] %s\n' "$(date +%H:%M:%S)" "$*" | tee -a "$LOGF"; }
bad()  { printf '  [%s] [!!] %s\n' "$(date +%H:%M:%S)" "$*" | tee -a "$LOGF"; }

rollback() {
  bad "中止：$1，正在恢复日常网络"
  "$PY" - "$BASE" <<'PYEOF' 2>/dev/null
import re, os, sys
p = os.path.join(sys.argv[1], "verge.yaml")
s = open(p, encoding="utf-8").read()
s = re.sub(r'^enable_tun_mode:.*$',     'enable_tun_mode: false',    s, flags=re.M)
s = re.sub(r'^enable_system_proxy:.*$', 'enable_system_proxy: true', s, flags=re.M)
open(p, "w", encoding="utf-8").write(s)
PYEOF
  osascript -e 'quit app "Clash Verge"' >/dev/null 2>&1
  sleep 5
  pkill -9 -x clash-verge 2>/dev/null
  sleep 2
  open -j -a "$APP"
  sleep 15
  echo "FAIL|switch|$1" > "$RESULT_FILE"
  exit 2
}

# ── 1) 读住宅 IP（不写死）──
say "读取住宅节点信息"
RESI_JSON=$("$PY" "$HERE/provision.py" check 2>/dev/null)
RESI_IP=$(printf '%s' "$RESI_JSON" | "$PY" -c "import sys,json
try: print((json.load(sys.stdin).get('residential') or {}).get('server',''))
except Exception: print('')" 2>/dev/null)
if [ -z "$RESI_IP" ]; then
  bad "配置里没有住宅节点，请先在启动器里写一次住宅配置"
  echo "FAIL|config|no-residential" > "$RESULT_FILE"
  exit 3
fi
ok "住宅出口：$RESI_IP"

# ── 2) 切规则 ──
say "规则切换为 global（全部流量走住宅）"
"$PY" "$HERE/set-rules.py" global 2>&1 | tee -a "$LOGF" || rollback "set-rules 失败"
ok "规则已切换"

# ── 3) 只改三个开关 ──
say "写入 Clash 开关（TUN 开 / 系统代理关 / DNS 设置关）"
"$PY" - "$BASE" <<'PYEOF'
import re, os, sys
b = sys.argv[1]
p = os.path.join(b, "verge.yaml")
s = open(p, encoding="utf-8").read()
s = re.sub(r'^enable_tun_mode:.*$',     'enable_tun_mode: true',      s, flags=re.M)
s = re.sub(r'^enable_system_proxy:.*$', 'enable_system_proxy: false', s, flags=re.M)
s = re.sub(r'^enable_dns_settings:.*$', 'enable_dns_settings: false', s, flags=re.M)
open(p, "w", encoding="utf-8").write(s)

# 只修 stack 合法性，其余 tun 字段不动
c = os.path.join(b, "config.yaml")
t = open(c, encoding="utf-8").read()
t = re.sub(r'^(\s+)stack:\s*(?!gvisor|system|mixed).*$', r'\1stack: gvisor', t, flags=re.M)
open(c, "w", encoding="utf-8").write(t)
print("  开关已写入；stack 已确保合法")
PYEOF
ok "开关已写入"

# ── 4) 真退出 Clash ──
say "退出 Clash Verge"
osascript -e 'quit app "Clash Verge"' >/dev/null 2>&1
for _ in $(seq 1 20); do pgrep -x clash-verge >/dev/null 2>&1 || break; sleep 1; done
pkill -9 -x clash-verge 2>/dev/null
sleep 3
if pgrep -x clash-verge >/dev/null 2>&1; then
  rollback "Clash 无法退出"
fi
ok "已退出"

# ── 5) 启动并等端口 ──
say "关闭网卡 IPv6（防止 Clash 挂掉时走 IPv6 直连泄漏）"
V6_SERVICES=$(networksetup -listallnetworkservices 2>/dev/null | grep -v '^\*' | grep -v '^An asterisk')
while IFS= read -r _svc; do
  [ -z "$_svc" ] && continue
  networksetup -setv6off "$_svc" 2>/dev/null && ok "已关闭：$_svc" || true
done < <(printf '%s\n' "$V6_SERVICES")

say "启动 Clash Verge"
open -j -a "$APP"
for _ in $(seq 1 15); do
  sleep 1
  nc -z -w 2 127.0.0.1 7897 2>/dev/null && break
done
if ! nc -z -w 2 127.0.0.1 7897 2>/dev/null; then
  rollback "端口 7897 未监听"
fi
ok "端口 7897 已监听"

# 收起 Clash 窗口（同步执行，可靠）。
# open -j 已经让它后台启动，但 Clash Verge 会主动把窗口亮出来，
# 所以启动后 3 秒内连收 3 次，确保窗口一出现就被压下去。
for _i in 1 2 3; do
  sleep 1
  /usr/bin/osascript -e 'tell application "System Events" to if exists process "Clash Verge" then set visible of process "Clash Verge" to false' >/dev/null 2>&1
done
/usr/bin/osascript -e 'tell application "System Events" to if exists process "Claude 安全启动器" then set frontmost of process "Claude 安全启动器" to true' >/dev/null 2>&1



# ── 6) 等 TUN 与出口就绪（单次 5 秒 × 15 轮，最多约 90 秒）──
say "等待 TUN 建立并校验出口"
EXIT_IP=""
for _ in $(seq 1 15); do
  sleep 1
  EXIT_IP=$(curl -s --max-time 5 -x http://127.0.0.1:7897 \
            https://www.cloudflare.com/cdn-cgi/trace 2>/dev/null | awk -F= '/^ip=/{print $2}')
  [ -n "$EXIT_IP" ] && break
done

if [ -z "$EXIT_IP" ]; then
  rollback "出口探测失败"
fi

if [ "$EXIT_IP" = "$RESI_IP" ]; then
  ok "出口 = ${EXIT_IP}（住宅）"
  TUN_UP="no"
  ifconfig utun1024 >/dev/null 2>&1 && TUN_UP="yes"
  ok "TUN 网卡：$TUN_UP"

# 兜底：主手段是 `open -j`（启动即隐藏），正常情况 Clash 根本不会露脸。
# 这里只保留 3 次兜底，防止某些版本忽略 -j。

  echo "OK|global|$EXIT_IP" | tee "$RESULT_FILE"
  exit 0
else
  bad "出口是 ${EXIT_IP}，预期 ${RESI_IP}"
  echo "FAIL|verify|$EXIT_IP" > "$RESULT_FILE"
  rollback "出口不是住宅 IP"
fi

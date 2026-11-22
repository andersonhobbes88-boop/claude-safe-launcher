# -*- coding: utf-8 -*-
"""切换 Clash Verge 的规则模式（写当前 profile 的 rules 增强文件）。

用法：
    python set-rules.py off      日常：清空增强规则，用订阅自带分流（GEOIP,CN,DIRECT + MATCH,机场组）
    python set-rules.py global   全局：所有流量走住宅节点 US-Residential
    python set-rules.py domain   分流：只有 Claude / OpenAI 走住宅，其余走订阅规则

动态定位：从 profiles.yaml 的 current + option.rules 解析出规则增强文件，不写死文件名。
"""
import io
import os
import sys

import yaml

BASE = os.path.join(os.environ["APPDATA"], "io.github.clash-verge-rev.clash-verge-rev")
PR = os.path.join(BASE, "profiles")
RESIDENTIAL = "US-Residential"

COMMON = [
    "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
    "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
    "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
]

GLOBAL_RULES = COMMON + [
    "IP-CIDR6,::/0,REJECT,no-resolve",
    "AND,((NETWORK,udp),(DST-PORT,3478)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19302)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19305)),REJECT",
    "MATCH," + RESIDENTIAL,
]

DOMAIN_SUFFIXES = [
    "claude.ai",
    "claude.com",
    "claudeusercontent.com",
    "anthropic.com",        # 覆盖 api.anthropic.com / statsig.anthropic.com 等子域
]
# 只保留 Anthropic 系。OpenAI / ChatGPT / sora 不再走住宅（用户 2026-11-21 明确要求）。
# 注意：不要加 statsig.com —— 那是第三方通用遥测，会被非 Claude 产品共用。

# ── 国内站点直连 ──
# 为什么需要：订阅自带的 GEOIP,CN,DIRECT 是按 **IP** 判断的。
# 字节系大量域名（byteimg / bytescm / toutiao / feishu …）解析到海外 CDN 的 IP，
# GEOIP 判成非 CN → 落到 MATCH 走机场 → 打开极慢。
# GEOSITE 是按 **域名** 分类的，不受 IP 位置影响，能一次覆盖。
CN_DIRECT = [
    "GEOSITE,cn,DIRECT",
    # 字节系补漏（GEOSITE 更新有滞后，这些是实测容易漏的）
    "DOMAIN-SUFFIX,bytedance.com,DIRECT",
    "DOMAIN-SUFFIX,bytedance.net,DIRECT",
    "DOMAIN-KEYWORD,byteimg,DIRECT",
    "DOMAIN-KEYWORD,bytescm,DIRECT",
    "DOMAIN-KEYWORD,bytedns,DIRECT",
    "DOMAIN-KEYWORD,snssdk,DIRECT",
    "DOMAIN-KEYWORD,pstatp,DIRECT",
    "DOMAIN-KEYWORD,toutiao,DIRECT",
    "DOMAIN-KEYWORD,douyin,DIRECT",
    "DOMAIN-KEYWORD,feishu,DIRECT",
    "DOMAIN-KEYWORD,larksuite,DIRECT",
    "DOMAIN-KEYWORD,volcengine,DIRECT",
    "DOMAIN-KEYWORD,ixigua,DIRECT",
    "DOMAIN-KEYWORD,zjcdn,DIRECT",
    "DOMAIN-KEYWORD,byteoversea,DIRECT",
]

DOMAIN_RULES = COMMON + [
    "AND,((NETWORK,udp),(DST-PORT,3478)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19302)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19305)),REJECT",
] + ["DOMAIN-SUFFIX,%s,%s" % (d, RESIDENTIAL) for d in DOMAIN_SUFFIXES]   + CN_DIRECT
# 顺序很重要：Claude 规则必须排在 CN_DIRECT 之前（否则万一 geosite 把 anthropic 归到 cn 就错了）
# 仍然不写 MATCH —— 让订阅自带的 GEOIP,CN,DIRECT / MATCH,机场组 接管其余流量

MODES = {
    "off": [],              # 彻底断开住宅（连 Claude 也走机场，仅用于完全不用住宅的场景）
    "domain": DOMAIN_RULES,  # 日常模式：Claude/OpenAI 永久走住宅，其余走订阅分流
    "global": GLOBAL_RULES,  # 全局住宅：所有流量走住宅（验收检测页用）
}


def find_rules_file():
    profiles = yaml.safe_load(io.open(os.path.join(BASE, "profiles.yaml"), encoding="utf-8"))
    items = {it.get("uid"): it for it in profiles.get("items") or []}
    current = items.get(profiles.get("current"))
    if not current:
        raise SystemExit("ERROR: 找不到当前 profile")
    uid = (current.get("option") or {}).get("rules")
    it = items.get(uid)
    if not it:
        raise SystemExit("ERROR: 当前 profile 没有 rules 增强项")
    return os.path.join(PR, it.get("file")), (current.get("name") or current.get("file"))


# ══════════════ DNS 随模式切换 ══════════════
# 日常模式允许分流（国内域名用国内 DNS，快）
# 全局模式统一走 8.8.8.8 / 1.1.1.1 的 DoH 经机场（安全）

# ══════════════ 机场组名探测 ══════════════
# DNS 的 #组名 必须指向真实存在的代理组，否则配置校验失败。
# 不写死具体名字（那是个人订阅信息，别人克隆后也对不上）。

def proxy_group_name():
    """从当前订阅里找主代理组：select 类型、节点最多的那个"""
    try:
        profiles = yaml.safe_load(io.open(os.path.join(BASE, "profiles.yaml"), encoding="utf-8"))
        items = {it.get("uid"): it for it in profiles.get("items") or []}
        cur = items.get(profiles.get("current"))
        if not cur:
            return "PROXY"
        data = yaml.safe_load(io.open(os.path.join(PR, cur["file"]), encoding="utf-8")) or {}
        groups = data.get("proxy-groups") or []
        best, best_n = None, -1
        for g in groups:
            if g.get("type") != "select":
                continue
            n = len(g.get("proxies") or [])
            if n > best_n:
                best, best_n = g.get("name"), n
        return best or "PROXY"
    except Exception:
        return "PROXY"


# 启动时探测一次，DNS 配置里用它
GROUP = proxy_group_name()

DNS_SPLIT = {
    # 国内优先（快） + 海外走机场（不被污染）
    "nameserver": [
        "https://dns.alidns.com/dns-query",
        "https://doh.pub/dns-query",
        "https://dns.google/dns-query#" + GROUP,
    ],
    "nameserver-policy": {
        "geosite:cn": [
            "https://dns.alidns.com/dns-query",
            "https://doh.pub/dns-query",
        ],
        "geosite:geolocation-!cn": [
            "https://dns.google/dns-query#" + GROUP,
        ],
    },
}

DNS_UNIFIED = {
    # 全部用 8.8.8.8 / 1.1.1.1 的 DoH，经机场查询
    "nameserver": [
        "https://dns.google/dns-query#" + GROUP,
        "https://dns.cloudflare.com/dns-query#" + GROUP,
    ],
}


def find_merge_file():
    profiles = yaml.safe_load(io.open(os.path.join(BASE, "profiles.yaml"), encoding="utf-8"))
    items = {it.get("uid"): it for it in profiles.get("items") or []}
    cur = items.get(profiles.get("current"))
    if not cur:
        raise RuntimeError("找不到当前 profile")
    uid = (cur.get("option") or {}).get("merge")
    if not uid or uid not in items:
        raise RuntimeError("当前 profile 没有 merge 增强文件")
    return os.path.join(PR, items[uid]["file"])


def apply_dns_for_mode(mode):
    """按模式改 merge 增强里的 dns 段，其他字段保持不动。"""
    path = find_merge_file()
    data = yaml.safe_load(io.open(path, encoding="utf-8")) or {}
    dns = data.setdefault("dns", {})

    # 保留不变的基础项
    dns["enable"] = True
    dns["enhanced-mode"] = "fake-ip"
    dns["fake-ip-range"] = "198.18.0.1/16"
    # bootstrap：解析机场节点域名，必须是纯 IP
    dns["default-nameserver"] = ["8.8.8.8", "1.1.1.1"]
    dns["proxy-server-nameserver"] = ["8.8.8.8", "1.1.1.1"]

    cfg = DNS_UNIFIED if mode == "global" else DNS_SPLIT
    dns["nameserver"] = list(cfg["nameserver"])
    if "nameserver-policy" in cfg:
        dns["nameserver-policy"] = dict(cfg["nameserver-policy"])
    else:
        dns.pop("nameserver-policy", None)

    yaml.safe_dump(data, io.open(path, "w", encoding="utf-8"),
                   allow_unicode=True, sort_keys=False)
    return os.path.basename(path), ("统一 8.8.8.8 DoH" if mode == "global" else "国内外分流")


def main():
    if len(sys.argv) < 2 or sys.argv[1] not in MODES:
        print("用法: python set-rules.py domain|global|off")
        print("  domain = 日常（Claude 走住宅，其余分流）  ← 默认推荐")
        print("  global = 全局住宅（验收检测页用）")
        print("  off    = 彻底不碰住宅（Claude 也走机场，有风控风险）")
        return 1
    mode = sys.argv[1]
    path, prof_name = find_rules_file()
    data = {"prepend": MODES[mode], "append": [], "delete": []}
    yaml.safe_dump(data, io.open(path, "w", encoding="utf-8"), allow_unicode=True, sort_keys=False)
    print("模式: %s | profile: %s | 文件: %s" % (mode, prof_name, os.path.basename(path)))
    print("规则条数: %d" % len(MODES[mode]))
    print("首条住宅规则:", next((r for r in MODES[mode] if RESIDENTIAL in r), "(无)"))

    # 顺带切 DNS（日常允许分流，全局统一走 8.8.8.8）
    try:
        dns_file, dns_desc = apply_dns_for_mode(mode)
        print("DNS: %s（%s）| 机场组名: %s" % (dns_desc, dns_file, GROUP))
    except Exception as exc:
        print("DNS 切换失败（不影响规则）: %s" % exc)

    return 0


if __name__ == "__main__":
    sys.exit(main())

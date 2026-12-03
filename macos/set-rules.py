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

BASE = os.path.join(os.path.expanduser("~"), "Library/Application Support/io.github.clash-verge-rev.clash-verge-rev")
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

# 国内域名直连（按域名分类，不依赖 IP 判断）
# 订阅自带的 GEOIP,CN,DIRECT 按 IP 判断，字节/飞书系大量域名解析到海外 CDN
# → 认不出 → 落到 MATCH 走代理，打开很慢。
CN_DIRECT = [
    "GEOSITE,cn,DIRECT",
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

DOMAIN_SUFFIXES = [
    "claude.ai",
    "claude.com",
    "claudeusercontent.com",
    "anthropic.com",        # 覆盖 api.anthropic.com / statsig.anthropic.com 等子域
]
# 只保留 Anthropic 系。OpenAI / ChatGPT / sora 不再走住宅（用户 2026-11-21 明确要求）。
# 注意：不要加 statsig.com —— 那是第三方通用遥测，会被非 Claude 产品共用。

DOMAIN_RULES = COMMON + [
    "AND,((NETWORK,udp),(DST-PORT,3478)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19302)),REJECT",
    "AND,((NETWORK,udp),(DST-PORT,19305)),REJECT",
] + ["DOMAIN-SUFFIX,%s,%s" % (d, RESIDENTIAL) for d in DOMAIN_SUFFIXES] + CN_DIRECT
# 注意：domain 模式故意不写 MATCH，让订阅自带的 GEOIP,CN,DIRECT / MATCH,机场组 接管其余流量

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
    return 0


if __name__ == "__main__":
    sys.exit(main())

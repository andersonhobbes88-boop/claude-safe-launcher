# -*- coding: utf-8 -*-
"""Clash Verge 配置一键生成器（GUI 配置页的后端）

命令：
  python provision.py check                                  # 汇总当前配置
  python provision.py import  --url URL [--name NAME]         # 导入机场订阅
  python provision.py residential --ip IP --port P --user U --pass W   # 写住宅节点
  python provision.py us-relay                                # 从订阅提取美国节点建 US-Relay 组
  python provision.py dns --servers "8.8.8.8,1.1.1.1"         # 写 DNS 到 merge 增强
  python provision.py apply --url ... --ip ... --port ... --user ... --pass ... --dns ...
                                                              # 一次做完上面全部

所有命令输出一行 JSON：{"ok": true/false, ...}
写入前自动备份到 ~/.guardian/provision-<时间戳>/
"""
import argparse
import io
import json
import os
import random
import shutil
import string
import sys
import time
import urllib.request

# 换行符（消息拼接用）
NL = chr(10)

try:
    import yaml
except ImportError:
    print(json.dumps({"ok": False, "error": "缺少 PyYAML"}, ensure_ascii=False))
    sys.exit(1)

def _find_base():
    """Clash Verge 的配置目录。标准名是固定的，但兼容几种可能的变体。"""
    cands = [
        os.path.join(os.environ.get("APPDATA", ""), "io.github.clash-verge-rev.clash-verge-rev"),
        os.path.join(os.environ.get("APPDATA", ""), "io.github.clash-verge-rev.clash-verge"),
        os.path.join(os.environ.get("LOCALAPPDATA", ""), "io.github.clash-verge-rev.clash-verge-rev"),
        os.path.join(os.environ.get("APPDATA", ""), "clash-verge-rev"),
    ]
    for c in cands:
        if c and os.path.exists(os.path.join(c, "profiles.yaml")):
            return c
    return cands[0]


BASE = _find_base()
PR = os.path.join(BASE, "profiles")
PROFILES = os.path.join(BASE, "profiles.yaml")
BACKUP_ROOT = os.path.join(os.environ["USERPROFILE"], ".guardian")

RESIDENTIAL_NAME = "US-Residential"
RELAY_NAME = "US-Relay"


def out(obj):
    print(json.dumps(obj, ensure_ascii=False))
    sys.exit(0 if obj.get("ok") else 1)


def info(msg):
    sys.stderr.write(msg + "\n")
    sys.stderr.flush()


def rand_uid(n=10):
    return "".join(random.choice(string.ascii_letters + string.digits) for _ in range(n))


def load_yaml(path):
    if not os.path.exists(path):
        return None
    return yaml.safe_load(io.open(path, encoding="utf-8"))


def dump_yaml(path, data):
    with io.open(path, "w", encoding="utf-8", newline="\n") as fh:
        yaml.safe_dump(data, fh, allow_unicode=True, sort_keys=False)


def backup():
    ts = time.strftime("%Y%m%d-%H%M%S")
    dst = os.path.join(BACKUP_ROOT, "provision-" + ts)
    os.makedirs(os.path.join(dst, "profiles"), exist_ok=True)
    for f in ("profiles.yaml", "verge.yaml", "config.yaml", "dns_config.yaml"):
        src = os.path.join(BASE, f)
        if os.path.exists(src):
            shutil.copy2(src, dst)
    if os.path.isdir(PR):
        for f in os.listdir(PR):
            if f.endswith((".yaml", ".js")):
                shutil.copy2(os.path.join(PR, f), os.path.join(dst, "profiles", f))
    info("备份: " + dst)
    return dst


def current():
    cfg = load_yaml(PROFILES)
    if not cfg:
        raise RuntimeError(
            "读不到 Clash 配置文件（profiles.yaml）。" + NL +
            "请先启动一次 Clash Verge，让它生成配置，再回来导入订阅。")

    # items 可能是 None（YAML 里的 null）或不是列表 —— 兜底成列表
    if not isinstance(cfg.get("items"), list):
        cfg["items"] = []

    items = {it.get("uid"): it for it in cfg["items"] if isinstance(it, dict)}
    cur = items.get(cfg.get("current"))

    if not cur:
        if not cfg["items"]:
            raise RuntimeError(
                "Clash 里还没有任何订阅（profiles.yaml 的 items 是空的）。" + NL +
                "请先在 Clash Verge 里手动添加一个订阅（随便一个都行），" + NL +
                "或者在 Clash Verge 里导入一次，然后回来用本软件。")
        # 有 items 但 current 指向不存在的 uid → 退到第一个
        cur = cfg["items"][0]
        info("警告：profiles.yaml 的 current 无效，已临时改用第一个 profile（%s）" % cur.get("uid"))

    return cfg, items, cur


def option_files(items, cur):
    opt = cur.get("option") or {}
    out_map = {}
    for key in ("merge", "script", "rules", "proxies", "groups"):
        it = items.get(opt.get(key))
        out_map[key] = os.path.join(PR, it["file"]) if it else None
    return out_map


def sub_proxies(cur):
    data = load_yaml(os.path.join(PR, cur["file"]))
    return (data or {}).get("proxies") or []


# ─────────────────────── 各项操作 ───────────────────────

# ── 下载 / 解码 / 解析（错误信息要能让用户知道下一步做什么）──

_HTTP_HINTS = {
    400: "链接格式不对",
    401: "需要登录或链接已失效",
    403: "被拒绝（可能限制了 IP 或需要重新生成链接）",
    404: "链接不存在（机场可能换了订阅地址）",
    429: "请求太频繁，等几分钟再试",
    500: "机场服务器出错",
    502: "机场网关出错",
    503: "机场暂时不可用",
}


def _download(url):
    req = urllib.request.Request(url, headers={"User-Agent": "clash-verge/v2.5.10"})
    try:
        with urllib.request.urlopen(req, timeout=90) as resp:
            return resp.read()
    except urllib.error.HTTPError as e:
        hint = _HTTP_HINTS.get(e.code, "服务器返回错误")
        raise RuntimeError("下载订阅失败：HTTP %d —— %s。" % (e.code, hint) + NL +
                           "请到机场后台重新复制订阅链接，确认没有过期。")
    except urllib.error.URLError as e:
        reason = getattr(e, "reason", e)
        raise RuntimeError("连不上订阅服务器：%s。" % reason + NL +
                           "检查网络是否正常、链接有没有写错（国内直连一般能打开机场官网）。")
    except Exception as e:
        raise RuntimeError("下载订阅失败：%s" % e)


def _decode(raw):
    for enc in ("utf-8", "utf-8-sig", "gbk"):
        try:
            return raw.decode(enc)
        except (UnicodeDecodeError, LookupError):
            continue
    return raw.decode("utf-8", "replace")


def _looks_like_b64_nodes(text):
    """base64 节点列表的特征：解开后能看到 ss:// / vmess:// 等协议头"""
    t = "".join(text.split())
    if len(t) < 40 or ":" not in t:
        # 没有 http 之类的冒号但也不像 base64
        pass
    import base64 as _b64
    for pad in ("", "=", "==", "==="):
        try:
            dec = _b64.b64decode(t + pad, validate=False)
        except Exception:
            continue
        head = dec[:4000]
        for proto in (b"ss://", b"vmess://", b"vless://", b"trojan://", b"hysteria", b"tuic://"):
            if proto in head:
                return True
    return False


def _parse_clash(text):
    data = None
    try:
        data = yaml.safe_load(text)
    except Exception as e:
        info("YAML 解析失败：%s" % e)

    if isinstance(data, dict):
        return data

    # 不是 YAML —— 常见原因是机场返回了 base64 节点列表
    if _looks_like_b64_nodes(text):
        raise RuntimeError(
            "这个链接返回的是 base64 节点列表，不是 Clash 配置。" + NL +
            "很多机场的 Clash 订阅需要加参数，可以试：" + NL +
            "  在链接末尾加  &flag=clash   或   ?flag=clash" + NL +
            "或者到机场后台复制「Clash 订阅 / Clash 配置」，不要复制「通用订阅」。" + NL +
            "（用这种链接导入后 Clash 也读不了节点，所以这里直接拦下。）")

    preview = (text or "").strip().replace(NL, " ")[:120]
    raise RuntimeError(
        "下载到的内容不是 Clash 配置。" + NL +
        "开头是：%s" % (preview if preview else "(空内容)") + NL +
        "可能原因：链接指向的是网页而不是订阅文件，或者订阅已失效。")


def do_import(url, name):
    cfg, items, cur = current()
    files = option_files(items, cur)

    raw = _download(url)
    text = _decode(raw)
    data = _parse_clash(text)
    n_proxy = len(data.get("proxies") or [])
    n_group = len(data.get("proxy-groups") or [])
    if n_proxy == 0 and n_group == 0:
        raise RuntimeError(
            "订阅里既没有 proxies 也没有 proxy-groups —— 可能不是 Clash 格式的订阅。" + NL +
            "到机场后台确认选的是「Clash」订阅，而不是「通用/SSR/V2Ray」订阅。")

    # 同一 URL 已经导入过 → 只更新内容和时间，不重复添加 profile
    for it in cfg.get("items") or []:
        if it.get("type") == "remote" and (it.get("url") or "") == url:
            old_file = it.get("file")
            if old_file:
                with io.open(os.path.join(PR, old_file), "w", encoding="utf-8", newline="\n") as fh:
                    fh.write(text)
                it["updated"] = int(time.time())
                if name:
                    it["name"] = name
                cfg["current"] = it["uid"]
                dump_yaml(PROFILES, cfg)
                info("已更新现有订阅: %s（%d 节点 / %d 组）" % (old_file, n_proxy, n_group))
                return {"uid": it["uid"], "file": old_file, "name": it.get("name"),
                        "proxies": n_proxy, "groups": n_group, "reused": True}

    uid = rand_uid()
    fname = uid + ".yaml"
    with io.open(os.path.join(PR, fname), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(text)

    opt = cur.get("option") or {}
    cfg["items"].append({
        "uid": uid,
        "type": "remote",
        "name": name or ("订阅-" + uid[:6]),
        "file": fname,
        "url": url,
        "selected": [],
        "extra": {"upload": 0, "download": 0, "total": 0, "expire": 0},
        "updated": int(time.time()),
        "option": {
            "update_interval": 1440,
            "allow_auto_update": True,
            "merge": opt.get("merge"),
            "script": opt.get("script"),
            "rules": opt.get("rules"),
            "proxies": opt.get("proxies"),
            "groups": opt.get("groups"),
        },
    })
    cfg["current"] = uid
    dump_yaml(PROFILES, cfg)
    info("已导入: %s（%d 节点 / %d 组）" % (fname, n_proxy, n_group))
    return {"uid": uid, "file": fname, "name": name or ("订阅-" + uid[:6]),
            "proxies": n_proxy, "groups": n_group, "reused": False}


def do_residential(ip, port, user, pwd):
    cfg, items, cur = current()
    files = option_files(items, cur)
    path = files.get("proxies")
    if not path:
        raise RuntimeError("当前 profile 没有 proxies 增强文件")

    dump_yaml(path, {
        "prepend": [{
            "name": RESIDENTIAL_NAME,
            "type": "socks5",
            "server": ip,
            "port": int(port),
            "username": user,
            "password": pwd,
            "udp": False,
            "dialer-proxy": RELAY_NAME,
        }],
        "append": [],
        "delete": [],
    })
    info("住宅节点已写入: " + os.path.basename(path))
    return {"file": os.path.basename(path), "server": ip, "port": int(port)}


# 判断节点名是不是美国的（机场命名五花八门，这里尽量覆盖）
_US_CITIES = ("洛杉矶", "圣何塞", "西雅图", "纽约", "达拉斯", "硅谷", "芝加哥",
              "迈阿密", "凤凰城", "亚特兰大", "波特兰", "拉斯维加斯", "波士顿",
              "休斯顿", "费城", "丹佛")
_US_EN = ("LOS ANGELES", "SAN JOSE", "SEATTLE", "NEW YORK", "DALLAS", "SILICON",
          "CHICAGO", "MIAMI", "PHOENIX", "ATLANTA", "PORTLAND", "VEGAS", "BOSTON")


def _is_us_node(name):
    n = str(name or "")
    if not n:
        return False
    if "美国" in n or "美國" in n:
        return True
    for c in _US_CITIES:
        if c in n:
            return True
    up = n.upper()
    # 按分隔符切成词，避免正则转义问题（反斜杠 b 曾被写成退格符）
    tokens = []
    for part in up.replace("_", " ").replace("-", " ").replace(".", " ").replace("/", " ").split():
        tokens.append(part)
    if "US" in tokens or "USA" in tokens:
        return True
    if "UNITED" in tokens and "STATES" in tokens:
        return True
    for c in _US_EN:
        if c in up:
            return True
    return False


def do_us_relay():
    cfg, items, cur = current()
    files = option_files(items, cur)
    path = files.get("groups")
    if not path:
        raise RuntimeError("当前 profile 没有 groups 增强文件")

    us = [p["name"] for p in sub_proxies(cur) if _is_us_node(p.get("name"))]
    if not us:
        raise RuntimeError(
            "订阅里找不到美国节点，无法生成 US-Relay 组（第一跳）。" + NL +
            "这个组负责连到住宅代理，必须有至少一个美国节点。" + NL +
            "如果你的机场节点命名比较特殊（比如只写城市名），请用「配置 → 住宅代理」里的手动方式，" + NL +
            "或把节点名改成包含「美国」/「US」后再导入。")
    if len(us) < 3:
        info("提示：只找到 %d 个美国节点，建议机场里至少有 3 个做故障转移" % len(us))

    dump_yaml(path, {
        "prepend": [{
            "name": RELAY_NAME,
            "type": "fallback",
            "proxies": us,
            "url": "https://www.gstatic.com/generate_204",
            "interval": 300,
            "timeout": 5000,
        }],
        "append": [],
        "delete": [],
    })
    info("US-Relay 组已写入（%d 个美国节点）" % len(us))
    return {"file": os.path.basename(path), "nodes": us}


def proxy_group_name():
    """从当前订阅里找主代理组：select 类型、节点最多的那个。

    DNS 的 #组名 必须指向真实存在的代理组，否则配置校验失败。
    不写死具体名字（那是个人订阅信息，别人克隆后也对不上）。
    """
    try:
        cfg, items, cur = current()
        data = load_yaml(os.path.join(PR, cur["file"])) or {}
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


def do_dns(servers):
    cfg, items, cur = current()
    files = option_files(items, cur)
    path = files.get("merge")
    if not path:
        raise RuntimeError("当前 profile 没有 merge 增强文件")

    parts = [s.strip() for s in servers.replace(";", ",").split(",") if s.strip()]
    if not parts:
        raise RuntimeError("DNS 列表为空")

    dump_yaml(path, {
        "dns": {
            "enable": True,
            "ipv6": False,
            "enhanced-mode": "fake-ip",
            "fake-ip-range": "198.18.0.1/16",
            "fake-ip-range6": "fdfe:dcba:9876::1/64",
            "fake-ip-filter-mode": "blacklist",
            "fake-ip-filter": ["*.lan", "*.local", "*.arpa", "time.*.com", "ntp.*.com",
                               "*.msftncsi.com", "www.msftconnecttest.com"],
            "default-nameserver": parts,
            # 解析机场节点域名用纯 IP 的 DNS（不能是 DoH，否则要先把 DoH 域名解析出来）
            "proxy-server-nameserver": parts,
            # ⚠ 这里踩过两个大坑：
            #
            # 坑1：只配海外 DoH 且不走代理 → 被墙 → 每次解析等 5 秒 → 所有网站慢 5 秒
            # 坑2：8.8.8.8 纯 UDP 直连 → 被污染 → google.com 解析成假 IP
            #
            # 结论（按模式区分，由 set-rules.py 自动切换）：
            #   · 日常模式（分流）：国内域名用国内 DNS（快），海外域名走机场 DoH
            #   · 全局模式（统一）：全部用 8.8.8.8 / 1.1.1.1 的 DoH 经机场
            #
            # 这里写的是「日常模式」版本 —— 用户点「生成配置」时通常是日常模式。
            # 切全局时 switch-tun.ps1 会调 set-rules.py global，自动换成统一版本。
            "nameserver": [
                "https://dns.alidns.com/dns-query",
                "https://doh.pub/dns-query",
                "https://dns.google/dns-query#" + proxy_group_name(),
            ],
            "nameserver-policy": {
                "geosite:cn": [
                    "https://dns.alidns.com/dns-query",
                    "https://doh.pub/dns-query",
                ],
                "geosite:geolocation-!cn": [
                    "https://dns.google/dns-query#" + proxy_group_name(),
                ],
            },
            "fallback": [],
            "respect-rules": False,
            "prefer-h3": False,
            "use-hosts": False,
            "use-system-hosts": False,
            "fallback-filter": {"geoip": False},
        },
        "hosts": {},
    })
    info("DNS 已写入 merge 增强: " + os.path.basename(path) + "（机场组名: " + proxy_group_name() + "）")
    return {"file": os.path.basename(path), "servers": parts, "group": proxy_group_name()}


def do_check():
    cfg, items, cur = current()
    files = option_files(items, cur)
    proxies = sub_proxies(cur)
    us = [p["name"] for p in proxies if "美国" in str(p.get("name", ""))]

    res = load_yaml(files["proxies"]) if files.get("proxies") else {}
    residential = None
    for item in (res or {}).get("prepend") or []:
        if item.get("name") == RESIDENTIAL_NAME:
            residential = {"server": item.get("server"), "port": item.get("port"),
                           "user": item.get("username"), "password": item.get("password")}

    merge = load_yaml(files["merge"]) if files.get("merge") else {}
    dns_cfg = (merge or {}).get("dns") or {}
    relay_file = load_yaml(files["groups"]) if files.get("groups") else {}
    relay_nodes = []
    for g in (relay_file or {}).get("prepend") or []:
        if g.get("name") == RELAY_NAME:
            relay_nodes = g.get("proxies") or []

    return {
        "profile_name": cur.get("name") or cur.get("file"),
        "profile_url": cur.get("url") or "",
        "proxies": len(proxies),
        "us_nodes": len(us),
        "residential": residential,
        "relay_nodes": len(relay_nodes),
        "dns_servers": dns_cfg.get("default-nameserver") or [],
    }


# ─────────────────────── 入口 ───────────────────────

def main():
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd")

    sub.add_parser("check")

    p_imp = sub.add_parser("import")
    p_imp.add_argument("--url", required=True)
    p_imp.add_argument("--name", default="")

    p_res = sub.add_parser("residential")
    p_res.add_argument("--ip", required=True)
    p_res.add_argument("--port", default="443")
    p_res.add_argument("--user", required=True)
    p_res.add_argument("--pass", dest="pwd", required=True)

    sub.add_parser("us-relay")

    p_dns = sub.add_parser("dns")
    p_dns.add_argument("--servers", required=True)

    p_all = sub.add_parser("apply")
    p_all.add_argument("--url", default="")
    p_all.add_argument("--name", default="")
    p_all.add_argument("--ip", required=True)
    p_all.add_argument("--port", default="443")
    p_all.add_argument("--user", required=True)
    p_all.add_argument("--pass", dest="pwd", required=True)
    p_all.add_argument("--dns", default="8.8.8.8,1.1.1.1")

    args = ap.parse_args()
    if not args.cmd:
        ap.print_help()
        sys.exit(2)

    try:
        if args.cmd == "check":
            res = do_check()
            res["ok"] = True
            out(res)

        backup()

        if args.cmd == "import":
            out({"ok": True, "step": "import", "result": do_import(args.url, args.name)})

        elif args.cmd == "residential":
            out({"ok": True, "step": "residential",
                 "result": do_residential(args.ip, args.port, args.user, args.pwd)})

        elif args.cmd == "us-relay":
            out({"ok": True, "step": "us-relay", "result": do_us_relay()})

        elif args.cmd == "dns":
            out({"ok": True, "step": "dns", "result": do_dns(args.servers)})

        elif args.cmd == "apply":
            steps = []
            if args.url:
                steps.append({"step": "import", "result": do_import(args.url, args.name)})
            steps.append({"step": "us-relay", "result": do_us_relay()})
            steps.append({"step": "residential",
                          "result": do_residential(args.ip, args.port, args.user, args.pwd)})
            steps.append({"step": "dns", "result": do_dns(args.dns)})
            out({"ok": True, "step": "apply", "steps": steps})

    except Exception as exc:
        out({"ok": False, "error": str(exc)})


if __name__ == "__main__":
    main()

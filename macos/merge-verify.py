# -*- coding: utf-8 -*-
"""合并当前 Clash Verge 配置（订阅 + 增强文件 + 全局覆盖），生成可离线验证的 YAML。

不写死 profile 名字：从 profiles.yaml 的 current + option 映射动态解析，
这样以后换订阅、换增强文件也不用改脚本。
"""
import io
import os
import sys

import yaml

BASE = os.path.join(os.path.expanduser("~"), "Library/Application Support/io.github.clash-verge-rev.clash-verge-rev")
PR = os.path.join(BASE, "profiles")


def load(name):
    return yaml.safe_load(io.open(os.path.join(PR, name), encoding="utf-8"))


def main():
    profiles = yaml.safe_load(io.open(os.path.join(BASE, "profiles.yaml"), encoding="utf-8"))
    items = {it.get("uid"): it for it in profiles.get("items") or []}
    current = items.get(profiles.get("current"))
    if not current:
        print("ERROR 找不到当前 profile:", profiles.get("current"))
        return 1

    option = current.get("option") or {}
    sub_file = current.get("file")
    print("当前 profile:", current.get("name") or sub_file, "| file:", sub_file)
    sub = load(sub_file)

    def enhance(uid, key):
        it = items.get(uid)
        if not it:
            print("  [skip] 无增强项:", key, uid)
            return
        e = load(it.get("file")) or {}
        lst = sub.get(key) or []
        drop = set(e.get("delete") or [])
        kept = [x for x in lst if (x.get("name") if isinstance(x, dict) else x) not in drop]
        sub[key] = list(e.get("prepend") or []) + kept + list(e.get("append") or [])
        print("  [%s] %s → %d 条（prepend %d / delete %d）" % (
            key, it.get("file"), len(sub[key]), len(e.get("prepend") or []), len(drop)))

    enhance(option.get("proxies"), "proxies")
    enhance(option.get("groups"), "proxy-groups")
    enhance(option.get("rules"), "rules")

    # merge 项：顶层字段覆盖（支持仅 merge 的场景）
    merge_item = items.get(option.get("merge"))
    if merge_item:
        m = load(merge_item.get("file")) or {}
        for k, v in m.items():
            if k in ("prepend", "append", "delete"):
                continue
            sub[k] = v
        print("  [merge] %s 已应用顶层覆盖 %d 项" % (merge_item.get("file"), len(m)))

    cfg_path = os.path.join(BASE, "config.yaml")
    if os.path.exists(cfg_path):
        cfg = yaml.safe_load(io.open(cfg_path, encoding="utf-8"))
        if cfg.get("tun"):
            sub["tun"] = cfg["tun"]

    dns_path = os.path.join(BASE, "dns_config.yaml")
    if os.path.exists(dns_path):
        dns_cfg = yaml.safe_load(io.open(dns_path, encoding="utf-8"))
        # enable_dns_settings 关闭时不吃这份 dns
        verge = yaml.safe_load(io.open(os.path.join(BASE, "verge.yaml"), encoding="utf-8"))
        if dns_cfg.get("dns") and verge.get("enable_dns_settings"):
            sub["dns"] = dns_cfg["dns"]
            print("  [dns] 已套用 dns_config.yaml")
        else:
            print("  [dns] enable_dns_settings 为 false，不套用（用订阅自带 dns）")

    sub["mixed-port"] = 7897
    sub["external-controller"] = "127.0.0.1:9097"
    sub["secret"] = "set-your-secret"

    out = os.path.join(BASE, "verify-merged.yaml")
    yaml.safe_dump(sub, io.open(out, "w", encoding="utf-8"), allow_unicode=True, sort_keys=False)

    first = (sub.get("proxies") or [{}])[0]
    print("生成:", out)
    print("节点数:", len(sub.get("proxies") or []),
          "| 组数:", len(sub.get("proxy-groups") or []),
          "| 规则数:", len(sub.get("rules") or []))
    print("首节点:", first.get("name"), "| dialer-proxy:", first.get("dialer-proxy"))
    return 0


if __name__ == "__main__":
    sys.exit(main())

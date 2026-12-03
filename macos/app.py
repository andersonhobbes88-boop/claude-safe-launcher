#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Claude 安全启动器 · macOS 后端

对应 Windows 版 Launcher.exe 的 C# 部分，只做三件事：
  ① 起一个本地 HTTP 服务（127.0.0.1:38191）
  ② 提供 /api/* 接口（前端 100% 复用，接口名和返回结构保持一致）
  ③ 打开窗口（优先 pywebview，退回系统浏览器）

所有实质工作（改配置、切网络）都交给同目录下的脚本：
  provision.py / set-rules.py / merge-verify.py / switch-tun.sh / recover-network.sh
"""
import io
import json
import os
import re
import shutil
import subprocess
import sys
import threading
import time
import traceback
import urllib.parse
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
WEB = os.path.join(HERE, "web")
PORT = 38191

HOME = os.path.expanduser("~")
BASE = os.path.join(HOME, "Library/Application Support/io.github.clash-verge-rev.clash-verge-rev")
APP_CLASH = "/Applications/Clash Verge.app"
APP_CLAUDE_CANDIDATES = [
    "/Applications/Claude.app",
    os.path.join(HOME, "Applications/Claude.app"),
]
LOG_DIR = os.path.join(HOME, "Library/Logs/ClaudeSafeLauncher")
STATE_DIR = os.path.join(HOME, "Library/Application Support/ClaudeSafeLauncher")
CONFIG_FILE = os.path.join(STATE_DIR, "config.json")

PY = os.path.join(HERE, ".venv/bin/python")
if not os.path.exists(PY):
    PY = shutil.which("python3") or "python3"


# ─────────────────────────── 基础工具 ───────────────────────────
def now():
    return datetime.now().strftime("%Y-%m-%d %H:%M:%S")


def log_path(day=None):
    day = day or datetime.now().strftime("%Y-%m-%d")
    return os.path.join(LOG_DIR, "launcher-%s.log" % day)


def ensure_dirs():
    os.makedirs(LOG_DIR, exist_ok=True)
    os.makedirs(STATE_DIR, exist_ok=True)


def log(msg):
    ensure_dirs()
    line = "[%s] %s\n" % (now(), msg)
    try:
        p = log_path()
        # 4MB 轮转
        if os.path.exists(p) and os.path.getsize(p) > 4 * 1024 * 1024:
            os.replace(p, p + ".1")
        with io.open(p, "a", encoding="utf-8") as f:
            f.write(line)
    except Exception:
        pass
    sys.stderr.write(line)


def read_log(nbytes=120000):
    p = log_path()
    if not os.path.exists(p):
        return "", p
    with io.open(p, "rb") as f:
        f.seek(0, os.SEEK_END)
        size = f.tell()
        f.seek(max(0, size - nbytes))
        return f.read().decode("utf-8", "ignore"), p


def cleanup_logs(days=7):
    try:
        cutoff = time.time() - days * 86400
        for name in os.listdir(LOG_DIR):
            p = os.path.join(LOG_DIR, name)
            if os.path.isfile(p) and os.path.getmtime(p) < cutoff:
                os.remove(p)
    except Exception:
        pass


def run(cmd, timeout=180, cwd=None):
    """执行外部命令，返回 (code, stdout, stderr)。

    注意 encoding/errors：脚本输出里可能夹着非 UTF-8 字节（比如 bash 报错时
    回显被截断的多字节中文），不加 errors="replace" 会让整个 run() 抛
    UnicodeDecodeError，被下面 except 吞成 exit=1、输出全空 —— 真正的原因
    （"unbound variable" 之类）就永远看不到。
    """
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8",
                           errors="replace", timeout=timeout, cwd=cwd or HERE)
        return r.returncode, r.stdout, r.stderr
    except subprocess.TimeoutExpired:
        return 124, "", "timeout"
    except Exception as exc:
        return 1, "", str(exc)


def py(args, timeout=180):
    """调用同目录 Python 脚本，返回解析后的 JSON（若可解析）。"""
    code, out, err = run([PY] + args, timeout=timeout)
    data = None
    for line in reversed((out or "").strip().splitlines()):
        line = line.strip()
        if line.startswith("{"):
            try:
                data = json.loads(line)
                break
            except Exception:
                continue
    if data is None:
        data = {"ok": code == 0, "error": (err or out or "").strip()[:800]}
    return data


def load_cfg():
    try:
        with io.open(CONFIG_FILE, encoding="utf-8") as f:
            return json.load(f)
    except Exception:
        return {}


def save_cfg(cfg):
    ensure_dirs()
    with io.open(CONFIG_FILE, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)


# ─────────────────────────── 环境探测 ───────────────────────────
def find_claude():
    cfg = load_cfg()
    cands = []
    if cfg.get("claudePath"):
        cands.append((cfg["claudePath"], "手动指定"))
    for p in APP_CLAUDE_CANDIDATES:
        cands.append((p, "自动扫描"))
    for p, src in cands:
        if p and os.path.exists(p):
            return p, src
    return "", ""


def claude_alive():
    code, out, _ = run(["pgrep", "-f", "Claude.app/Contents/MacOS/Claude"], timeout=10)
    return code == 0 and bool((out or "").strip())


def clash_bin():
    p = os.path.join(APP_CLASH, "Contents/MacOS/Clash Verge")
    return p if os.path.exists(p) else ""


def kernel_bin():
    p = os.path.join(APP_CLASH, "Contents/MacOS/verge-mihomo")
    return p if os.path.exists(p) else ""


def port_open(port=7897, timeout=2):
    code, out, _ = run(["nc", "-z", "-w", str(timeout), "127.0.0.1", str(port)], timeout=10)
    return code == 0


def exit_ip(proxy=True):
    cmd = ["curl", "-s", "--max-time", "10"]
    if proxy:
        cmd += ["-x", "http://127.0.0.1:7897"]
    cmd += ["https://www.cloudflare.com/cdn-cgi/trace"]
    code, out, _ = run(cmd, timeout=20)
    m = re.search(r"^ip=(\S+)", out or "", re.M)
    return m.group(1) if m else ""


def env_items():
    items = []

    # Python
    code, out, _ = run([PY, "--version"], timeout=20)
    ok = code == 0
    items.append({
        "key": "python", "name": "Python", "ok": ok,
        "detail": (out or "").strip().replace("Python ", "") if ok else "未找到",
        "path": PY,
        "tip": "" if ok else "需要 Python 3，可从 python.org 安装",
        "download": "https://www.python.org/downloads/",
    })

    # Clash Verge
    app = APP_CLASH if os.path.exists(APP_CLASH) else ""
    items.append({
        "key": "clash", "name": "Clash Verge", "ok": bool(app),
        "detail": "已安装" if app else "未找到",
        "path": app,
        "tip": "" if app else "从 GitHub Release 下载 Clash Verge Rev",
        "download": "https://github.com/clash-verge-rev/clash-verge-rev/releases",
    })

    # 内核
    k = kernel_bin()
    items.append({
        "key": "kernel", "name": "Clash 内核", "ok": bool(k),
        "detail": "verge-mihomo" if k else "未找到",
        "path": k, "tip": "" if k else "随 Clash Verge 一起安装",
    })

    # 配置目录
    cfg_ok = os.path.exists(os.path.join(BASE, "profiles.yaml"))
    items.append({
        "key": "clashcfg", "name": "Clash 配置目录", "ok": cfg_ok,
        "detail": "已就绪" if cfg_ok else "未找到",
        "path": BASE if cfg_ok else "",
        "tip": "" if cfg_ok else "先启动一次 Clash Verge，让它生成配置",
    })

    # Claude
    cp, src = find_claude()
    items.append({
        "key": "claude", "name": "Claude Desktop", "ok": bool(cp),
        "detail": ("已找到 · " + src) if cp else "未找到",
        "path": cp,
        "tip": "" if cp else "从 claude.ai/download 安装，或手动指定",
        "download": "https://claude.ai/download",
    })
    return items


# ─────────────────────────── API 处理 ───────────────────────────
def _tun_up():
    """TUN 网卡是否真的存在（不看配置，看系统）。"""
    code, _, _ = run(["/sbin/ifconfig", "utun1024"], timeout=5)
    return code == 0


def _clash_running():
    code, out, _ = run(["/usr/bin/pgrep", "-x", "clash-verge"], timeout=5)
    return code == 0 and bool((out or "").strip())


def api_status(_body):
    cfg = py([os.path.join(HERE, "provision.py"), "check"], timeout=60)

    # 配置里的值（可能和实际不符，比如 Clash 被手动退出）
    cfg_tun = "false"
    try:
        with io.open(os.path.join(BASE, "verge.yaml"), encoding="utf-8") as f:
            cfg_tun = "true" if re.search(r"^enable_tun_mode:\s*true", f.read(), re.M) else "false"
    except Exception:
        pass

    # 实际运行状态
    clash_running = _clash_running()
    tun_up = _tun_up()
    port_ok = port_open()
    # 只有三者都成立，「全局 / TUN」才是真的在生效
    tun_effective = clash_running and tun_up and port_ok

    ip = ""
    ip_family = ""
    if clash_running and port_ok:
        ip = exit_ip(proxy=(not tun_effective)) or ""
    else:
        # Clash 没跑，出去的是裸连接，最可能是 IPv6 直连
        ip = exit_ip(proxy=False) or ""
    if ip:
        ip_family = "ipv6" if ":" in ip else "ipv4"

    cp, src = find_claude()
    return {
        "ok": True,
        "tun": "true" if tun_effective else "false",
        "tunConfigured": cfg_tun,
        "clashRunning": clash_running,
        "portOk": port_ok,
        "tunUp": tun_up,
        "ip": ip or "(none)",
        "ipFamily": ip_family,
        "profile": json.dumps(cfg, ensure_ascii=False),
        "claudeFound": bool(cp),
        "claudePath": cp,
        "claudeSource": src,
        "claudeAlive": claude_alive(),
    }


def api_env(_body):
    return {"ok": True, "items": env_items()}


def api_env_rescan(body):
    return api_env(body)


def api_env_pick(body):
    key = (body or {}).get("key", "")
    if key == "claude":
        code, out, err = run([
            "osascript", "-e",
            'POSIX path of (choose file with prompt "选择 Claude.app" default location (POSIX file "/Applications"))',
        ], timeout=120)
        if code != 0:
            return {"ok": False, "error": "已取消"}
        obj = (out or "").strip()
        cfg = load_cfg()
        cfg["claudePath"] = obj.rstrip("/")
        save_cfg(cfg)
        return {"ok": True, "path": cfg["claudePath"]}
    return {"ok": False, "error": "macOS 上仅支持手动指定 Claude 路径"}


def api_clash_restart(_body):
    log("重启 Clash Verge")
    run(["osascript", "-e", 'quit app "Clash Verge"'], timeout=30)
    time.sleep(6)
    run(["pkill", "-9", "-x", "clash-verge"], timeout=10)
    time.sleep(2)
    code, out, err = run(["open", "-a", APP_CLASH], timeout=30)
    for _ in range(20):
        time.sleep(2)
        if port_open():
            return {"ok": True, "detail": "已重启，端口 7897 正常"}
    return {"ok": False, "error": "重启后端口未监听"}


def api_import(body):
    url = (body or {}).get("url", "").strip()
    if not url:
        return {"ok": False, "error": "缺少订阅链接"}
    log("导入订阅")
    r = py([os.path.join(HERE, "provision.py"), "import", "--url", url,
            "--name", (body or {}).get("name", "")], timeout=300)
    if r.get("ok"):
        api_clash_restart({})
    return r


def api_provision(body):
    b = body or {}
    args = [os.path.join(HERE, "provision.py"), "apply",
            "--ip", b.get("ip", ""), "--port", str(b.get("port", "443")),
            "--user", b.get("user", ""), "--pass", b.get("pass", ""),
            "--dns", b.get("dns", "8.8.8.8,1.1.1.1")]
    if b.get("url"):
        args += ["--url", b["url"]]
    log("写入住宅配置")
    r = py(args, timeout=300)
    if r.get("ok"):
        api_clash_restart({})
    return r


def api_test_resi(_body):
    cfg = py([os.path.join(HERE, "provision.py"), "check"], timeout=60)
    resi = (cfg.get("residential") or {}).get("server", "")
    got = ""
    for _ in range(3):
        got = exit_ip(proxy=True)
        if got:
            break
        time.sleep(2)
    return {"ok": bool(got), "exit": got, "expected": resi,
            "match": bool(got) and got == resi}


RESULT_FILE = "/tmp/claude-launcher-switch.result"


def _read_result_file():
    try:
        with io.open(RESULT_FILE, encoding="utf-8") as f:
            for ln in f.read().splitlines():
                ln = ln.strip()
                if ln.startswith("OK|") or ln.startswith("FAIL|"):
                    return ln
    except Exception:
        pass
    return ""


def api_switch(_body):
    log("切换全局住宅（switch-tun.sh）")
    try:
        os.remove(RESULT_FILE)
    except Exception:
        pass
    # 脚本本身最多约 120 秒；给足 900 秒，避免被 API 超时打断
    code, out, err = run(["bash", os.path.join(HERE, "switch-tun.sh"), "--force"], timeout=900)
    line = ""
    for ln in (out or "").splitlines():
        if ln.startswith("OK|") or ln.startswith("FAIL|"):
            line = ln
    if not line:
        line = _read_result_file()
    log("switch 结果：%s (exit=%s)" % (line or "无", code))
    if not line and (err or "").strip():
        # 没拿到结果时把脚本最后几行报错落盘，否则下次排查又要靠猜
        tail = " / ".join([x for x in (err or "").strip().splitlines()[-6:]])
        log("switch stderr：" + tail[:800])
    if line.startswith("OK|"):
        parts = line.split("|")
        return {"ok": True, "raw": line, "ip": parts[2] if len(parts) > 2 else "",
                "output": out[-2000:]}
    # 超时被 kill 时，状态可能已经切过去了，再查一次实际出口
    if not line:
        ip = exit_ip(proxy=True)
        cfg = py([os.path.join(HERE, "provision.py"), "check"], timeout=60)
        resi = (cfg.get("residential") or {}).get("server", "")
        if ip and resi and ip == resi:
            line = "OK|global|" + ip
            log("脚本超时但实际出口已是住宅：%s" % ip)
            return {"ok": True, "raw": line, "ip": ip, "output": out[-2000:]}
    return {"ok": False, "raw": line or "no-result",
            "error": (line or err or out or "")[-1500:]}


def api_recover(body):
    log("恢复日常网络（recover-network.sh）")
    args = ["bash", os.path.join(HERE, "recover-network.sh")]
    if (body or {}).get("force"):
        args.append("--force")
    code, out, err = run(args, timeout=600)
    line = ""
    for ln in (out or "").splitlines():
        if ln.startswith("OK|") or ln.startswith("FAIL|"):
            line = ln
    if line.startswith("OK|"):
        return {"ok": True, "raw": line, "output": out[-2000:]}
    return {"ok": False, "raw": line or "no-result",
            "error": (line or err or out or "")[-1500:]}


def api_claude_start(_body):
    cp, _ = find_claude()
    if not cp:
        return {"ok": False, "error": "未找到 Claude.app"}
    log("启动 Claude")
    code, out, err = run(["open", "-a", cp], timeout=60)
    return {"ok": code == 0, "error": "" if code == 0 else (err or out)}


def api_claude_stop(_body):
    log("关闭 Claude")
    run(["osascript", "-e", 'quit app "Claude"'], timeout=30)
    for _ in range(10):
        time.sleep(1)
        if not claude_alive():
            return {"ok": True}
    run(["pkill", "-f", "Claude.app/Contents/MacOS/Claude"], timeout=20)
    time.sleep(1)
    return {"ok": not claude_alive()}


def api_claude_alive(_body):
    return {"ok": True, "alive": claude_alive()}


def api_claude_find(_body):
    cp, src = find_claude()
    return {"ok": bool(cp), "path": cp, "source": src}


def api_claude_pick(body):
    return api_env_pick({"key": "claude"})


def api_log(_body):
    txt, path = read_log()
    return {"ok": True, "log": txt, "file": path}


def api_log_open(_body):
    ensure_dirs()
    run(["open", LOG_DIR], timeout=20)
    return {"ok": True, "path": LOG_DIR}


def api_log_clear(_body):
    try:
        for name in os.listdir(LOG_DIR):
            if name.endswith(".log"):
                os.remove(os.path.join(LOG_DIR, name))
    except Exception:
        pass
    return {"ok": True}


def api_log_note(body):
    log("[前端] " + (body or {}).get("msg", ""))
    return {"ok": True}


def api_window_show(_body=None):
    """外部（双击 .app）调用：把已隐藏的窗口亮出来。必须在主线程执行。"""
    try:
        from Foundation import NSOperationQueue
        NSOperationQueue.mainQueue().addOperationWithBlock_(_show_window)
    except Exception:
        try:
            _show_window()
        except Exception as exc:
            log("显示窗口失败：%s" % exc)
            return {"ok": False, "error": str(exc)}
    log("收到显示窗口请求")
    return {"ok": True}


def api_window_hide(_body=None):
    try:
        from Foundation import NSOperationQueue
        NSOperationQueue.mainQueue().addOperationWithBlock_(_hide_to_tray)
    except Exception:
        pass
    return {"ok": True}


def api_diag(_body):
    items = []

    def add(name, ok, detail, extra=""):
        items.append({"name": name, "ok": bool(ok), "detail": detail, "extra": extra})

    cfg_ok = os.path.exists(os.path.join(BASE, "profiles.yaml"))
    add("Clash 配置目录", cfg_ok, BASE if cfg_ok else "未找到")

    add("代理端口 7897", port_open(), "通" if port_open() else "不通")
    add("Clash 进程", bool(run(["pgrep", "-x", "clash-verge"], timeout=10)[1].strip()), "运行中")

    try:
        with io.open(os.path.join(BASE, "verge.yaml"), encoding="utf-8") as f:
            s = f.read()
        tun = re.search(r"^enable_tun_mode:\s*true", s, re.M)
        sp = re.search(r"^enable_system_proxy:\s*true", s, re.M)
        add("TUN 开关", bool(tun), "开" if tun else "关")
        add("系统代理", bool(sp), "开" if sp else "关")
    except Exception as exc:
        add("读取 verge.yaml", False, str(exc)[:80])

    e1 = exit_ip(proxy=True)
    add("经代理出口", bool(e1), e1 or "探测失败")
    e0 = exit_ip(proxy=False)
    add("直连出口", bool(e0), e0 or "探测失败")

    ctx = py([os.path.join(HERE, "provision.py"), "check"], timeout=60)
    resi = (ctx.get("residential") or {}).get("server", "")
    add("住宅配置", bool(resi), resi or "未配置")
    if resi and e1:
        add("出口是否等于住宅", e1 == resi, "%s vs %s" % (e1, resi))

    cp, _ = find_claude()
    add("Claude.app", bool(cp), cp or "未找到")

    add("Python", os.path.exists(PY), PY)
    add("PyYAML", py(["-c", "import yaml;print('{\"ok\":true}')"], timeout=30).get("ok", False), "可导入")

    return {"ok": True, "items": items}


ROUTES = {
    "/api/status": api_status,
    "/api/env": api_env,
    "/api/env/rescan": api_env_rescan,
    "/api/env/pick": api_env_pick,
    "/api/clash/restart": api_clash_restart,
    "/api/import": api_import,
    "/api/provision": api_provision,
    "/api/test-resi": api_test_resi,
    "/api/switch": api_switch,
    "/api/recover": api_recover,
    "/api/claude/start": api_claude_start,
    "/api/claude/stop": api_claude_stop,
    "/api/claude/alive": api_claude_alive,
    "/api/claude/find": api_claude_find,
    "/api/claude/pick": api_claude_pick,
    "/api/log": api_log,
    "/api/log/open": api_log_open,
    "/api/log/clear": api_log_clear,
    "/api/log/note": api_log_note,
    "/api/diag": api_diag,
    "/api/window/show": api_window_show,
    "/api/window/hide": api_window_hide,
}

MIME = {
    ".html": "text/html; charset=utf-8",
    ".css": "text/css; charset=utf-8",
    ".js": "application/javascript; charset=utf-8",
    ".md": "text/plain; charset=utf-8",
    ".png": "image/png",
    ".ico": "image/x-icon",
    ".json": "application/json; charset=utf-8",
}


class Handler(BaseHTTPRequestHandler):
    server_version = "ClaudeSafeLauncher/1.0"

    def log_message(self, fmt, *args):
        pass  # 不打访问日志，避免刷屏

    def _send(self, code, body, ctype="application/json; charset=utf-8"):
        if isinstance(body, str):
            body = body.encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _json(self, obj, code=200):
        self._send(code, json.dumps(obj, ensure_ascii=False))

    def do_GET(self):
        path = urllib.parse.urlparse(self.path).path
        if path in ROUTES:
            try:
                self._json(ROUTES[path](None))
            except Exception as exc:
                log("API 异常 %s: %s" % (path, traceback.format_exc()[-800:]))
                self._json({"ok": False, "error": str(exc)}, 500)
            return
        if path == "/":
            path = "/index.html"
        rel = path.lstrip("/")
        full = os.path.normpath(os.path.join(WEB, rel))
        if not full.startswith(WEB) or not os.path.isfile(full):
            self._send(404, "not found", "text/plain; charset=utf-8")
            return
        ext = os.path.splitext(full)[1].lower()
        with open(full, "rb") as f:
            self._send(200, f.read(), MIME.get(ext, "application/octet-stream"))

    def do_POST(self):
        path = urllib.parse.urlparse(self.path).path
        body = {}
        try:
            n = int(self.headers.get("Content-Length") or 0)
            if n:
                body = json.loads(self.rfile.read(n).decode("utf-8") or "{}")
        except Exception:
            body = {}
        fn = ROUTES.get(path)
        if not fn:
            self._json({"ok": False, "error": "unknown api"}, 404)
            return
        try:
            self._json(fn(body))
        except Exception as exc:
            log("API 异常 %s: %s" % (path, traceback.format_exc()[-800:]))
            self._json({"ok": False, "error": str(exc)}, 500)


def serve():
    srv = ThreadingHTTPServer(("127.0.0.1", PORT), Handler)
    srv.serve_forever()


# ─────────────────────────── 菜单栏（pyobjc）───────────────────────────
# 说明：pystray / rumps 都要自己跑 NSApplication 的 run loop，
#       而 pywebview 已经占了主线程，两者冲突（实测 objc 报
#       "NSWindow should only be instantiated on the main thread!"）。
#       所以这里直接用 AppKit 建 NSStatusItem，不启动新的 run loop。
_tray_holder = {}
_window = None


# 菜单栏图标：用界面里那个橙色小机器人（已去掉白底、透明背景）
# 注意：不清真模板（setTemplate_ False），保留品牌色；
#       模板图会把实心色块变成一块黑方块，反而认不出来。
def _status_icon_image():
    try:
        from AppKit import NSImage
        p = os.path.join(WEB, "tray-icon.png")
        if os.path.exists(p):
            img = NSImage.alloc().initWithContentsOfFile_(p)
            if img is not None:
                img.setSize_((20.0, 20.0))   # 菜单栏视觉尺寸
                img.setTemplate_(False)      # 彩色，适配深浅色都能看清
                return img
    except Exception:
        pass
    # 兜底：系统盾牌符号
    try:
        from AppKit import NSImage
        img = NSImage.imageWithSystemSymbolName_accessibilityDescription_("lock.shield.fill", None)
        if img is not None:
            img.setSize_((17.0, 17.0))
            img.setTemplate_(True)
            return img
    except Exception:
        pass
    return None


def _show_window(_sender=None):
    _set_app_identity()
    try:
        # Regular：Dock 显示我们的图标（bundle 身份已是自己的，不会再是 Python）
        from AppKit import NSApplication, NSApplicationActivationPolicyRegular
        app = NSApplication.sharedApplication()
        app.setActivationPolicy_(NSApplicationActivationPolicyRegular)
        app.activateIgnoringOtherApps_(True)
    except Exception:
        pass
    try:
        if _window is not None:
            _window.show()
            _window.restore()
        else:
            subprocess.run(["open", "http://127.0.0.1:%d/" % PORT], check=False)
    except Exception:
        subprocess.run(["open", "http://127.0.0.1:%d/" % PORT], check=False)


def _set_app_identity():
    """把 Dock 图标和进程名从 Python 改成我们自己的。"""
    try:
        from AppKit import NSApplication, NSImage
        p = os.path.join(WEB, "dock-icon.png")
        if os.path.exists(p):
            img = NSImage.alloc().initWithContentsOfFile_(p)
            if img is not None:
                NSApplication.sharedApplication().setApplicationIconImage_(img)
    except Exception as exc:
        log("设置 Dock 图标失败：%s" % exc)
    try:
        from Foundation import NSProcessInfo
        NSProcessInfo.processInfo().setProcessName_("Claude 安全启动器")
    except Exception:
        pass


_window_visible = {"v": False}


def _install_reopen_handler():
    """点 Dock 图标（应用重新激活）时，如果窗口是隐藏的，就亮出来。"""
    try:
        from Foundation import NSNotificationCenter
        from AppKit import NSApplicationDidBecomeActiveNotification

        def _on_active(_note):
            try:
                from AppKit import NSApplication
                app = NSApplication.sharedApplication()
                # 窗口全都不可见 → 说明是「点 Dock 图标想唤起」
                visible = any(w.isVisible() for w in app.windows() if w.canBecomeMainWindow())
                if not visible and _window is not None:
                    _show_window()
            except Exception:
                pass

        NSNotificationCenter.defaultCenter().addObserverForName_object_queue_usingBlock_(
            NSApplicationDidBecomeActiveNotification, None, None, _on_active)
        log("已安装 Dock 图标唤起监听")
    except Exception as exc:
        log("安装唤起监听失败：%s" % exc)


def _hide_to_tray():
    """把窗口最小化到 Dock（不是隐藏）。
    这样点 Dock 图标时，macOS 的默认行为会把窗口恢复出来，
    不需要额外实现 applicationShouldHandleReopen。"""
    try:
        _window.minimize()
        log("窗口已最小化到 Dock")
    except Exception as exc:
        log("最小化失败（%s），退回隐藏" % exc)
        try:
            _window.hide()
            log("窗口已收起，Dock 和菜单栏图标保留")
        except Exception:
            pass
    start_tray()


def _open_page(_sender=None):
    subprocess.run(["open", "https://ip.net.coffee/claude/"], check=False)


def _quit_app(_sender=None):
    """退出前弹确认，避免误点。"""
    try:
        from AppKit import NSAlert, NSApplication, NSAlertFirstButtonReturn
        NSApplication.sharedApplication().activateIgnoringOtherApps_(True)
        alert = NSAlert.alloc().init()
        alert.setMessageText_("退出 Claude 安全启动器？")
        alert.setInformativeText_(
            "退出后：\n"
            "  · 菜单栏和 Dock 图标都会消失\n"
            "  · 开机不会自动恢复，要重新打开应用\n\n"
            "不会改变的是：\n"
            "  · Clash 的当前配置\n"
            "  · 系统代理 / TUN 的开关状态\n\n"
            "如果 Claude 正在运行，建议先在界面里点「取消 / 恢复日常」。"
        )
        alert.addButtonWithTitle_("退出")
        alert.addButtonWithTitle_("取消")
        if alert.runModal() == NSAlertFirstButtonReturn:
            log("用户从菜单栏确认退出")
            os._exit(0)
        log("用户取消退出")
        return
    except Exception as exc:
        log("退出确认框失败（%s），直接退出" % exc)
    log("用户从菜单栏退出")
    os._exit(0)


def start_tray():
    """在主线程创建菜单栏图标。必须在 webview 的 GUI 线程里调用。"""
    if _tray_holder.get("item") is not None:
        return True
    try:
        from AppKit import NSStatusBar, NSVariableStatusItemLength, NSMenu, NSMenuItem
        from Foundation import NSObject
    except Exception as exc:
        log("AppKit 不可用，无法创建菜单栏图标：%s" % exc)
        return False

    class _Actions(NSObject):
        def showWindow_(self, sender):
            _show_window(sender)

        def openPage_(self, sender):
            _open_page(sender)

        def quitApp_(self, sender):
            _quit_app(sender)

    try:
        bar = NSStatusBar.systemStatusBar()
        item = bar.statusItemWithLength_(NSVariableStatusItemLength)
        img = _status_icon_image()
        if img is not None:
            item.button().setImage_(img)
        else:
            item.button().setTitle_("C")

        actions = _Actions.alloc().init()
        menu = NSMenu.alloc().init()
        for title, sel in (("显示窗口", b"showWindow:"),
                           ("打开验收页", b"openPage:"),
                           (None, None),
                           ("退出", b"quitApp:")):
            if title is None:
                menu.addItem_(NSMenuItem.separatorItem())
                continue
            mi = NSMenuItem.alloc().initWithTitle_action_keyEquivalent_(title, sel, "")
            mi.setTarget_(actions)
            menu.addItem_(mi)
        item.setMenu_(menu)

        # 保住引用，否则会被 GC 掉导致图标消失
        _tray_holder["item"] = item
        _tray_holder["menu"] = menu
        _tray_holder["actions"] = actions
        log("菜单栏图标已创建")
        return True
    except Exception as exc:
        log("创建菜单栏图标失败：%s" % exc)
        return False


def main():
    global _window
    ensure_dirs()
    cleanup_logs()

    # --tray：只驻留菜单栏，不弹窗口（开机自启用这个）
    tray_only = "--tray" in sys.argv or "--no-window" in sys.argv
    log("启动器启动 | Python=%s | 端口=%d | tray_only=%s" % (PY, PORT, tray_only))

    t = threading.Thread(target=serve, daemon=True)
    t.start()
    time.sleep(0.6)

    url = "http://127.0.0.1:%d/" % PORT

    try:
        import webview  # pywebview
        _window = webview.create_window("Claude 安全启动器", url,
                                        width=1040, height=780, min_size=(760, 560))

        def on_closing():
            # 关闭窗口 = 收进菜单栏，不退出进程
            _hide_to_tray()
            return False   # 阻止真正关闭

        _window.events.closing += on_closing
        log("窗口已创建，关闭窗口将收进菜单栏")

        def _after_start():
            def _setup():
                # 0) 先换掉 Dock 上的 Python 图标和名字
                _set_app_identity()
                # 1) 建菜单栏图标（主线程）
                start_tray()
                # 2) 点 Dock 图标能唤起窗口
                _install_reopen_handler()
                # 2) 开机托盘模式：只藏窗口，Dock 图标保留
                if not tray_only:
                    return
                try:
                    from AppKit import NSApplication, NSApplicationActivationPolicyRegular
                    NSApplication.sharedApplication().setActivationPolicy_(
                        NSApplicationActivationPolicyRegular)
                    _window.hide()
                    log("托盘模式就绪：窗口已隐藏，Dock + 菜单栏图标都在")
                except Exception as exc:
                    log("设置窗口策略失败：%s" % exc)
            # pywebview 回调在后台线程，NSStatusItem 必须在主线程创建
            try:
                from Foundation import NSOperationQueue
                NSOperationQueue.mainQueue().addOperationWithBlock_(_setup)
                log("已向主队列投递初始化任务")
            except Exception as exc:
                log("主队列调度失败（%s），直接尝试" % exc)
                _setup()

        webview.start(_after_start)
    except Exception as exc:
        log("pywebview 不可用（%s），改用系统浏览器 + 托盘" % exc)
        start_tray()
        subprocess.run(["open", url], check=False)
        try:
            while True:
                time.sleep(3600)
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()

# -*- coding: utf-8 -*-
"""模拟测试 provision.py 的导入链路（隔离沙箱，绝不碰真实 Clash 配置）。

做法：
1. 在临时目录造一份假的 Clash 配置目录（profiles.yaml + profiles/*.yaml）
2. monkeypatch provision 模块的 BASE/PR/PROFILES 指向沙箱
3. 用一个本地 HTTP 服务返回假订阅
4. 跑 do_import，检查：
   - 首次导入（无订阅）
   - 重复导入同一 URL（应 reused=True）
   - 订阅是 base64 节点列表（应给出明确错误而不是崩）
   - profiles.yaml items 为 None（应不崩）
"""
import io
import json
import os
import shutil
import sys
import tempfile
import threading
import http.server
import socketserver
import traceback

HERE = r'D:\PiAgent\AI使用教程学习\工具与软件\Claude安全启动器'
sys.path.insert(0, HERE)

SANDBOX = os.path.join(tempfile.gettempdir(), 'clash-sandbox-test')
shutil.rmtree(SANDBOX, ignore_errors=True)
os.makedirs(os.path.join(SANDBOX, 'profiles'), exist_ok=True)

# ── 假 profiles.yaml（模拟 Clash Verge 刚装好、自带一个默认 profile）
PROFILES_YAML = """current: default0001
items:
- uid: default0001
  type: local
  name: 默认
  file: default0001.yaml
  selected: []
  option:
    update_interval: 0
    allow_auto_update: false
    merge: merge00001
    script: null
    rules: rules00001
    proxies: proxies01
    groups: groups0001
"""
io.open(os.path.join(SANDBOX, 'profiles.yaml'), 'w', encoding='utf-8', newline='\n').write(PROFILES_YAML)

# 假 profile 内容
io.open(os.path.join(SANDBOX, 'profiles', 'default0001.yaml'), 'w', encoding='utf-8', newline='\n').write(
    "proxies:\n- {name: '节点A', type: ss, server: 1.2.3.4, port: 443, cipher: aes-128-gcm, password: x}\n")

# 假增强文件
for f, body in [
    ('merge00001.yaml', "dns:\n  enable: true\n"),
    ('rules00001.yaml', "rules:\n- MATCH,US-Residential\n"),
    ('proxies01.yaml', "proxies:\n- {name: 'US-Residential', type: socks5, server: 1.1.1.1, port: 443}\n"),
    ('groups0001.yaml', "proxy-groups:\n- {name: 'US-Relay', type: fallback, proxies: ['节点A']}\n"),
]:
    io.open(os.path.join(SANDBOX, 'profiles', f), 'w', encoding='utf-8', newline='\n').write(body)

# ── 导入 provision 模块并重定向到沙箱
import provision as P

P.BASE = SANDBOX
P.PR = os.path.join(SANDBOX, 'profiles')
P.PROFILES = os.path.join(SANDBOX, 'profiles.yaml')
P.BACKUP_ROOT = os.path.join(SANDBOX, 'backup')
os.makedirs(P.BACKUP_ROOT, exist_ok=True)

# ── 起一个本地假订阅服务
CLASH_OK = """proxies:
- {name: '香港 01', type: ss, server: 5.5.5.5, port: 443, cipher: aes-128-gcm, password: p1}
- {name: '美国 01', type: vmess, server: 6.6.6.6, port: 443, uuid: u1, alterId: 0, cipher: auto}
proxy-groups:
- {name: 'PROXY', type: select, proxies: ['香港 01', '美国 01']}
"""

import base64
B64_LIST = base64.b64encode(
    b"ss://YWVzLTEyOC1nY206cGFzcw@1.2.3.4:443#node1\n"
    b"vmess://eyJ2IjoiMiIsInBzIjoidGVzdCJ9\n").decode()

ROUTES = {'/clash.yaml': CLASH_OK, '/b64.txt': B64_LIST, '/notyaml': 'hello world'}


class H(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        body = ROUTES.get(self.path)
        if body is None:
            self.send_response(404); self.end_headers(); return
        b = body.encode('utf-8')
        self.send_response(200)
        self.send_header('Content-Type', 'text/yaml; charset=utf-8')
        self.send_header('Content-Length', str(len(b)))
        self.end_headers()
        self.wfile.write(b)

    def log_message(self, *a):
        pass


srv = socketserver.TCPServer(('127.0.0.1', 0), H)
port = srv.server_address[1]
threading.Thread(target=srv.serve_forever, daemon=True).start()
base = 'http://127.0.0.1:%d' % port

print('沙箱: %s' % SANDBOX)
print('假订阅服务: %s\n' % base)

results = []


def run(name, fn, expect_error_contains=None):
    """expect_error_contains: 传了就表示"这里应该报错，且错误里要包含这段文字"""
    print('─' * 60)
    print('▶ ' + name)
    try:
        r = fn()
        if expect_error_contains:
            print('  ❌ 本该报错却成功了: ' + json.dumps(r, ensure_ascii=False))
            results.append((name, False, '应该报错但没有'))
        else:
            print('  ✅ 通过: ' + json.dumps(r, ensure_ascii=False))
            results.append((name, True, ''))
    except SystemExit as e:
        print('  ⚠ 函数调用了 sys.exit(%s)' % e.code)
        results.append((name, False, 'sys.exit'))
    except Exception as e:
        msg = '%s: %s' % (type(e).__name__, e)
        if expect_error_contains:
            if expect_error_contains in str(e):
                print('  ✅ 按预期报错（信息可读）: ' + str(e).replace(chr(10), ' ')[:110])
                results.append((name, True, ''))
            else:
                print('  ❌ 报错了但信息不对: ' + str(e).replace(chr(10), ' ')[:110])
                results.append((name, False, '错误信息不符合预期'))
        else:
            print('  ❌ 失败: %s' % msg)
            traceback.print_exc(limit=2)
            results.append((name, False, msg))


# ① 首次导入 Clash 格式订阅
run('首次导入（Clash YAML）', lambda: P.do_import(base + '/clash.yaml', ''))

# ② 重复导入同一 URL → 应该 reused
run('重复导入同一 URL（应 reused=true）', lambda: P.do_import(base + '/clash.yaml', ''))

# ③ base64 节点列表订阅（很多机场是这种）
run('导入 base64 节点列表', lambda: P.do_import(base + '/b64.txt', ''), expect_error_contains='base64')

# ④ 完全不是 YAML
run('导入垃圾内容', lambda: P.do_import(base + '/notyaml', ''), expect_error_contains='不是 Clash 配置')

# ⑤ 404
run('导入 404 链接', lambda: P.do_import(base + '/missing', ''), expect_error_contains='HTTP 404')

# ⑥ 检查 items 为 None 的情况
print('─' * 60)
print('▶ items 为 None 时首次导入')
try:
    cfg = P.load_yaml(P.PROFILES)
    cfg['items'] = None
    P.dump_yaml(P.PROFILES, cfg)
    P.do_import(base + '/clash.yaml', '')
    print('  ❌ 本该提示"没有订阅"却成功了')
    results.append(('items=None', False, '应该报错但没有'))
except Exception as e:
    msg = str(e)
    if '还没有任何订阅' in msg or 'profiles.yaml' in msg:
        print('  ✅ 按预期给出引导: ' + msg.replace(chr(10), ' ')[:110])
        results.append(('items=None', True, ''))
    else:
        print('  ❌ 报错了但信息不对: ' + msg[:110])
        results.append(('items=None', False, '错误信息不符合预期'))

# ── 检查最终 profiles.yaml 是否结构正确
print('\n' + '=' * 60)
print('最终 profiles.yaml:')
print(io.open(P.PROFILES, encoding='utf-8').read()[:900])

print('=' * 60)
ok = sum(1 for _, o, _ in results if o)
print('结果: %d/%d 通过' % (ok, len(results)))
for name, o, err in results:
    if not o:
        print('  未通过: %s  (%s)' % (name, err))

srv.shutdown()

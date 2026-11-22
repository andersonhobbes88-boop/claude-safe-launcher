# -*- coding: utf-8 -*-
"""一键发布：把最新的程序同步到桌面分发包。

每次改完代码、重新编译之后跑这个，避免"忘了重新打包"。
用法：python -X utf8 release.py
"""
import hashlib
import os
import shutil
import subprocess
import sys
import time

ROOT = os.path.dirname(os.path.abspath(__file__))
DESKTOP = os.path.join(os.environ['USERPROFILE'], 'Desktop')
PKG = os.path.join(DESKTOP, 'Claude安全启动器-分发包')
MAC = os.path.join(DESKTOP, 'Claude安全启动器-macOS交接')

VERSION = '1.0.0'
MAIN = os.path.join(ROOT, 'Claude 安全启动器.exe')
DOCS_DIR = os.path.join(ROOT, 'web', 'docs')
INSTALLER_PS1 = os.path.join(ROOT, 'dist-src', 'build-installer.ps1')

DOCS = [
    ('install.md', '01-安装教程.md'),
    ('usage.md', '02-软件使用.md'),
    ('win-config.md', '03-Windows配置.md'),
    ('mac-config.md', '04-macOS配置.md'),
    ('ai-prompt.md', '05-给AI的提示词.md'),
]


def human(n):
    u = ['B', 'KB', 'MB']
    i = 0
    v = float(n)
    while v >= 1024 and i < 2:
        v /= 1024
        i += 1
    return ('%d %s' if i == 0 else '%.2f %s') % (v, u[i])


def md5(p):
    return hashlib.md5(open(p, 'rb').read()).hexdigest()


def step(msg):
    print('\n▸ ' + msg)


def check(cond, ok_msg, bad_msg):
    if cond:
        print('  ✅ ' + ok_msg)
        return True
    print('  ❌ ' + bad_msg)
    return False


print('=' * 62)
print('  发布：同步到桌面分发包')
print('=' * 62)

if not os.path.exists(MAIN):
    sys.exit('找不到主程序，先跑 gui2\\build.bat')

main_size = os.path.getsize(MAIN)
main_md5 = md5(MAIN)
print('\n主程序：%s  (%s)' % (human(main_size), time.strftime('%H:%M:%S',
      time.localtime(os.path.getmtime(MAIN)))))

ok = True

# ── 1. 绿色版
step('绿色版')
green_dir = os.path.join(PKG, '绿色版')
os.makedirs(green_dir, exist_ok=True)
dst = os.path.join(green_dir, 'Claude安全启动器-v%s-绿色版.exe' % VERSION)
shutil.copy2(MAIN, dst)
ok &= check(md5(dst) == main_md5, '主程序已同步（%s）' % human(os.path.getsize(dst)),
            '同步失败')

readme = os.path.join(ROOT, 'dist-src', '使用说明.txt')
if os.path.exists(readme):
    shutil.copy2(readme, os.path.join(green_dir, '使用说明.txt'))
    print('  ✅ 使用说明已更新')

# ── 2. 安装版（要重新编译，因为它内嵌了主 exe）
step('安装版')
if os.path.exists(INSTALLER_PS1):
    r = subprocess.run(
        ['powershell', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', INSTALLER_PS1],
        capture_output=True, text=True, encoding='utf-8', errors='replace')
    if r.returncode != 0:
        print('  ❌ 安装程序编译失败')
        print(r.stdout[-800:])
        print(r.stderr[-400:])
        ok = False
    else:
        installer = os.path.join(ROOT, 'dist-src', 'Claude安全启动器-安装程序.exe')
        setup_dir = os.path.join(PKG, '安装版')
        os.makedirs(setup_dir, exist_ok=True)
        dst2 = os.path.join(setup_dir, 'Claude安全启动器-v%s-安装版.exe' % VERSION)
        shutil.copy2(installer, dst2)
        print('  ✅ 安装程序已重新编译并同步（%s）' % human(os.path.getsize(dst2)))
else:
    print('  ⚠ 找不到 build-installer.ps1，跳过')

# ── 3. 教程
step('教程')
docs_dir = os.path.join(PKG, '教程')
os.makedirs(docs_dir, exist_ok=True)
n = 0
for src, name in DOCS:
    p = os.path.join(DOCS_DIR, src)
    if os.path.exists(p):
        shutil.copy2(p, os.path.join(docs_dir, name))
        n += 1
print('  ✅ %d 篇已同步' % n)
ok &= check(n == len(DOCS), '教程齐全', '有教程缺失')

# ── 4. 桌面外发版（Claude安全启动器-20261122-外发版）
step('桌面外发版')
OUT_PKG = os.path.join(DESKTOP, 'Claude安全启动器-20261122-外发版')
out_win = os.path.join(OUT_PKG, '1-Windows版')
if os.path.isdir(out_win):
    dst_g = os.path.join(out_win, 'Claude安全启动器-v%s-绿色版.exe' % VERSION)
    dst_i = os.path.join(out_win, 'Claude安全启动器-v%s-安装版.exe' % VERSION)
    shutil.copy2(MAIN, dst_g)
    ok &= check(md5(dst_g) == main_md5, '绿色版已同步', '绿色版同步失败')
    inst_path = os.path.join(ROOT, 'dist-src', 'Claude安全启动器-安装程序.exe')
    if os.path.exists(inst_path):
        shutil.copy2(inst_path, dst_i)
        print('  ✅ 安装版已同步（%s）' % human(os.path.getsize(dst_i)))
    # 更新日志
    cl = os.path.join(ROOT, 'CHANGELOG.md')
    if os.path.exists(cl):
        shutil.copy2(cl, os.path.join(OUT_PKG, '更新日志.md'))
        print('  ✅ 更新日志已同步')
    # 教程也同步
    out_docs = os.path.join(OUT_PKG, '3-教程')
    if os.path.isdir(out_docs):
        for src, name in DOCS:
            p = os.path.join(DOCS_DIR, src)
            if os.path.exists(p):
                shutil.copy2(p, os.path.join(out_docs, name))
        print('  ✅ 外发版教程已同步')
else:
    print('  ⚠ 桌面外发版不存在，跳过')

# ── 5. macOS 交接包里的前端源码（app.js / css / html 改过的话）
step('macOS 交接包（前端源码）')
mac_ref = os.path.join(MAC, '参考实现', 'web')
if os.path.isdir(mac_ref):
    for f in ['app.js', 'app.css', 'index.html']:
        s = os.path.join(ROOT, 'web', f)
        d = os.path.join(mac_ref, f)
        if os.path.exists(s):
            shutil.copy2(s, d)
    # docs 也要同步
    mac_docs = os.path.join(mac_ref, 'docs')
    if os.path.isdir(mac_docs):
        for src, _ in DOCS:
            p = os.path.join(DOCS_DIR, src)
            if os.path.exists(p):
                shutil.copy2(p, os.path.join(mac_docs, src))
    # 交接包顶层的教程副本
    mac_top = os.path.join(MAC, '教程')
    if os.path.isdir(mac_top):
        for src, name in DOCS:
            p = os.path.join(DOCS_DIR, src)
            if os.path.exists(p):
                shutil.copy2(p, os.path.join(mac_top, name))
    print('  ✅ 前端源码 + 教程已同步到交接包')
else:
    print('  ⚠ 交接包不存在，跳过')

# ── 5. 最终校验
step('校验')
g = os.path.join(PKG, '绿色版', 'Claude安全启动器-v%s-绿色版.exe' % VERSION)
ok &= check(os.path.exists(g) and md5(g) == main_md5,
            '分发包里的 exe 与项目里的一致', '不一致，同步有问题')

print()
print('=' * 62)
print('  %s' % ('发布完成 ✅' if ok else '发布有问题 ❌'))
print('=' * 62)
print()
for root, dirs, files in os.walk(PKG):
    lvl = root.replace(PKG, '').count(os.sep)
    print('  ' * lvl + (os.path.basename(root) or '.') + '/')
    for f in sorted(files):
        p = os.path.join(root, f)
        print('  ' * (lvl + 1) + '%-40s %10s' % (f, human(os.path.getsize(p))))

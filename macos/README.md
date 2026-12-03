# Claude 安全启动器 · macOS 版

点一下「开始」→ 自动切全局住宅 IP → 启动 Claude → 关掉 Claude 后自动恢复日常网络。

前端和 Windows 版完全一致（同一套 HTML/CSS/JS），后端换成了 Python + bash。

---

## 一、怎么启动

双击 **`启动.command`**。

第一次打开可能被 Gatekeeper 拦，右键 → 打开 → 仍要打开。

如果双击没反应，先给执行权限：

```bash
chmod +x 启动.command
xattr -dr com.apple.quarantine 启动.command
```

启动后会开一个窗口（pywebview）；如果 pywebview 出问题，会自动退回系统浏览器打开 `http://127.0.0.1:38191/`。

---

## 二、目录里都是什么

```
Claude安全启动器-macOS/
├── 启动.command              ← 双击这个
├── app.py                    ← 主程序（HTTP 服务 + 20 个 API）
├── provision.py              ← 写 Clash 配置（节点 / 组 / DNS）
├── set-rules.py              ← 切换规则模式：domain / global / off
├── merge-verify.py           ← 离线合并配置做校验
├── switch-tun.sh             ← 切全局住宅
├── recover-network.sh        ← 恢复日常
├── web/                      ← 前端（macOS 版）
└── README.md                 ← 本文
```

仓库里**不带 `.venv`**。要跑的话先建环境：

```bash
cd macos
python3 -m venv .venv
.venv/bin/pip install pyyaml pywebview pillow
./启动.command
```

---

## 三、三个页签怎么用

### 运行

```
点「开始」
  → 切全局住宅（TUN 开，网络短暂中断 15~40 秒）
  → 校验出口 IP 是否等于住宅 IP
  → 弹窗问「现在打开 Claude 吗」
  → 确认后启动 Claude
  → 后台每 2 秒检测 Claude 进程
  → 你关掉 Claude → 自动恢复日常网络
```

「取消」会先尝试关闭 Claude，关不掉就**中止恢复**，网络继续停在住宅出口。这是故意的——宁可停在住宅，也不让 Claude 用机场 IP 发请求。

### 配置

四件事，顺序不能乱：

1. **导入机场订阅**（第一跳）
2. **填住宅代理**（IP / 端口 / 账号 / 密码）
3. **点「测试连通性」**，显示出口等于住宅 IP 才算通
4. **点「生成并写入 Clash 配置」**

> 「测试连通性」失败很常见：住宅代理不接受直连，必须经第一跳机场。
> 机场节点当时不可用就会失败——换个时间或换个节点再测。

### 日志

所有操作、脚本输出、自检结果都在这里。出问题先看这个。

路径：`~/Library/Logs/ClaudeSafeLauncher/launcher-YYYY-MM-DD.log`

---

## 四、两个模式的差别

| | 日常（domain） | 全局（global） |
|---|---|---|
| TUN | 关 | 开 |
| 系统代理 | 开（127.0.0.1:7897） | 关 |
| 规则 | 只有 `claude.ai` / `claude.com` / `anthropic.com` 走住宅，其余走机场分流 | 全部走住宅 |
| 国内网站 | 正常 | 变慢或打不开（预期） |
| 用途 | 平时上网 | 用 Claude 时 |

切换由脚本自动完成，不用手动改配置。

---

## 五、macOS 特有的三个坑（都已处理）

### 1. `nameserver` 必须做国内外分流

Windows 版文档写的是「DoH 都走代理」，在 Mac 上会导致：

```
百度域名在美国节点解析 → 拿到海外 IP → 规则判定 DIRECT → 连海外 IP → 超时 000
```

正确写法：

```yaml
nameserver:          # 国内 DoH，直连可达 → 国内域名拿真实 IP
  - https://doh.pub/dns-query
  - https://dns.alidns.com/dns-query
fallback:            # 海外 DoH，走代理 → 国外域名
  - https://dns.cloudflare.com/dns-query#US-Relay
  - https://dns.google/dns-query#US-Relay
fallback-filter:
  geoip: true
  geoip-code: CN
```

`provision.py` 里已经固定成这个写法。

### 2. `tun.stack` 必须是 gvisor

Clash Verge 有时会把它写成 `mips` 这种非法值，表现是「核心进程活着但端口不监听」。

`switch-tun.sh` 每次会检查并修正，**只改 stack 这一个字段**，其余 tun 字段不动。

### 3. `strict-route` 必须是 false

设成 `true` 会挡住 mihomo 自己的出站，表现为「TUN 网卡建起来了但所有连接超时」。脚本不会碰这个字段。

---

## 六、出问题怎么查

### 启动器打不开

```bash
# 看端口有没有起来
lsof -nP -iTCP:38191 -sTCP:LISTEN

# 手动跑，看报错
.venv/bin/python app.py
```

### 切换后网络不通

```bash
# 看脚本输出
bash switch-tun.sh --force

# 手动恢复
bash recover-network.sh
```

脚本失败时会**自动恢复日常网络**再退出，不会把你卡在半路。

### 代理能翻墙但国内站点打不开

就是上面第 1 条那个坑。检查运行时的 DNS：

```bash
python3 -c "
import yaml, os
p = os.path.expanduser('~/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev/clash-verge.yaml')
d = yaml.safe_load(open(p))
print(d.get('dns', {}).get('nameserver'))
print(d.get('dns', {}).get('fallback'))
"
```

`nameserver` 应该是国内 DoH，`fallback` 应该是带 `#US-Relay` 的海外 DoH。

### 想彻底恢复原状

备份都在 `~/.claude-launcher-backup/` 下，每次写入配置前自动建的。

---

## 七、和 Windows 版的差异

| 项 | Windows | macOS |
|---|---|---|
| 界面 | WinForms + WebView2 | pywebview（或系统浏览器） |
| HTTP 服务 | HttpListener | Python `http.server` |
| 配置目录 | `%APPDATA%\...` | `~/Library/Application Support/...` |
| 日志 | `%LOCALAPPDATA%\...` | `~/Library/Logs/ClaudeSafeLauncher/` |
| 备份 | `~\.guardian\` | `~/.claude-launcher-backup/` |
| 脚本 | PowerShell | bash |
| DNS | DoH 全走代理 | **国内外分流**（见第五节） |

接口名、返回结构、前端代码完全一致，两边可以共用。

---

## 八、安全说明

- 住宅账号密码只存在 Clash 自己的配置文件里，启动器不另外存
- 配置里已经有真实凭据，**这个文件夹不要外发**
- 脚本没加 `--force` 时会拒绝执行切换（防止误触）
- 所有写入前都会自动备份到 `~/.claude-launcher-backup/`

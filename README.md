# Claude 安全启动器

> 一键把整台电脑的网络临时切到海外住宅 IP，启动 Claude Desktop，用完自动切回日常网络。

**解决的问题**：Claude 从机场共享 IP 发请求容易被风控。这个工具让它的请求走干净的住宅 IP，
但不用每次手动折腾 Clash 配置。

Windows 和 macOS 两个版本，功能一致。

---

## ⬇️ 直接下载（不想自己编译的看这里）

| 平台 | 文件 | 说明 |
|---|---|---|
| **Windows 免安装** | [ClaudeSafeLauncher-v1.0.0-win64-portable.exe](https://github.com/andersonhobbes88-boop/claude-safe-launcher/releases/download/v1.0.0/ClaudeSafeLauncher-v1.0.0-win64-portable.exe) | 双击即用，不需要管理员权限，不写注册表，放 U 盘也能跑 |
| **Windows 安装版** | [ClaudeSafeLauncher-v1.0.0-win64-setup.exe](https://github.com/andersonhobbes88-boop/claude-safe-launcher/releases/download/v1.0.0/ClaudeSafeLauncher-v1.0.0-win64-setup.exe) | 会装到 `%LOCALAPPDATA%\Programs\ClaudeSafeLauncher` 并建桌面快捷方式 |
| **macOS（M 系列）** | [ClaudeSafeLauncher-v1.0.1-macOS-arm64.dmg](https://github.com/andersonhobbes88-boop/claude-safe-launcher/releases/download/v1.0.1/ClaudeSafeLauncher-v1.0.1-macOS-arm64.dmg) | 挂载后把 App 拖进 Applications（或双击「首次安装.command」） |

> 📦 [**查看所有版本 / Release 页面**](https://github.com/andersonhobbes88-boop/claude-safe-launcher/releases)

**首次运行被拦怎么办**：

- **Windows**：SmartScreen 提示「未知发布者」→ 点「更多信息」→「仍要运行」；
  或右键 exe → 属性 → 底部勾「解除锁定」→ 确定
- **macOS**：Gatekeeper 拦截 → **右键点 App → 打开 → 仍要打开**

---

## 它做什么

```
点「开始」
  ↓ 切全局住宅模式（重启 Clash，网络短暂中断）
  ↓ 校验出口 IP 确实是住宅
  ↓ 等你确认
  ↓ 启动 Claude Desktop
  ↓ 监控（关掉 Claude 会自动恢复）
关掉 Claude
  ↓ 自动恢复日常网络
  ↓ 五步全绿，「已完成 · 已恢复日常状态」
```

**安全策略**：恢复日常网络前必须先关 Claude；关不掉就**中止恢复**，网络继续停在住宅出口。
宁可让你手动处理，也不让 Claude 用机场 IP 发请求。

---

## 界面

![主界面](docs/screenshots/main-redacted.png)

> 截图中的订阅节点、住宅地址、出口 IP 已隐去。

四个页签：

| 页签 | 干什么 |
|---|---|
| **运行** | 每天用这个。五步进度 + 开始/取消 |
| **配置** | 运行环境检查、机场订阅、住宅代理、DNS |
| **教程** | 内置 5 篇文档（给 AI 的提示词 / 安装 / 使用 / Windows 配置 / macOS 配置） |
| **日志** | 全部操作 + 脚本逐行输出 + 通信自检 |

---

## 用之前要装什么

两个平台都要：

| 依赖 | 说明 |
|---|---|
| **Clash Verge Rev** | 代理客户端。Windows 装「服务模式」；macOS 装「增强模式」 |
| **Python 3.9+**（macOS 3.12） | 生成 Clash 配置（YAML 处理） |
| **Claude Desktop** | 目标应用 |
| **住宅 IP** | 自己买，服务商给 IP / 端口 / 账号 / 密码 |

Windows 额外需要 **WebView2 Runtime**（Win11 自带，Win10 可能需单独装）。
macOS 额外需要 `pywebview`（`pip3 install --user pywebview`，不装则退回浏览器模式）。

---

## 安装

### Windows

下载 `Claude安全启动器-v1.0.0-绿色版.exe`，双击运行。不需要管理员权限，不写注册表。

或者用 `Claude安全启动器-v1.0.0-安装版.exe`，会装到 `%LOCALAPPDATA%\Programs\ClaudeSafeLauncher` 并建桌面快捷方式。

**首次运行被 SmartScreen 拦**：右键 → 属性 → 底部勾「解除锁定」→ 确定；或「更多信息 → 仍要运行」。

### macOS

下载 `ClaudeSafeLauncher-v1.0.1-macOS-arm64.dmg`，挂载后把 App 拖进 Applications
（或双击镜像里的「首次安装.command」，它会先检查 Python 3.12 / Clash / Claude Desktop）。

**首次打开被 Gatekeeper 拦**：右键 → 打开 → 仍要打开。

**仅支持 Apple Silicon（M 系列）**，Intel Mac 不支持。

---

## 第一次怎么配

1. 打开软件，切到「配置」页
2. 看最上面的「运行环境」——软件会自动找 Python / Clash Verge / Claude Desktop，
   找到的打绿点，缺的标红，有「去下载」和「手动指定」
3. 填「机场订阅」→ 点「导入」（会自动重启 Clash）
4. 填「住宅代理」四项 → 点「测试连通性」确认能通
5. 点「生成并写入 Clash 配置」
6. 回「运行」页点「开始」试一次

---

## 从源码构建

### Windows

```bat
cd gui2
build.bat
```

需要 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（Windows 自带）。
输出 `Claude 安全启动器.exe`，全部资源已内嵌。

编译安装程序：

```powershell
powershell -File dist-src\build-installer.ps1
```

### macOS

```bash
cd macos
pip3 install --user pywebview pyyaml
python3 app.py
```

macOS 版源码全部在 `macos/` 目录：

- `app.py` 主程序，`switch-tun.sh` / `recover-network.sh` 对应 Windows 的 `.ps1`
- `provision.py`、`set-rules.py`、`merge-verify.py`、`web/` 是 macOS 专用副本
  （路径写的是 `~/Library/Application Support/...`，和根目录的 Windows 版不通用）
- 直接双击 `macos/启动.command` 也能跑（需要先建 `.venv` 或全局装依赖）

> 两个平台的 `web/` 已经分叉：根目录那份是 Windows 版，`macos/web/` 这份是 macOS 版。
> 改前端时注意两边都要同步。

---

## 目录结构

```
├── gui2/Launcher.cs          主程序（C# WinForms + WebView2 + HttpListener）
├── web/                      前端 + 5 篇内置教程（Windows 版）
│   ├── index.html
│   ├── app.css
│   ├── app.js
│   └── docs/
├── macos/                    macOS 版源码（Python + bash，平台文件独立一份）
│   ├── app.py                主程序（HTTP 服务 + API）
│   ├── switch-tun.sh         切全局住宅（替代 switch-tun.ps1）
│   ├── recover-network.sh    恢复日常（替代 recover-network.ps1）
│   ├── provision.py / set-rules.py / merge-verify.py
│   ├── web/                  前端（macOS 版，与根目录那份已分叉）
│   └── 启动.command
├── provision.py              生成 Clash 配置（订阅 / 住宅节点 / DNS）
├── set-rules.py              切规则 + 切 DNS（domain / global / off）
├── merge-verify.py           离线验证 Clash 配置
├── switch-tun.ps1            切全局住宅（PowerShell）
├── recover-network.ps1       恢复日常（PowerShell）
├── dist-src/Installer.cs     安装程序源码
├── release.py                一键发布到分发包
├── CHANGELOG.md              更新日志
```

---

## 关键设计（改代码前必读）

### 1. DNS 分三层，别搞混

| 层 | 用什么 | 作用 |
|---|---|---|
| `default-nameserver` / `proxy-server-nameserver` | `8.8.8.8, 1.1.1.1`（纯 IP） | 解析机场节点域名 |
| `nameserver` | 日常：国内 DoH + 海外 DoH 走机场<br>全局：全部 8.8.8.8 的 DoH 走机场 | 解析普通域名 |
| `nameserver-policy` | 只在日常模式有 | 国内外分流 |

**踩过的坑**：
- 只配 cloudflare/google 的 DoH 且不走代理 → 这两个在国内被墙 → 每次解析等 5 秒 → **所有网站慢 5 秒**
- 8.8.8.8 纯 UDP 直连 → 被污染 → `www.google.com` 解析出假 IP
- `DIRECT` 只是"流量不走代理"，Clash 仍要自己解析域名 → 解析慢全家慢

### 2. `config.yaml` 的 tun 段一个字节都不能改

```
device: Mihomo / mtu: 1500 / stack: gvisor / strict-route: false
```

`strict-route: true` 会用 WFP 挡住 mihomo 自己的出站，表现为「网卡建起来了但所有连接超时」。

### 3. 住宅节点必须有 `dialer-proxy`

```yaml
- name: US-Residential
  type: socks5
  server: <住宅IP>
  port: 443
  username: <账号>
  password: <密码>
  udp: false
  dialer-proxy: US-Relay      # ← 缺这行住宅服务商直接拒绝
```

住宅代理只认白名单 IP，必须经机场的美国节点中转。

### 4. 状态显示必须查实际运行

不能只读 `verge.yaml` 的 `enable_tun_mode`——Clash 进程挂了配置还是 true，界面会骗人。
必须查：Clash 进程 + 端口 7897 + TUN 网卡，三者都成立才算生效。

### 5. IPv6 要关

家居宽带的 IPv6 是直连的，代理只管 IPv4。Clash 一旦挂掉，浏览器会优先走 IPv6，
出口变成真实家宽地址。切全局时关网卡 IPv6（需管理员权限，失败要警告）。

---

## 隐私

- 程序**不联网上传任何数据**
- 住宅账号密码存在你自己电脑上（Clash 配置文件里）
- 日志在本机：Windows `%LOCALAPPDATA%\ClaudeSafeLauncher\logs\`，macOS `~/Library/Logs/ClaudeSafeLauncher/`
- 日志里住宅 IP 是明文，转发日志前先看一眼
- Windows 版不写注册表（除了「开机自启」一项，托盘菜单能关）
- 分发版**不含任何人的配置**

---

## 已知限制

**Windows**
- 需要 Python 3.9+ 在 PATH 里
- 关网卡 IPv6 需要管理员权限；非管理员启动时给警告
- 无代码签名，首次运行会被 SmartScreen 拦

**macOS**
- 仅 Apple Silicon
- 需要 Python 3.12
- 无代码签名，首次打开要右键 → 打开

---

## 关于这个项目

**本软件由 AI 辅助开发**（Pi / Claude 协作完成），**开发者本人没有编程经验**。

所以有几件事想先说清楚：

| 你可能会遇到的 | 说明 |
|---|---|
| 代码风格不统一 | 是 AI 分段写的，没有严格的重构 |
| 结构不是最优 | 能跑通是第一目标，不是最优雅 |
| 某些边界情况没覆盖 | 只测了我自己那台机器和常见场景 |
| 文档里可能有啰嗦的地方 | 都是踩坑记录，宁多勿少 |

**遇到问题**：

- 欢迎提 [Issue](https://github.com/andersonhobbes88-boop/claude-safe-launcher/issues)，
  但**不保证及时回复**（我不是专业维护者）
- **更推荐你自己改** —— GPL v3 允许你自由修改、分发、商用，但衍生作品也要同样开源

**用之前请按自己的实际情况调整**：

- DNS 服务器（默认 8.8.8.8 / 1.1.1.1，你可以换）
- 机场组名（代码里是动态探测的，但规则可能要调）
- 住宅节点配置（IP / 端口 / 账号，这些必须填你自己的）
- 端口号（默认 38191，冲突了可以改）

**使用风险自负**：

这个工具会改你电脑的网络设置——切 TUN、改系统代理、重启 Clash、关网卡 IPv6。
虽然做了回滚和多重防护（关不掉 Claude 就中止恢复、配置改动前先备份、离线验证），
但**不保证在所有环境下都安全**。

重要场合请：**先备份 Clash 配置** → **在能随时断网重连的环境下试** → 确认没问题再日常用。

---

## 许可证

**GNU General Public License v3.0**

Copyright (C) 2026 Claude Safe Launcher contributors

- ✅ 可自由使用、修改、分发、商用
- ⚠️ 衍生作品必须同样以 GPL v3 开源
- ❌ 不可改成闭源产品

完整条款见 [LICENSE](LICENSE)。

---

## 相关文档

- [CHANGELOG.md](CHANGELOG.md) — 更新日志
- `web/docs/` — 5 篇内置教程

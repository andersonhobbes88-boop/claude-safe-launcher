# Claude 安全启动器 v1.0.0

> 一键把整台电脑的网络临时切到海外住宅 IP，启动 Claude Desktop，用完自动切回。

---

## 为什么做这个

Claude 如果从机场的共享 IP 发请求，容易被风控。住宅 IP 是干净的。

但「用住宅 IP」这件事手动做很麻烦：

```
打开 Clash → 切全局 → 等 TUN 起来 → 确认出口 IP → 打开 Claude
→ 用完 → 关 Claude → 切回日常 → 关 TUN → 开系统代理
```

任何一步忘了都有风险。尤其是**忘了关 Claude 就切回日常**——它后续的请求会走机场 IP，正好是我们要避免的。

所以做了这个：**点一下，剩下的它管**。

---

## 它怎么工作

```
点「开始」
  ↓ 切全局住宅（重启 Clash，网络短暂中断）
  ↓ 校验出口 IP 确实是住宅（不是机场）
  ↓ 弹窗等你确认
  ↓ 启动 Claude Desktop
  ↓ 后台监控（每 2 秒查一次进程）
关掉 Claude
  ↓ 自动恢复日常网络
  ↓ 五步全绿，「已完成 · 已恢复日常状态」
  ↓ 2.5 秒后自动归零，可以再跑一轮
```

**安全策略**：恢复日常前必须先关 Claude；**关不掉就中止恢复**，网络继续停在住宅出口。
宁可让你手动处理，也不让 Claude 用机场 IP 发请求。

---

## 三个模式

| 模式 | 规则 | DNS | 什么时候用 |
|---|---|---|---|
| **日常** | 只有 Claude 系域名走住宅，其余按 GEOIP 分流 | 国内外分流（国内 DoH 快） | 平时 |
| **全局** | `MATCH,US-Residential` 全部走住宅 | 统一 8.8.8.8 的 DoH 走机场 | 启动器切过去 |
| 关闭 | 清空自定义规则 | 同日常 | 完全不用住宅时 |

---

## 关键设计（踩坑换来的）

### DNS 分三层，混了就出事

```
① default-nameserver / proxy-server-nameserver
   8.8.8.8, 1.1.1.1（纯 IP）
   → 解析机场节点域名。必须是纯 IP，不能写 DoH（否则死循环）

② nameserver
   日常：阿里/腾讯 DoH + 海外 DoH 走机场
   全局：全部 8.8.8.8 的 DoH 走机场
   → 解析普通域名

③ nameserver-policy
   只在日常模式有：geosite:cn 用国内 DNS
   → 按域名分流
```

**踩过的三个坑**：

| 坑 | 后果 |
|---|---|
| 只配 cloudflare/google 的 DoH 且不走代理 | 这两个在国内被墙 → 每次解析等 5 秒 → **所有网站慢 5 秒** |
| 8.8.8.8 纯 UDP 直连 | 被污染 → `www.google.com` 解析出 `174.132.167.252`（假 IP） |
| `DIRECT` 以为就不解析了 | Clash 仍要解析域名才能连 → 解析慢全家慢 |

**实测**：飞书 `men8aijj61.feishu.cn`
```
统一 DNS（8.8.8.8 走机场）   1~3 秒（波动）
分流 DNS（国内域名用阿里）    0.099 秒
```

### `GEOIP,CN` 认不出海外 CDN

订阅自带的 `GEOIP,CN,DIRECT` 按 **IP** 判断。
字节系大量域名（`byteimg` / `bytescm` / `toutiao` / `feishu`）解析到**海外 CDN 的 IP**，
规则认不出来 → 落到 `MATCH` 走机场 → 打开很慢。

**修法**：加 `GEOSITE,cn,DIRECT`（按**域名**分类，110,177 条）+ 16 条域名补漏。

### `config.yaml` 的 tun 段一个字节都不能改

```
device: Mihomo / mtu: 1500 / stack: gvisor / strict-route: false
```

`strict-route: true` 会用 WFP 挡住 mihomo 自己的出站 →
表现为「网卡建起来了但所有连接超时」，极难排查。

### 住宅节点必须有 `dialer-proxy`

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

住宅代理只认白名单 IP，必须经机场的美国节点中转（叫「第一跳」）。

### 状态显示必须查实际运行

不能只读 `verge.yaml` 的 `enable_tun_mode`——Clash 进程挂了配置还是 `true`，界面会骗人。

必须查**四个条件**都成立才算 TUN 生效：

```
配置想开 + Clash 进程在 + 端口 7897 通 + TUN 网卡 Up
```

界面三种状态：

```
● 全局 / TUN              （橙点）
● 日常 / 系统代理          （绿点）
● Clash 未运行            （红点）
```

出口是 IPv6 时会标「IPv6 直连，未走代理」——那是没走代理的裸连接。

### IPv6 要关

家居宽带的 IPv6 是直连的，代理只管 IPv4。Clash 一旦挂掉，浏览器会优先走 IPv6，
出口变成真实家宽地址。

切全局时尝试关网卡 IPv6（`Disable-NetAdapterBinding`），**需要管理员权限**。
非管理员启动时给警告 + 检测公网 IPv6 地址，不静默跳过。

---

## 两个平台

| | Windows | macOS |
|---|---|---|
| 界面外壳 | C# WinForms + WebView2 | Python + pywebview |
| 前端 | **同一份 web/** | 同左 |
| 配置生成 | `provision.py` | 同一个 |
| 网络切换 | PowerShell | bash |
| 分发 | 单文件 exe（绿色版 + 安装版） | DMG |
| 要求 | Python 3.9+ / WebView2 | Python 3.12 / 仅 Apple Silicon |

**Python 部分三个脚本完全通用**，只改路径常量。前端一份都不用改。

---

## 安装

### Windows

下载 `Claude安全启动器-v1.0.0-绿色版.exe`，双击运行。
不需要管理员权限，不写注册表，放 U 盘也能跑。

或用 `Claude安全启动器-v1.0.0-安装版.exe`，会装到 `%LOCALAPPDATA%\Programs\ClaudeSafeLauncher`。

**SmartScreen 拦了怎么办**：右键 → 属性 → 底部勾「解除锁定」→ 确定；或「更多信息 → 仍要运行」。

### macOS

下载 `Claude安全启动器-1.0.0.dmg`，挂载后把 App 拖进 Applications。
首次打开被 Gatekeeper 拦：**右键 → 打开 → 仍要打开**。

---

## 用之前要装什么

| 依赖 | Windows | macOS |
|---|---|---|
| Clash Verge Rev | 装「服务模式」 | 装「增强模式 / helper」 |
| Python | 3.9+，勾「Add python.exe to PATH」 | 3.12 |
| Claude Desktop | ✓ | Claude.app |
| 住宅 IP | 自己买 | 同左 |
| WebView2 Runtime | Win11 自带 | — |

---

## 第一次怎么配

1. 打开软件 → 「配置」页
2. 看「运行环境」——自动找 Python / Clash Verge / Claude，
   找到的打绿点，缺的标红（有「去下载」和「手动指定」）
3. 填「机场订阅」→ 点「导入」（会自动重启 Clash）
4. 填「住宅代理」四项 → 点「测试连通性」
5. 点「生成并写入 Clash 配置」
6. 回「运行」页点「开始」试一次

---

## 隐私

- 程序**不联网上传任何数据**
- 住宅账号密码存在你自己电脑上（Clash 配置文件里）
- 日志在本机，**住宅 IP 是明文**，转发日志前先看一眼
- Windows 版不写注册表（除了「开机自启」一项，托盘菜单能关）
- **分发版不含任何人的配置**

---

## 已知限制

**Windows**
- 需要 Python 3.9+ 在 PATH 里
- 关网卡 IPv6 需要管理员权限
- 无代码签名，首次运行会被 SmartScreen 拦

**macOS**
- 仅 Apple Silicon（M 系列），Intel Mac 不支持
- 需要 Python 3.12（没内嵌运行时）
- 无代码签名，首次打开要右键 → 打开

---

## 源码结构

```
├── gui2/Launcher.cs          主程序（C#，约 2100 行）
├── web/                      前端 + 5 篇内置教程
├── provision.py              生成 Clash 配置
├── set-rules.py              切规则 + 切 DNS（按模式自动换）
├── merge-verify.py           离线验证
├── switch-tun.ps1            切全局住宅
├── recover-network.ps1       恢复日常
├── dist-src/Installer.cs     安装程序
├── release.py                一键发布
├── CHANGELOG.md              更新日志
└── UI开发规范.md              UI 踩坑清单
```

**内置 5 篇教程**（软件里「教程」页签）：
给 AI 的提示词 / 安装 / 软件使用 / Windows 配置 / macOS 配置

其中「**给 AI 的提示词**」比较特别——复制给任何 AI（Claude / ChatGPT / Codex / DeepSeek），
它就能帮你配这个软件、判断故障。把架构、硬约束、排障顺序、故障对照表都写进去了。

---

## 许可证

MIT（v1.0.0 当时的选择；2026-12-03 起改为 GPL v3，见仓库 LICENSE）

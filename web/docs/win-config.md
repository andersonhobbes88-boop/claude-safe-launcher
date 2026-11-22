# Claude 使用环境配置教程（Windows + Clash Verge）

> 面向：想在自己的 Windows 上为 Claude / ChatGPT 配一套「稳定、干净、不泄漏」网络环境的人，以及**被派来指导别人配置的 AI 助手**。
>
> 本文所有 IP、账号、密钥、机场组名均已替换为占位符（`<住宅IP>`、`<用户名>`、`<密码>`、`<机场组名>`）。实际配置时替换成你自己的。
>
> **配套文档**：macOS 版见 `Claude使用环境配置教程-MacOs通用版.md`。两份是同一套逻辑，只换操作方式。

---

## 0. 这份文档怎么用

- **人**：按第 4 章一步步做，第 5 章验收，第 6 章排错。
- **AI 助手**：读第 3 章（原理）和第 9 章（提示词模板），按第 4 章顺序执行；**执行前必须先看第 6 章**，每一条都是真机踩出来的。
- **重要**：本文标注了三类结论——
  - **【硬约束】** 踩坑换来的，不照做必出问题
  - **【已实测】** 本机（Windows 11 + Clash Verge Rev 2.5.10）验证过
  - **【候选】** 有多种做法，看情况挑

### 与 macOS 版的关键差异（先看这个）

| 项 | macOS | Windows |
|---|---|---|
| 配置目录 | `~/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev/` | `%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\` |
| TUN 权限 | 安装「服务模式」 | 安装 Clash Verge 服务（管理员一次），首次开 TUN 弹 UAC |
| 关闭 IPv6 | `networksetup -setv6off` | `Disable-NetAdapterBinding -ComponentID ms_tcpip6` |
| 查端口 | `nc -z` | `Test-NetConnection` |
| 查 DNS | `dscacheutil -q host` | `Resolve-DnsName` |
| 脚本语言 | bash | PowerShell |
| 杀进程 | `pkill -9 clash-verge` | `Stop-Process clash-verge, verge-mihomo`（**两个都要杀**，见 6.1） |
| 防火墙 | PF | Windows Defender（**本方案不需要**） |

**完全相同的部分**：住宅节点参数、`dialer-proxy` 链式思路、规则内容、DNS 结构、验证标准。

---

## 1. 目标与最终效果

配好之后，访问检测页 https://ip.net.coffee/claude/ 应该看到：

| 检测项 | 期望结果 |
|---|---|
| 中国出口 IPv4 | 与 Claude 出口 IP **完全一致**（都是住宅 IP） |
| Cloudflare 出口 IP | 同上 |
| Claude AI 出口 IP | 同上 |
| DNS 泄露检测 | **未检测到泄露** |
| WebRTC UDP 泄露 | **未检测到泄露** |
| 系统 IPv6 | 所有网卡已禁用，`curl -6` 不可达 |
| IP 属性 | 住宅 IP 最佳，机房 IP（Hosting）次之 |

**核心原则**：所有出网流量（TCP / UDP / DNS）走同一条链路、同一个出口 IP。任何一项不一致，都构成「可关联特征」。

---

## 2. 前置准备

### 2.1 购买住宅 IP

**为什么用住宅 IP**：机房 IP（AWS / GCP / 阿里云 ASN）在 Claude、ChatGPT 风控里天然低分，容易触发验证或功能限制。住宅 IP 的 ASN 属于宽带运营商，可信度更高。

需要拿到四项：`server`（IP）、`port`、`username`、`password`。

### 2.2 软件与版本

| 软件 | 版本要求 | 检查方法 |
|---|---|---|
| Clash Verge Rev | 2.5.x | 界面「设置」页看版本号 |
| Node.js | 22.19.0+ | `node --version` |
| Python | 3.9+ | `python --version` |
| PyYAML | 任意 | `python -c "import yaml; print(yaml.__version__)"` |

> 【已实测】Python + PyYAML 只用于「生成/验证 YAML」这一步；不装也能手工改配置，但脚本化会很麻烦。

### 2.3 找 Clash Verge 的**真实**安装路径

**【硬约束】不要把路径写死成 `C:\Program Files\Clash Verge\`。** 安装时选了别的盘就会找不到，脚本会「关得掉、起不来」，直接导致断网。

```powershell
# 从正在运行的进程反查（最可靠）
Get-Process clash-verge -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Path
```

可能的位置（按优先级）：

```
D:\Program Files\Clash Verge\clash-verge.exe
C:\Program Files\Clash Verge\clash-verge.exe
%LOCALAPPDATA%\Programs\Clash Verge\clash-verge.exe
```

同目录下还有两个关键文件：

- `clash-verge.exe` —— 界面
- `verge-mihomo.exe` —— 内核（**离线验证配置要用它**）

### 2.4 确认服务模式已安装

TUN 依赖它。管理员身份打开 Clash Verge →「设置 → 服务模式 → 安装」。

```powershell
Get-Service | Where-Object { $_.Name -match 'clash|verge' } | Select-Object Name, Status
# 期望看到 clash_verge_service  Running
```

---

## 3. 架构原理

```
[应用] → 系统代理 或 TUN → mihomo 内核(7897) → 规则匹配
                                              ├─ 命中「住宅域名/全局」→ socks5 住宅IP ─┐
                                              └─ 其他 → 机场组（第一跳）────────────┤
                                                                                      ↓
                                                                              目标网站看到的出口
```

三个关键概念，混了就会做错（**【硬约束】这条最容易误判**）：

| 概念 | 作用 | 不负责 |
|---|---|---|
| **TUN 模式** | 决定「哪些程序的流量被接管」（靠近全部） | **不决定流量去哪** |
| **系统代理** | 决定「走 7897 的流量」（浏览器/多数应用） | **不决定流量去哪** |
| **规则（rules）** | **决定流量去哪**（住宅 / 机场 / 直连 / 拒绝） | 不负责接管 |

> 【已实测】典型误判：关掉 TUN、只留系统代理，发现「所有流量还在走住宅」。
> 原因不是 TUN 没关干净，而是**规则还是 `MATCH,<住宅节点>`**。见 6.3。

---

## 4. 配置流程（9 步）

### 步骤 1：确认目录结构

```powershell
$BASE = "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev"
explorer $BASE
```

```
$BASE\
├── verge.yaml           ← 客户端开关（TUN / 系统代理 / DNS 接管）
├── config.yaml          ← 内核配置（端口 / TUN 段）
├── dns_config.yaml      ← DNS 配置（新版 Clash Verge 单独存放！）
├── profiles.yaml        ← 订阅列表与增强文件映射
└── profiles\
    ├── <订阅>.yaml                  ← 机场订阅本体
    ├── <proxies 对应的文件>.yaml    ← 住宅节点写这里
    ├── <rules 对应的文件>.yaml      ← 规则写这里
    ├── <groups 对应的文件>.yaml     ← 代理组增强
    ├── <merge 对应的文件>.yaml      ← 顶层字段合并
    └── <script 对应的文件>.js       ← 配置后处理脚本（删节点等）
```

### 步骤 2：读出增强文件映射（**不要照抄别人的文件名**）

**【硬约束】增强文件名是每台机器、每个订阅随机生成的。** 照抄别的教程里的文件名（例如 `pnG3t26C3SF0.yaml`）会创建出两个**没人引用的孤儿文件**，表现是「改了配置但一点没变」。

```powershell
Get-Content "$BASE\profiles.yaml" | Select-String -Pattern "option" -Context 0,8
```

会看到：

```yaml
option:
  merge: mSdmU51M72Qb
  script: sbgNIWHx4kPy
  rules: rjRwmug77gkj
  proxies: pnG3t26C3SF0
  groups: gaJiXVqbtyhc
```

再用 uid 到 `items:` 里找对应的 `file:` 字段，就是你要改的文件。

> 【已实测】更稳的做法：用脚本从 `profiles.yaml` 的 `current` + `option` 动态解析（见附录 10.1），换订阅也不用改代码。

### 步骤 3：写住宅节点（proxies 增强文件）

整份替换为：

```yaml
prepend:
- name: US-Residential
  type: socks5
  server: <住宅IP>
  port: <端口>
  username: <用户名>
  password: <密码>
  udp: true
  dialer-proxy: <机场组名>
append: []
delete: []
```

**五个必须注意的点**：

1. `name` 用**纯 ASCII**（`US-Residential`）。带 emoji 或中文会让 `MATCH` 规则匹配异常，表现为「域名全超时、IP 却能通」。
2. `dialer-proxy` 填**机场的组名**（不是节点名）。组名在 `profiles.yaml` 的 `selected:` 里能看到，或打开 Clash 界面「代理」页看分组标题。
3. `server` 只写 IP，不要带 `http://`，端口单独写。
4. **`delete:` 留空**。想删节点请看附录 10.3，直接在这里删会破坏组引用（见 6.1）。
5. **【候选】前置节点要选「离住宅 IP 出口近」的**。完整链路是：

   ```
   本机 → 机场节点（前置IP/第一跳） → 住宅IP（出口） → 目标网站
   ```

   住宅在哪个地区，机场节点就选那边。这样只有第一段跨境，后两段都在同地区境内；
   反之（住宅在美国、机场选亚洲节点）要多跳一次跨境，延迟和丢包都会明显变差。
   例：住宅 IP 在美国 → 把 `<机场组名>` 切到美国节点；住宅在欧洲 → 切到欧洲节点。

   在 Clash 界面「代理」页直接切换该组选中的节点即可，不用改配置文件。
   （【已实测】住宅在美国、机场前置也选美国节点时，链路稳定、出口时不抖动。）

> 【已实测】住宅代理通常**不接受直连**，必须先经机场第一跳。所以直连测试失败是正常的：
> ```
> curl -x socks5h://<用户名>:<密码>@<住宅IP>:<端口> https://api.ipify.org
> curl: (97) Failed to receive SOCKS response, proxy closed connection
> ```
> 这个报错不代表凭据不对，别据此去改密码。

### 步骤 4：写规则（rules 增强文件）

三种模式，按需选一种（**这是「走不走住宅」的唯一开关**）：

#### 模式 A · 全局住宅（验收/严格场景）

```yaml
prepend:
- IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
- IP-CIDR,192.168.0.0/16,DIRECT,no-resolve
- IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
- IP-CIDR6,::/0,REJECT,no-resolve
- AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
- AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
- AND,((NETWORK,udp),(DST-PORT,19305)),REJECT
- MATCH,US-Residential
append: []
delete: []
```

| 规则 | 作用 |
|---|---|
| `127/192.168/10` 三行 | 保留回环和局域网（打印机会不会掉，就看这三行） |
| `IP-CIDR6,::/0,REJECT` | 规则层拒绝全部 IPv6 |
| `AND,((NETWORK,udp),(DST-PORT,...))` | 精确阻断 STUN，WebRTC 探测拿不到出口 |
| `MATCH,US-Residential` | 其余全部走住宅；**不要保留 `GEOIP,CN,DIRECT` 在它前面** |

> 【已实测】`MATCH` 必须在最前，一旦前面的规则放行，后面就不起作用了。
> 因为是 `prepend`，它会插在订阅自带规则之前，所以订阅里的 `GEOIP,CN,DIRECT` 不会生效。

#### 模式 B · 日常（完全不碰住宅）

```yaml
prepend: []
append: []
delete: []
```

清空增强规则 → 用订阅自带的分流（通常是 `GEOIP,CN,DIRECT` + `MATCH,<机场组>`）。

#### 模式 C · 只让 Claude / OpenAI 走住宅（推荐日常使用）

```yaml
prepend:
- IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
- IP-CIDR,192.168.0.0/16,DIRECT,no-resolve
- IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
- AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
- AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
- AND,((NETWORK,udp),(DST-PORT,19305)),REJECT
- DOMAIN-SUFFIX,claude.ai,US-Residential
- DOMAIN-SUFFIX,claude.com,US-Residential
- DOMAIN-SUFFIX,claudeusercontent.com,US-Residential
- DOMAIN-SUFFIX,anthropic.com,US-Residential
- DOMAIN-SUFFIX,openai.com,US-Residential
- DOMAIN-SUFFIX,chatgpt.com,US-Residential
- DOMAIN-SUFFIX,oaistatic.com,US-Residential
- DOMAIN-SUFFIX,oaiusercontent.com,US-Residential
- DOMAIN-SUFFIX,sora.com,US-Residential
- DOMAIN-SUFFIX,statsig.com,US-Residential
append: []
delete: []
```

**注意模式 C 故意不写 `MATCH`** —— 让订阅自带的分流接管其余流量。

> 【已实测】模式 C 下检测页**不会全绿**（检测页本身走机场，显示机场 IP），但实际访问 claude.ai 时出口是住宅 IP。验收请用模式 A，日常用模式 C。

#### 三种模式的代价（**【已实测】数据，务必提前告知使用者**）

| 模式 | Claude 出口 | 国内网站（百度） | 检测页 |
|---|---|---|---|
| A 全局住宅 | 住宅 | **3.8 ~ 7 秒** | 全绿 |
| B 日常 | 机场机房 IP | 0.05 秒 | 不绿 |
| C Claude 分流 | 住宅 | 0.05 秒 | 部分绿 |

> **住宅流量按量计费**。模式 A 下看一眼网页都在花钱，长期挂机会很贵。

### 步骤 5：改客户端开关（`verge.yaml`）

```yaml
enable_tun_mode: true        # 开 TUN（接管所有程序）
enable_system_proxy: false   # TUN 模式下关系统代理，避免双重代理
enable_dns_settings: true    # 让 Clash 接管 DNS（fake-ip 依赖它）
```

> 【硬约束】`enable_system_proxy: true` 和 `enable_tun_mode: true` 同时开，会出现「流量走两遍代理」，症状是慢一倍、部分站点 502。二选一。
> 日常模式下用 `enable_system_proxy: true` + `enable_tun_mode: false` 即可。

### 步骤 6：改 TUN 段（`config.yaml`）

```yaml
tun:
  enable: true
  stack: gvisor
  auto-route: true
  strict-route: true
  auto-detect-interface: true
  dns-hijack:
  - any:53
```

> 【硬约束】`strict-route: true` 会禁止任何绕过 TUN 的流量。副作用：局域网设备（打印机 / NAS / 路由器管理页）可能连不上，虚拟机和 Docker 也可能受影响。用不上就设 `false`。

### 步骤 7：改 DNS

**【硬约束】`default-nameserver` 和 `proxy-server-nameserver` 必须用国外 DNS：`8.8.8.8, 1.1.1.1`。**

这两个字段负责**解析机场节点的域名**。用国内 DNS（223.5.5.5 等）拿不到机场节点域名的正确解析，
结果是**所有节点 Error**，表现为「TUN 建起来了、但全局模式下全部连接超时」。
2026-11-22 实测确认：换成 `8.8.8.8` 后立即恢复。

**DNS 写在哪里，两种都可以：**

| 位置 | 特点 |
|---|---|
| 界面「DNS 覆写」里的字段 | 直观，但**把覆写开关关掉就失效** |
| **profile 的 merge 增强文件**（推荐） | `profiles/<merge 对应文件>.yaml` 的顶层字段会覆盖订阅，**不受界面开关影响** |

merge 增强文件里写：

```yaml
dns:
  enable: true
  ipv6: false
  enhanced-mode: fake-ip
  fake-ip-range: 198.18.0.1/16
  fake-ip-filter:
  - '*.lan'
  - '*.local'
  - '*.arpa'

  # ① bootstrap + 解析机场节点域名：必须是国外 DNS
  default-nameserver:
  - 8.8.8.8
  - 1.1.1.1
  proxy-server-nameserver:
  - 8.8.8.8
  - 1.1.1.1

  # ② 业务域名：不带 #组名 → 按规则走（日常走机场、全局走住宅，自适应）
  nameserver:
  - https://dns.cloudflare.com/dns-query
  - https://dns.google/dns-query

  fallback: []
  fallback-filter:
    geoip: false
```

> **为什么 `nameserver` 不写 `#<机场组名>`**：写了之后，DNS 查询要先连代理，
> 而解析代理节点域名又要 DNS → 容易变成互相等待。不带 `#` 时按规则走，日常/全局两种模式都合适。

### 步骤 8：重启并验证（**先离线验证，再启动**）

**【硬约束】改完文件不会自动生效，必须重启客户端**；而且**重启前应该先离线验证**，否则配置写错会被退回「默认最小配置」，你会在毫不知情的情况下失去代理。

#### 8.1 离线验证（强烈推荐）

```powershell
# 合并订阅 + 增强文件，生成一份完整配置
python -X utf8 merge-verify.py        # 脚本见附录 10.1

# 用内核干跑一遍，不启动、不断网
$CV = Split-Path (Get-Process clash-verge -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Path)
& "$CV\verge-mihomo.exe" -t -d $BASE -f "$BASE\verify-merged.yaml"
```

必须看到：

```
configuration file ... test is successful
```

失败会明确告诉你哪条规则/哪个节点有问题，例如：

```
level=error msg="proxy [US-Residential] dialer-proxy [xxx] not found"
level=error msg="proxy group[0]: 故障转移: '香港 联通 A1' not found"
```

#### 8.2 重启客户端

```powershell
# 两个进程都要结束：界面 + 内核；只杀界面的话内核还占着 7897 和 TUN
# 先取路径（进程停了就取不到了），再停进程
$EXE = (Get-Process clash-verge -ErrorAction SilentlyContinue | Select-Object -First 1).Path
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 8
Start-Process $EXE
Start-Sleep -Seconds 30
```

#### 8.3 确认配置真的加载了

```powershell
# 正常应是几十 KB；如果只有几百字节 = 退回了「默认最小配置」
(Get-Item "$BASE\clash-verge.yaml").Length
```

> 【已实测】`clash-verge.yaml` 只有 688 字节、界面显示「**未获取到代理信息**」= 配置验证失败，内核用了最小配置。这时你**没有任何代理节点**，必须先看 `logs\latest.log` 的 `[Validate]` 段找原因。

### 步骤 9：关闭网卡 IPv6（必做）

```powershell
# 需要管理员
Get-NetAdapter | ForEach-Object {
    Disable-NetAdapterBinding -Name $_.Name -ComponentID ms_tcpip6 -ErrorAction SilentlyContinue
}
```

验证：

```powershell
Get-NetAdapterBinding -ComponentID ms_tcpip6 | Format-Table Name, Enabled   # 应该全是 False
curl.exe -6 -s -o NUL -w "%{http_code}`n" --max-time 8 https://api6.ipify.org/   # 应失败
```

> 【硬约束】不要只关一块网卡。有线和 Wi-Fi 都要关，否则换网络就漏。
> **恢复时要还原成你原来的状态**（有些机器原本就是禁用，别一恢复就全开）。

---

## 5. 验证方法

### 5.1 命令行五项

```powershell
# 1) 端口
Test-NetConnection 127.0.0.1 -Port 7897 -InformationLevel Quiet      # True

# 2) TUN 网卡（名字一般是 Meta）
Get-NetAdapter | Where-Object { $_.InterfaceDescription -match 'TUN|Mihomo|WinTun|Wintun' } |
    Format-Table Name, Status                                         # Status = Up

# 3) DNS 是否 fake-ip（应返回 198.18.x.x）
Resolve-DnsName www.google.com -Type A | Select-Object -First 1 IPAddress

# 4) 出口 IP（必须等于住宅 IP）
curl.exe -s --max-time 20 https://www.cloudflare.com/cdn-cgi/trace   # ip=<住宅IP> / loc=US

# 5) 系统代理状态（TUN 模式应为 0）
(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings').ProxyEnable
```

### 5.2 STUN 是否被阻断

```powershell
$blocked = $false
try {
    $udp = New-Object System.Net.Sockets.UdpClient
    $udp.Client.ReceiveTimeout = 5000
    $bytes = [byte[]](0x00,0x01,0x00,0x00,0x21,0x12,0xA4,0x42) + (New-Object byte[] 12)
    $udp.Send($bytes, $bytes.Length, '74.125.250.129', 19302) | Out-Null
    $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any, 0)
    $udp.Receive([ref]$ep) | Out-Null
    $udp.Close()
} catch { $blocked = $true }
Write-Host "STUN 阻断: $blocked"     # True = 阻断成功
```

### 5.3 浏览器验收

打开 **https://ip.net.coffee/claude/**，三项全绿才算过：三个出口 IP 一致、DNS 无泄露、WebRTC 无泄露。

### 5.4 分项测试原则

**每改一处，立刻验证一处**。一次改五处再启动，失败了不知道是哪处的问题。

---

## 6. 常见问题（全部为真机踩坑记录）

### 6.1 配置层

#### ① 界面显示「未获取到代理信息」，配置文件只剩几百字节

**现象**：Clash Verge 代理页空白，提示「当前没有可展示的代理组或节点」，`clash-verge.yaml` 只有 688 字节。

**原因**：写入的配置**没有通过内核校验**，Clash Verge 退回「默认最小配置」。

**排查**：

```powershell
Get-Content "$BASE\logs\latest.log" | Select-String -Pattern "Validate|error" -Context 0,3
```

会看到具体错因（`proxy [...] dialer-proxy [...] not found` / `proxy group[...] '...' not found`）。

**解决**：修好配置 → 重启。**别在「最小配置」状态下以为自己在用代理** —— 那等于所有流量直连。

#### ② `dialer-proxy [???] not found`，组名变成问号

**原因**：**编码问题**。如果你用「PowerShell 管道把代码喂给 Python」（`$code | python -`），Python 会按系统 GBK 解码 stdin，中文组名全变成 `?`。

**解决**：

- 【硬约束】Python 代码写成独立 `.py` 文件（UTF-8）后再 `python file.py`，**不要走管道**
- 或在代码里用 `\uXXXX` 转义中文
- 或给 Python 加 `-X utf8`

**验证**：直接比对码点，而不是看控制台（控制台本身可能是 GBK，显示乱码不代表文件坏）：

```powershell
python -X utf8 -c "import yaml,io; d=yaml.safe_load(io.open(r'<proxies文件>',encoding='utf-8')); print([hex(ord(c)) for c in d['prepend'][0]['dialer-proxy']])"
```

#### ③ `proxy group[0]: 故障转移: '香港 联通 A1' not found`

**原因**：在 proxies 增强文件里 `delete:` 掉了某个节点，但**订阅的代理组还引用着它**。

**解决**：不要把 `delete:` 用于「被组引用的节点」。要按地区删节点，用 **script 增强**（附录 10.3），它会同步清理组引用。

#### ④ 改了配置完全没反应

三个可能，按顺序查：

1. **文件名不对**：照抄了别的教程的文件名 → 写进孤儿文件。回到步骤 2，用 `profiles.yaml` 里的真实 uid。
2. **没重启**：Clash Verge 只在启动时读配置。**【硬约束】改完必须重启**，而且两个进程都要结束。
3. **改了 `config.yaml` 的 DNS**：新版用 `dns_config.yaml`（见步骤 7）。

#### ⑤ DNS 死活不生效

排查顺序：

1. `default-nameserver` / `proxy-server-nameserver` 是不是 `8.8.8.8, 1.1.1.1`（**改用国内 DNS 会导致所有节点 Error**）
2. DNS 写在哪：界面「DNS 覆写」里，还是 merge 增强文件里（覆写开关关着 → 后者才生效）
3. TUN 是否建立（`dns-hijack` 依赖 TUN）
4. 浏览器是否开了自带「安全 DNS / DoH」，要关掉

#### ⑥ 脚本「关得掉、起不来」

**原因**：写死了 `C:\Program Files\Clash Verge\clash-verge.exe`，而实际装在别的盘。

**后果**：脚本已经把 TUN 开关改成 `true`、系统代理改成 `false`，但客户端没起来 → **完全断网**。

**解决**：用 2.3 的方法动态查路径；脚本里找不到 exe 时**必须回滚**，不能继续往下走。

### 6.2 网络层

#### ① 住宅节点直连测试失败，是不是凭据错了？

**大概率不是**。住宅代理通常只接受「经第一跳」的连接：

```
curl: (97) Failed to receive SOCKS response, proxy closed connection
curl: (28) Connection timed out
```

这两种报错都正常。判断凭据对不对，要看**经过机场第一跳之后**的出口 IP（见 7.2 影子内核验证法）。

#### ② 全局住宅模式下国内网站巨慢

| 场景 | 百度耗时 |
|---|---|
| 日常分流（`GEOIP,CN,DIRECT`） | 0.05 秒 |
| TUN + 全局住宅 | 3.8 秒 |
| 系统代理 + 全局住宅（还叠了系统代理开销） | **7~20 秒** |

**这是方案本身的代价，不是配置错了。** 需要速度就用模式 C（只 Claude 走住宅）。

**补充：前置节点选错会让延迟被放大（和「慢」不是同一回事）**

链路是三段：`本机 → 机场节点（前置）→ 住宅IP → 目标站`。若住宅在美国而前置选了亚洲节点，
中间就多跳一次跨境，表现为「时快时慢、偶尔超时、出口 IP 每次测都不一样快」。
把 `<机场组名>` 切到与住宅同地区的节点，通常能明显稳住。

#### ③ 机场节点部分失效，导致住宅链路整体不通

住宅节点通过 `dialer-proxy` 串在机场组后面。如果组里当前选中的节点挂了，住宅也不通。

**【候选】解决**：让规则 `MATCH` 到**组**而不是节点；或把 `dialer-proxy` 指向一个 `url-test` / `fallback` 类型的组，让它自己挑可用节点。

#### ④ 关掉 TUN 之后，出口还是住宅 IP

见 6.3 —— 这是**恢复流程不完整**，不是网络问题。

### 6.3 恢复层（**本文最贵的坑**）

#### 只关 TUN 不等于恢复

**【硬约束】「走不走住宅」由规则决定，跟 TUN 无关。**

| 操作 | 实际效果 |
|---|---|
| 关 TUN，规则仍 `MATCH,住宅`，系统代理开着 | **所有流量继续走住宅**（还更慢，多一层系统代理） |
| 关 TUN + 系统代理开 + **清空规则增强文件** | 回到日常分流 ✅ |

**恢复网络必须做四件事**：

1. `enable_tun_mode: false`
2. `enable_system_proxy: true`
3. **把 rules 增强文件清空**（回到订阅自带分流）← 最容易漏
4. 重启 Clash Verge

**再加一道兜底**：如果 Clash 起不来，直接把 Windows 系统代理关掉，保证能直连：

```powershell
Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -Name ProxyEnable -Value 0 -Type DWord
```

> 【已实测】系统代理指向 7897 但 Clash 没运行时，浏览器是**完全打不开网页**的（连百度都不行）。用户在断网状态下最需要的就是这条命令。

### 6.4 脚本层

#### ① Python 输出的中文在 PowerShell 里全是 `?`

**原因**：Python 往管道写时默认用系统 GBK，PowerShell 按 UTF-8 解码。

**解决**（三件一起做）：

```powershell
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
# 调用处
& python -X utf8 script.py
```

**自检**：看字节而不是看屏幕 —— `304 243`（GBK）是坏的，`346 250 241`（UTF-8）是对的。

#### ② `.bat` 里出现中文就静默失败

**原因**：`cmd.exe` 按系统 ANSI 代码页（中文 Windows = GBK/936）解析批处理，UTF-8 中文会被拆成乱码当命令执行。

**【硬约束】`.bat` / `.cmd` 内容一律纯 ASCII**，包括 `echo` 里的提示语。中文提示放 `.ps1` 里（UTF-8 **带 BOM**），或让 `.ps1` 自己弹窗。

自检：

```python
python -c "print(sum(b>127 for b in open('x.bat','rb').read()))"   # 必须是 0
```

#### ③ `.ps1` 出现中文乱码或解析错误

保存为 **UTF-8 with BOM**。无 BOM 的 UTF-8 在 Windows PowerShell 5.1 里会被按 ANSI 读取。

#### ④ 脚本不能假设自己能活到最后

**已实测**：从 agent/计划任务派生的脚本，在启动托盘类程序之后可能被系统终止。所以：

- 浏览器要在「服务确认就绪」后**立刻打开**，不要留到最后一步
- 结尾提示要写清「若未自动打开，手动访问 http://127.0.0.1:7897 或对应页面」
- 关键结论先写进结果文件，别只留在内存

---

## 7. 脚本化（强烈推荐）

手动改五六处、每次重启客户端，出错概率很高。整套流程应该做成**两个对称的脚本**。

### 7.1 两个脚本，必须对称

| 脚本 | 职责 | 必须包含 |
|---|---|---|
| 开启 | 日常 → TUN + 全局住宅 | 离线验证、启动、出口校验、失败回滚 |
| 恢复 | TUN + 全局 → 日常 | 关 TUN、开系统代理、**清空规则**、重启、起不来就关系统代理 |

**对称的含义**：开启时改了哪几项，恢复时就要把这**同样几项**改回去。少一项就是今天这个 bug。

### 7.2 开启脚本要做的 7 步

| 步骤 | 内容 | 关键点 |
|---|---|---|
| 1 | **离线验证配置** | 合并 + `verge-mihomo -t`，不过就直接退出，**此时还没碰网络** |
| 2 | 检查目标节点存在 | 配置里没有 `<住宅节点>` → 提示「先切到含住宅节点的订阅」 |
| 3 | 停止 Clash | 界面 + 内核都要杀，等 8 秒 |
| 4 | 写开关 + 写规则 | TUN / 系统代理 / DNS 接管 / 规则模式，**一起写** |
| 5 | 启动并等就绪 | 等 25~30 秒，再验端口 7897 |
| 6 | 校验 TUN + 出口 | 出口必须等于住宅 IP |
| 7 | 失败 → 自动回滚 | 回到日常模式，并写明原因 |

### 7.3 三个必须内建的机制

#### ① 离线验证（最大的价值）

```
verge-mihomo.exe -t -d <配置目录> -f <合并后的 yaml>
```

**在改任何线上状态之前**先跑一次。它能在 1 秒内告诉你配置是否合法，而且**完全不碰你的网络**。没有这一步，就是把用户的网络当试验场。

#### ② 影子内核实测链路（不影响当前上网）

另开一个端口、关掉 TUN，跑一个独立的 mihomo 实例，用真实流量测住宅链路：

```powershell
# 用 2.3 的方法拿到安装目录
$CV = Split-Path (Get-Process clash-verge -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Path)
# 复制合并后的配置，改端口 + 关 TUN
#   mixed-port: 17897
#   tun.enable: false
Start-Process "$CV\verge-mihomo.exe" -ArgumentList @('-d', $BASE, '-f', "$BASE\verify-shadow.yaml") -WindowStyle Hidden
Start-Sleep -Seconds 10

curl.exe -x http://127.0.0.1:17897 -s --max-time 25 https://www.cloudflare.com/cdn-cgi/trace
# 期望 ip=<住宅IP>
```

拿到住宅 IP 再去改正式配置 —— 这一步能把「配完才知道不通」变成「切之前就知道通不通」。

#### ③ 出口校验 + 自动回滚

```
验证未通过 → 恢复日常模式 → 重启 → 确认 7897 在听 → 写结果文件
```

没有这一段，脚本会在「TUN 已开、链路不通」的状态下退出，用户直接断网，只能手动救。

### 7.4 脚本编写红线

- 【硬约束】不要在没有离线验证的情况下直接改线上配置
- 【硬约束】路径不要写死（至少要按 2.3 的方法回退查找）
- 【硬约束】关闭/恢复要动到「同样几项」，不能只改开关
- 【硬约束】`.bat` 纯 ASCII；`.ps1` 带 BOM
- 【候选】失败时打印可截图的诊断块（时间 / 失败步骤 / 端口 / TUN / 出口 / 开关值 / 最近错误）

---

## 8. 恢复与回滚

### 8.1 必须保留的备份

开改之前，把这几处整体复制到带时间戳的目录：

```
%APPDATA%\io.github.clash-verge-rev.clash-verge-rev\
├── verge.yaml
├── config.yaml
├── dns_config.yaml
├── profiles.yaml
└── profiles\*.yaml   *.js
```

```powershell
$snap = "$env:USERPROFILE\.guardian\backup-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
New-Item -ItemType Directory -Force -Path "$snap\profiles" | Out-Null
Copy-Item "$BASE\verge.yaml","$BASE\config.yaml","$BASE\dns_config.yaml","$BASE\profiles.yaml" $snap
Copy-Item "$BASE\profiles\*.yaml","$BASE\profiles\*.js" "$snap\profiles\"
```

### 8.2 恢复顺序（手动）

```powershell
# 1. 停客户端（界面 + 内核）
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 8

# 2. 开关复位
#    enable_tun_mode: false / enable_system_proxy: true / enable_dns_settings: false
#    config.yaml 里 tun.enable: false / strict-route: false

# 3. 【最容易漏】规则增强文件内容清空为：
#    prepend: []
#    append: []
#    delete: []

# 4. 启动
Start-Process '<真实路径>\clash-verge.exe'
Start-Sleep -Seconds 25

# 5. 验证：端口 + 国内可达
Test-NetConnection 127.0.0.1 -Port 7897 -InformationLevel Quiet
curl.exe -s -o NUL -w "%{http_code}" --max-time 12 https://www.baidu.com
```

### 8.3 网卡 IPv6 恢复

如果原本就是禁用状态，**不要恢复成启用**。改之前先记下来：

```powershell
Get-NetAdapterBinding -ComponentID ms_tcpip6 | Format-Table Name, Enabled
```

---

## 9. 给 AI 的提示词模板

> 把下面整段发给 AI，它就能按同样逻辑引导配置。

```
我要在 Windows 上用 Clash Verge 配置一套 Claude 使用环境，要求：
1. 所有出网流量（TCP / UDP / DNS）走同一个住宅 IP 出口
2. 检测页 https://ip.net.coffee/claude/ 的三个出口 IP 必须一致
3. DNS 和 WebRTC UDP 都不能泄漏
4. 不要求国内外分流（全局走代理，国内慢可接受）
5. 【重要】全程不能让我断网；如果需要断网，必须先告诉我并给恢复办法

请按以下顺序执行，每一步做完先验证再继续：

【第 0 步 · 只读检查，不改任何东西】
- 用 Get-Process clash-verge | Select-Object -ExpandProperty Path 找出真实安装路径（不要假设在 C 盘）
- 读 %APPDATA%\io.github.clash-verge-rev.clash-verge-rev\profiles.yaml，
  找到 current 指向的订阅，读出它的 option 里 merge / script / rules / proxies / groups 分别对应哪个文件
  （注意：这些文件名每台机器都不同，不要照抄教程里的名字）
- 读 verge.yaml 的 enable_tun_mode / enable_system_proxy / enable_dns_settings 当前值
- 确认 clash_verge_service 服务在运行
- 把整个配置目录备份到 %USERPROFILE%\.guardian\backup-<时间戳>\

【第 1 步 · 写住宅节点】
往 proxies 对应的文件写：
  prepend: [ {name: US-Residential (纯 ASCII), type: socks5, server, port,
              username, password, udp: true, dialer-proxy: <机场组名>} ]
  append: [] / delete: []     ← delete 必须留空，否则会破坏组引用
  然后把 <机场组名> 选到「和住宅 IP 同地区」的节点
  （链路是 本机→机场节点→住宅IP→目标站，前置选近的才不多跨一次跨境）

【第 2 步 · 写规则】
  prepend:
    - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
    - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve
    - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
    - IP-CIDR6,::/0,REJECT,no-resolve
    - AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
    - AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
    - AND,((NETWORK,udp),(DST-PORT,19305)),REJECT
    - MATCH,US-Residential
  不要保留 GEOIP,CN,DIRECT

【第 3 步 · 写开关】
  verge.yaml:  enable_tun_mode=true, enable_system_proxy=false, enable_dns_settings=true
  config.yaml: tun.enable=true, tun.stack=gvisor, tun.strict-route=true
  DNS（写在 merge 增强文件里，或界面「DNS 覆写」）:
    default-nameserver + proxy-server-nameserver = 8.8.8.8, 1.1.1.1（★ 关键）
    nameserver = fake-ip + 海外 DoH，不带 #组名

【第 4 步 · 离线验证，不启动、不断网】
  合并订阅 + 增强文件 → verge-mihomo.exe -t -d <配置目录> -f <合并结果>
  必须看到 test is successful；不通过就修，不要进入下一步

【第 5 步 · 影子内核试链路，不影响我上网】
  另开端口（mixed-port 17897 + tun.enable=false）跑一个 mihomo，
  curl -x http://127.0.0.1:17897 https://www.cloudflare.com/cdn-cgi/trace
  确认 ip = 住宅 IP，再继续；测完关掉影子实例

【第 6 步 · 正式切换】
  退出 Clash（界面 + 内核都杀）→ 写配置 → 启动 → 等 25~30 秒
  验证：端口 7897、TUN 网卡（Meta）、出口 = 住宅 IP、DNS 返回 198.18.x.x
  任一不通过：立刻按第 3 步反向恢复，并告诉我发生了什么

【第 7 步 · 关闭 IPv6】
  Get-NetAdapter | ForEach-Object { Disable-NetAdapterBinding -Name $_.Name -ComponentID ms_tcpip6 }

【第 8 步 · 给我一个恢复脚本】
  必须做到：关 TUN + 开系统代理 + 清空规则增强文件 + 重启；
  如果 Clash 起不来，直接把 Windows 系统代理关掉（ProxyEnable=0）保证能直连。
  中文提示，双击即用，不依赖网络。

【约束】
- 写文件用 Python 时不要用 PowerShell 管道（$code | python -），会把中文变成 ?；
  改成独立 .py 文件（UTF-8）+ python -X utf8 执行
- .bat 内容必须是纯 ASCII
- 路径不要写死成 C:\Program Files\Clash Verge\
- 每改一步都要能回滚
```

---

## 10. 附录：完整配置参考

### 10.1 动态解析增强文件（merge + 离线验证）

```python
# -*- coding: utf-8 -*-
"""合并当前 Clash Verge 配置，生成可离线验证的 YAML。不写死任何文件名。"""
import io, os, sys
import yaml

BASE = os.path.join(os.environ["APPDATA"], "io.github.clash-verge-rev.clash-verge-rev")
PR = os.path.join(BASE, "profiles")

profiles = yaml.safe_load(io.open(os.path.join(BASE, "profiles.yaml"), encoding="utf-8"))
items = {it.get("uid"): it for it in profiles.get("items") or []}
current = items[profiles["current"]]
option = current.get("option") or {}
sub = yaml.safe_load(io.open(os.path.join(PR, current["file"]), encoding="utf-8"))

def enhance(uid, key):
    it = items.get(uid)
    if not it:
        return
    e = yaml.safe_load(io.open(os.path.join(PR, it["file"]), encoding="utf-8")) or {}
    lst = sub.get(key) or []
    drop = set(e.get("delete") or [])
    kept = [x for x in lst if (x.get("name") if isinstance(x, dict) else x) not in drop]
    sub[key] = list(e.get("prepend") or []) + kept + list(e.get("append") or [])

for key, uid in (("proxies", option.get("proxies")),
                 ("proxy-groups", option.get("groups")),
                 ("rules", option.get("rules"))):
    enhance(uid, key)

cfg = yaml.safe_load(io.open(os.path.join(BASE, "config.yaml"), encoding="utf-8"))
if cfg.get("tun"):
    sub["tun"] = cfg["tun"]

v = yaml.safe_load(io.open(os.path.join(BASE, "verge.yaml"), encoding="utf-8"))
d = os.path.join(BASE, "dns_config.yaml")
if v.get("enable_dns_settings") and os.path.exists(d):
    dns = yaml.safe_load(io.open(d, encoding="utf-8"))
    if dns.get("dns"):
        sub["dns"] = dns["dns"]

out = os.path.join(BASE, "verify-merged.yaml")
yaml.safe_dump(sub, io.open(out, "w", encoding="utf-8"), allow_unicode=True, sort_keys=False)
print("生成:", out, "| 节点", len(sub.get("proxies") or []), "| 规则", len(sub.get("rules") or []))
```

用法：

```powershell
python -X utf8 merge-verify.py
& '<真实路径>\verge-mihomo.exe' -t -d $BASE -f "$BASE\verify-merged.yaml"
```

### 10.2 三种规则模式速查

| 模式 | rules 增强文件内容 | 用途 |
|---|---|---|
| 全局住宅 | `MATCH,US-Residential` + 局域网 + IPv6/STUN 阻断 | 验收检测页、必须单出口的场景 |
| 日常 | 全空 `[]` | 平时上网，完全不碰住宅 |
| Claude 分流 | 域名列表 → `US-Residential`，**不写 MATCH** | 平时上网 + Claude 走住宅（推荐） |

切换后**必须重启 Clash Verge** 才生效。

> 本节是纯手动操作。用「Claude 安全启动器」的话，点「开 始 / 取消」时脚本会自动杀掉并重新拉起 Clash Verge，不需要你手动重启。

### 10.3 删除某个地区的节点（不能直接 delete）

**【硬约束】** 直接删节点会让引用它的组报 `'节点名' not found`。要用 script 增强，节点和组引用一起处理。

在 `profiles.yaml` 的 `option.script` 指向的 `.js` 文件里写：

```javascript
// 删除指定地区节点（以香港为例），并同步清理各组的 proxies 引用
function main(config, profileName) {
  const hit = (name) => /香港|Hong\s?Kong/i.test(String(name));

  const before = (config.proxies || []).length;
  config.proxies = (config.proxies || []).filter((p) => !hit(p.name));

  for (const group of config["proxy-groups"] || []) {
    if (Array.isArray(group.proxies)) {
      const kept = group.proxies.filter((n) => !hit(n));
      if (kept.length !== group.proxies.length) {
        group.proxies = kept.length > 0 ? kept : ["DIRECT"];   // 组被筛空时兜底
      }
    }
    if (typeof group.filter === "string" && /香港|HK/.test(group.filter)) {
      group.filter = group.filter.split("|").filter((p) => !/香港|HK/.test(p)).join("|");
      if (!group.filter) delete group.filter;
    }
  }
  console.log(`[no-hk] 删除 ${before - config.proxies.length} 个，剩余 ${config.proxies.length} 个`);
  return config;
}
```

**为什么放 script 而不是 proxies 增强文件**：script 在合并阶段执行，能同时改 `proxies` 和 `proxy-groups`；而且**日常模式 / 全局模式都生效**（用的是同一份合并结果），不用分别处理。

订阅更新后 script 会重新执行，机场把节点加回来也会被再删掉。

### 10.4 常用速查

```powershell
# 进程
Get-Process clash-verge, verge-mihomo -ErrorAction SilentlyContinue

# 端口
Get-NetTCPConnection -LocalPort 7897 -ErrorAction SilentlyContinue

# 系统代理
Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' |
    Select-Object ProxyEnable, ProxyServer

# 默认路由
Get-NetRoute -DestinationPrefix "0.0.0.0/0" | Sort-Object RouteMetric |
    Select-Object -First 3 InterfaceAlias, NextHop, RouteMetric

# 网卡 IPv6
Get-NetAdapterBinding -ComponentID ms_tcpip6 | Format-Table Name, Enabled

# 实际出口（绕开系统代理，看真实链路）
curl.exe -s --max-time 20 https://www.cloudflare.com/cdn-cgi/trace

# 指定代理端口测出口
curl.exe -x http://127.0.0.1:7897 -s --max-time 20 https://www.cloudflare.com/cdn-cgi/trace

# 配置有没有真的加载（几 KB 正常，几百字节 = 退回最小配置）
(Get-Item "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev\clash-verge.yaml").Length

# 内核报错
Get-Content "$env:APPDATA\io.github.clash-verge-rev.clash-verge-rev\logs\latest.log" |
    Select-String -Pattern "error|Validate" | Select-Object -Last 20
```

---

## 11. 免责与边界

- 本文只解决网络路径，不涉及账号注册、支付、KYC；这些必须本人完成，不要把凭据交给任何工具或 AI。
- 全局走住宅后，国内站点变慢、部分服务异常属预期；住宅流量按量计费，用完记得恢复。
- `strict-route` 可能影响局域网设备、虚拟机和 Docker。
- 平台风控是综合判断（IP、账号历史、行为模式、支付方式），网络只是一环。
- 重启电脑后，Clash Verge 会按 `verge.yaml` 自动恢复上次的开关状态；如果你开了 TUN，开机会直接进入全局住宅模式 —— **不想要的话先把规则恢复成日常模式再关机**。
- Windows 大版本更新后建议重跑一次第 5 章验证，特别是网络组件更新可能重置网卡绑定。

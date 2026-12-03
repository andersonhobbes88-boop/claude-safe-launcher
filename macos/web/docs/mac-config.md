# Claude 使用环境配置教程（macOS + Clash Verge）

> 面向：想在自己的 Mac 上为 Claude / ChatGPT 等海外服务配一套「稳定、干净、不泄漏」网络环境的人，以及**被派来指导别人配置的 AI 助手**。
>
> 本文所有 IP、账号、密钥均已替换为占位符（`x.x.x.x`、`<用户名>`、`<密码>`）。实际配置时替换成你自己的。

---

## 0. 这份文档怎么用

- **人**：按第 4 章一步步做，第 5 章验收，第 6 章排错。
- **AI 助手**：直接读第 3 章（原理）和第 8 章（提示词模板），按第 4 章的顺序执行，遇到第 6 章的坑对照处理。
- **重要**：第 6 章每一条都是真机上踩出来的，不是理论推测。跳过会导致卡住。

---

## 1. 目标与最终效果

配好之后，访问检测页 https://ip.net.coffee/claude/ 应该看到：

| 检测项 | 期望结果 |
|---|---|
| 中国出口 IPv4 | 与 Claude 出口 IP **完全一致**（都是住宅 IP） |
| Cloudflare 出口 IP | 同上 |
| Claude AI 出口 IP | 同上 |
| DNS 泄露检测 | **未检测到泄露**，DNS 出口为海外解析器 |
| WebRTC UDP 泄露 | **未检测到泄露**（不再出现真实 IP 或前置节点 IP） |
| 系统 IPv6 | 所有接口均为 Off，无公网 IPv6 残留，`curl -6` 不可达 |
| IP 属性 | 住宅 IP 最佳，机房 IP（Hosting）次之 |

**核心原则**：所有出网流量（TCP / UDP / DNS）走同一条链路、同一个出口 IP。三者任何一项不一致，都构成「可关联特征」。

---

## 2. 前置准备

### 2.1 购买住宅 IP（推荐 NovProxy）

**为什么必须用住宅 IP**：机房 IP（AWS / GCP / 阿里云等 ASN）在 Claude、ChatGPT 的风控里天然低分，容易被要求验证或限制功能。住宅 IP 的 ASN 属于宽带运营商，可信度明显更高。

**购买路径**：

1. 打开 https://novproxy.com ，注册账号
2. 进入定价页，选择 **ISP / 静态住宅（Static Residential）** 产品线
   - `/pricing/isp/` — 长效固定住宅 IP（推荐，本文按这个写）
   - `/pricing/isp-socks5/` — 明确标注 SOCKS5 的版本
3. 选择目标国家（建议美国，Claude 支持且延迟可接受）
4. 按「端口 + 天数」计费，一般每天每个端口 0.3 美元左右，先买短期试用
5. 购买后在后台 **提取代理**，记录四项信息：

```
服务器地址：x.x.x.x
端口：443（或你的实际端口）
用户名：<用户名>
密码：<密码>
```

> **注意**：NovProxy 的服务条款写明「不支持在中国大陆使用」。请自行评估合规风险。
>
> **注意**：住宅代理通常按流量计费，全量走住宅消耗较快，注意后台用量。

### 2.2 软件准备

| 软件 | 说明 |
|---|---|
| Clash Verge Rev | 2.5.x 版本，从官方 GitHub Release 安装 |
| 一个可用的机场订阅 | 作为**第一跳**（中转），本文用国内订阅代称「你的机场组名」 |
| Python 3.10+ | 用于生成配置，可选 |

**为什么要机场做第一跳**：中国大陆直连境外住宅代理的端口大概率被阻断，表现为测速超时。必须先把流量送到机场节点，再由机场节点连到住宅代理。

---

## 3. 架构原理

```
应用（浏览器 / Claude 客户端）
        │
        ▼
   TUN 虚拟网卡（接管整机流量）
        │
        ▼
   mihomo 内核
        │
        ├─ 规则匹配 → MATCH,住宅节点
        │
        ▼
   第一跳：机场节点（例：美国 电信 A1）      ← dialer-proxy
        │
        ▼
   第二跳：住宅代理 <住宅IP>:<端口> (SOCKS5)     ← 最终出口
        │
        ▼
   目标网站（Claude / ChatGPT / …）
```

**关键点**：

1. **链式代理用 `dialer-proxy` 字段**，不是 `relay` 组（mihomo 1.19+ 已移除 relay）
2. **TUN 必须开**，否则不认系统代理的程序（Node.js、Electron、命令行工具）会绕过代理直连
3. **DNS 必须走 fake-ip 且由代理解析**，否则检测页会显示中国 DNS
4. **UDP 要么能走住宅、要么精确阻断**，否则 WebRTC 会暴露不一致的 IP

---

## 4. 配置流程（8 步）

> 以下操作全部在 macOS 上完成。配置文件路径：
> `~/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev/`

### 步骤 1：确认版本与目录结构

```bash
defaults read "/Applications/Clash Verge.app/Contents/Info.plist" CFBundleShortVersionString
```

打开配置目录，确认当前订阅的增强文件：

```bash
cat ~/Library/Application\ Support/io.github.clash-verge-rev.clash-verge-rev/profiles.yaml
```

**看 `items` 里 `type: remote` 的那一项**，它的 `option` 字段指明了各项增强文件：

```yaml
option:
  merge: mSdmU51M72Qb      # 对应 profiles/mSdmU51M72Qb.yaml
  script: sbgNIWHx4kPy     # 对应 profiles/sbgNIWHx4kPy.js
  rules: rjRwmug77gkj      # 对应 profiles/rjRwmug77gkj.yaml
  proxies: pnG3t26C3SF0    # 对应 profiles/pnG3t26C3SF0.yaml
  groups: gaJiXVqbtyhc     # 对应 profiles/gaJiXVqbtyhc.yaml
```

> ⚠️ **这是第一步必须做的事**。到处找 `Merge.yaml` 是错的——2.5.x 用的是 **Profile 增强**机制，每个订阅有自己的一组增强文件。

### 步骤 2：写入住宅节点

编辑 `profiles/<proxies 对应的文件>`，格式固定为 `prepend / append / delete`：

```yaml
prepend:
  - name: US-Residential          # ⚠️ 必须纯 ASCII，不能含 emoji
    type: socks5                  # socks5 或 http，见下方说明
    server: x.x.x.x
    port: 443
    username: "<用户名>"
    password: "<密码>"
    udp: true
    dialer-proxy: 你的机场组名           # 第一跳，填机场的代理组名
append: []
delete: []
```

**协议怎么选**：

| 类型 | TCP | UDP | 适用 |
|---|---|---|---|
| `http` | ✅ | ❌ 不支持，会回落到前置节点 | 只关心 TCP 出口时 |
| `socks5` | ✅ | 取决于服务商是否实现 UDP ASSOCIATE | 想尝试 UDP 走住宅时 |

> 实测：NovProxy 的 443 端口**同时支持 HTTP 和 SOCKS5**，但 SOCKS5 的 UDP ASSOCIATE 不生效（STUN 全部超时）。所以本文最终采用「SOCKS5 + 精确阻断 STUN」，牺牲视频通话换取出口一致性。

### 步骤 3：写规则

编辑 `profiles/<rules 对应的文件>`：

```yaml
prepend:
  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
  - IP-CIDR,192.168.0.0/23,DIRECT,no-resolve
  - IP-CIDR6,::/0,REJECT,no-resolve
  - AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
  - AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
  - AND,((NETWORK,udp),(DST-PORT,19305)),REJECT
  - MATCH,US-Residential
append: []
delete: []
```

**逐条解释**：

| 规则 | 作用 |
|---|---|
| `127.0.0.0/8` / `192.168.0.0/23` | 保留回环和局域网。**网段要改成你自己的实际局域网**（用 `ifconfig` 看 netmask） |
| `IP-CIDR6,::/0,REJECT` | 拒绝全部 IPv6。你的家宽 IPv6 是原生公网，不堵就是一条绕过代理的真实出口 |
| `AND,((NETWORK,udp),(DST-PORT,3478))` | 精确拒绝 STUN，让 WebRTC 探测拿不到出口 |
| `MATCH,US-Residential` | 其余全部走住宅。**不要保留 `GEOIP,CN,DIRECT`**，它会让检测页的「中国出口 IPv4」暴露真实 IP |

### 步骤 4：改 Clash 主开关

编辑 `verge.yaml`：

```yaml
enable_tun_mode: true          # 开 TUN
enable_system_proxy: false     # TUN 下关掉系统代理
enable_dns_settings: true      # 启用 DNS 设置覆写
```

编辑 `config.yaml`，确认 TUN 段与 DNS 段：

```yaml
tun:
  stack: gvisor                # ⚠️ 必须是 gvisor / system / mixed
  strict-route: true           # 严格路由

dns:
  enable: true
  listen: 127.0.0.1:1053
  ipv6: false
  enhanced-mode: fake-ip
  fake-ip-range: 198.18.0.1/16
  fake-ip-filter:
    - '*.lan'
    - '*.local'
  default-nameserver:
    - 223.5.5.5                # 只用于解析 DoH 域名，必须国内可达
    - 119.29.29.29
  proxy-server-nameserver:
    - 223.5.5.5                # 解析代理服务器域名用，必须国内可达
    - 119.29.29.29
  nameserver:
    - https://dns.cloudflare.com/dns-query#你的机场组名    # ⚠️ # 是指定的代理组名
    - https://dns.google/dns-query#你的机场组名
  fallback:
    - https://dns.cloudflare.com/dns-query#你的机场组名
  fallback-filter:
    geoip: false
```

**DNS 段的关键**：

- `nameserver` 必须用**海外 DoH**，否则检测页显示中国 DNS
- `#你的机场组名` 后缀指定 DNS 查询走代理，**这里填稳定的组名，不要填节点名**（节点改名会导致解析全挂）
- `default-nameserver` / `proxy-server-nameserver` 必须用**国内 IP**，否则解析不了 DoH 域名，形成循环

### 步骤 5：重启并验证基础连通

写入配置必须在 **Clash Verge 完全退出**的状态下进行，否则会被内存状态覆盖：

```bash
osascript -e 'quit app "Clash Verge"'
sleep 8
# ... 写入配置 ...
open -a "/Applications/Clash Verge.app"
sleep 25
```

验证四项：

```bash
nc -z -w 2 127.0.0.1 7897 && echo "端口OK"          # 端口（不要用 lsof，看不到 root 进程）
ifconfig utun1024 >/dev/null 2>&1 && echo "TUN OK"   # TUN 网卡
dscacheutil -q host -a name www.cloudflare.com | grep ip_address   # 应返回 198.18.x.x
curl -s https://www.cloudflare.com/cdn-cgi/trace | grep '^ip='      # 应返回住宅 IP
```

### 步骤 6：关闭网卡 IPv6（必做，不能跳过）

IPv6 是整套方案里最容易被忽略的泄漏路径。你的家宽往往有一个**原生公网 IPv6**，
只要它存在，即使 TUN 和规则都配好了，某些程序仍可能走 IPv6 直连出去。

规则里的 `IP-CIDR6,::/0,REJECT` 只在 mihomo 内部生效；
如果代理核心崩溃或 TUN 消失，IPv6 会直接走物理网卡。所以在系统层面也要关掉。

**代码要点（服务名必须动态获取，不能写死）：**

```bash
SERVICES=$(networksetup -listallnetworkservices | grep -v '^\*' | grep -v '^An asterisk')
for SVC in ${SERVICES}; do
  sudo networksetup -setv6off "${SVC}"
done
```

**验证（两条都要过）：**

```bash
# 1. 所有服务都应为 Off
networksetup -listallnetworkservices | grep -v '^\*' | while read -r s; do
  printf '%-22s ' "$s"; networksetup -getinfo "$s" | grep -i '^IPv6:' | head -1
done

# 2. 没有任何公网 IPv6 地址残留（应输出 0）
ifconfig | grep -c 'inet6 2[0-9a-f][0-9a-f][0-9a-f]:'

# 3. curl -6 应失败
curl -6 -s -o /dev/null -w '%{http_code}\n' --max-time 8 https://api6.ipify.org/
```

> ⚠️ **不要写死服务名**（如 `AX88179B`）。USB 网卡、雷雳网桥、Wi-Fi 的服务名在不同机器上不同，
> 写死会导致"执行成功但实际没关"。`Thunderbolt Bridge` 这类未连接的服务保持 Automatic 无妨，
> 只要它没有 IPv4 地址就不会承载流量。

### 步骤 7：防火墙（PF）—— 默认不做

**结论：不需要装 PF。**

三个核心需求（出口一致 / DNS 不泄漏 / WebRTC 不泄漏）靠 TUN + 规则层就能全部达成，
PF 提供的只是「代理核心崩溃瞬间不直连」这一层额外保险。

**取舍：**

| | 不装 PF（推荐） | 装 PF |
|---|---|---|
| 平时表现 | 完全一样 | 完全一样 |
| 核心崩溃时 | 网络回落到常规路由，DNS / IPv6 有短暂泄漏可能 | 整机断网，不会泄漏 |
| 恢复成本 | 无 | 要重启客户端或手动撤销规则 |
| 新增出错点 | 无 | 配置不当会导致整机断网 |

**什么时候才值得装：** 长期挂机、无人值守跑自动化任务。
坐在这里用一会儿就关掉的场景，收益远小于风险。

> 本方案选择「规则层阻断 STUN + 关闭网卡 IPv6」代替 PF，既堵住了泄漏，又保留了网络可用性。

### 步骤 8：浏览器验收

**由用户本人在实际使用的浏览器打开** https://ip.net.coffee/claude/ ，对照第 1 章的表格逐项确认。

---

## 5. 验证方法

### 5.1 命令行验证（快速）

```bash
# 出口 IP 与地区
curl -s https://www.cloudflare.com/cdn-cgi/trace | grep -E '^ip=|^loc='

# DNS 是否走 fake-ip（返回 198.18.x.x 才对）
dscacheutil -q host -a name www.google.com | grep ip_address

# STUN 是否被阻断（超时 = 阻断成功）
python3 - <<'EOF'
import socket, struct, os
ip, port = "74.125.250.129", 19302
tid = os.urandom(12)
req = struct.pack("!HHI", 1, 0, 0x2112A442) + tid
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.settimeout(6)
try:
    s.sendto(req, (ip, port)); s.recvfrom(2048); print("UDP 通（未阻断）")
except socket.timeout: print("UDP 超时（已阻断）")
finally: s.close()
EOF
```

### 5.2 浏览器验证（最终判定）

https://ip.net.coffee/claude/ ，重点确认这三项全部为绿：

1. 三个出口 IP 完全一致
2. DNS 泄露检测：未检测到泄露
3. WebRTC UDP 泄露检测：未检测到泄露

### 5.3 分项测试原则

| 测试项 | 通过标准 |
|---|---|
| 出口一致性 | 三个 IP 完全相同 |
| DNS | 「未检测到泄露」，解析器为海外 |
| WebRTC UDP | 「未检测到泄露」 |
| 国内站点 | 慢或打不开是**预期行为**，不是故障 |

> ⚠️ **判定铁律**：改完网络后必须同时满足
> 1. `curl https://ipinfo.io/json` 返回 200（域名解析 + TCP 都通）
> 2. STUN 测试超时（UDP 被阻断）
>
> 缺第 1 条说明网络被搞坏了，不是"配置成功"。

---

## 6. 常见问题（全部为真机踩坑记录）

### 6.1 配置层

**Q：到处找不到 `Merge.yaml`，或者写 `prepend-proxies` 没生效？**
A：2.5.x 用 Profile 增强，不是全局 Merge。先看 `profiles.yaml` 里当前订阅的 `option` 字段，确认各增强文件指向哪个文件名，再往对应文件里写 `prepend/append/delete` 结构。

**Q：报 `unsupported type: The group [xxx] with relay type was removed`？**
A：mihomo 1.19+ 移除了 `relay` 组。改用节点的 `dialer-proxy: <前置组名>` 字段实现链式。

**Q：核心启动但端口不监听？**
A：`tun.stack` 写成了非法值（如 `mips`）。必须是 `gvisor` / `system` / `mixed`。

**Q：`MATCH` 规则匹配到了，但域名全部超时、IP 却通？**
A：**节点名含 emoji**（如 `🇺🇸 静态住宅ISP`）导致规则匹配失败。实测对比：
```
名称 🇺🇸 静态住宅ISP → 域名全部 000
名称 US-Residential  → 200，出口正确
```
**节点名一律用纯 ASCII。**

**Q：改了节点名之后 DNS 全挂？**
A：`config.yaml` 的 `dns.nameserver` 里写了 `#节点名`。节点改名后引用失效，DNS 查询全部失败。
**`#` 后面一律填稳定的组名（如机场组名），不要填会变动的节点名。**

### 6.2 网络层

**Q：检测页「中国出口 IPv4」显示真实家宽 IP？**
A：规则末尾有 `GEOIP,CN,DIRECT`，保留了一条直连路径。去掉它，用 `MATCH,<代理组>` 兜底。

**Q：DNS 检测显示中国 DNS？**
A：`nameserver` 配的是国内 DoH（`doh.pub`、`dns.alidns.com`）。换成海外 DoH 并加 `#组名` 指定走代理。

**Q：WebRTC UDP 检测显示「可能泄露」，出口是前置节点 IP？**
A：HTTP 代理不支持 UDP，UDP 回落到前置节点。两个解法：
- 换 SOCKS5（前提是服务商支持 UDP ASSOCIATE）
- 精确阻断 STUN 端口（本文采用，见步骤 3）

**Q：把节点 `udp` 设为 `false` 后整个网络全断？**
A：**不要这么做。** TUN 的 DNS 劫持本身依赖 UDP，关掉节点 UDP 等于把 DNS 一起关了，域名解析全线失败，TCP 也跟着挂。表现是「网络全断」，不是「UDP 被阻断」。

**Q：节点是 SOCKS5，但 UDP 还是不通？**
A：SOCKS5 协议支持 UDP ASSOCIATE，但多数服务商只实现 TCP CONNECT。只能实测：STUN 有响应才算支持。

### 6.3 工具与操作

**Q：`lsof` 看不到核心在监听 7897？**
A：核心以 root 身份（service 模式）运行，普通用户看不到。
**判断端口用 `nc -z -w 2 127.0.0.1 7897`。**

**Q：API 切换代理组，重启后又变回去了？**
A：Clash Verge 会把内存状态写回 `profiles.yaml` 的 `selected`。
**组选择必须在 Clash Verge 退出状态下改 `profiles.yaml`。**

**Q：界面里设的链式代理，重启后没了？**
A：界面设置不持久。`dialer-proxy` 要写进 Profile 增强的节点定义里。

**Q：界面里点了「链式代理」按钮，结果全断了？**
A：该操作会改「你的机场组名」组的选择，可能形成自己指向自己的环路。
**配置文件里已经写死 `dialer-proxy`，不要再去界面设置。**

**Q：写脚本时 `$VAR` 后面跟中文标点，报 `unbound variable`？**
A：全角标点会被 bash 当成变量名的一部分。
**变量一律写 `${VAR}`**，并用正则全量扫描：
```python
re.finditer(r'\$([A-Za-z_][A-Za-z0-9_]*)([^\x00-\x7F])', line)
```

**Q：`osascript do shell script` 里的后台进程活不下来？**
A：会话结束时会被终止。需要长活的进程，要么放到用户自己的终端里跑，要么不依赖它（直接写确认标记 + 移动规则文件）。

### 6.4 脚本与流程（实战补充）

**Q：脚本跑完提示"验证未通过"，然后整个网络断了？**
A：说明脚本在 `exit` 之前没恢复网络。正确做法是：验证失败时**先改回 TUN=关 / 系统代理=开**，
重启客户端并确认百度 200，再打印诊断退出。否则用户会卡在"配置已改但链路不通"的状态。

**Q：脚本明明写了节点，`/proxies` 里却查不到（`Resource not found`）？**
A：规则里写的节点名和实际写入的节点名不一致。常见原因是增强文件被旧备份覆盖、
或上一次恢复把节点名改回了带 emoji 的版本。**规则引用的名字必须和节点定义完全一致**，
且都用纯 ASCII。

**Q：第一天能跑通，第二天同样的脚本就失败？**
A：第一跳机场节点失效了。机场订阅里部分节点长期不可用（实测 10 个里只有 4 个稳定）。
**脚本必须在启动后把机场组切到「故障转移」，让它自动选可用节点**，不能依赖上次的选择。

**Q：关 IPv6 时报"成功"，但实际没关？**
A：服务名写死了。不同机器的网络服务名不同（`AX88179B`、`USB 10/100/1000 LAN`、`Wi-Fi`…），
必须用 `networksetup -listallnetworkservices` 动态获取。

### 6.5 验证层

**Q：单次测试失败就判定配置错了？**
A：节点切换瞬间必然瞬断，实测 3 次里会有 1 次失败。
**关键探测必须重试 3 次再判定。**

**Q：全局走住宅后百度打不开？**
A：预期行为。国内站点从海外出口访问会被限速或拒绝。需要国内可用就走分流，但那样出口就不统一了，二者不可兼得。

---

## 7. 脚本化（强烈推荐）

手动改五六处配置、每次都重启客户端，出错概率很高。建议直接把整套流程写成两个脚本，
放在桌面双击运行。**关键是把「失败自动恢复」和「诊断输出」做进去。**

### 7.1 一键开启脚本要做的 8 步

| 步骤 | 内容 | 关键点 |
|---|---|---|
| 0 | 快照当前配置 | 带时间戳，存到独立目录 |
| 1 | 退出 Clash Verge | 等进程真的消失（最多 25 秒，必要时 `pkill -9`），否则写完会被覆盖 |
| 2 | 写配置 | 节点 / 规则 / 开关，全部用 `yaml.safe_dump` 生成 |
| 3 | 启动并等就绪 | `sleep 25`，再用 `nc` 验证端口 |
| 3.5 | **确保第一跳可用** | 通过 API 把机场组切到「故障转移」，让它自己挑可用节点 |
| 4 | 验证出口 | 重试 3 次，确认出口 = 住宅 IP，DNS 返回 fake-ip |
| 5 | 关闭网卡 IPv6 | `sudo`，服务名动态获取，验证无公网 IPv6 残留 |
| 6-8 | 结果汇总 / 自动打开验收页 | 失败则打印诊断框并**自动恢复** |

### 7.2 三个必须内建的机制

**① 验证不通过就停，且先恢复网络**

```bash
if [ "$FAIL" -ne 0 ]; then
  say "验证未通过，正在自动恢复到可用状态"
  # 改回 TUN=关 / 系统代理=开 → 重启客户端 → 验证百度 200
  exit 3
fi
```

没有这一段，脚本会在"配置已改成 TUN、但链路不通"的状态下退出，用户直接断网，
只能手动跑恢复脚本。**这是最容易踩的交互坑。**

**② 第一跳节点必须自动兜底**

机场节点经常部分失效。写死某个节点，今天能跑明天就断。
启动后通过 API 把组切到 `故障转移`（Fallback），让客户端自己选可用的：

```bash
curl -s --unix-socket "$SOCK" -X PUT -H "$AUTH" \
  -H "Content-Type: application/json" \
  -d '{"name":"故障转移"}' "http://localhost/proxies/<机场组名>"
```

**③ 失败时输出可截图的诊断块**

把关键状态打成一个方框，用户只需截图这一段，不用翻整份日志：

```
┌──────────── 诊断信息（截图这段就够）────────────
│ 时间 / 失败步骤 / 失败原因
├────────────────────────────────────────────
│ 进程 / 端口 / TUN / 默认路由 / 出口 IP / DNS / PF 状态
├──────────────── 配置开关 ────────────────
│ enable_tun_mode / enable_system_proxy / enable_dns_settings
├──────────────── 规则扩展 ────────────────
│ （当前规则的实际内容）
├──────────────── Clash 最近错误 ──────────
│ （过滤 error/fatal/fail 后的最近几行）
└────────────────────────────────────────────
```

### 7.3 一键恢复脚本要做的 6 步

| 步骤 | 内容 | 关键点 |
|---|---|---|
| 1 | 卸载 PF（若装过） | 撤销规则 + 移除开机项，失败要明确提示手动命令 |
| 2 | 退出 Clash Verge | 同开启脚本，必须确认进程消失 |
| 3 | 恢复配置 | 从基线快照恢复，**然后强制写入开关** |
| 4 | 恢复网卡 IPv6 / DNS | `setv6automatic` + `setdnsservers empty`，服务名动态获取 |
| 5 | 启动 | `sleep 22` |
| 6 | 验证 | 端口 / TUN 已关 / 系统代理=1 / 百度 200 / 代理可访问 Google |

**③ 的坑：不要依赖备份文件里的开关值**

恢复时如果只 `cp` 备份文件，Clash Verge 若退出较慢，会在退出时把内存里的旧状态写回，
把"已恢复的 TUN=false"又覆盖成 `true`。

**必须在恢复后强制写一次开关值：**

```python
s = re.sub(r'^enable_tun_mode:.*$',     'enable_tun_mode: false',    s, flags=re.M)
s = re.sub(r'^enable_system_proxy:.*$', 'enable_system_proxy: true', s, flags=re.M)
s = re.sub(r'^enable_dns_settings:.*$', 'enable_dns_settings: false', s, flags=re.M)
```

并在启动后检查系统代理是否真的生效，未生效则再修一次并重启。

### 7.4 脚本编写红线

| 规则 | 原因 |
|---|---|
| 变量一律写 `${VAR}` | 全角标点会被 bash 当成变量名的一部分 |
| 用正则扫 `$VAR` 后跟非 ASCII 的写法 | 肉眼看不出来，只在报错路径上炸 |
| 关键网络探测重试 3 次 | 节点切换瞬间必然瞬断 |
| 危险步骤前必须有 `exit` 闸门 | 先证明出口对，再上锁 |
| 日志带时间戳 + 失败诊断块 | 用户能一段截图说清问题 |
| 服务名动态获取 | 不同机器网卡服务名不同 |

---

## 8. 恢复与回滚

### 7.1 必须保留的备份

动手前先把以下文件复制到独立目录：

```
verge.yaml
config.yaml
profiles.yaml
profiles/<merge 对应的文件>
profiles/<proxies 对应的文件>
profiles/<groups 对应的文件>
profiles/<rules 对应的文件>
```

建议放 `~/.guardian-state/baseline/`，作为「干净状态」的唯一依据。

### 7.2 恢复顺序

1. **先卸防火墙**（如果有）
2. 退出 Clash Verge，**确认进程真的消失**（等 25 秒，必要时 `pkill -9`）
3. 复制回备份文件
4. **强制写入开关**（不要依赖备份里的值）：
   ```yaml
   enable_tun_mode: false
   enable_system_proxy: true
   enable_dns_settings: false
   ```
5. 启动 Clash Verge
6. 验证：系统代理 = 1、百度 200、代理可访问 Google
7. 如果系统代理没生效，说明 Clash 又回写了配置，再修一次并重启

> ⚠️ 恢复后必须**逐项读回验证**（TUN、系统代理、DNS 开关、IPv6、防火墙、规则扩展），不能执行完命令就报告完成。

### 7.3 网卡状态恢复

```bash
# IPv6 恢复自动
sudo networksetup -setv6automatic "你的网卡服务名"
# DNS 恢复自动
sudo networksetup -setdnsservers "你的网卡服务名" empty
```

---

## 9. 给 AI 的提示词模板

> 把下面整段发给 AI，它就能按同样逻辑引导配置。

```
我要在 macOS 上用 Clash Verge 配置一套 Claude 使用环境，要求：
1. 所有出网流量（TCP / UDP / DNS）走同一个住宅 IP 出口
2. 检测页 https://ip.net.coffee/claude/ 的三个出口 IP 必须一致
3. DNS 和 WebRTC UDP 都不能泄漏
4. 不做国内外分流，全局走代理（国内站点变慢可接受）

请按以下顺序执行，每一步做完先验证再继续：

【准备】
- 我已购买 NovProxy 静态住宅 IP，拿到 server / port / username / password
- 我有一个机场订阅做第一跳

【步骤 1】读取 ~/Library/Application Support/io.github.clash-verge-rev.clash-verge-rev/profiles.yaml
  找到 type: remote 的那一项，读出它的 option 字段（merge / script / rules / proxies / groups 分别指向哪个文件）

【步骤 2】往 proxies 对应的文件写节点，结构必须是：
  prepend: [ {name, type, server, port, username, password, udp, dialer-proxy} ]
  append: []
  delete: []
  要求：name 必须是纯 ASCII（不能有 emoji）；dialer-proxy 填机场的组名

【步骤 3】往 rules 对应的文件写规则：
  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
  - IP-CIDR,<我的局域网>,DIRECT,no-resolve
  - IP-CIDR6,::/0,REJECT,no-resolve
  - AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
  - AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
  - MATCH,<住宅节点名>
  不要保留 GEOIP,CN,DIRECT

【步骤 4】改 verge.yaml：enable_tun_mode=true, enable_system_proxy=false, enable_dns_settings=true
  改 config.yaml：tun.stack=gvisor, tun.strict-route=true, 加 dns 段（fake-ip + 海外 DoH + #组名）

【步骤 5】退出 Clash Verge（等进程真的消失）→ 写配置 → 启动 → 等 25 秒

【步骤 6】验证四项：
  nc -z 127.0.0.1 7897
  ifconfig utun1024
  dscacheutil -q host -a name www.cloudflare.com   （应返回 198.18.x.x）
  curl https://www.cloudflare.com/cdn-cgi/trace | grep ip=   （应是住宅 IP）

【步骤 7】关闭网卡 IPv6（必做）：
  SERVICES=$(networksetup -listallnetworkservices | grep -v '^\*' | grep -v '^An asterisk')
  for SVC in ${SERVICES}; do sudo networksetup -setv6off "${SVC}"; done
  验证：ifconfig | grep -c 'inet6 2[0-9a-f][0-9a-f][0-9a-f]:'  应输出 0
  注意：服务名必须动态获取，不能写死

【步骤 8】浏览器验收：自动打开 https://ip.net.coffee/claude/
  三项都要绿：三个出口 IP 一致、DNS 未泄漏、WebRTC UDP 未泄漏

【不需要做的】
- 不用装 PF 防火墙。规则层阻断 STUN + 关闭网卡 IPv6 已经足够。
  只有长期无人值守挂机时才考虑 PF。

【约束】
- 不要用 relay 组，用 dialer-proxy
- 不要把节点 udp 设为 false（会连带断 DNS）
- 不要用 lsof 判断端口，用 nc
- 组选择改动要在 Clash 退出状态改 profiles.yaml
- 启动后必须把机场组切到「故障转移」，否则第一跳节点失效会导致失败
- 动手前先备份全部配置到独立目录
- 任何一步失败，先恢复网络（TUN关/系统代理开）再排查，不要连续重试

【必须交付的两份脚本】
1. 一键开启：8 步，验证失败时自动恢复网络，并打印可截图的诊断块
2. 一键恢复：6 步，恢复后强制写入 TUN=关/系统代理=开，并逐项验证

如果 WebRTC 检测仍显示泄漏，再抓具体是哪个 UDP 端口，补充对应的 AND 规则。
```

---

## 10. 附录：完整配置参考

### 9.1 节点定义

```yaml
prepend:
  - name: US-Residential
    type: socks5
    server: x.x.x.x
    port: 443
    username: "<用户名>"
    password: "<密码>"
    udp: true
    dialer-proxy: 你的机场组名
append: []
delete: []
```

### 9.2 规则

```yaml
prepend:
  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve
  - IP-CIDR,192.168.0.0/23,DIRECT,no-resolve
  - IP-CIDR6,::/0,REJECT,no-resolve
  - AND,((NETWORK,udp),(DST-PORT,3478)),REJECT
  - AND,((NETWORK,udp),(DST-PORT,19302)),REJECT
  - AND,((NETWORK,udp),(DST-PORT,19305)),REJECT
  - MATCH,US-Residential
append: []
delete: []
```

### 9.3 verge.yaml 关键项

```yaml
enable_tun_mode: true
enable_system_proxy: false
enable_dns_settings: true
```

### 9.4 config.yaml 关键段

```yaml
tun:
  auto-detect-interface: true
  auto-route: true
  device: utun1024
  dns-hijack:
    - any:53
  mtu: 1500
  stack: gvisor
  strict-route: true

dns:
  enable: true
  listen: 127.0.0.1:1053
  ipv6: false
  enhanced-mode: fake-ip
  fake-ip-range: 198.18.0.1/16
  fake-ip-filter:
    - '*.lan'
    - '*.local'
  default-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  proxy-server-nameserver:
    - 223.5.5.5
    - 119.29.29.29
  nameserver:
    - https://dns.cloudflare.com/dns-query#你的机场组名
    - https://dns.google/dns-query#你的机场组名
  fallback:
    - https://dns.cloudflare.com/dns-query#你的机场组名
  fallback-filter:
    geoip: false
```

---

## 11. 免责与边界

- 本文只解决**网络路径**问题，不构成任何平台使用许可或合规保证
- 住宅 IP 服务商的条款、地区限制、计费方式请自行确认
- 账号注册、支付、KYC 全程由本人完成，不要把凭据交给任何工具或 AI
- 配置改动前务必备份；任何涉及防火墙的改动都要留好回滚路径
- 平台风控是综合判断（IP、账号历史、行为模式、支付方式），网络只是一环

---

## 附录：用「Claude 安全启动器」代替手动操作

上面第 4 章到第 8 章是**手动配置**流程。如果不想每次手动改，可以用配套的启动器。

### A. 启动器做了什么

| 手动步骤 | 启动器 |
|---|---|
| 改 `verge.yaml` 三个开关 | 自动 |
| 改规则增强文件（global / domain） | 自动 |
| 重启 Clash 加载配置 | 自动（后台，窗口不弹出） |
| 校验出口 IP | 自动（重试 3 次） |
| 关网卡 IPv6 | 自动 |
| 恢复日常 | 自动（关 Claude 后触发） |

### B. 界面上的状态判断

右上角的状态**基于实际运行状态**，不是配置文件里写的值：

```
● 日常 / 系统代理      绿点 —— 系统代理模式，走机场分流
● 全局 / TUN           橙点 —— TUN 生效，全部走住宅
● Clash 未运行         灰点 —— 代理没接管，出口是裸连接
```

第二种状态最容易误判：如果 `verge.yaml` 里是 `enable_tun_mode: true`，但 Clash 进程已经退出了，
**不能**显示「全局 / TUN」——必须同时满足三个条件：

```python
clash_running and tun_interface_exists and port_listening
```

否则用户会误以为在保护中，实际流量走的是 IPv6 直连。

### C. 出口是 IPv6 要显眼标出来

```
出口 2001:db8:1:...（IPv6 直连，未走代理）
```

只要有这个提示，说明流量完全没经过代理，是最危险的状态。

### D. 切全局必须关网卡 IPv6

规则里的 `IP-CIDR6,::/0,REJECT` 只在 mihomo 内部生效。
Clash 一退出，系统就恢复平常行为，IPv6 直接出去。

所以要在**系统层**关掉：

```bash
networksetup -listallnetworkservices | grep -v '^\*' | grep -v '^An asterisk' | while read -r s; do
  networksetup -setv6off "$s"
done
```

恢复日常时再打开：

```bash
networksetup -setv6automatic "$s"
```

**关 IPv6 要放在切全局的第一步**，这样从切换开始就没有泄漏窗口。

### E. 进度自动对账

如果网络被外部改变（手动改 Clash 设置、命令行恢复、Clash 崩溃），
界面会在 4 秒内自动发现并重置进度，不会出现「显示在全局、实际是日常」。

### F. 启动器的两个坑（如果自己实现）

1. **Clash 启动会抢焦点**：用 `open -j` 后台启动，并在启动后**立刻**收起（不能等校验完再收）
2. **收起的时机**：要放在「启动之后、校验之前」，放最后的话，校验那段 10 多秒 Clash 一直亮着


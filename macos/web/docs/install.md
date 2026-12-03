# 安装教程（macOS）

## 一、你需要装什么

| 软件 | 是否必须 | 用途 | 下载 |
|---|---|---|---|
| **Clash Verge Rev** | 必须 | 代理客户端，本软件的开关和规则都作用在它身上 | github.com/clash-verge-rev/clash-verge-rev/releases |
| **Python 3.12** | 必须 | 本软件用它读写 Clash 配置 | `brew install python@3.12` |
| **Claude Desktop** | 必须 | 你要启动的目标应用 | claude.ai/download |

> **系统要求**：Apple Silicon（M1/M2/M3/M4），macOS 11 以上。Intel Mac 不支持。

---

## 二、装 Clash Verge Rev

1. 从 GitHub Releases 下载 `.dmg`，拖进「应用程序」
2. 打开后进入 **设置 → 服务模式 → 安装**（会弹一次密码）
   - 不装服务模式，**TUN（虚拟网卡）模式用不了**
3. 在「订阅」页添加你的机场订阅，确认能正常上网

---

## 三、装本软件

### 方式 A：用安装脚本（推荐）

双击 DMG 里的 **`首次安装.command`**，它会：

1. 检查是不是 Apple Silicon
2. 检查 macOS 版本
3. 检查 Python 3.12（没有会告诉你装什么）
4. 检查 Clash Verge / Claude Desktop
5. 把应用复制进「应用程序」

### 方式 B：手动拖

直接把 `Claude 安全启动器.app` 拖进「应用程序」文件夹。
前提是已经装好 Python 3.12。

---

## 四、首次打开

**第一次会被 Gatekeeper 拦**，处理方式：

```
右键点击应用图标 → 打开 → 在弹窗里再点「打开」
```

之后双击就能正常启动。

如果提示「已损坏，无法打开」：

```bash
xattr -dr com.apple.quarantine "/Applications/Claude 安全启动器.app"
```

---

## 五、安装后的样子

- **Dock**：有色小机器人图标（橙色）
- **菜单栏**：同样的小图标（常驻）
- **点窗口红叉**：窗口收起，程序不退出
- **点 Dock 或菜单栏图标**：窗口重新出现
- **退出**：菜单栏图标 → 退出（会弹确认框）

---

## 六、开机自启（可选，不预装）

本版本**不会**自动装开机自启。需要的话手动执行：

```bash
cat > ~/Library/LaunchAgents/local.claude-safe-launcher.plist <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>local.claude-safe-launcher</string>
    <key>ProgramArguments</key>
    <array>
        <string>/Applications/Claude 安全启动器.app/Contents/MacOS/launcher</string>
        <string>--tray</string>
    </array>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><false/>
</dict>
</plist>
PLIST

launchctl bootstrap gui/$(id -u) ~/Library/LaunchAgents/local.claude-safe-launcher.plist
```

开了之后：开机只在菜单栏出现图标，**不弹窗口、不改网络、不启动 Claude**。

想关掉：

```bash
launchctl bootout gui/$(id -u)/local.claude-safe-launcher
rm ~/Library/LaunchAgents/local.claude-safe-launcher.plist
```

---

## 七、卸载

```bash
# 1. 先停掉自启（如果装了）
launchctl bootout gui/$(id -u)/local.claude-safe-launcher 2>/dev/null
rm -f ~/Library/LaunchAgents/local.claude-safe-launcher.plist

# 2. 删应用
rm -rf "/Applications/Claude 安全启动器.app"

# 3. 删日志和配置（可选）
rm -rf ~/Library/Logs/ClaudeSafeLauncher
rm -rf ~/Library/Application\ Support/ClaudeSafeLauncher
```

**注意**：卸载不会改动 Clash 的配置。如果卸载前在全局住宅模式，先点「取消 / 恢复日常」。

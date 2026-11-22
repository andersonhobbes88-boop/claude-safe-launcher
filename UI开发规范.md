# Claude 安全启动器 · UI 开发规范

> 这份文件是"踩过的坑"清单。每次改界面代码前后都过一遍，避免同类 bug 复发。
> 技术栈：C# / WinForms / .NET Framework 4.8 / 手写像素布局（无 WPF、无设计器）

---

## 一、必须知道的三个前提

**1. .NET Framework 的 WinForms 在高 DPI 下是"半残"的**

- 微软官方 issue：PerMonitorV2 模式下**只缩放 `Font` 属性**（dotnet/winforms#12350）
- Anchor 布局在高低 DPI 混用时有已知 bug，**微软到 .NET 8 才修**（PR #7956）
- .NET Framework 4.8 **拿不到这些修复**

结论：**不能依赖 WinForms 自动缩放**，所有运行时布局必须手动按 DPI 换算。

**2. 运行时 `SetBounds` 的坐标不会被 AutoScaleMode 缩放**

`AutoScaleMode` 只在控件"初始化"时缩放一次属性；之后代码里 `SetBounds(x, y, w, h)` 用的是**物理像素**。

**3. 无边框窗口（FormBorderStyle.None）要自己实现**

拖动、缩放、任务栏图标、最大化边界、DPI 变化响应，全部要自己写。

---

## 二、五条硬规则（违反任何一条都会出可视化 bug）

### 规则 1：禁止在事件里"捕获创建时的坐标"

```csharp
// ❌ 错：捕获的是创建那一刻的 Location（通常是 0,0）
Point home = b.Location;
b.MouseUp += delegate { b.Location = home; };

// ✅ 对：按下时现读当前坐标
Point pressAt = Point.Empty;
b.MouseDown += delegate { pressAt = b.Location; b.Location = (pressAt+1); };
b.MouseUp   += delegate { b.Location = pressAt; };
```

**踩坑记录**：按钮的"按下位移 1px"效果让「开始」按钮点一次就跳到左上角，还压在流程卡上。

### 规则 2：同一个控件不要同时用 `Anchor` 和手动 `SetBounds`

.NET Framework 下两者会互相覆盖（dotnet/winforms#8494）。

```csharp
// ❌ 错
btn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
btn.Location = new Point(x, y);      // 父容器尺寸变化时 Anchor 会重新算，覆盖你的值
// 而且父容器尺寸还是 0×0 时设 Anchor，位置会被算成负坐标 → 控件跑到左上角

// ✅ 对：二选一
//   A) 用 Anchor，初始位置一次算对，之后不手动改
//   B) 不用 Anchor，每次父容器变化时在 Relayout 里 SetBounds
```

**取舍**：这个项目统一用 **B（手动 Relayout）**，因为要精确控制居中布局。

### 规则 3：`Region`（圆角裁剪）必须跟尺寸联动

```csharp
// ❌ 错：只设一次，之后控件放大就被裁掉
c.Region = new Region(RoundRect(new Rectangle(0,0,c.Width,c.Height), 10));

// ✅ 对：SizeChanged 时重算
void RoundCorners(Control c, int radius)
{
    Action apply = delegate { c.Region = new Region(RoundRect(new Rectangle(0,0,c.Width,c.Height), radius)); };
    apply();
    c.SizeChanged += delegate { apply(); };
}
```

**踩坑记录**：窗口放大后，状态栏右侧整块变空白（圆角 Region 还是旧尺寸，超出部分被裁）。

### 规则 4：所有运行时布局常量必须按 DPI 换算

```csharp
int S(int v) { return (int)Math.Round(v * DeviceDpi / 96.0); }

// ❌ 错：200% 缩放屏上，这个 700 还是 700 物理像素（只有一半宽）
int CW = Math.Min(W - 120, 700);

// ✅ 对
int CW = Math.Min(W - S(120), S(700));
```

**并且**：`OnDpiChanged` 里要重新布局（拖到另一块 DPI 不同的屏幕时）。

### 规则 5：`Padding` 越界的控件会静默消失

WinForms 不会报错，只是不显示。所有坐标都要保证在父容器范围内。

**已踩**：关闭按钮 x=872 宽 32 → 超出 896 的状态栏 8px；配置页按钮 y=528 正好在 528 高的页面边界外。

---

## 三、改 UI 后的自检清单

改完任何界面代码，**逐条过**：

- [ ] 三个尺寸下都看过？`860×600`（最小）/ `900×650`（默认）/ `1500×950`（大）
- [ ] 每个按钮都点过一次？点了之后位置有没有跳
- [ ] 每个输入框都能点进去、能看到边框、能输入？
- [ ] 切一次深色/浅色主题？布局有没有被重置、内容有没有丢
- [ ] 窗口放大再缩小回来？控件有没有错位、有没有被裁
- [ ] 最大化 → 还原 → 再最大化？按钮图标和窗口状态是否同步
- [ ] 教程页搜索框输入关键字能定位？
- [ ] 日志页文字能看清（对比度）？
- [ ] 有 4K 屏的话拖过去看一次（没有就调系统缩放到 150% 测）

---

## 四、已知的结构性局限（要提前告诉用户）

| 局限 | 影响 | 能修吗 |
|---|---|---|
| WinForms 手写像素布局 | 每次改布局都要手动算坐标，容易重叠 | 换成 TableLayoutPanel/FlowLayoutPanel 能缓解，但工作量相当于重写 |
| .NET Framework WinForms 的 DPI 支持不全 | 极端 DPI（125%/175% 这种非整数倍）仍可能轻微错位 | 迁移到 WPF 或 .NET 8+ 才能根治 |
| RichTextBox 没有 `Padding` 属性 | 只能靠 `EM_SETRECT` Win32 消息设内边距 | 已用该方案解决 |
| RichTextBox 渲染 Markdown 表格 | 纯文本无法可靠对齐中英混排，只能改成"标签 + 各列值"形式 | 要真表格得换成 TableLayoutPanel 动态生成 |

---

## 五、如果要"重写一遍"会更省心的做法

按性价比排序：

1. **布局改用 `FlowLayoutPanel` + `TableLayoutPanel`** —— 不用手算坐标，窗口缩放自动适应
2. **圆角用自定义控件的 `OnPaint`**，而不是 `Region` —— 不会有裁剪边缘问题
3. **迁移到 .NET 8 + WinForms** —— 微软在这之后修了大部分 Anchor/DPI bug
4. **或换 WPF** —— 布局系统（Grid/StackPanel）+ 矢量渲染，DPI 天然适配，动效也好写

当前这套（.NET Framework + 手写坐标）能跑，但**每次改 UI 都要靠人工量坐标**，这是所有可视化 bug 的来源。

---

## 架构：WebView2 原生窗口（2026-11-22 定稿，取代 msedge --app）

### 为什么不再用 `msedge --app=URL`

一开始用 `msedge --app=http://127.0.0.1:38191/` 启动，遇到三个无法绕过的问题：

| 问题 | 表现 | 根因 |
|---|---|---|
| 任务栏图标糊 / 变形 | 32px 白底 + 橙色团块 | `--app` 的任务栏图标取的是**页面 favicon**，最大 32px，无论源图多大都会糊 |
| 窗口位置记不住 | 每次都在默认位置 | Edge 会复用已有的 app 窗口，**忽略 `--window-position` / `--window-size`** |
| 图标不刷新 | 改了 favicon 还是旧图标 | 窗口创建时图标就定了，复用窗口不会更新 |

### 现在的做法：WebForms + WebView2

```
Form（原生 WinForms 窗口）
 └─ WebView2 控件（Dock=Fill）→ 加载 http://127.0.0.1:38191/
```

| 好处 | 原因 |
|---|---|
| 任务栏图标清晰 | 用 `Form.Icon` + exe 的多尺寸 ICO，系统按 DPI **精确选取** 32×32 那一档 |
| 窗口位置精确 | 直接保存 `Form.Location/Bounds`，不依赖任何外部进程 |
| 不依赖 Edge | 只要装了 WebView2 Runtime（Win11 自带） |
| 关闭到托盘 | `FormClosing` 里 `Cancel=true` + `Hide()`，Claude 监控不断 |

### 单文件分发的实现

WebView2 需要三样东西，全部内嵌进 exe：

| 文件 | 处理方式 |
|---|---|
| `Microsoft.Web.WebView2.Core.dll` | 嵌入资源 → `AppDomain.AssemblyResolve` 从流加载 |
| `Microsoft.Web.WebView2.WinForms.dll` | 同上 |
| `WebView2Loader.dll`（原生） | 嵌入 → 启动时解压到 `%LOCALAPPDATA%\ClaudeSafeLauncher\wv2\` → `SetDllDirectory` 指过去 |

**关键顺序**（错了会 `FileNotFoundException`）：

```csharp
[STAThread]
static void Main(string[] args)
{
    AppDomain.CurrentDomain.AssemblyResolve += ResolveWv2;  // ① 先注册
    ExtractAll();                                            // ② 解压资源
    PrepareWv2Loader();                                      // ③ loader 落地 + SetDllDirectory
    StartApp(args);                                          // ④ 这个方法里才引用 WebView2 类型
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void StartApp(string[] args) { ... }
```

`StartApp` 必须标 `NoInlining`，否则 JIT 可能在 AssemblyResolve 注册前就去解析 WebView2 类型。

### WebView2 用户数据目录要改

默认会写到 **exe 同级目录** `<exe名>.WebView2\`，污染项目。必须显式指定：

```csharp
string dataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "ClaudeSafeLauncher", "wv2data");
var env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
await Web.EnsureCoreWebView2Async(env);
```

想重置主题/页签记忆 = 删 `%LOCALAPPDATA%\ClaudeSafeLauncher\wv2data`。

### 页面内 logo 的清晰度

内联 SVG 用整数坐标（viewBox 0 0 32 32），显示尺寸若不是 32 的整数倍，边缘会落在半像素上 → 糊。

解决：`.logo svg { shape-rendering: crispEdges; }`，并把尺寸设成 40px。

---

## 外部程序定位：一律自动搜索，绝不写死路径

这条规则对 **Clash Verge** 和 **Claude Desktop** 都适用。换台机器、换个安装盘符、改过安装目录，都不能让软件失效。

### Clash Verge

```
1. 运行中进程的 Path（最准）
2. %ProgramFiles%\Clash Verge\clash-verge.exe
3. %ProgramFiles(x86)%\Clash Verge\clash-verge.exe
4. %LOCALAPPDATA%\Programs\Clash Verge\clash-verge.exe
5. D:\ / E:\ 兜底
```
内核 `verge-mihomo.exe` 跟随 `clash-verge.exe` 所在目录，不单独写死。

配置目录同理：在 APPDATA / LOCALAPPDATA 下找含 `profiles.yaml` 的目录，兼容多种命名。

### Claude Desktop

8 步，按可靠性排序（详见教程第 12 节）：

```
① 用户手动指定的（存 launcher-config.json，最高优先）
② 注册表 App Paths\Claude.exe
③ 运行中的 Claude 进程（读 MainModule.FileName）
④ 注册表卸载项的 InstallLocation
⑤ 10 个常见固定路径
⑥ app-* 版本目录（取版本号最大）
⑦ WindowsApps 别名
⑧ 开始菜单 .lnk（解析 TargetPath）
```

实测 8 步全跑完 0.03 秒，可以每次启动都跑。

### 找不到时的处理（不能静默失败）

三个出路必须同时在 UI 上给到：

| 按钮 | 做什么 |
|---|---|
| 重新扫描 | 重跑搜索（刚装好/刚移动过时用） |
| 手动选择 | `OpenFileDialog` 选 exe，存进 `launcher-config.json`，下次优先 |
| 去下载 | 打开官方下载页 |

**并且**：主要动作（如"开始切网络"）之前要**先检查**，别让用户白走一遍流程才发现缺东西。

### 手动指定的路径失效了怎么办

`File.Exists` 检查不过就**跳过并记日志**，继续走自动搜索 —— 不能因为一条过期配置就卡死。

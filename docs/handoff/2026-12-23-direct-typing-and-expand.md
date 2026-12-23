# 交接：双击白条放大，Mac 呼出后直接输入

| 项目 | 内容 |
| --- | --- |
| 状态 | 待实现，代码还没有改 |
| 基于 | `main` 的 `64289dc`（2026-12-23）；已发布 Mac 0.1.16、Windows 0.1.15 |
| 先读 | [AGENTS.md](../../AGENTS.md)、[行为约定](../behavior.md) |
| 下一步 | 从任务一开始。任务二要新建签名证书，动手前先征得用户同意 |

两项任务互不依赖，可以分别实现和合并。接手、暂停或完成时，更新上面的状态，并在文末“进度”里加一行。

## 目标

1. **两端**：双击浮窗顶部的白条，窗口铺满屏幕；再双击恢复原来的大小。
2. **Mac**：按下呼出快捷键后不用点输入框，直接就能打字，包括使用中文输入法。

Windows 呼出后已经会定位输入框，不在这次范围内。

## 不做

- 不用系统全屏。Mac 的系统全屏会切到单独的桌面，浮窗就不能盖在其他窗口上。
- 不为放大新增快捷键、菜单项或设置。
- 不向网页注入脚本，不读取输入内容，不改 `NavigationPolicy` 和 `shared/`，不加依赖。
- 不放宽“页面里恰好有一个可编辑的多行输入框才聚焦”的规则。

## 任务一：双击白条放大（两端）

### 行为

| 操作 | 结果 |
| --- | --- |
| 双击白条 | 铺满窗口所在屏幕的可用区域，保留菜单栏、Dock 和任务栏 |
| 再次双击 | 恢复放大前的大小和位置；窗口已在另一块屏幕时，保持原大小并居中 |
| 放大后收起再呼出 | 保持放大，铺满鼠标所在的屏幕 |
| 放大后拖动白条 | 只移动窗口，不退出放大，也不保存 |
| 放大后拖边缘缩放 | 退出放大，把新的大小和位置保存为普通大小 |
| 退出后重开 | 恢复普通大小 |
| 单击白条 | 没有变化 |

拖动时不保存，是为了避免双击时手抖移动了一两个像素，就把铺满屏幕的尺寸存成普通大小，再也恢复不回去。

### Mac

改 `macos/Sources/TapAsk/ChatPanel.swift`：

- `PanelDragView.mouseDown`：`clickCount == 2` 时通知窗口切换放大，其余情况照旧调用 `performDrag`。
- `ChatPanel` 增加放大状态，只放在内存里。放大期间 `saveFrame()` 不保存，`savedFrame` 和 `PanelFrame` 始终是普通大小。
- 放大使用窗口所在屏幕的 `visibleFrame`；恢复沿用 `chatPanelFrame` 计算位置。
- `prepareForPresentation(screenFrame:visibleFrame:)`：处于放大状态时，直接铺满目标屏幕的 `visibleFrame`。
- 只在用户拖边缘缩放结束时（`windowDidEndLiveResize`）退出放大并保存。`windowDidMove` 和 `windowDidResize` 在程序调用 `setFrame` 时也会触发，不能用来判断。`LoginPopup.swift` 里的 `LoginPanel` 已有类似的区分方式。

### Windows

改 `windows/src/TapAsk/` 下的 `DragHandleForm.cs` 和 `MainForm.cs`：

- `DragHandleForm.OnMouseDown`：`e.Clicks == 2` 时通知 `MainForm` 切换放大，不调用 `MovePanel`。
- `MainForm` 增加放大状态。放大期间 `SaveFrame()` 不保存，`PlaceOnCursorScreen()` 直接使用目标屏幕的 `WorkingArea`。
- 直接设置 `Bounds`，不用 `WindowState.Maximized`：`ShowPanel()` 每次都会把它设回 `Normal`，`SaveFrame()` 也只在 `Normal` 时保存。把窗口拖到屏幕顶部可能触发系统最大化，所以恢复前先设回 `Normal`。
- 判断用户是否拖边缘缩放：`MainForm.WndProc` 收到 `WM_NCLBUTTONDOWN`（`0x00A1`）且命中边缘（10 到 17）时记下尺寸，`base.WndProc` 返回后再比较，变了才退出放大并保存。不要用 `ResizeEnd` 判断，移动窗口也会触发它，而且跨不同缩放比例的屏幕时尺寸会自动变化。
- 程序使用 `PerMonitorV2`。放大状态下换到缩放比例不同的屏幕，系统会再调整一次窗口大小，需要在 `DpiChanged` 处理完之后（例如用 `BeginInvoke`）重新铺满 `WorkingArea`。

### 测试

- **Mac**：在 `ChatPanelPresentationTests` 和 `ChatPanelTests` 中补充：双击放大与恢复、放大期间移动不改 `PanelFrame`、放大后收起再呼出、缩放结束后保存新大小、单击仍然只拖动。
- **Windows**：在 `LayeredOverlayInteractionTests` 中补充双击不进入系统拖动；用 `MainForm` 测试放大与恢复、放大期间 `PanelFrame` 不变。

## 任务二：Mac 呼出后直接输入

### 原因（已核实）

- 0.1.16 已有聚焦代码（`WebComposerFocus.swift`），但只在 TapAsk 有“辅助功能”权限时运行。App 从不提示授权，也没有入口，当前安装版没有这项权限，所以自动聚焦在上面没有运行过。
- 没有权限时，查询网页进程会返回 `-25211`。在不注入脚本的前提下，没有找到别的办法。
- 现在使用 ad-hoc 签名，系统按每次构建的哈希识别 App，更新后旧授权对不上新版本。用证书签名时，系统按 bundle id 和证书指纹识别，不随构建变化。
- 换成自签名证书应当不会挡住自动更新：实测证书不受信任时，签名校验仍能通过；按 Sparkle 源码，可以更换签名身份，前提是更新签名用的 Ed25519 密钥（`SUPublicEDKey`）不变。真实的更新过程还要验收。

第 1 步和第 2 步必须在同一个版本里发布，否则用户每次更新后都要重新授权。

### 第 1 步：固定签名身份

- **新建证书**：名称 `TapAsk Code Signing`，自签名，类型为代码签名，有效期 3650 天。用“钥匙串访问 › 证书助理 › 创建证书”，勾选覆盖默认值才能改有效期；默认只有 365 天，到期后不能继续签名。不要借用其他项目的证书。
- **备份**：由用户导出并保管，私钥和备份不进仓库。证书丢失后只能换新的，所有用户都要重新授权。
- **`build-app.sh`**：没有设置 `CODE_SIGN_IDENTITY` 时，钥匙串里有这张证书就使用它；没有就沿用 ad-hoc 并打印提示，保证 CI 和其他电脑仍能构建。
- **entitlement**：自签名证书同样没有 Team ID，仍需要 `disable-library-validation`。现在的条件是“ad-hoc 才添加”，要改成“不是 Developer ID 就添加”。漏改会加载不了 Sparkle，App 启动就崩溃，因此签名后必须实际启动一次。
- **`prepare-update.sh`**：拒绝用 ad-hoc 签名生成发布包。`codesign -d -r-` 的输出应包含 `certificate`，不能是 `cdhash`。
- **`build-debug-app.sh`**：保持 ad-hoc，不变。

### 第 2 步：引导授权

- 用户第一次呼出浮窗且没有权限时，弹一次系统授权框，用 `UserDefaults` 记录，之后不再自动弹。开机自启的后台启动和 DEBUG 版都不弹。
- 没有权限时，菜单栏右键菜单的设置区显示“开启呼出后直接输入…”，点击后请求授权并打开“系统设置 › 隐私与安全性 › 辅助功能”；有权限后不显示。入口加在 `AppDelegate.makeCurrentStatusMenu()`。
- 权限的查询和请求像 `updater` 一样从 `AppDelegate` 的初始化参数传入，测试时不弹系统窗口。
- Swift 6 下直接使用 `kAXTrustedCheckOptionPrompt` 会编译失败（并发检查），改用它的字符串值 `"AXTrustedCheckOptionPrompt"`，已试过可以编译。
- 从 ad-hoc 版升级的用户，系统设置里可能留着看似已打开、实际无效的旧 TapAsk 条目，需要删掉后重新开启。把这一步写进 README 和更新说明，不要替用户修改系统设置。

这一步会改变现有的“无权限时不弹系统授权框”约定，需要同步修改行为约定。

### 第 3 步：聚焦完成前暂存按键

现在 `ChatPanel.sendEvent` 收到按键就会取消聚焦。即使有权限，呼出后马上打字仍可能丢掉开头的字。改成：

- **开始**：`requestComposerFocus` 真正启动聚焦任务时。没有权限或页面还在加载时不暂存。
- **范围**：只暂存不带 ⌘ 和 ⌃ 的 `keyDown`。不写日志，不保存内容。
- **交回**：聚焦成功、失败，或满 0.5 秒时，按原顺序交给网页。满 0.5 秒且已有暂存按键时，同时取消聚焦，避免打字途中抢焦点。
- **点击鼠标或按 ⌘ 快捷键**：先交回已暂存的按键并取消聚焦，再处理这次操作。
- **收起、切换服务商或窗口失去前台**：直接丢弃。
- **中文输入法**：聚焦成功后，网页进程要过一会儿才把状态同步给 App。等 `webView.inputContext` 不为 `nil` 再交回按键，否则可能绕过输入法、直接出现英文字母；等待时间计入 0.5 秒。

### 测试

- 没有权限时首次呼出只请求一次；后台启动不请求；菜单项随权限出现和消失。
- 暂存按键按顺序交回；0.5 秒到时交回并取消聚焦；⌘ 快捷键不被暂存；收起后丢弃。
- 不带证书的环境仍能构建；`prepare-update.sh` 会拒绝 ad-hoc 签名。

## 还没验证的假设

| 假设 | 不成立时怎么办 |
| --- | --- |
| 六家网页呼出时都恰好有一个可编辑的多行输入框 | 记下是哪一家、有几个候选，交给用户决定，不自行放宽规则 |
| 第一次呼出时，输入框已经能被辅助功能接口查到 | 如果第一次失败、再次呼出成功，把 `WebComposerFocus.focus` 找到网页却没找到输入框时立即放弃，改成继续等到现有的 2 秒时限 |
| 系统授权框不会被置顶的浮窗挡住 | 先收起浮窗再请求授权 |
| 授权后下次呼出即可生效 | 提示用户重启 TapAsk |
| Windows 第一次点击进入系统拖动后，第二次仍能识别为双击 | 用 `SystemInformation.DoubleClickTime` 和 `DoubleClickSize` 自行判断两次按下 |

## 验证

Mac（需要能打开窗口的正常会话）：

```bash
macos/scripts/verify.sh
```

```bash
codesign -d -r- macos/build/TapAsk.app
```

Windows：

```powershell
windows/scripts/verify.ps1
```

推送后还要确认 GitHub Actions 的 Windows 检查通过。

**实现方手动检查**

- [ ] Mac 和 Windows 分别双击白条放大、恢复，连续操作 5 次后，大小和位置不变。
- [ ] 焦点在其他 App 时，双击白条也能放大；单击、拖动和右键菜单照旧。
- [ ] 用证书签名的 App 能正常启动。
- [ ] 授权后换成另一次构建的 App，菜单里不再出现“开启呼出后直接输入…”。

**用户验收**

- [ ] 六家网页呼出后立即打中文，开头的字不丢，原有草稿还在。
- [ ] 登录弹窗或查找栏打开时，不抢焦点。
- [ ] 从 0.1.16 自动更新到新版本，重新授权一次后，再次更新仍然有效。
- [ ] 两块屏幕（最好缩放比例不同）之间放大、收起、呼出和恢复都正常。

## 收尾

1. 更新 [行为约定](../behavior.md)：窗口大小与位置、呼出后的焦点、签名说明，以及对应的手动验收项。
2. 更新 README 的使用说明和授权步骤；更新 [开发与发布](../development.md) 的“打包与签名”。
3. 两端一起发 0.1.17，步骤见 [开发与发布](../development.md)。打标签和发布前先问用户。
4. 两项都验收后删除本文，历史保留在 Git 中。

## 进度

| 日期 | 执行 | 内容 |
| --- | --- | --- |
| 2026-12-23 | Claude | 查清原因，写好方案，没有改代码 |

# TapAsk 开发约定

给在这个仓库里写代码的 agent 看。任务单只写这一次要做什么；下面这些每次都适用，任务单不再重复。

## 先读

- `docs/behavior.md`：行为约定，以它为准。改了用户能看到的行为，同一次改动里把它同步更新。
- `README.md`：构建和发布说明。

## 不能做

- 默认禁止向网页注入脚本。唯一例外是 Mac 呼出浮窗时，允许 `WebComposerFocus` 用 `callAsyncJavaScript` 在 WebKit 隔离环境中执行一次固定脚本，仅用于聚焦当前服务商主文档中唯一可见、可编辑的多行聊天输入框。沿用 `LastPage` 的主机和路径限制，跳过登录页、弹窗和子框架。不读取聊天或输入内容，不修改草稿、不模拟按键、不发送消息，仅返回聚焦是否成功。
- 其他用途仍禁止执行脚本。不得使用 `evaluateJavaScript`、`WKUserScript`、WebMessage 或常驻脚本监听，不读取页面内容判断登录结果。Windows 仍禁止脚本注入，包括 `ExecuteScriptAsync` 和 `AddScriptToExecuteOnDocumentCreatedAsync`。
- 不放宽导航规则：不改 `NavigationPolicy` 的判断逻辑，不加后缀匹配。新增允许主机只能是精确主机，而且要有真机日志作依据，由任务单明确给出。
- 不改 `shared/`，除非任务单写了可以改。
- 不加依赖；已授权的 Sparkle 2.10.1，以及 Windows 的 WebView2、xUnit（含测试运行器和 SDK）和 Velopack 除外。
- 不提交、不推送、不切换分支。分支和提交由调度方负责。
- 不改系统或其他 app 的设置；本机 TapAsk 更新按下面的约定执行。
- TapAsk 日志只记主机名、阶段和结果，不记完整 URL、路径、查询参数、令牌或网页标题。用户于 2026-11-11 允许 Windows 的 Velopack 安装器、启动器和更新器在本机诊断日志中记录安装路径；该例外不包括网页地址或令牌。

## 构建和测试

在 `windows/` 下：

```powershell
dotnet build
dotnet test
scripts/verify.ps1
```

Windows 开发使用 .NET 10 SDK；GUI、网页登录、输入法和快捷键仍需在 Windows 会话中实测。

在 `macos/` 下：

```
swift build --disable-sandbox
swift test --disable-sandbox
scripts/build-app.sh
```

- 需要窗口或 WebKit 的测试在 Codex 沙盒里会超时。在沙盒里能编译就行，调度方会在沙盒外运行 `macos/scripts/verify.sh` 跑全量。
- 缓存目录写不进去时，把缓存路径指到 `macos/.build/` 下（`build-app.sh` 里有现成写法）。
- 新行为要有测试。修 bug 时，测试必须能在修之前的代码上失败；在最后的总结里写明你怎么确认了这一点。
- 本机 TapAsk 改动完成并通过适用检查后，直接覆盖 `/Applications/TapAsk.app`，必要时正常退出旧进程并重开新版，无须每次请求确认。本机只保留一个日常安装版本，保留网站登录数据和偏好设置。
- 真机账号和业务效果由用户验收，编译成功不能替代真机验证。上述更新授权不扩展到其他 app、系统设置或 Git 提交、推送、发布。

## 写法

- 名字写 `TapAsk`。
- 能放进 `TapAskCore` 的纯逻辑放进去，方便单元测试；AppKit 和 WebKit 相关的留在 `TapAsk`。
- 沿用现有结构。要做大范围的架构调整，先在总结里提出来，不要直接改。

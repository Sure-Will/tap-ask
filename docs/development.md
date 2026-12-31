# 开发与发布

TapAsk 的 macOS 和 Windows 版本分别使用原生实现。服务商列表在 `shared/providers.json`，导航规则的测试用例在 `shared/policy-cases.json`。具体行为和手工验收清单见 [行为约定](behavior.md)，Windows 开发方案见 [Windows 开发方案](windows-plan.md)。

## 版本号

两端共用一个版本号，写在仓库根目录的 `VERSION`，构建和打包脚本都从这里读取。每次正式发布两端一起升、一起重新打包，只改了一端也一样，不沿用另一端的旧安装包。

`macos/Info.plist` 不写版本号，由构建脚本填入；其中的 `CFBundleVersion` 是 Mac 内部的 build 号，每次发布加一。

## macOS

### 构建与测试

需要 Xcode Command Line Tools（Swift 6）。自动更新使用 [Sparkle 2.10.1](https://github.com/sparkle-project/Sparkle/releases/tag/2.10.1)，由 Swift Package Manager 获取。

在仓库根目录运行：

```bash
cd macos
swift build --disable-sandbox
swift test --disable-sandbox
scripts/build-app.sh
```

产物是 `macos/build/TapAsk.app`，同时包含 arm64 和 x86_64。在能打开窗口并运行 WebKit 的正常 macOS 会话中，也可以运行 `scripts/verify.sh` 完成全量检查。

`ChatPanelTests`、`NavigationDelegateTests` 和 `ProviderOrderWindowTests` 需要窗口与 WebKit；在沙盒中可以先跳过：

```bash
swift test --disable-sandbox --skip 'NavigationDelegateTests|ChatPanelTests|ProviderOrderWindowTests'
```

### 打包与签名

在 `macos/` 下运行 `scripts/make-dmg.sh`，会先构建应用，再生成并校验 `build/TapAsk-<版本>-macOS.dmg`。打包使用系统自带的 `hdiutil`。

构建脚本通过 `CODE_SIGN_IDENTITY` 指定签名身份，默认使用 ad-hoc 签名。此时主应用的 Hardened Runtime 签名包含 `disable-library-validation` entitlement，以便加载 Sparkle；使用证书签名时不添加该 entitlement。当前发布包没有 Developer ID 签名或 Apple 公证。

菜单栏图标和应用图标的图形定义在 `macos/Sources/TapAskCore/BrandMark.swift`。修改后运行 `scripts/make-icons.sh` 重新生成应用图标。

### 准备自动更新

发布更新前，更新根目录的 `VERSION`，并递增 `macos/Info.plist` 中的 `CFBundleVersion`。Sparkle 的 Ed25519 私钥保存在登录钥匙串，账号为 `io.github.sure-will.tap-ask.updates`；公钥写入应用的 `SUPublicEDKey`，并用于在解包前验证更新签名。私钥不进入仓库，应沿用并妥善备份现有密钥；丢失后会影响已有安装的后续更新。

在 `macos/` 下运行：

```bash
scripts/prepare-update.sh
```

脚本生成并签名 DMG，在 `build/updates/` 中准备 `appcast.xml`、DMG、SHA-256 校验文件，以及内容相同、文件名固定的 `TapAsk-macOS.dmg`（供 README 下载链接使用），不会上传或发布。签名后不要修改 DMG。更新源是 [最新正式 Release 的 appcast](https://github.com/Sure-Will/tap-ask/releases/latest/download/appcast.xml)。

## Windows

### 构建与测试

需要 Windows x64、.NET 10 SDK 和 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)。在 Windows 上运行：

```powershell
cd windows
.\scripts\verify.ps1
```

脚本会构建、测试并生成自包含的 x64 程序到 `windows/build/app/`，也会查找仓库 `private/dotnet/` 下的 SDK。如果程序正在运行，可以换一个输出目录：

```powershell
.\scripts\verify.ps1 -OutputDirectory "$PWD\build\verify"
```

### 打包

本地打包需要 Velopack 的 `vpk` 1.2.161，可将它放在 PATH 中或安装到仓库的 `private/vpk/`。以下命令只生成本地产物，不上传或发布：

```powershell
.\scripts\pack.ps1
```

版本号默认取自 `VERSION`，只有本地测试升级时才用 `-Version` 指定其他版本。产物位于 `windows/build/releases/`，包括 `TapAsk-win-Setup.exe`、便携包、Windows 更新清单、更新包和 SHA-256 校验文件。

推送 `v*` 标签时，GitHub Actions 会先核对标签与 `VERSION`，再打包并上传构建产物 `TapAsk-windows`，保留 14 天；也可以在 Actions 页面手动运行。CI 不创建或发布 Release。

`pack.ps1` 先由 Velopack 打包自带 .NET 10 的主程序，再把原生安装器原样嵌入 `TapAsk.Setup.exe`。目录选择和旧数据迁移使用 [Windows 自带的 .NET Framework](https://learn.microsoft.com/zh-cn/dotnet/framework/install/on-windows-and-server)（`net462`），无需再带一份 .NET 10。脚本会检查外层增加的体积是否在 1 MiB 以内。便携版、更新包和清单仍由 Velopack 生成。

Windows 构建同时编译安装前端的 `net462` 和 `net10.0-windows` 两个目标，后者供现有测试项目引用。前者直接编入 `TapAsk.Core` 的目录校验和数据迁移源码。开发机未安装 4.6.2 目标包时，使用系统自带的 Framework 程序集编译。

`dotnet build` 会编译安装前端，正式安装 EXE 必须通过 `scripts/pack.ps1` 生成。安装器支持 `--installto <目录>` 和 `--silent`；静默模式不显示界面、不启动程序。已有安装沿用原目录；安装前须退出 TapAsk。安装升级、开机自启、真实账号迁移及整机关机仍需实机验收。

## 正式发布

macOS 和 Windows 共用一个正式 Release，版本号必须一致：

1. 更新 `VERSION`，递增 `CFBundleVersion`，提交后打上对应的 `v<版本>` 标签并推送。
2. 在 Mac 上运行 `macos/scripts/prepare-update.sh`；从该标签的 Actions 运行中下载 `TapAsk-windows`。
3. 将两端这一版的全部产物放进同一个空目录，在仓库根目录检查：

   ```bash
   scripts/check-release.py <目录> --tag v<版本>
   ```

   缺少文件、混入旧版文件，或标签、安装包、更新清单、校验值对不上时，检查会失败，此时不能发布。
4. 将目录中的文件全部上传到 Release 草稿，核对附件后再发布并设为 Latest。

更新说明分“Mac”和“Windows”两栏；没有改动的一端写“本次无功能变化，仅同步版本号”。

README 的下载链接固定指向 Latest，发版后不用修改。因此每个 Latest Release 都必须包含 `TapAsk-macOS.dmg`、`TapAsk-win-Setup.exe` 和 `TapAsk-win-Portable.zip`。

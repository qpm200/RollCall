# RollCallApp.WinUI3（随机点名助手 WinUI 3 现代版）

基于 **.NET 10 + Windows App SDK 2.7.2 + WinUI 3 (Fluent Design 2)** 构建的现代化桌面版本，与传统 WinForms 版共享同一份 [`RollCallCore`](../RollCallCore) 业务逻辑与 `# 姓名` 注释持久化规则。

## 主要特性

- **Fluent Design 2 视觉体验**：`MicaBackdrop` 材质、自定义精简标题栏、圆角悬浮卡片与 `35/38` 参与人数胶囊。
- **深浅主题动态切换**：支持 **跟随系统 / 浅色 / 深色** 三态切换，主窗体、名册管理窗体、修改标题窗体与标题栏按钮同步刷新。
- **独立副窗体设计**：
  - `RosterManagerWindow`（`440×590`）：三栏 KPI 统计卡、按姓名/序号实时搜索、`仅看已划掉` 筛选、单击任意行划掉/恢复（红色删除线 + `已划掉` 徽章）、`全部恢复`、点击文件名徽章一键在文件资源管理器中定位 `.txt`。
  - `ChangeTitleWindow`（`420×156`）：自动全选，支持 `Enter` 确定、`Esc` 取消。
- **多屏高 DPI 边缘自动隐藏**：基于 `AppWindow`、`DisplayArea` 与 `GetDpiForWindow`，靠近上/左/右边缘保留 `6px` 露边，鼠标移近 `50px` 自动唤出；打开副窗体时自动暂停贴边隐藏。
- **免打包 + 双模式名单路径**：
  - 采用 Unpackaged 部署（`WindowsPackageType=None`），免 MSIX 证书；
  - 优先读写可执行文件同目录的 `随机点名助手.txt`；若安装于只读目录且无写入权限，自动无缝回退至 `%LocalAppData%\RollCall\随机点名助手.txt`。
- **系统应用安装器（Inno Setup）**：位于 `Installer/RollCallWinUI3.iss`，支持安装到 `Program Files\随机点名助手`、注册到开始菜单与 Windows「设置 → 应用」（支持标准卸载）、可选桌面快捷方式与开机自启，并对 `随机点名助手.txt` 赋予普通用户修改权限且在升级/卸载时自动保留用户已有班级名单。

## 本地构建与打包（Windows）

需要安装 **.NET 10 SDK** 与 **Windows App SDK / Windows SDK Build Tools**（Visual Studio 或 `dotnet` CLI 自动还原 NuGet 包）：

```powershell
# 还原并编译 x64 Release
dotnet build RollCallApp.WinUI3/RollCallApp.WinUI3.csproj -c Release -p:Platform=x64

# 发布免打包自包含便携版（内置 .NET 10 与 Windows App SDK，免装运行时）
Remove-Item -Recurse -Force RollCallApp.WinUI3/obj -ErrorAction SilentlyContinue
dotnet publish RollCallApp.WinUI3/RollCallApp.WinUI3.csproj -c Release -r win-x64 --self-contained true `
  -p:WindowsAppSDKSelfContained=true -p:WindowsPackageType=None -p:PublishTrimmed=false `
  -p:DebugType=None -p:DebugSymbols=false -o artifacts/RollCall-winui3-win-x64-self-contained

# 编译系统应用安装器（需安装 Inno Setup 6）
"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" `
  "/DSourceDir=$(Resolve-Path artifacts/RollCall-winui3-win-x64-self-contained)" `
  "/DOutputDir=$(Resolve-Path .)\artifacts\RollCall-winui3-win-x64-installer" `
  "/DAppVersion=3.0.0" `
  RollCallApp.WinUI3\Installer\RollCallWinUI3.iss
```

## 系统要求

- Windows 10 版本 2004（Build 19041）及以上，推荐使用 Windows 11 以获得原生 Mica 与圆角效果。
- 便携版与安装器均已内置运行时，目标电脑无需额外安装 .NET 或 Windows App SDK。

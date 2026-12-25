# RollCallApp.WinUI3（随机点名助手 WinUI 3 现代版）

基于 **.NET 10 + Windows App SDK 2.7.2 + WinUI 3 (Fluent Design 2)** 构建的现代化桌面版本，与传统 WinForms 版共享同一份 [`RollCallCore`](../RollCallCore) 业务逻辑与 `# 姓名` 注释持久化规则。

## 主要特性

- **原生 Windows 11 窗口特性**：
  - 全窗口统一采用 WinUI 3 官方 `<TitleBar>` 控件，自动对齐系统标题按钮高度（`Standard` 32px / `Tall` 48px）、`AppWindowTitleBar.PreferredTheme`、`RightHeader` 交互透传区域与窗口失活变暗效果；
  - `MicaBackdrop` 材质（Windows 10 自动回退至 `DesktopAcrylicBackdrop`），无透传遮挡与硬编码颜色；
  - 主窗体（`500×184`）保留原生最小化与关闭按钮，标题栏提供「窗口置顶」（`Alt+P`）快速切换与 `Subtitle` 实时显示当前可抽取比例（如 `36/38 可抽`）；
  - 副窗体通过 Win32 Owner（`GWLP_HWNDPARENT`）+ `OverlappedPresenter.IsModal` + `IsShownInSwitchers = false` 与主窗体绑定模态所有权，不产生多余任务栏图标。
- **777 滚轮抽取动效与新视觉体系**：
  - 全新 Windows 11 Fluent 三滚轮蓝底图标（`16/24/32` 像素对齐简化版 + `48/64/128/256` 高清版）与应用内 2D 扁平极简浅/深双主题空状态插画；
  - 无框融合卡片内由共享引擎 `SlotReelPresenter` 驱动 60/120fps 纵滚，包含错峰 C¹ 蓄力吸气、动态滚动字位磁吸融合/分裂（`4→3`、`2→3`、`3→4`、`3→2`）、欠阻尼弹簧（`ζ=0.80, ω=9.2`）逐字定格、主题色柔闪与整组微弹；
  - 菜单提供「滚轮抽取动画」开关，并自动遵循 Windows 系统 `UISettings.AnimationsEnabled` 动效偏好。
- **官方 Fluent Design 2 排版与细节**：
  - 统一使用 `Segoe UI Variable` + `Microsoft YaHei UI` 字阶、系统 `AccentFillColorDefaultBrush` 复选框（原生 `<CheckBox>`）、`SystemFillColorCriticalBrush` 语义状态、全宽原生模态底部操作栏及 16px 对齐的 `Segoe Fluent Icons`；
  - 支持主界面与菜单 `Ctrl+M`（名册管理）、`Ctrl+T`（修改标题）、`Alt+P`（置顶切换）、`Space`（点名/停止）、名册管理 `Ctrl+F`（搜索）/ `Ctrl+S`（保存）/ `Esc`（取消）。
- **独立副窗体设计**：
  - `RosterManagerWindow`（`480×640`，可调整大小且带最小尺寸限制）：三栏 KPI 统计卡、`AutoSuggestBox` 搜索框、`仅看已划掉` 筛选、双主题扁平极简无结果插画引导、原生 `CheckBox` 单击划掉/恢复（红色删除线 + `已划掉` 徽章）、`全部恢复`，标题栏右侧提供一键打开名单文件所在位置按钮；
  - `ChangeTitleWindow`（`420×248`）：原生 `ContentDialog` 风格底部等宽按钮条、标签输入框、一键「恢复默认」、自动全选，支持 `Enter` 确定、`Esc` 取消。
- **深浅主题动态切换**：支持 **跟随系统 / 浅色 / 深色** 三态切换，标题栏按钮、所有打开窗体及 `MenuFlyout` 同步刷新并适配高对比度模式。
- **多屏高 DPI 边缘自动隐藏**：基于 `AppWindow`、`DisplayArea.WorkArea` 与 `GetDpiForWindow`，靠近上/左/右边缘保留 `6px` 露边，鼠标移近 `50px` 自动唤出；可在菜单中开关「贴边自动隐藏」，打开菜单或副窗体时自动暂停贴边隐藏。
- **极简无背桌面悬浮安装器 / 卸载器（替代 Inno Setup）**：
  - 与主程序共享同一份 `.NET 10` + `Windows App SDK` 运行时，经 `RollCallSetupBootstrapper`（~35 KB `net48` 引导壳 + 尾部 ZIP Overlay）封装为单个 `RollCall-WinUI3-Setup-x64.exe`；
  - 无边框每像素透明悬浮窗，空白区可直接拖拽；5 步极简流程（`安装位置` → `安装选项` → `初始名单` URL/本地 TXT 预检并拷贝至程序自有目录 → `进行安装` 复用 777 滚轮呈现 `0% → 10.0% → 100%` 字位分裂融合 → `安装完成`），并注册至 Windows「设置 → 应用」唤起同款悬浮卸载（默认保留学生名单）。

## 本地构建与打包（Windows）

需要安装 **.NET 10 SDK** 与 **Windows App SDK / Windows SDK Build Tools**（Visual Studio 或 `dotnet` CLI 自动还原 NuGet 包）：

```powershell
# 还原并编译 x64 Release
dotnet build src/RollCallApp.WinUI3/RollCallApp.WinUI3.csproj -c Release -p:Platform=x64

# 发布免打包自包含便携版（内置 .NET 10 与 Windows App SDK，免装运行时）
Remove-Item -Recurse -Force src/RollCallApp.WinUI3/obj -ErrorAction SilentlyContinue
dotnet publish src/RollCallApp.WinUI3/RollCallApp.WinUI3.csproj -c Release -r win-x64 --self-contained true `
  -p:WindowsAppSDKSelfContained=true -p:WindowsPackageType=None -p:PublishTrimmed=false `
  -p:DebugType=None -p:DebugSymbols=false -o artifacts/RollCall-winui3-win-x64-self-contained

# 单独调试悬浮安装器 / 卸载器界面
.\artifacts\RollCall-winui3-win-x64-self-contained\随机点名助手.exe --setup
.\artifacts\RollCall-winui3-win-x64-self-contained\随机点名助手.exe --uninstall
```

## 系统要求

- Windows 10 版本 2004（Build 19041）及以上，推荐使用 Windows 11 以获得原生 Mica、透明悬浮与圆角效果。
- 便携版与单文件安装器均已内置运行时，目标电脑无需额外安装 .NET 10 或 Windows App SDK。

## 一键导出真实 UI 截图（`--capture-ui`）

在 Windows 10/11 本机运行以下命令，程序会通过 WinUI 3 原生 `RenderTargetBitmap` + `BitmapEncoder` 自动导出主程序（待机/定格/滚动中/空状态/名册管理/修改标题）及悬浮安装器全流程的真实高清 PNG：

```powershell
.\artifacts\RollCall-winui3-win-x64-self-contained\随机点名助手.exe --capture-ui artifacts\winui3-screenshots --roster samples\随机点名助手.txt
```


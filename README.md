![随机点名助手 (RollCall)](docs/banner.png)

# 随机点名助手 (RollCall)

原版 VB6《随机点名助手》的 C# 复刻项目，并在 `plan-b` 分支完成了核心逻辑解耦、**名册管理窗口（划掉/恢复 + `# 姓名` 注释回写）**以及**经典 WinForms / 现代 WinUI 3（777 滚轮逐字揭晓 + 极简无背悬浮安装器）**多版本并行架构：所有客户端共享同一份多目标核心库 `RollCallCore`，并配套多目标 xUnit 单元测试与 GitHub Actions CI。

## 目录结构

| 路径 | 说明 |
|------|------|
| `RollCall.sln` | Visual Studio 17 解决方案文件，包含以下 7 个项目 |
| `RollCallCore/` | 核心类库（`net40;net6.0;net10.0`），提供 `RosterEntry`、`RosterFileData`、`INameLoader`、`IRosterStore`、`TextFileNameLoader`、`IRollCallService`、`MemoryRollCallService` |
| `RollCallApp/` | 经典 WinForms 桌面端（`net40;net6.0-windows`），复古浅黄/淡紫风格，含 `RosterManagerForm` |
| `RollCallApp.Net10/` | 现代重构 WinForms 桌面端（`net10.0-windows`），`PerMonitorV2`、零 P/Invoke、构造函数注入，含高 DPI `RosterManagerForm`，详见 [RollCallApp.Net10/README.md](RollCallApp.Net10/README.md) |
| `RollCallApp.WinUI3/` | 现代化 WinUI 3 桌面端（`net10.0-windows10.0.19041.0`），Fluent Design 2 / Mica / 777 滚轮抽取动效 / 新版品牌图标与扁平空状态 / 独立名册管理窗体 + 内置极简无背桌面悬浮安装/卸载向导，详见 [RollCallApp.WinUI3/README.md](RollCallApp.WinUI3/README.md) |
| `RollCallSetupBootstrapper/` | 轻量 `net48` 单文件自解压引导壳（~35 KB，含 UAC 提权清单与新版图标），与 `RollCallApp.WinUI3` 共享运行时打包成单个 `RollCall-WinUI3-Setup-x64.exe` |
| `RollCallCore.Tests/` | xUnit 单元测试项目（`net6.0;net10.0`），覆盖编码探测、`# 注释` 读写往返、滚动定时器、并发启停、防连续重复、彩蛋隔离、777 滚轮物理曲线及单文件 SFX 打包往返 |
| `IconGen/` | WinForms 旧版多尺寸 `.ico` 生成工具（`net6.0-windows`） |
| `随机点名助手.txt` | 根目录提交的“24计2”班级名单示例文件 |
| `UI设计/`、`反编译项目/` | 原版 VB6 反编译与界面设计历史参考目录 |
| `12.txt`、`random_name_picker_ui.py` | 历史参考文件与原型脚本 |

> 教学文档见 [RollCallApp/随机点名助手教学文档.md](RollCallApp/随机点名助手教学文档.md)；`.NET 10` WinForms 说明见 [RollCallApp.Net10/README.md](RollCallApp.Net10/README.md)；WinUI 3 与安装器说明见 [RollCallApp.WinUI3/README.md](RollCallApp.WinUI3/README.md)。

## 三版本对比

| 维度 | `RollCallApp` (`net40;net6.0-windows`) | `RollCallApp.Net10` (`net10.0-windows`) | `RollCallApp.WinUI3` (`net10.0-windows10.0.19041.0`) |
|------|------|------|------|
| 适用系统 | Win7+ / 老旧教室电脑 | Win10 / Win11 通用轻量版 | Win10 2004+ / **Win11 原生 Fluent 体验** |
| 视觉风格 | 经典复古浅黄 `#FFFFC0` / 淡紫 `#C0C0FF` | 同复古风格 + PerMonitorV2 高 DPI | **Mica 材质**、圆角卡片、浅/深/跟随系统、**777 滚轮逐字揭晓**、扁平极简空状态 |
| 名册管理 | `RosterManagerForm`（自绘 `ListBox` 红线删除线） | 高 DPI `RosterManagerForm` | 独立 `RosterManagerWindow`（三栏统计卡 + `ListView` 红线删除线 + 文件定位） |
| 边缘自动隐藏 | 主屏 1000ms 轮询（5px 露边） | 多屏 `Screen.FromControl`（200ms，5px 露边） | `AppWindow` + `DisplayArea` 多屏 DPI（200ms，6px 露边） |
| 互操作 / 部署 | P/Invoke（`SetWindowPos` 等） | 零 P/Invoke 单文件 | 免打包便携版 + **极简无背悬浮 WinUI 3 单文件安装器** |

## 功能与特性

- **777 滚轮抽取动效（WinUI 3 专属）**：无框融合卡片内逐字纵滚，支持错峰蓄力起转、动态滚动字位磁吸融合/分裂（`4→3`、`2→3`、`3→4`、`3→2`）与欠阻尼弹簧逐字定格；菜单支持开关「滚轮抽取动画」并自动遵循 Windows 系统动效设置。
- **名册管理窗口（全版本同步）**：
  - 右键菜单点击「名册管理...」（WinUI 3 标题栏亦提供快捷图标按钮）即可查看完整已读名册与实时统计（总人数 / 参与抽取 / 已划掉）。
  - 单击任意学生行（或 WinForms 中按空格）即可划掉/恢复，划掉行显示**红色贯穿删除线与 `[已划掉]` 标识**，并即时移出抽取列表。
  - 支持按姓名关键字或序号实时搜索、`仅看已划掉` 筛选、`全部恢复`。
  - 保存时以 **`# 姓名`** 注释格式写回原 `.txt` 文件（保留原编码与换行符），重启后状态不丢失且可随时恢复。
- **边缘自动隐藏与唤出**：靠近屏幕上、左、右边缘且鼠标移开时自动隐藏；打开名册管理或修改标题弹窗期间自动暂停贴边隐藏。
- **多编码名单自动识别**：按 `UTF-8 BOM` → `UTF-16 LE BOM` → `UTF-16 BE BOM` → 严格 `UTF-8` → `GB18030`（`net6.0`/`net10.0`）/ 系统默认编码（`net40`）顺序探测。
- **防连续重复与彩蛋隔离**：人数大于 1 时避免连续两次抽中同一人；保留原版彩蛋（排除 `孙笑川`；有未划掉的 `曾沛洋` 且完整名册无 `罗宇豪` 时自动补充 `罗宇豪`；未划掉的 `陈文俊` 享有 25% 额外命中率）。划掉 `陈文俊` 或 `罗宇豪` 后不会误触发或复活。

## 名单文件说明

程序启动时会读取与可执行文件**同名、扩展名为 `.txt`** 的名单文件（默认为 `随机点名助手.txt`；WinUI 3 安装器导入远程 URL 或本地 TXT 时也会完整拷贝至程序自有目录中，升级覆盖前自动备份 `.bak`；若目录只读则保存时自动回退至 `%LocalAppData%\RollCall\随机点名助手.txt`）：

- 每行填写一个姓名，自动去除首尾空白及 BOM，忽略空行；
- 以 `#` 开头的行视为**已划掉**（例如 `# 陈文俊`），加载进名册管理界面但不参与抽取；
- 若文件缺失或总名册为空（含全员划掉时**不会**回退），才回退至内置示例名单（`张三`、`李四`、`王五`、`赵六`、`钱七`、`孙八`、`周九`、`吴十`）。

## 构建、测试与成品包

在 Windows 环境下安装 `.NET SDK 6.0`、`8.0` 与 `10.0` 后，在仓库根目录执行：

```powershell
# 还原依赖
dotnet restore RollCall.sln

# 编译 Release 版本（包含全部 7 个项目）
dotnet build RollCall.sln -c Release --no-restore

# 运行多目标核心层单元测试（net6.0 与 net10.0）
dotnet test RollCallCore.Tests/RollCallCore.Tests.csproj -c Release --no-build --verbosity normal
```

### GitHub Actions 产物清单

每次推送到 `plan-b` / `main`（或推送 `v*` 标签发布 GitHub Release）后，CI 会在 `windows-latest` 上输出全套成品包与实机截图：

| Artifact 名称 | 目标框架 | 运行时形态 | 说明 |
|---|---|---|---|
| `RollCall-net40-x86` | `net40` | Windows 自带 | 复古 WinForms 目标程序 |
| `RollCall-net6.0-win-x64-framework-dependent` | `net6.0-windows` | 框架依赖（单文件） | 轻量版，需 .NET 6 Desktop Runtime |
| `RollCall-net6.0-win-x64-self-contained` | `net6.0-windows` | **内置运行时（单文件）** | 双击即用 |
| `RollCall-net10.0-win-x64-framework-dependent` | `net10.0-windows` | 框架依赖（单文件） | 现代重构 WinForms 轻量版 |
| `RollCall-net10.0-win-x64-self-contained` | `net10.0-windows` | **内置运行时（单文件）** | 现代重构 WinForms，双击即用 |
| `RollCall-winui3-win-x64-self-contained` | `WinUI 3 (.NET 10)` | **免打包便携版** | 内置 .NET 10 + Windows App SDK，解压即用 |
| `RollCall-winui3-win-x64-installer` | `WinUI 3 (.NET 10)` | **极简无背悬浮单文件安装器** | `RollCall-WinUI3-Setup-x64.exe`，共享运行时 SFX，含 5 步向导、`0%→10.0%→100%` 滚轮进度与同款悬浮卸载 |
| `RollCall-winforms-ui-screenshots` | `WinForms (.NET 10)` | **真实 UI 截图（PNG）** | CI 自动通过 `DrawToBitmap` 导出 5 张真实窗口截图 |
| `RollCall-winui3-ui-screenshots` | `WinUI 3 (.NET 10)` | **真实 UI 截图（PNG）** | CI 自动导出主程序（含滚轮/扁平空状态）与悬浮安装器全流程真实截图 |

### 一键导出真实 UI 截图（`--capture-ui`）

- WinForms（`RollCallApp.Net10`）：`随机点名助手.exe --capture-ui ui-screenshots --roster 随机点名助手.txt`
- WinUI 3（`RollCallApp.WinUI3`，需 Windows 10/11 桌面会话）：`随机点名助手.exe --capture-ui winui3-screenshots --roster 随机点名助手.txt`

### 重新生成应用图标（`IconGen`）

```powershell
dotnet run --project IconGen
```

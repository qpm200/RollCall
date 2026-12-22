# 随机点名助手 (RollCall)

原版 VB6《随机点名助手》的 C# WinForms 复刻项目，并在 `plan-b` 分支完成了核心逻辑解耦与 `.NET 10` 双版本并行架构：将名单读取、编码检测、定时滚动与抽取规则下沉至多目标核心库 `RollCallCore`，同时维护 `RollCallApp`（`net40`）与 `RollCallApp.Net10`（`net10.0-windows`），并配套多目标 xUnit 单元测试与 GitHub Actions CI。

## 目录结构

| 路径 | 说明 |
|------|------|
| `RollCall.sln` | Visual Studio 17 解决方案文件，包含以下 5 个项目 |
| `RollCallCore/` | 核心类库（多目标 `net40;net6.0;net10.0`），提供 `INameLoader`、`TextFileNameLoader`、`IRollCallService`、`MemoryRollCallService` |
| `RollCallApp/` | WinForms 桌面端（多目标 `net40;net6.0-windows`），负责窗口置顶、边缘自动隐藏、右键菜单与 UI 呈现 |
| `RollCallApp.Net10/` | 现代化 WinForms 桌面端（`net10.0-windows`），启用 PerMonitorV2、零 P/Invoke 与构造函数依赖注入，详见 [RollCallApp.Net10/README.md](RollCallApp.Net10/README.md) |
| `RollCallCore.Tests/` | xUnit 单元测试项目（多目标 `net6.0;net10.0`），覆盖编码检测、滚动定时器、并发启停、防连续重复及彩蛋规则 |
| `IconGen/` | 多尺寸 `.ico` 生成工具（`net6.0-windows`） |
| `UI设计/`、`反编译项目/` | 原版 VB6 反编译与界面设计历史参考目录 |
| `12.txt`、`random_name_picker_ui.py` | 历史参考文件与原型脚本 |

> 教学文档见 [RollCallApp/随机点名助手教学文档.md](RollCallApp/随机点名助手教学文档.md)；`.NET 10` 迁移细节见 [RollCallApp.Net10/README.md](RollCallApp.Net10/README.md)。

## 双版本对比

| 维度 | `RollCallApp` (`net40`，传统版) | `RollCallApp.Net10` (`net10.0-windows`，现代版) |
|------|------|------|
| 运行时与语言 | .NET Framework 4.0（x86），传统 C#，无 Nullable | .NET 10，C# `latest`，开启 `Nullable` 与 `ImplicitUsings` |
| DPI 与多屏 | 无显式高 DPI 模式，边缘隐藏仅按 `Screen.PrimaryScreen`（1000ms 轮询） | `PerMonitorV2`、`AutoScaleMode.Dpi`，独立 `EdgeAutoHideController` 支持多屏/负坐标（200ms 轮询） |
| 核心计时与锁 | `RollCallCore` (`net40`/`net6.0`)：`System.Timers.Timer` (50ms) + `object` 锁 + `new Random()` | `RollCallCore` (`net10.0`)：`PeriodicTimer` (50ms) + `System.Threading.Lock` + `Random.Shared` + `sessionId` 防竞态 |
| 名单解析 | `Split` 拆分 + `Encoding.Default`（`net40`）/ `GB18030`（`net6.0`）回退 | `AsSpan()` 跳过 BOM + `EnumerateLines()` 逐行解析 + `GB18030` 回退 |
| Win32 互操作 | 使用 `SetWindowPos`、`GetCursorPos`、`DestroyIcon` | 零 P/Invoke（`TopMost = true`、`Cursor.Position`、内嵌资源加载） |
| 依赖与资源 | 窗体内直接实例化服务，单文件实现 | 构造函数注入 `IRollCallService` / `INameLoader`，按职责拆分并统一释放资源 |

## 功能与特性

- **紧凑置顶悬浮窗**：客户区 `494×72`，启动后保持置顶（`net40` 调用 `SetWindowPos`，`net10.0-windows` 使用 `TopMost = true`）。
- **边缘自动隐藏与唤出**：靠近屏幕上、左、右边缘且鼠标移开时自动隐藏，仅保留 `5px` 可见边距；鼠标移至距边缘 `50px` 内自动恢复显示。
- **右键菜单**：支持“作者主页”与“改变标题”（自定义主窗体标题）。
- **多编码名单自动识别**：`TextFileNameLoader` 单次读取字节并按 `UTF-8 BOM` → `UTF-16 LE BOM` → `UTF-16 BE BOM` → 严格 `UTF-8` 无 BOM → `GB18030`（`net6.0`/`net10.0`）/ 系统默认编码（`net40`）顺序检测。
- **跨线程安全更新**：`RollCallCore` 以 50ms 周期驱动滚动（`net40`/`net6.0` 为 `System.Timers.Timer`，`net10.0` 为 `PeriodicTimer` + `sessionId`），窗体通过 `BeginInvoke` 安全更新 UI，关闭时统一清理定时器和服务资源。
- **防连续重复**：名单人数大于 1 时，连续两次停止点名结果不重复（最多重试 100 次）。
- **保留的点名彩蛋规则**：
  - 自动排除 `孙笑川`；
  - 名单中存在 `曾沛洋` 且不存在 `罗宇豪` 时，自动补充 `罗宇豪`；
  - 名单中存在 `陈文俊` 时，停止点名有 25% 额外概率优先命中 `陈文俊`（仍受防连续重复规则约束）。

## 名单文件说明

程序启动时会读取与可执行文件**同名、扩展名为 `.txt`** 的名单文件（构建后默认为 `随机点名助手.txt`，由 `RollCallApp/RollCallApp.txt` 复制到输出目录）：

- 每行填写一个姓名，自动去除首尾空白及 BOM，忽略空行；
- 支持 UTF-8（带/不带 BOM）、UTF-16 LE/BE（带 BOM）、GB18030 / ANSI；
- 若文件缺失、为空或过滤后无有效姓名，自动回退到内置默认示例名单（`张三`、`李四`、`王五`、`赵六`、`钱七`、`孙八`、`周九`、`吴十`）。

## 构建、测试与发布

在 Windows 环境下安装 `.NET SDK 6.0`、`8.0` 与 `10.0` 后，在仓库根目录执行：

```powershell
# 还原依赖
dotnet restore RollCall.sln

# 编译 Release 版本（包含 RollCallCore、RollCallApp、RollCallApp.Net10、RollCallCore.Tests、IconGen）
dotnet build RollCall.sln -c Release --no-restore

# 运行多目标核心层单元测试（net6.0 与 net10.0）
dotnet test RollCallCore.Tests/RollCallCore.Tests.csproj -c Release --no-build --verbosity normal
```

### 运行与发布 `RollCallApp.Net10`

```powershell
# 直接运行 .NET 10 WinForms 桌面端
dotnet run --project RollCallApp.Net10/RollCallApp.Net10.csproj

# 可选：发布单文件（框架依赖，需目标机已安装 .NET 10 Desktop Runtime）
dotnet publish RollCallApp.Net10/RollCallApp.Net10.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true

# 可选：发布单文件（自包含，免装运行时）
dotnet publish RollCallApp.Net10/RollCallApp.Net10.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

### 成品 EXE 打包（4.0 / 6.0 / 10.0）

GitHub Actions 每次推送到 `plan-b` / `main`（或手动触发 `workflow_dispatch`）后，会自动校验并在 **Actions Artifacts** 中上传 5 个成品包：

| Artifact 名称 | 目标框架 | 运行时形态 | 说明 |
|---|---|---|---|
| `RollCall-net40-x86` | `net40` | Windows 自带 | 仅编译目标程序（`随机点名助手.exe` + `RollCallCore.dll` + 配置与名单） |
| `RollCall-net6.0-win-x64-framework-dependent` | `net6.0-windows` | 框架依赖（单文件） | 轻量版，需目标机已安装 .NET 6 Desktop Runtime |
| `RollCall-net6.0-win-x64-self-contained` | `net6.0-windows` | **打包运行时（单文件）** | 内置 .NET 6 运行时，双击即用 |
| `RollCall-net10.0-win-x64-framework-dependent` | `net10.0-windows` | 框架依赖（单文件） | 现代重构轻量版，需目标机已安装 .NET 10 Desktop Runtime |
| `RollCall-net10.0-win-x64-self-contained` | `net10.0-windows` | **打包运行时（单文件）** | 现代重构内置 .NET 10 运行时，双击即用 |

本地 PowerShell 打包示例（不含 `.pdb`）：

```powershell
# net40（仅目标程序）
dotnet build RollCallApp/RollCallApp.csproj -f net40 -c Release -p:DebugType=None -p:DebugSymbols=false -o artifacts/RollCall-net40-x86

# net6.0-windows（自带运行时单文件）
dotnet publish RollCallApp/RollCallApp.csproj -f net6.0-windows -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/RollCall-net6.0-win-x64-self-contained

# net10.0-windows（自带运行时单文件）
dotnet publish RollCallApp.Net10/RollCallApp.Net10.csproj -f net10.0-windows -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o artifacts/RollCall-net10.0-win-x64-self-contained
```

### 重新生成应用图标（`IconGen`）

`IconGen` 默认将根目录的 `QQ20260320-214038.png` 转换为包含 16/32/48/64/128/256 多帧 PNG 的 `RollCallApp/app.ico`：

```powershell
# 使用默认输入输出路径
dotnet run --project IconGen

# 或指定自定义路径
dotnet run --project IconGen -- path\to\input.png path\to\output.ico
```

## CI 与已知事项

- **GitHub Actions CI**：工作流位于 `.github/workflows/ci.yml`，在 `push` 和 `pull_request`（`plan-b`、`main` 分支）时于 `windows-latest` 上安装 `.NET 6.0.x`、`8.0.x` 与 `10.0.x`，自动执行还原、Release 构建与多目标（`net6.0;net10.0`）单元测试。
- **双版本并行**：`RollCallApp`（`net40`）与 `RollCallApp.Net10`（`net10.0-windows`）共享同一份 `RollCallCore` 业务逻辑、`app.ico`、`button_icon.png` 与默认名单资源。
- **历史参考目录**：`UI设计/`、`反编译项目/`、`12.txt`、`random_name_picker_ui.py` 仅作历史归档保留，不参与解决方案构建。

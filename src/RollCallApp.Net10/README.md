# RollCallApp.Net10（随机点名助手 .NET 10 版）

## 项目定位

`RollCallApp.Net10` 是“随机点名助手”的现代化 `.NET 10`（`net10.0-windows`）WinForms 桌面端实现，与原有 `RollCallApp`（`net40`）并行维护。该项目在保持界面外观、交互流程和点名规则一致的前提下，启用了可空引用类型、PerMonitorV2 高 DPI、零 Win32 P/Invoke 与构造函数依赖注入，并直接复用 `RollCallCore` 核心库。

## 与 RollCallApp (net40) 对比

| 维度 | RollCallApp (`net40`) | RollCallApp.Net10 (`net10.0-windows`) |
| --- | --- | --- |
| 运行时与语言 | .NET Framework 4.0，传统 C#，无 Nullable | .NET 10，C# `latest`，开启 `Nullable` 与 `ImplicitUsings` |
| DPI 适配 | 无显式高 DPI 模式，固定像素阈值 | `PerMonitorV2`、`AutoScaleMode.Dpi`、`LogicalToDeviceUnits`、`OnDpiChanged` 重新居中 |
| 边缘自动隐藏 | `MainForm` 内联逻辑，仅按 `Screen.PrimaryScreen`、1000ms 轮询 | 独立 `EdgeAutoHideController`，使用 `Screen.FromControl` 与隐藏时的显示器边界（兼容多屏及负坐标）、200ms 轮询 |
| 计时与线程安全 | `RollCallCore` (`net40`)：`System.Timers.Timer` (50ms) + `object` 锁 + `new Random()` | `RollCallCore` (`net10.0`)：`PeriodicTimer` (50ms) + `System.Threading.Lock` + `Random.Shared` + `sessionId` 防竞态，UI 通过 `BeginInvoke` 更新 |
| 文本名单解析 | `RollCallCore` (`net40`)：`Split` 拆分 + `Encoding.Default` 回退 | `RollCallCore` (`net10.0`)：`AsSpan()` 跳过 BOM、`EnumerateLines()` 逐行解析、缓存严格 UTF-8 与 `GB18030` 回退（空名单回退默认名单） |
| Win32 P/Invoke | 使用 `SetWindowPos`、`GetCursorPos`、`DestroyIcon` | 零 P/Invoke（使用 `TopMost = true`、`Cursor.Position` 与直接加载 `app.ico`） |
| 闪烁优化 | 每次更新切换 `AutoSize` 并强制调用 `Refresh()` | 开启 `DoubleBuffered`，使用 `TextRenderer.MeasureText` + 单次 `SetBounds` 居中 |
| 资源与依赖管理 | 窗体内直接 `new` 核心服务，字体/图标/按钮位图未集中释放 | 构造函数注入 `IRollCallService` 与 `INameLoader`；直接复用 `RollCallApp` 的图标与默认名单资源，并在 `Dispose` 中统一释放字体、图标、位图与菜单 |
| 代码精简 | 单文件 804 行（含未使用调试标签 `lblIndex` 与大量 Win32 声明） | 按职责拆分为 `Program.cs`、`MainForm.cs`、`EdgeAutoHideController.cs`、`ChangeTitleDialog.cs`，移除死代码 |

## 功能与规则一致性

- 窗体样式与布局一致：`随机点名助手`、背景色 `#FFFFC0`（OLE `0xC0FFFF`）、标签背景色 `#C0C0FF`（OLE `0xFFC0C0`）、宋体 `42pt`/`9pt`、`494×72` 客户区、置顶显示、按钮文本 `"点"` 与图标一致。
- 名单加载一致：优先读取同目录下的 `随机点名助手.txt`（即 `{可执行文件名}.txt`）；缺失或为空时回退至默认名单 `张三 / 李四 / 王五 / 赵六 / 钱七 / 孙八 / 周九 / 吴十`。
- 核心规则与彩蛋一致（由 `RollCallCore.MemoryRollCallService` 提供）：
  - 过滤空白项并忽略 `"孙笑川"`。
  - 若名单包含 `"曾沛洋"` 且不含 `"罗宇豪"`，自动追加 `"罗宇豪"`。
  - 若名单包含 `"陈文俊"`，停止抽取时有 25% 概率优先选中 `"陈文俊"`。
  - 名单人数大于 1 时尽量避免与上一次最终结果连续重复（最多重试 100 次）。
- 右键菜单一致：`作者主页`（`http://hi.baidu.com/penglaoshi`）与 `改变标题`（弹窗 `ChangeTitleDialog`）。

## 构建、运行与发布

需要安装 .NET 10 SDK，且 WinForms 应用需在 Windows 环境运行：

```bash
# 构建（框架依赖）
dotnet build src/RollCallApp.Net10/RollCallApp.Net10.csproj

# 直接运行
dotnet run --project src/RollCallApp.Net10/RollCallApp.Net10.csproj

# 发布单文件（框架依赖，体积小，需目标机已安装 .NET 10 Desktop Runtime）
dotnet publish src/RollCallApp.Net10/RollCallApp.Net10.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true

# 发布单文件（自包含，可选，免装运行时）
dotnet publish src/RollCallApp.Net10/RollCallApp.Net10.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## 导出真实 UI 截图（`--capture-ui`）

通过真实窗体 `DrawToBitmap` 离屏导出主窗体、名册管理与修改标题对话框的 PNG 截图（CI 每次运行也会自动产出 `RollCall-winforms-ui-screenshots` Artifact）：

```powershell
dotnet run --project src/RollCallApp.Net10/RollCallApp.Net10.csproj -- --capture-ui artifacts/ui-screenshots --roster samples/随机点名助手.txt
```


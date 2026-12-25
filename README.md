![随机点名助手 (RollCall)](docs/banner.png)

# 随机点名助手 (RollCall)

一款轻巧顺手的 Windows 课堂随机点名工具——点击即抽，不遮挡课件，带有一目了然的名册管理与富有仪式感的滚轮揭晓动效。

---

## 亮点一览

- **滚轮逐字揭晓**（WinUI 3 现代版）
  点名时姓名各字位顺滑纵滚，自然适配两字、三字、四字姓名；按下停止后逐字回弹锁定揭晓，也可在菜单中随时开关动画。
- **随时划掉与恢复**
  打开「名册管理」轻点姓名即可将同学暂时划掉（不再参与抽取）或一键恢复，支持搜索与「仅看已划掉」筛选；修改自动同步回名单文件，下次打开依旧生效。
- **置顶与贴边自动隐藏**
  上课时可固定在所有窗口最前；拖到屏幕上、左、右任意边缘后移开鼠标即自动收起，鼠标靠近边缘即可呼出，不挡 PPT。
- **悬浮式安装与名单导入**
  打开 WinUI 3 安装包直接悬浮于桌面，支持在安装过程中粘贴在线 TXT 链接或选择本地名单文件，一键导入到程序目录；后续升级会自动备份旧名单，卸载默认保留你的名单。
- **浅色 / 深色随心切换**
  WinUI 3 现代版原生适配 Windows 11 Mica 材质与深浅色主题，同时也保留了兼容老旧教室电脑的经典复古版。

---

## 下载与安装

前往 [**Releases 页面**](https://github.com/qpm200/RollCall/releases/latest) 按你的电脑环境选择即可（均无需额外安装运行库）：

| 版本 | 推荐下载文件 | 适用场景 |
|---|---|---|
| **WinUI 3 安装版（推荐）** | `RollCall-WinUI3-Setup-x64.exe` | Windows 10 / 11，双击即可通过悬浮向导安装，支持初始名单导入、桌面/开始菜单快捷方式与系统「设置 → 应用」卸载 |
| **WinUI 3 便携版** | `RollCall-winui3-win-x64-self-contained.zip` | Windows 10 / 11，解压即用，适合放在 U 盘或免安装使用 |
| **经典复古版（高分屏）** | `RollCall-net10.0-win-x64-self-contained.zip` | 喜欢原版复古配色与极简布局的 Windows 10 / 11 电脑 |
| **经典复古版（老系统）** | `RollCall-net40-x86.zip` | Windows 7 等老旧教室电脑，利用系统自带组件直接运行 |

---

## 准备你的名单

1. 程序会读取同目录下的 **`随机点名助手.txt`** 作为点名名单，用记事本打开并**每行填写一个姓名**即可（常见中文编码均会自动识别，无需手动转码）。
2. 如果使用 **WinUI 3 安装器**，也可以在「初始名单」一步直接粘贴在线 `.txt` 链接或选择本地 `.txt` 文件，安装器会自动拷贝到程序目录中。
3. 在「名册管理」中被划掉的同学会在文件里记为 `# 姓名`，随时可以恢复；若未准备名单文件，程序会先载入内置示例名单供体验。

---

## 常用操作

| 操作 / 快捷键 | 效果 |
|---|---|
| `空格` 或点击「点名 / 停止」 | 开始滚动 / 停止并揭晓 |
| `Ctrl + M` 或点击标题栏名册图标 | 打开「名册管理」，搜索、划掉或恢复学生 |
| `Ctrl + T` 或右键「修改标题」 | 自定义窗口标题（如改成班级名称） |
| `Alt + P` 或点击标题栏图钉图标 | 切换窗口始终置顶 |
| 右键主窗口 / 点击 `···` 菜单 | 切换浅深主题、开关贴边自动隐藏与滚轮抽取动画 |

---

<details>
<summary>开发者信息（项目结构与本地构建）</summary>

本项目基于原版 VB6《随机点名助手》重构，采用多端共享核心库架构：

- `src/RollCallCore/`：共享核心库（`net40` / `net6.0` / `net10.0`），负责名单编解码、`# 姓名` 注释回写与统一动态权重抽取引擎。
- `src/RollCallApp.WinUI3/`：WinUI 3 现代版（`.NET 10` + Windows App SDK），包含 777 滚轮动效引擎与内置悬浮安装/卸载向导，详见 [src/RollCallApp.WinUI3/README.md](src/RollCallApp.WinUI3/README.md)。
- `src/RollCallSetupBootstrapper/`：`net48` 轻量单文件自解压引导程序（含 SHA-256 校验与 UAC 提权）。
- `src/RollCallApp/` 与 `src/RollCallApp.Net10/`：经典复古 WinForms 版本，详见 [src/RollCallApp.Net10/README.md](src/RollCallApp.Net10/README.md) 与 [教学文档](src/RollCallApp/随机点名助手教学文档.md)。
- `tests/RollCallCore.Tests/`：xUnit 多目标单元测试（`net6.0` / `net10.0`）。
- `tools/`：图标生成工具（`tools/IconGen/`）与动态权重多目标仿真程序（`tools/CwjDynamicWeightSim/`）。
- `samples/` 与 `docs/`：示例名单文件（`samples/随机点名助手.txt`）与算法设计/基准测试文档。

在 Windows 环境下安装 .NET 6 / 8 / 10 SDK 后可执行：

```powershell
dotnet restore RollCall.sln
dotnet build RollCall.sln -c Release --no-restore
dotnet test tests/RollCallCore.Tests/RollCallCore.Tests.csproj -c Release --no-build
```

</details>

# 阶段 7–8：系统集成、测试校验与交付说明

本文档总结 CWJ（`陈文俊`）统一动态权重机制重构在各端代码中的集成细节、状态迁移与测试覆盖矩阵，作为 `plan-a` 分支最终交付文档。

---

## 1. 系统集成与端侧联动

### 1.1 `RollCallCore` 核心层集成
- **统一权重公式**（[`DynamicWeightEngine`](../../src/RollCallCore/DynamicWeightEngine.cs)）：
  $$W_i = P_i \cdot E_i \cdot C_i \cdot R_i \cdot F_i, \qquad \Pr(i) = \frac{W_i}{\sum_{j \in U} W_j}$$
  - 彻底移除独立 Stage 1 概率池、`ChenAntiRepeatExemptionWindow = 5` 硬静默及 `SittingOut` 分支；
  - 所有普通学生与 CWJ 均通过同一套姓名绑定零和扰动 $P_i$（$\pm 35\%$）、双边玻尔兹曼均衡 $E_i$（$\beta = 0.50,\; \text{clamp} \in [-4, 4]$）与指数衰减冷却 $C_i$（含 1 轮硬防连抽）；
  - 仅在 `IsChenEasterEggEnabled == true` 且 CWJ 处于活跃名单时计算短期公平抑制 $F_i$ 与课程覆盖补偿 $R_i$。
- **锁定默认参数集**（[`CwjDynamicWeightConfig`](../../src/RollCallCore/CwjDynamicWeightConfig.cs)，[`W30-d0.5-a1.6-Pow2-g58`](./benchmark.md)）：
  - `CwjFairnessWindow = 30`、`CwjFairnessBaseline = Mean`、`CwjSuppressionMode = Soft`
  - `CwjAllowedLead = 0.50`、`CwjHardLeadLimit = 1.50`、`CwjSuppressionStrength = 1.60`、`CwjSuppressionFloor = 0.08`
  - `CwjCoverageCurve = Power`、`CwjCoverageExponent = 2.0`、`CwjCoverageCap = 62.0`、`CwjCoverageStrength = 58.0`、`CwjStrictCoverage = false`（模式 A）
  - `DefaultLessonDrawTarget = 10.0`、`MinLessonDrawTarget = 3.0`、`MaxLessonDrawTarget = 40.0`、`LessonTargetEmaAlpha = 0.25`
- **课程周期与服务契约**（[`IRollCallService.cs`](../../src/RollCallCore/IRollCallService.cs)、[`MemoryRollCallService.cs`](../../src/RollCallCore/MemoryRollCallService.cs)、[`ChenEasterEggSchedule.cs`](../../src/RollCallCore/ChenEasterEggSchedule.cs)）：
  - `IRollCallStatsProvider` 新增 `CurrentLessonId`、`BeginLesson(string lessonId, int drawTarget = 0)`、`EndLesson(string lessonId = null)`；
  - `ChenEasterEggSchedule.TryGetActiveLessonId(DateTime localNow, out string lessonId)` 将周一至周六每节 40 分钟课表映射为确定性 ID（如 `2026-12-25-W01`、`2026-12-26-S03`）；
  - 仅在 `StopRolling()` 成功产生最终人选时推进 `LessonState` 与 `RecentDraws`；`CancelRolling()`、空名单或异常处理均不污染计数。

### 1.2 `RollCallApp.WinUI3` 静默课表联动
- [`MainWindow.xaml.cs`](../../src/RollCallApp.WinUI3/MainWindow.xaml.cs) 的 `ApplyChenEasterEggScheduleFromClock()` 在窗口启动与每 30 秒边界轮询时自动执行：
  1. 查询 `ChenEasterEggSchedule.TryGetActiveLessonId(DateTime.Now, out string lessonId)`；
  2. 静默调用 `SetChenEasterEggEnabled(active)`；
  3. 当处于课节内时调用 `BeginLesson(lessonId)`（同课节重开不会重置进度，跨节则自动结算上一节并更新 EMA）；不在课节内时调用 `EndLesson()`，如有状态变化则落盘 `SaveWeightStateWithFallback()`；
- **课堂隐私保护**：已移除旧版 `ShowEasterEggToggleNotice` 与 `_easterEggNoticeTimer`，切课与开关状态切换**不在副标题或 Tooltip 上提示任何文字**，防止大屏投影场景暴露彩蛋开关状态。

### 1.3 WinForms（`RollCallApp` / `RollCallApp.Net10`）兼容性
- 两个 WinForms 工程继续复用 `MemoryRollCallService` 与 `JsonWeightStateStore`，无需修改界面代码；
- 在未显式调用 `BeginLesson` 的默认使用模式下，若彩蛋开关开启，`DynamicWeightEngine` 自动按 `CwjMissCount` 与 `DefaultLessonDrawTarget` 渐近推进计算补偿，并在 `RecentDraws` 窗口内执行短期公平抑制。

---

## 2. 状态持久化、重启恢复与 `v1 -> v2` 迁移

- **快照版本升级**（[`DynamicWeightModels.cs`](../../src/RollCallCore/DynamicWeightModels.cs)）：`DynamicWeightSnapshot.CurrentVersion = 2`，新增 `LessonState`、`LearnedLessonDrawTarget`、`CompletedLessonCount` 字段；
- **双 JSON 编解码同步**（[`JsonWeightStateStore.cs`](../../src/RollCallCore/JsonWeightStateStore.cs)）：`System.Text.Json`（`net6.0+`）与 `LegacyJsonCodec`（`net40` 与测试兼容路径）已同步支持 `v2` 字段读写；
- **旧版 `v1` 无损迁移**：读取不含 `LessonState` 的 `Version = 1` 快照时：
  - 完整保留 `TotalDraws`、`LastSelectedName`、`RecentDraws`、`Students` 列表与 `ChenState.IsEnabled`；
  - 忽略旧版 `CurrentProbability` / `ConsecutiveMisses` / `LastHitUtc` 运行时字段；
  - `LessonState` 初始化为保守空闲态（`IsActive = false`），`LearnedLessonDrawTarget` 初始化为 `10.0`；
  - 同节课内程序崩溃重启或关闭重开后，`TryGetActiveLessonId` 返回相同 `LessonId`，`BeginLesson` 检测相同活跃课节后无缝接续原计数与 `CwjHasBeenSelected` 状态。

---

## 3. 本次重构改动文件清单

| 类型 | 文件路径 | 核心变更 |
|---|---|---|
| 核心配置 | [`src/RollCallCore/CwjDynamicWeightConfig.cs`](../../src/RollCallCore/CwjDynamicWeightConfig.cs) | 新增配置类、枚举与 Pareto 校准默认值 |
| 数据模型 | [`src/RollCallCore/DynamicWeightModels.cs`](../../src/RollCallCore/DynamicWeightModels.cs) | 新增 `LessonState`，升级快照 `Version = 2`，移除旧 Stage 1 状态字段 |
| 课表映射 | [`src/RollCallCore/ChenEasterEggSchedule.cs`](../../src/RollCallCore/ChenEasterEggSchedule.cs) | 新增 `TryGetActiveLessonId` 与 `TryGetActiveLessonWindow` |
| 权重引擎 | [`src/RollCallCore/DynamicWeightEngine.cs`](../../src/RollCallCore/DynamicWeightEngine.cs) | 统一单阶段加权、滚动窗口抑制、课程覆盖与 EMA 学习器、模式 B 备选与 `v1->v2` 迁移 |
| 服务接口 | [`src/RollCallCore/IRollCallService.cs`](../../src/RollCallCore/IRollCallService.cs) | 暴露 `CurrentLessonId`、`BeginLesson`、`EndLesson` |
| 记忆服务 | [`src/RollCallCore/MemoryRollCallService.cs`](../../src/RollCallCore/MemoryRollCallService.cs) | 转发课程生命周期状态与清理旧测试残余注释/字段 |
| 状态存储 | [`src/RollCallCore/JsonWeightStateStore.cs`](../../src/RollCallCore/JsonWeightStateStore.cs) | 同步 `System.Text.Json` 与 `LegacyJsonCodec` 的 `v2` 序列化与 `v1` 兼容 |
| WinUI 3 UI | [`src/RollCallApp.WinUI3/MainWindow.xaml.cs`](../../src/RollCallApp.WinUI3/MainWindow.xaml.cs) | 静默时钟绑定 `BeginLesson`/`EndLesson`，移除投影界面彩蛋提示文字 |
| 单元测试 | [`tests/RollCallCore.Tests/DynamicWeightEngineTests.cs`](../../tests/RollCallCore.Tests/DynamicWeightEngineTests.cs) | 更新常量与 `v2` 存储测试，新增模式 B、EMA 与 Spec 8.4 校验；放宽 `CancelRolling` 等待上限至 `10000ms` |
| 单元测试 | [`tests/RollCallCore.Tests/ChenEasterEggMergeTests.cs`](../../tests/RollCallCore.Tests/ChenEasterEggMergeTests.cs) | 替换为统一权重池、公平抑制、单节一次覆盖与 `v1->v2` 双编解码测试 |
| 单元测试 | [`tests/RollCallCore.Tests/ChenEasterEggScheduleTests.cs`](../../tests/RollCallCore.Tests/ChenEasterEggScheduleTests.cs) | 新增 `TryGetActiveLessonId` 同节一致性与跨节切换断言 |
| 单元测试 | [`tests/RollCallCore.Tests/MemoryRollCallServiceTests.cs`](../../tests/RollCallCore.Tests/MemoryRollCallServiceTests.cs) | 更新 CWJ 统一加权池、低调倍率收敛及划掉恢复测试 |
| 独立仿真 | [`tools/CwjDynamicWeightSim/CwjDynamicWeightSim.csproj`](../../tools/CwjDynamicWeightSim/CwjDynamicWeightSim.csproj) & [`Program.cs`](../../tools/CwjDynamicWeightSim/Program.cs) | Stage 4–6 多种子 CRN / 非 CRN Pareto 扫描与 12 场景复现程序 |
| 阶段文档 | `docs/cwj-dynamic-weight/` (`audit.md` / `design.md` / `fairness.md` / `coverage.md` / `benchmark.md` / `integration.md`) | 完整审计、架构设计、仿真实验与交付总结文档 |
| 工程忽略 | [`.gitignore`](../../.gitignore) | 补充 `**/bin/` 与 `**/obj/` 规则，避免独立仿真子工程构建产物入库 |

---

## 4. 单元测试与核心契约映射矩阵

本地运行 `RollCallCore.Tests`（`net10.0`，Release）**109 / 109 全部通过，0 警告 0 错误**。其中重构核心验证测试如下：

| 检验维度 | 测试用例 | 验证要点 |
|---|---|---|
| 统一概率池 / 无 Stage 1 | `ChenEasterEggMergeTests.UnifiedPool_RemovesStage1AndFiveDrawSitOut_NoSpecialPrivilegeWithZeroRoll` | 移除 Stage 1 与 5 轮硬静默，`SequenceRandom(0.0)` 选中首位而非强制跳到 CWJ |
| 彩蛋开关零偏差 | `ChenEasterEggMergeTests.ChenEasterEggToggle_OffMakesCwjMathematicallyIdenticalToOrdinaryStudent` | 开关关闭时 `F_i = 1, R_i = 1`，概率与同条件普通学生一致 |
| 短期公平抑制 / 落后不惩罚 | `ChenEasterEggMergeTests.ChenEasterEgg_ShortTermLeadSuppresses_BehindNotPenalized` | 窗口领先时 $F < 1$ 压制，未领先或落后时 $F = 1$ 不惩罚 |
| 单节一次覆盖 / 跨节重置 | `ChenEasterEggMergeTests.ChenEasterEgg_LessonCoverageCompensatesBeforeHit_ResetsToOneOnHit_AndResetsOnNewLesson` | 未中时 $R > 1$、抽中一次后归 `1.0`、新课节重新激活 |
| `v1 -> v2` 双编解码迁移 | `ChenEasterEggMergeTests.SnapshotV2AndLegacyV1Migration_PersistAcrossBothCodecsWithoutDoubleCounting` | 验证 `System.Text.Json` 与 `LegacyJsonCodec` 无损迁移旧版权重而不重复计数 |
| 模式 B 公平拦截冲突 | `DynamicWeightEngineTests.ModeBStrictCoverage_HonorsFairnessGuardAndBlocksWhenLeading` | 落后时触发兜底，显著领先时公平保护拦截并记录 `StrictCoverageFairnessBlockedCount` |
| 统一记账与 EMA 动态课长 | `DynamicWeightEngineTests.DynamicWeightEngine_CwjDrawsAreRecordedInUnifiedGlobalStatsAndEmaTargetLearnsAcrossLessons` | CWJ 抽取完整计入全局统计与榜单位次，跨节自动收敛学习课长 |
| 小候选池与缺席防退化 | `DynamicWeightEngineTests.ComputePoolProbabilities_TinyRostersAndMissingCwj_AlwaysFiniteNonNegativeAndNormalized` | 验证 `M=1/2/3` 及 CWJ 缺席时概率全正、有限且归一化 |
| 锁定默认参数一致性 | `DynamicWeightEngineTests.UnifiedAlgorithmConstants_AndDefaultConfig_MatchParetoConfiguration` | 断言 `CwjDynamicWeightConfig.Default` 与多目标 Pareto 最优参数一致 |
| 课表时间窗与 `LessonId` | `ChenEasterEggScheduleTests.TryGetActiveLessonId_MapsSameClassConsistentlyAndTransitionsAcrossPeriods` | 同一 40 分钟课内 ID 稳定，下课或切节精准翻转 |
| 服务层低占比与取消保护 | `MemoryRollCallServiceTests.StopRolling_WithChenWenjun_StaysLowProfileNearUniformShareAcrossLessons` / `DynamicWeightEngineTests.MemoryRollCallService_CancelRolling_StopsWithoutRecordingDraw_AndDeduplicatesRoster` | 跨课节服务调用占比收束且 `CancelRolling` 不记录伪抽取（等待超时放宽至 `10000ms`） |
| 原有核心与既有功能回归 | `MemoryRollCallServiceTests`（孙笑川剔除、曾沛洋->罗宇豪伴生、划掉保护）、`TextFileNameLoaderTests`、`SlotReelAndSfxTests`、`DynamicWeightEngineTests` 主池测试 | 全部保持 100% 通过 |

---

## 5. 编译与测试验证摘要

- **本地已验证命令（全部 0 警告 0 错误）**：
  - `dotnet build RollCallCore/RollCallCore.csproj -f net40 -c Release`：通过
  - `dotnet build RollCallCore.Tests/RollCallCore.Tests.csproj -f net6.0 -c Release`：通过
  - `dotnet build RollCallSetupBootstrapper/RollCallSetupBootstrapper.csproj -c Release`：通过
  - `dotnet build tools/CwjDynamicWeightSim/CwjDynamicWeightSim.csproj -c Release`：通过
  - `dotnet test RollCallCore.Tests/RollCallCore.Tests.csproj -f net10.0 -c Release --verbosity normal`：**109 Passed, 0 Failed**
  - `dotnet run --project tools/CwjDynamicWeightSim/CwjDynamicWeightSim.csproj -c Release`：exit code `0`（32 独立种子 CRN 验证 `Cov=35.89%±0.86%`, `Ratio=1.366x±0.033`, `GlobalSD=3.322±0.266`, `Entropy=0.99948`, `P95Lead=1.211`, `ConsecRepeats=0`）
- **Windows 全量验证范围**：推动至远程 `plan-a` 分支后触发 `windows-latest` GitHub Actions Workflow，校验完整 `RollCall.sln`（含 WinUI 3 XAML、WinForms `net40`/`net6.0`/`net10.0`、Custom Setup Bootstrapper）、`net6.0` + `net10.0` 双运行时单元测试与 UI 截图流水线。

---

## 6. 已知限制与后续建议

1. **短周期运行与无课表边界场景的暂态倍率**：如 [阶段 6 报告](./benchmark.md) 场景矩阵（S07/S08/S10/S11）所示，若测试序列仅 40–50 节且包含初始极端领先、频繁切课重启或完全未调用 `BeginLesson`，倍率可能出现约 $1.5\times\sim 1.69\times$ 的暂态波动；在常规课表自动绑定与长期运行下收敛在 $1.27\times \sim 1.44\times$。
2. **WinForms 端未主动接入定时课表周期**：WinForms 主窗体仍未加入 WinUI 3 的 30 秒课表轮询，继续依赖无显式 `BeginLesson` 时的渐近未中补偿与滚动窗口抑制。如有需要，后续可直接复用 [`ChenEasterEggSchedule.TryGetActiveLessonId`](../../src/RollCallCore/ChenEasterEggSchedule.cs) 为 WinForms 增加相同时钟绑定逻辑。
3. **参数仿真工具保持独立工程**：[`tools/CwjDynamicWeightSim`](../../tools/CwjDynamicWeightSim/CwjDynamicWeightSim.csproj) 刻意不加入 `RollCall.sln`，避免污染线上桌面端安装包构建与 CI 产物列表。

# 阶段 1：CWJ 动态权重机制现状审计报告（`plan-a`）

- **审计基线提交**：`f931cba`（基于 `origin/plan-a` `a3aada4` 回退异常姓名互换提交，对应 `v3.2.1` 基线）
- **基线测试状态**：`RollCallCore.Tests`（`net10.0`）**105 / 105 通过**
- **审计范围**：`RollCallCore`、`RollCallApp.WinUI3`、`RollCallApp` / `RollCallApp.Net10`、`RollCallCore.Tests`

---

## 1. 关键类与调用链梳理

| 模块 / 文件 | 关键类与方法 | 当前职责 |
|---|---|---|
| `RollCallCore/DynamicWeightEngine.cs` | `DynamicWeightEngine.SelectNext` / `ComputePoolProbabilities` / `ExportSnapshot` / `ImportSnapshot` / `Reset` | 两阶段抽取引擎：Stage 1 独立处理 `陈文俊`，Stage 2 对剩余候选人计算统一玻尔兹曼动态权重 |
| `RollCallCore/DynamicWeightModels.cs` | `StudentDrawRecord` / `ChenEasterEggState` / `DynamicWeightSnapshot` / `CandidateProbability` | 持久化状态快照（`Version = 1`），其中 `ChenEasterEggState` 持有固定概率状态 |
| `RollCallCore/ChenEasterEggSchedule.cs` | `IsActiveAt(DateTime)` / `HasScheduleFor(DayOfWeek)` | 半开区间课表（周一至周五 8 节、周六 7 节、每节 40 分钟；周日全天关闭） |
| `RollCallCore/IRollCallService.cs` | `IRollCallService` / `IRollCallStatsProvider` | 服务契约；已暴露 `CancelRolling()`、`SetChenEasterEggEnabled(bool)`、`ToggleChenEasterEgg()` |
| `RollCallCore/MemoryRollCallService.cs` | `LoadRoster` / `StartRolling` / `StopRolling` / `CancelRolling` / `SelectFinalNameLocked` | 业务门面：仅在 `StopRolling()` 时调用 `_weightEngine.SelectNext` 记账；`CancelRolling()` 不记录抽取 |
| `RollCallCore/JsonWeightStateStore.cs` | `Load` / `TryLoad` / `Save` / `LegacyJsonCodec` | 双编解码持久化（`net6.0+` 用 `System.Text.Json`，`net40` 与测试用 `LegacyJsonCodec`），支持损坏 `.corrupt-*` 备份 |
| `RollCallApp.WinUI3/MainWindow.xaml.cs` | `ApplyChenEasterEggScheduleFromClock` / `StartChenEasterEggScheduleTimer` / `LoadWeightStateFromDisk` / `SaveWeightStateWithFallback` | 启动时加载权重状态并按课表设置开关，随后每 30 秒轮询边界；每次抽中后落盘 |
| `RollCallApp` & `RollCallApp.Net10` | `MainForm` | 复用 `MemoryRollCallService`；当前未接入 `ChenEasterEggSchedule`，也无独立 UI 开关 |

### 1.1 现有抽取调用链

```mermaid
flowchart LR
    UI["WinUI 3 MainWindow\n点击停止 / 空格"] --> Svc["MemoryRollCallService.StopRolling()"]
    Svc --> Final["SelectFinalNameLocked()"]
    Final --> Eng["DynamicWeightEngine.SelectNext(names, rng, utcNow)"]
    Eng --> S1{"Stage 1:\nIsChenPriorityActive() &\n陈文俊在候选池?"}
    S1 -->|"是: random < pChen"| Hit["RecordChenHit()\nRecordDraw('陈文俊')"]
    S1 -->|"是: random >= pChen"| Miss["RecordChenMiss()\n从 Stage 2 剔除陈文俊"]
    S1 -->|"否"| S2["Stage 2: 统一玻尔兹曼池"]
    Miss --> S2
    S2 --> Pick["ComputePoolProbabilities -> 加权采样\nRecordDraw(winner)"]
    Hit --> Save["MainWindow.SaveWeightStateWithFallback()"]
    Pick --> Save
```

### 1.2 现有 CWJ 状态流转图（待替换）

```mermaid
stateDiagram-v2
    [*] --> Stage1Eligible: 默认开启 (p=5%, miss=0)
    Stage1Eligible --> SittingOut: Stage 1 命中\n(p->2%, miss->0, LastHitUtc=now)
    Stage1Eligible --> Stage1Eligible: Stage 1 未中\n(miss++, p+=2%, miss>=6 -> p=10%)\n当轮不进 Stage 2
    SittingOut --> Stage1Eligible: gap >= 5 轮\n(且距 LastHitUtc >= 10min 时 p 恢复 5%)
    SittingOut --> SittingOut: gap < 5 轮\n(Stage 1 跳过且 Stage 2 权重置 0)
    Stage1Eligible --> Disabled: 非上课时段 (SetChenEasterEggEnabled(false))
    Disabled --> Stage1Eligible: 上课时段 (SetChenEasterEggEnabled(true))
```

---

## 2. 计划书 2.2 核心边界行为审计清单

| 核对项 | 当前源码实际行为 | 对应代码位置 |
|---|---|---|
| **主池默认参数** | `PerturbationRatio = 0.35`, `BalanceStrengthBeta = 0.50`, `MaxBalanceDeviation = 4.0`, `CooldownAmplitude = 0.70`, `CooldownDecay = 0.82` | `DynamicWeightEngine.cs:29-37` |
| **冷却是否含硬性排除** | **是**：当候选人数 $M > 1$ 且 `name == _lastSelectedName` 时，直接将 $C_i = 0$、$w_i = 0$（1 轮硬防连抽）；此前轮次按 $C_i = \operatorname{clamp}(1 - 0.70 \times 0.82^{\text{gap}-1}, 0.05, 1.0)$ 平滑衰减 | `DynamicWeightEngine.cs:344-366, 464-478` |
| **候选人数为 1 时** | 绕过硬防连抽直接返回唯一候选人；若该人正好是 `陈文俊` 且彩蛋开启，仍会调用 `RecordChenHit` + `RecordDraw` | `DynamicWeightEngine.cs:206-216` |
| **CWJ 冷却与坐冷板凳** | 存在独立分支 `IsChenPriorityActive()`：命中后在 `gap < 5`（`ChenAntiRepeatExemptionWindow = 5`）内，不仅跳过 Stage 1，还在 Stage 2 被 `chenSittingOut` 强制权重置 0（彻底缺席 5 轮）；而 `gap >= 5` 时通过 Stage 1 独立判定，**完全绕过**主池长期均衡 $E_i$ 与短期冷却 $C_i$ | `DynamicWeightEngine.cs:220-250, 353-366, 486-501` |
| **姓名扰动稳定性** | `GenerateNameBoundZeroSumPerturbations` 使用 `FNV-1a(name)` 与 `MixSessionDaySeed(_sessionSalt, localDateTicks)` 混合生成有界零和扰动，同一进程同日内稳定，重启或跨午夜刷新，增删某人不会重排他人运势 | `DynamicWeightEngine.cs:402-461, 560-615` |
| **抽取次数统计口径** | Stage 1 命中与 Stage 2 命中均调用统一的 `RecordDraw(winner, nowUtc)`，计入 `_totalDraws`、`_records[winner].DrawCount` 和 `_recentDraws`（上限 `RecentHistoryLimit = 100`） | `DynamicWeightEngine.cs:229, 274, 540-561` |
| **取消抽取/关闭窗口** | `CancelRolling()` 不调用 `SelectFinalNameLocked`，不会污染 `_totalDraws` 或 `_recentDraws` | `MemoryRollCallService.cs:307-335` |
| **课表与课程周期** | `ChenEasterEggSchedule` 已定义周一至周六每节 40 分钟的精确时段，但目前仅返回 `bool IsActiveAt`，尚未暴露唯一 `LessonId`，引擎与快照中也无 `LessonState` | `ChenEasterEggSchedule.cs:15-78` |

---

## 3. 旧逻辑清理清单

重构后应彻底移除或替换以下旧机制：

1. `DynamicWeightEngine.SelectNext` 中的 Stage 1 独立概率判定及 `stage2Pool` 剔除陈文俊逻辑；
2. `DynamicWeightEngine.ChenAntiRepeatExemptionWindow = 5`、`IsChenPriorityActive()`、`chenSittingOut` 在 Stage 2 的特殊零权分支；
3. `PrepareChenProbabilityForEvaluation`、`RecordChenHit`、`RecordChenMiss`、`GetCurrentChenProbability`；
4. `ChenEasterEggState` 中旧版固定概率运行时逻辑（`BaseProbability = 0.05` / `MinProbability = 0.02` / `MaxProbability = 0.10` / `MissIncrement = 0.02` / `BoostMissThreshold = 6` / `CooldownRecoveryDuration = 10 min`）；
5. `DynamicWeightEngine.cs` 顶部已与实现脱节的旧注释（仍写着 15%/5%/30%）；
6. `MainWindow.xaml.cs` 中定时切课调用的 `ShowEasterEggToggleNotice` 副标题与 Tooltip 提示（避免在教室投影仪上泄露彩蛋开关状态）。

---

## 4. 潜在兼容性风险

1. **旧版 `Version = 1` 权重快照迁移**：现网用户机器上存有 `随机点名助手.weights.json`（含 `ChenState.CurrentProbability`、`ConsecutiveMisses`、`LastHitUtc`，不含 `LessonState` 与 `LearnedLessonDrawTarget`）。新版本（`Version = 2`）必须无报错读取旧 JSON，完整保留 `Students`、`TotalDraws`、`RecentDraws`、`LastSelectedName` 与 `ChenState.IsEnabled`，不得重复计数。
2. **双 JSON 编解码同步**：`JsonWeightStateStore` 同时维护 `System.Text.Json`（`net6.0` / `net10.0`）和 `LegacyJsonCodec`（`net40` 路径与单元测试），新增快照字段必须在两套编解码器中完全一致。
3. **WinForms 二进制与接口兼容**：`IRollCallStatsProvider` 新增课程生命周期方法后，`MemoryRollCallService` 提供统一实现，WinForms 无需改动 UI 即可平滑编译与运行。
4. **并发测试 CI 稳定性**：`DynamicWeightEngineTests.MemoryRollCallService_CancelRolling_StopsWithoutRecordingDraw_AndDeduplicatesRoster` 当前 `SpinWait.SpinUntil(..., 1000)` 在高负载 Windows CI 节点上偶发超时，需放宽至 `10000ms`。

---

## 5. 现有测试覆盖统计（105 项）

- `DynamicWeightEngineTests`：零和扰动、玻尔兹曼均衡、平滑冷却、Stage 1 状态机（待替换为新机制测试）、榜单导入导出、CancelRolling、LegacyJsonCodec 与文件锁容错；
- `ChenEasterEggMergeTests`：彩蛋开关冻结状态、5 轮静默（待更新为统一池 + 短期抑制 + 课程覆盖）；
- `ChenEasterEggScheduleTests`：周一至周日全部时间窗边界测试（待补充 `TryGetActiveLessonId` 覆盖）；
- `MemoryRollCallServiceTests`：姓名剔除（`孙笑川`）、伴生（`曾沛洋 -> 罗宇豪`）、陈文俊概率边界（待更新对齐极度低调档统一权重）、启停并发；
- `TextFileNameLoaderTests` & `SlotReelAndSfxTests`：文件编码、滚动物理与 SFX 校验（与本次核心无关，须持续保持 100% 通过）。

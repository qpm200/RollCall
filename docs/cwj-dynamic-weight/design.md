# 阶段 2：CWJ 动态权重机制算法与架构设计说明书

本文档在 [阶段 1 审计报告](./audit.md) 基础上，给出统一的 CWJ（`陈文俊`）动态权重模型、短期公平约束、动态课长学习与课程覆盖补偿、状态持久化及多目标 Pareto 实验设计。

---

## 1. 统一动态权重公式

移除独立 Stage 1 概率池与旧 5 轮硬静默后，所有活跃候选人（包括 CWJ）均进入同一套权重计算流程。设当前活跃候选集合为 $U$（$|U| = M$）：

$$
W_i = P_i \cdot E_i \cdot C_i \cdot R_i \cdot F_i, \qquad \Pr(i) = \frac{W_i}{\sum_{j \in U} W_j}
$$

各因子定义如下：

| 因子 | 适用范围 | 公式 / 规则 | 说明 |
|---|---|---|---|
| $P_i$ | 全体学生 | $\max\!\left(0,\; \frac{1}{M} + \delta_i\right)$，$|\delta_i| \le 0.35 / M$，$\sum \delta_i = 0$ | 与原主池完全一致的姓名绑定零和扰动（同会话同日固定） |
| $E_i$ | 全体学生 | $\exp\!\left(-0.50 \cdot \operatorname{clamp}(c_i - \bar{c},\, -4,\, 4)\right)$ | 与原主池完全一致的双边玻尔兹曼长期均衡 |
| $C_i$ | 全体学生 | $M > 1$ 且为上一轮抽中者时 $C_i = 0$；否则 $\operatorname{clamp}(1 - 0.70 \times 0.82^{\text{gap}_i - 1},\, 0.05,\, 1.0)$ | 与原主池完全一致的 1 轮硬防连抽 + 指数衰减冷却 |
| $F_i$ | 仅 CWJ（彩蛋开启） | 普通学生或彩蛋关闭恒为 $1$；CWJ 按第 2 节短期领先抑制计算 | **短期公平约束**：防止近期重复命中导致领先突兀 |
| $R_i$ | 仅 CWJ（彩蛋开启） | 普通学生、彩蛋关闭或本节已抽中 CWJ 时恒为 $1$；未覆盖时按第 3 节计算 | **课程覆盖补偿**：课尾温和提升覆盖机会，**一节一次足矣** |

### 1.1 关键不变式
1. **单入口统一采样**：每次有效点名仅执行一次统一权重归一化与一次随机采样，不存在二次隐藏抽取。
2. **统一记账**：无论谁被抽中，统一写入 `_totalDraws`、`_records[winner]`、`_recentDraws` 与活跃 `LessonState`。
3. **彩蛋关闭零偏差**：当 `IsChenEasterEggEnabled == false` 时，$R_{\text{CWJ}} = 1,\; F_{\text{CWJ}} = 1$，CWJ 与其他学生在数学上完全等价。

---

## 2. 短期公平约束（滚动窗口 + 领先抑制）

### 2.1 滚动窗口统计
复用持久化保存的 `_recentDraws`（上限扩展为 $\max(100, N)$，按最近在前存储）。对最近 $N = \text{CwjFairnessWindow}$ 次有效抽取（实际长度 $W = \min(N, |\text{RecentDraws}|)$），统计每个**当前活跃学生** $i \in U$ 在窗口内的出现次数 $S_i(N)$。

- 当名单增删变化时，仅以**当前活跃候选池 $U$** 为分母统计基线，保证已划掉学生不扭曲基线；
- 当 CWJ 不在当前活跃名单 $U$ 中时，不触发任何 CWJ 因子计算，也不会错误累积其领先度；
- 阶段 4 仿真将对比两种基准口径：
  - **中位数口径**：$D_{\text{med}} = S_{\text{CWJ}}(N) - \operatorname{median}_{i \in U}(S_i(N))$
  - **均值口径**：$D_{\text{avg}} = S_{\text{CWJ}}(N) - \frac{1}{M}\sum_{i \in U} S_i(N)$

### 2.2 软性领先抑制函数（主方案）与硬性限制（对照备选）

- **主方案（平滑软性抑制）**：
  $$
  F(D) = \max\!\left(F_{\min},\; \exp\!\left(-\alpha \cdot \max(0,\, D - d_0)\right)\right)
  $$
  - 当 $D \le d_0$（未超过正常允许领先范围）时，$F(D) = 1$，不施加额外惩罚；
  - 当 $D > d_0$ 时随领先度指数平滑衰减，同时受下限 $F_{\min} \in (0, 0.25]$ 保护，确保权重严格有限、非负，不会触发全池零权或两人名单退化。
- **对照备选（硬性上限）**：当 $D > d_{\text{hard}}$ 时在 $M > 2$ 下强制置 $F = 0$（$M \le 2$ 时回退至软性抑制防退化）。阶段 4 将通过仿真量化对比软性抑制与硬性限制在 2/3/10/20/38 人池中的表现。

---

## 3. 课程覆盖机制与动态课长学习

### 3.1 课程状态与生命周期接口

```csharp
public sealed class LessonState
{
    public string LessonId { get; set; } = string.Empty;
    public int TotalDrawCount { get; set; }
    public bool CwjHasBeenSelected { get; set; }
    public int CwjMissCount { get; set; }
    public int LessonDrawTarget { get; set; } // <= 0 表示使用动态学习目标
    public bool IsActive { get; set; }
}
```

- **自动课表绑定**：`ChenEasterEggSchedule.TryGetActiveLessonId(DateTime localNow, out string lessonId)` 将周一至周六每节 40 分钟上课时段映射为稳定 ID（如 `2026-12-25-W01`、`2026-12-26-S03`）。同一节课内重启应用会得到相同 `LessonId`，`BeginLesson(lessonId)` 检测到相同活跃 `LessonId` 时保持原进度不重置；跨节则自动结算上一节课并开启新课节。
- **显式接口**：`IRollCallStatsProvider` 与 `DynamicWeightEngine` 同时暴露 `BeginLesson(string lessonId, int drawTarget = 0)` 与 `EndLesson(string lessonId = null)`，引擎本身绝不擅自猜测课程已结束。
- **有效抽取边界**：仅 `StopRolling()` 产生的真实结果更新 `LessonState`；`CancelRolling()`、空池或异常取消绝不推进课程进度。

### 3.2 动态学习预计抽取次数（EMA Learner）

按用户要求采用**动态学习**估计每节课抽取次数 $T_{\text{eff}}$，并严格满足计划书 5.5 的四级回退规范：

1. **显式配置优先**：若当前课程 `LessonState.LessonDrawTarget > 0`，直接使用 $T_{\text{eff}} = \text{LessonDrawTarget}$；
2. **EMA 动态学习目标**：若未显式指定，则使用持久化维护的 `LearnedLessonDrawTarget`（冷启动先验 `DefaultLessonDrawTarget = 10.0`）。每当一节有效课程结束（`EndLesson` 或切换至新 `LessonId`）且本节实际抽取次数 $t_{\text{actual}} \ge 1$ 时更新：
   $$
   T_{\text{learned}}^{\text{new}} = \operatorname{clamp}\!\left((1 - \lambda)\, T_{\text{learned}}^{\text{old}} + \lambda\, t_{\text{actual}},\; T_{\min},\; T_{\max}\right)
   $$
   其中推荐平滑系数 $\lambda = 0.25$，$T_{\min} = 3,\; T_{\max} = 40$，同时 `CompletedLessonCount++`。
3. **未知目标 / 超长课退化**：当本节已超过 $T_{\text{eff}}$ 或处于未显式启动课程但彩蛋开启的状态时，退化使用课内连续未中次数 $m$ 驱动的渐近进度：
   $$
   p_m = \frac{m}{m + T_{\text{eff}}}, \qquad p_{\text{eff}} = \begin{cases} \operatorname{clamp}\!\left(\max\!\left(\frac{t}{T_{\text{eff}}},\; \frac{m}{T_{\text{eff}}}\right),\, 0,\, 1\right) & \text{课程活跃且 } T_{\text{eff}} > 0 \\ \frac{m}{m + T_{\text{default}}} & \text{课程未显式绑定目标} \end{cases}
   $$
4. **绝不为零或无限**：所有分母均受 `Math.Max(1.0, ...)` 保护。

### 3.3 课程覆盖补偿函数 $R_{\text{CWJ}}(p, m)$

- **一节一次足矣**：只要 `LessonState.CwjHasBeenSelected == true`（无论 CWJ 是因补偿还是纯自然运气被抽中），立即令 $R_{\text{CWJ}} = 1.0$，本节后续彻底停止覆盖补偿。
- **未覆盖时的三类候选曲线**（阶段 5–6 仿真择优）：
  - **线性**：$R_{\text{lin}}(p) = 1 + \gamma\, p$
  - **幂函数（偏课尾）**：$R_{\text{pow}}(p) = 1 + \gamma\, p^q$（$q > 1$ 时前期几乎为 $1$，课尾温和抬升，最契合**极度低调档**）
  - **指数型**：$R_{\text{exp}}(p) = 1 + \gamma\, \frac{e^{k p} - 1}{e^k - 1}$
- **未中进度融合**：采用课内进度与连续未中融合进度 $u(p, m) = \operatorname{clamp}\!\left(0.5\, p + 0.5\, \min(1,\, m / T_{\text{eff}}),\, 0,\, 1\right)$（在 CWJ 始终在场时 $m = t$，若中途被划掉又恢复则 $m \le t$，天然避免缺席期间虚增补偿！），并施加安全上限 $R_{\text{CWJ}} = \min(R_{\max},\, R(u))$，保证不会无限抵消长期均衡惩罚 $E_{\text{CWJ}}$。

### 3.4 短期公平与严格覆盖的冲突策略（模式 A vs 模式 B）

| 模式 | 行为 | 公平冲突处理 | 定位 |
|---|---|---|---|
| **模式 A（软性覆盖）** | 始终使用统一权重 $W_i = P_i E_i C_i R_i F_i$ 采样，不强行保底 | $R_i$ 与 $F_i$ 乘算自然平衡：CWJ 领先时 $F_i$ 自动压低 $R_i$ 增益，无需硬切分支 | **线上默认模式** |
| **模式 B（有条件严格覆盖）** | 当课程进入最后机会窗口（$t \ge T_{\text{eff}} - 1$）且 `!CwjHasBeenSelected` 时：检查 CWJ 非硬防连抽且 $D \le d_{\text{strict}}$，满足则直接选中 CWJ；若 $D > d_{\text{strict}}$ 则**拒绝强行抽取**并递增 `StrictCoverageFairnessBlockedCount` | **短期公平严格优先于覆盖兜底**；透明上报公平拦截次数，绝不虚构抽取记录 | 仿真对照 & 可选配置 |

---

## 4. 伪代码

```text
function ComputePoolProbabilities(candidates, timeSeed):
    m = candidates.Count
    if m == 1: return [(candidates[0], prob = 1.0)]
    deltas = GenerateNameBoundZeroSumPerturbations(candidates, (1/m) * 0.35, timeSeed)
    avgEff = mean(EffectiveCount(c) for c in candidates)

    for each candidate i in candidates:
        E_i = exp(-0.50 * clamp(EffectiveCount(i) - avgEff, -4, 4))
        if m > 1 and i == _lastSelectedName:
            C_i = 0.0; R_i = 1.0; F_i = 1.0; W_i = 0.0
        else:
            C_i = ComputeCooldownFactor(i)
            R_i = 1.0; F_i = 1.0
            if IsChenEasterEggEnabled and i == "陈文俊":
                D = ComputeShortTermLead(candidates, "陈文俊")
                F_i = ComputeFairnessMultiplier(D)
                if not LessonState.CwjHasBeenSelected:
                    u = ComputeEffectiveCoverageProgress()
                    R_i = ComputeCoverageMultiplier(u)
            p0 = max(0.0, 1/m + deltas[i])
            W_i = p0 * E_i * C_i * R_i * F_i
            sanitize W_i (non-negative, finite)

    if sum(W) <= 0: fallback uniform over non-lastSelected (or all)
    return normalized W_i / sum(W)
```

---

## 5. 持久化（`Version = 2`）与旧版本迁移

- **新增持久化字段**：`Version = 2`、`LessonState`、`LearnedLessonDrawTarget`、`CompletedLessonCount`；`RecentDraws` 完整持久化用于重启后立即还原短期滚动窗口。
- **`Version = 1` 迁移策略**：
  1. 完整保留 `TotalDraws`、`LastSelectedName`、`RecentDraws`、`Students`（含 `DrawCount` / `EffectiveCountOffset` / `LastDrawRound` / `LastDrawUtc`）与 `ChenState.IsEnabled`；
  2. 忽略已废弃的 `CurrentProbability` / `ConsecutiveMisses` / `LastHitUtc`（写回 `Version = 2` 时不再输出）；
  3. `LessonState` 初始化为空闲保守态（`IsActive = false`、`TotalDrawCount = 0`、`CwjHasBeenSelected = false`），`LearnedLessonDrawTarget = 10.0`、`CompletedLessonCount = 0`；
  4. `ImportSnapshot` 对历史记录只做一次装载，严禁重复累加 `TotalDraws` 或 `DrawCount`。

---

## 6. 极度低调档量化验收红线与参数扫描设计

结合用户选择的**极度低调档**，定义以下量化参考目标（38 人标准班、每节 10 抽基准）：

- **CWJ 长期倍率约束**：$\text{Ratio}_{\text{CWJ}} = \frac{\text{CWJ 长期均值}}{\text{全班均等期望}} < 1.50$（即 38 人时长期占比 $< 3.95\%$）；
- **单节覆盖率目标**：38 人 10 抽基准下 $\text{Coverage}_{\text{CWJ}} \in [30\%,\, 40\%]$（相对 Unified 自然基线 $\approx 23.5\%$ 显著提升）；
- **短期领先约束**：滚动窗口内 CWJ 最大短期领先度 $L_{\text{CWJ}}$ 均值及 95 分位显著低于 `Baseline`（Stage 1）；
- **全局公平与熵约束**：全班标准差 $SD_{\text{global}}$ 劣化 $\le 5\%$，归一化 Shannon 熵 $H_{\text{global}} \ge 0.995$。

### 参数扫描范围与种子隔离
- **训练调参种子（16 个）**：`1001..1016`（CRN 配对比较，仅用于绘制 Pareto 前沿与筛参）
- **最终独立验证种子（32 个）**：`20001..20032`（与训练种子完全不重叠，输出均值、标准差、95% CI、P95 与最差值）
- **扫描维度**：
  - `CwjFairnessWindow` $N \in \{20, 30, 40\}$
  - `CwjFairnessBaseline` $\in \{\text{Median}, \text{Mean}\}$
  - `CwjAllowedLead` $d_0 \in \{0.5, 1.0, 1.5\}$
  - `CwjSuppressionStrength` $\alpha \in \{0.4, 0.8, 1.2, 1.6\}$
  - `CwjCoverageCurve` $\in \{\text{Linear}, \text{Power}(q=2.0), \text{Power}(q=3.0), \text{Exp}(k=2.5)\}$
  - `CwjCoverageStrength` $\gamma \in \{0.6, 1.0, 1.5, 2.0, 2.5, 3.0\}$

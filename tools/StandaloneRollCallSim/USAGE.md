# 使用说明

本目录包含同一套纯公平抽取算法的三个独立实现，无 UI、无数据库、无第三方依赖，且三端对同一份名单和种子算出完全相同的运势偏移 `δ_i`。

| 文件 | 语言 | 用途 |
|---|---|---|
| `Algorithm.cs` | C# | 纯算法类，可直接复制到任意 .NET 项目 |
| `Program.cs` + `StandaloneRollCallSim.csproj` | C# (.NET 10) | 命令行测试入口 |
| `rollcall_algo.c` | C99 | 独立 C 源码（自带测试入口） |
| `rollcall_algo.py` | Python 3 | 独立 Python 脚本（自带测试入口） |

---

## 快速运行

在 `tools/StandaloneRollCallSim` 目录下执行：

### C#（.NET 10）
```bash
dotnet run -c Release
dotnet run -c Release -- --draws 10000 --students 38 --seed 20261225 --refresh-every 20
dotnet run -c Release -- --roster ../../samples/随机点名助手.txt
```

### C（需要 gcc）
```bash
gcc -O3 -std=c99 rollcall_algo.c -lm -o rollcall_algo
./rollcall_algo
./rollcall_algo --draws 10000 --students 38 --seed 20261225 --refresh-every 20
```

### Python 3
```bash
python3 rollcall_algo.py
python3 rollcall_algo.py --draws 10000 --students 38 --seed 20261225 --refresh-every 20
python3 rollcall_algo.py --roster ../../samples/随机点名助手.txt
```

---

## 参数说明

不传 `--draws` 时，默认执行一套标准测试：**100 次单次快照 + 100 次 50 组种子均值 + 10,000 次快照（含检查点）**。

| 参数 | 默认值 | 说明 |
|---|---|---|
| `--draws N` | 未设置（跑默认套件） | 只跑指定次数 `N` |
| `--students M` | `38` | 人数（至少 2） |
| `--seed S` | `20261225` | 基础随机种子 |
| `--refresh-every K` | `20` | 每 `K` 次刷新一次会话运势；填 `0` 表示全程不刷新 |
| `--multi R` | `50` | 100 次汇总时使用的独立种子数量 |
| `--roster PATH` | 无 | 读取 UTF-8 文本名单（跳过空行和 `#` 注释行；C 版仅用默认名单） |
| `--check-deltas` | 关闭 | 只打印前 5 个人的 `δ_i` 和总和，用来核对三端结果是否一致 |

---

## 直接复用

- **C#**：直接把 `Algorithm.cs` 拷进项目，调用 `new StandaloneRollCallAlgorithm().SelectNext(names, Random.Shared, DateTime.UtcNow)`。
- **Python**：`from rollcall_algo import StandaloneRollCallAlgorithm`，调用 `algo.select_next(names, rng)`。
- **C**：复用 `rollcall_algo.c` 里的 `RollCallState`、`compute_probabilities` 和 `select_next`。

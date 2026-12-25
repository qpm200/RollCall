#!/usr/bin/env python3
"""
Extracted pure fair core formula from origin/main (v3.4.0, commit 008ec4c).
Zero third-party dependencies, zero WinUI/IO/CWJ/ScenarioRecognition logic.

Formula (pool size M):
  W_i = 0                                               if M > 1 and i == last_selected
  W_i = max(0, P_base + delta_i) * E_i * C_i            otherwise

  P_base  = 1 / M
  delta_i = name-bound zero-sum perturbation in [-0.35 * P_base, +0.35 * P_base]
  E_i     = exp(-0.50 * clamp(effective_count_i - avg_effective, -4, +4))
  C_i     = 1.0 if never drawn else clamp(1 - 0.70 * 0.82^(gap - 1), 0.05, 1.0)
"""

from __future__ import annotations

import argparse
import datetime as dt
import math
import random
from dataclasses import dataclass
from typing import Dict, List, Sequence, Tuple

MASK64 = (1 << 64) - 1
PERTURBATION_RATIO = 0.35
BALANCE_BETA = 0.50
MAX_BALANCE_DEV = 4.0
COOLDOWN_AMP = 0.70
COOLDOWN_DECAY = 0.82
MIN_COOLDOWN = 0.05


def _u64(x: int) -> int:
    return x & MASK64


def mix_name_seed(seed: int, name: str) -> int:
    # Exact UTF-16LE FNV-1a hash matching C# DynamicWeightEngine.MixNameSeed
    h = 14695981039346656037
    raw = name.encode("utf-16-le")
    for b in raw:
        h ^= b
        h = _u64(h * 1099511628211)
    state = _u64(_u64(seed) ^ _u64(h * 0x9E3779B97F4A7C15))
    return state if state != 0 else 0x9E3779B97F4A7C15


def next_u64(state: int) -> Tuple[int, int]:
    state = _u64(state + 0x9E3779B97F4A7C15)
    z = state
    z = _u64((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9)
    z = _u64((z ^ (z >> 27)) * 0x94D049BB133111EB)
    return _u64(z ^ (z >> 31)), state


def next_unit_double(state: int) -> Tuple[float, int]:
    val, state = next_u64(state)
    return (val >> 11) * (1.0 / (1 << 53)), state


def mix_session_day_seed(a: int, b: int) -> int:
    z = _u64(_u64(a) ^ _u64(_u64(b) * 0x9E3779B97F4A7C15) ^ 0xBF58476D1CE4E5B9)
    z = _u64((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9)
    z = _u64((z ^ (z >> 27)) * 0x94D049BB133111EB)
    return _u64(z ^ (z >> 31))


def dotnet_local_date_ticks(now_utc: dt.datetime) -> int:
    # .NET ticks since 0001-01-01 00:00:00
    local_date = now_utc.astimezone().date()
    days = local_date.toordinal() - 1
    return days * 86400 * 10_000_000


def clamp(v: float, lo: float, hi: float) -> float:
    return lo if v < lo else (hi if v > hi else v)


def generate_name_bound_perturbations(candidates: Sequence[str], max_abs_delta: float, seed: int) -> List[float]:
    count = len(candidates)
    if count <= 1 or max_abs_delta <= 0.0:
        return [0.0] * count

    raw: List[float] = []
    for name in candidates:
        st = mix_name_seed(seed, name.strip())
        u, _ = next_unit_double(st)
        raw.append(u * 2.0 - 1.0)

    mean = sum(raw) / count
    centered = [x - mean for x in raw]
    max_abs = max(abs(x) for x in centered)
    scale = (max_abs_delta / max_abs) if max_abs > 1.0 else max_abs_delta
    return [x * scale for x in centered]


@dataclass
class StudentRecord:
    draw_count: int = 0
    effective_offset: float = 0.0
    last_round: int = -1

    @property
    def effective_count(self) -> float:
        return self.draw_count + self.effective_offset


class StandaloneRollCallAlgorithm:
    def __init__(self, session_salt: int | None = None) -> None:
        if session_salt is None:
            session_salt = random.getrandbits(64)
        self.session_salt = _u64(session_salt) or 0x9E3779B97F4A7C15
        self.records: Dict[str, StudentRecord] = {}
        self.total_draws = 0
        self.last_selected = ""

    def set_session_salt(self, salt: int) -> None:
        self.session_salt = _u64(salt) or 0x9E3779B97F4A7C15

    def refresh_session_perturbation(self) -> None:
        nxt = random.getrandbits(64)
        if nxt == self.session_salt:
            nxt = _u64(self.session_salt ^ 0x9E3779B97F4A7C15)
        self.session_salt = nxt or 1

    def compute_session_day_seed(self, now_utc: dt.datetime | None = None) -> int:
        now = now_utc or dt.datetime.now(dt.timezone.utc)
        return mix_session_day_seed(self.session_salt, dotnet_local_date_ticks(now))

    def sync_roster(self, active_names: Sequence[str]) -> List[str]:
        seen = set()
        unique: List[str] = []
        for raw in active_names:
            name = raw.strip()
            if name and name not in seen:
                seen.add(name)
                unique.append(name)

        if not unique:
            return []

        existing = [self.records[n].effective_count for n in unique if n in self.records]
        baseline = (sum(existing) / len(existing)) if (existing and self.total_draws > 0) else 0.0
        for name in unique:
            if name not in self.records:
                self.records[name] = StudentRecord(effective_offset=baseline)
        return unique

    def compute_probabilities(self, candidates: Sequence[str], seed: int) -> Tuple[List[float], int]:
        m = len(candidates)
        if m == 0:
            return [], 0
        if m == 1:
            return [1.0], 0

        base_prob = 1.0 / m
        deltas = generate_name_bound_perturbations(candidates, base_prob * PERTURBATION_RATIO, seed)
        effs = [self.records[n].effective_count if n in self.records else 0.0 for n in candidates]
        avg_eff = sum(effs) / m

        weights: List[float] = []
        clamped_hits = 0
        hard_anti_repeat = m > 1 and bool(self.last_selected)

        for i, name in enumerate(candidates):
            raw_diff = effs[i] - avg_eff
            if raw_diff < -MAX_BALANCE_DEV or raw_diff > MAX_BALANCE_DEV:
                clamped_hits += 1
            diff = clamp(raw_diff, -MAX_BALANCE_DEV, MAX_BALANCE_DEV)
            balance = math.exp(-BALANCE_BETA * diff)

            if hard_anti_repeat and name == self.last_selected:
                weights.append(0.0)
            else:
                rec = self.records.get(name)
                if self.total_draws <= 0 or rec is None or rec.last_round < 0:
                    cooldown = 1.0
                else:
                    gap = max(1, self.total_draws - rec.last_round)
                    cooldown = clamp(1.0 - COOLDOWN_AMP * (COOLDOWN_DECAY ** (gap - 1)), MIN_COOLDOWN, 1.0)
                p0 = max(0.0, base_prob + deltas[i])
                weights.append(p0 * balance * cooldown)

        total_w = sum(weights)
        if total_w <= 0.0:
            return [1.0 / m] * m, clamped_hits
        return [w / total_w for w in weights], clamped_hits

    def select_next(self, active_names: Sequence[str], rng: random.Random, now_utc: dt.datetime | None = None) -> Tuple[str, List[float], int]:
        unique = self.sync_roster(active_names)
        if not unique:
            raise ValueError("active_names must contain at least one non-empty name")
        if len(unique) == 1:
            winner = unique[0]
            self._record_draw(winner)
            return winner, [1.0], 0

        seed = self.compute_session_day_seed(now_utc)
        probs, clamped_hits = self.compute_probabilities(unique, seed)
        u = rng.random()
        acc = 0.0
        winner = unique[-1]
        for name, p in zip(unique, probs):
            acc += p
            if u < acc:
                winner = name
                break
        self._record_draw(winner)
        return winner, probs, clamped_hits

    def _record_draw(self, winner: str) -> None:
        self.total_draws += 1
        self.last_selected = winner
        rec = self.records.setdefault(winner, StudentRecord())
        rec.draw_count += 1
        rec.last_round = self.total_draws


def run_once(roster: List[str], draws: int, seed: int, refresh_every: int, print_checkpoints: bool = False) -> dict:
    m = len(roster)
    log2_m = math.log2(m)
    log2_m1 = math.log2(m - 1)
    algo = StandaloneRollCallAlgorithm(session_salt=_u64(seed * 0x9E3779B9 + 17))
    rng = random.Random(seed)
    salt_rng = random.Random(seed ^ 0x5A5A5A5)
    now_utc = dt.datetime(2026, 12, 25, 0, 0, 0, tzinfo=dt.timezone.utc)

    recent5: List[str] = []
    prev_round: Dict[str, int] = {}
    gaps: List[int] = []
    repeats = 0
    rep5_hits = 0
    h_sum = 0.0
    clamp_hits = 0
    last_winner = ""
    checkpoints = {100, 1000, 5000, 10000, 100000, draws}

    for r in range(1, draws + 1):
        t = r - 1
        if refresh_every > 0 and t > 0 and (t % refresh_every) == 0:
            algo.set_session_salt(salt_rng.getrandbits(64))

        winner, probs, c_hits = algo.select_next(roster, rng, now_utc)
        clamp_hits += c_hits
        h_sum += -sum(p * math.log2(p) for p in probs if p > 0.0)

        if winner == last_winner:
            repeats += 1
        if winner in recent5:
            rep5_hits += 1
        if winner in prev_round:
            gaps.append(r - prev_round[winner])
        prev_round[winner] = r
        last_winner = winner
        recent5.append(winner)
        if len(recent5) > 5:
            recent5.pop(0)

        if print_checkpoints and r in checkpoints:
            counts = [algo.records[n].draw_count if n in algo.records else 0 for n in roster]
            avg = r / m
            sd = math.sqrt(sum((c - avg) ** 2 for c in counts) / m)
            print(f"  T={r:7,d} | mean={avg:7.2f} | std={sd:6.4f} | min={min(counts):4d} | max={max(counts):4d} | range={max(counts)-min(counts):2d}")

    counts = [algo.records[n].draw_count if n in algo.records else 0 for n in roster]
    mean = draws / m
    std = math.sqrt(sum((c - mean) ** 2 for c in counts) / m)
    avg_h = h_sum / draws
    gaps.sort()
    def q(p: float) -> int:
        return 0 if not gaps else gaps[min(len(gaps) - 1, math.ceil(p * len(gaps)) - 1)]

    return {
        "draws": draws,
        "mean": mean,
        "std": std,
        "min": min(counts),
        "max": max(counts),
        "range": max(counts) - min(counts),
        "zeros": sum(1 for c in counts if c == 0),
        "h_m": avg_h / log2_m,
        "h_m1": avg_h / log2_m1,
        "repeats": repeats,
        "rep5": 100.0 * rep5_hits / draws,
        "p50": q(0.50),
        "p95": q(0.95),
        "p99": q(0.99),
        "gmax": gaps[-1] if gaps else 0,
        "clamp_pct": 100.0 * clamp_hits / (draws * m),
    }


def main() -> None:
    ap = argparse.ArgumentParser(description="Standalone RollCall pure fair algorithm (from origin/main v3.4.0)")
    ap.add_argument("--draws", type=int, default=None, help="Run a single custom draw count")
    ap.add_argument("--students", type=int, default=38, help="Number of students (default 38)")
    ap.add_argument("--seed", type=int, default=20261225, help="Random seed")
    ap.add_argument("--refresh-every", type=int, default=20, help="Refresh fortune seed every N draws (0 = never)")
    ap.add_argument("--multi", type=int, default=50, help="Number of seeds for 100-draw average")
    ap.add_argument("--roster", type=str, default=None, help="Optional UTF-8 roster txt file")
    ap.add_argument("--check-deltas", action="store_true", help="Print first 5 name-bound perturbations for cross-language verification")
    args = ap.parse_args()

    roster: List[str] = []
    if args.roster:
        with open(args.roster, "r", encoding="utf-8") as f:
            seen = set()
            for line in f:
                s = line.strip()
                if s and not s.startswith("#") and s not in seen:
                    seen.add(s)
                    roster.append(s)
    if len(roster) < 2:
        roster = [f"同学{i}" for i in range(1, max(2, args.students) + 1)]

    if args.check_deltas:
        deltas = generate_name_bound_perturbations(roster, (1.0 / len(roster)) * PERTURBATION_RATIO, args.seed)
        for name, d in list(zip(roster, deltas))[:5]:
            print(f"{name}: {d:+.12f}")
        print(f"sum={sum(deltas):+.12e}")
        return

    print(f"Students: {len(roster)} | Refresh every: {args.refresh_every} | Seed: {args.seed}")
    if args.draws is not None:
        res = run_once(roster, max(1, args.draws), args.seed, max(0, args.refresh_every), print_checkpoints=True)
        print(res)
        return

    r100 = run_once(roster, 100, args.seed, max(0, args.refresh_every))
    print(f"100 draws (seed={args.seed}): mean={r100['mean']:.2f} std={r100['std']:.4f} min={r100['min']} max={r100['max']} range={r100['range']} H/Hmax={r100['h_m']:.5f} H/H(M-1)={r100['h_m1']:.5f} rep1={r100['repeats']} rep5={r100['rep5']:.2f}%")

    multi = [run_once(roster, 100, args.seed + t * 1009, max(0, args.refresh_every)) for t in range(max(1, args.multi))]
    print(f"100 draws ({args.multi}-seed avg): std={sum(x['std'] for x in multi)/len(multi):.4f} range={sum(x['range'] for x in multi)/len(multi):.2f} H/Hmax={sum(x['h_m'] for x in multi)/len(multi):.5f} rep5={sum(x['rep5'] for x in multi)/len(multi):.2f}%")

    print("10,000 draws checkpoints:")
    r10k = run_once(roster, 10000, args.seed, max(0, args.refresh_every), print_checkpoints=True)
    print(f"10,000 draws summary: std={r10k['std']:.4f} min={r10k['min']} max={r10k['max']} range={r10k['range']} H/Hmax={r10k['h_m']:.5f} H/H(M-1)={r10k['h_m1']:.5f} rep1={r10k['repeats']} rep5={r10k['rep5']:.2f}% gap=p50:{r10k['p50']}/p95:{r10k['p95']}/p99:{r10k['p99']}/max:{r10k['gmax']} clamp={r10k['clamp_pct']:.4f}%")


if __name__ == "__main__":
    main()

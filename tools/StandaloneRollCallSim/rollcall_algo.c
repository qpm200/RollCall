/*
 * Extracted pure fair core formula from origin/main (v3.4.0, commit 008ec4c).
 * Zero external dependencies (standard C99 + libm).
 * Zero WinUI / IO / persistence / CWJ easter egg / AdaptiveScenarioRecognizer logic.
 *
 * Build:
 *   gcc -O3 -std=c99 rollcall_algo.c -lm -o rollcall_algo
 * Run:
 *   ./rollcall_algo
 *   ./rollcall_algo --draws 10000 --students 38 --seed 20261225 --refresh-every 20
 *   ./rollcall_algo --check-deltas --students 38 --seed 20261225
 */

#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define PERTURBATION_RATIO 0.35
#define BALANCE_BETA       0.50
#define MAX_BALANCE_DEV    4.0
#define COOLDOWN_AMP       0.70
#define COOLDOWN_DECAY     0.82
#define MIN_COOLDOWN       0.05

typedef struct {
    int *counts;
    double *offsets;
    int *last_round;
    char **names;
    int count;
    int total_draws;
    int last_selected;
    uint64_t session_seed;
} RollCallState;

static double clamp_d(double v, double lo, double hi) {
    if (v < lo) return lo;
    if (v > hi) return hi;
    return v;
}

static uint64_t next_u64(uint64_t *state) {
    uint64_t z = (*state += 0x9E3779B97F4A7C15ULL);
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31);
}

static double next_unit_double(uint64_t *state) {
    return (double)(next_u64(state) >> 11) * (1.0 / (double)(1ULL << 53));
}

static uint64_t mix_seed(uint64_t a, uint64_t b) {
    uint64_t z = a ^ (b * 0x9E3779B97F4A7C15ULL) ^ 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31);
}

/*
 * Exact UTF-16LE FNV-1a hash matching C# DynamicWeightEngine.MixNameSeed.
 * Decodes UTF-8 code points (including BMP Chinese chars and surrogate pairs).
 */
static uint64_t mix_name_seed_utf8(uint64_t seed, const char *utf8) {
    uint64_t h = 14695981039346656037ULL;
    const unsigned char *p = (const unsigned char *)utf8;
    while (*p) {
        uint32_t cp = 0;
        if ((*p & 0x80) == 0) {
            cp = *p++;
        } else if ((*p & 0xE0) == 0xC0 && p[1]) {
            cp = ((uint32_t)(p[0] & 0x1F) << 6) | (uint32_t)(p[1] & 0x3F);
            p += 2;
        } else if ((*p & 0xF0) == 0xE0 && p[1] && p[2]) {
            cp = ((uint32_t)(p[0] & 0x0F) << 12) | ((uint32_t)(p[1] & 0x3F) << 6) | (uint32_t)(p[2] & 0x3F);
            p += 3;
        } else if ((*p & 0xF8) == 0xF0 && p[1] && p[2] && p[3]) {
            cp = ((uint32_t)(p[0] & 0x07) << 18) | ((uint32_t)(p[1] & 0x3F) << 12) |
                 ((uint32_t)(p[2] & 0x3F) << 6) | (uint32_t)(p[3] & 0x3F);
            p += 4;
        } else {
            cp = *p++;
        }

        if (cp <= 0xFFFF) {
            uint16_t u = (uint16_t)cp;
            h ^= (uint8_t)(u & 0xFF);
            h *= 1099511628211ULL;
            h ^= (uint8_t)(u >> 8);
            h *= 1099511628211ULL;
        } else {
            uint32_t v = cp - 0x10000;
            uint16_t hi = (uint16_t)(0xD800 + (v >> 10));
            uint16_t lo = (uint16_t)(0xDC00 + (v & 0x3FF));
            h ^= (uint8_t)(hi & 0xFF); h *= 1099511628211ULL;
            h ^= (uint8_t)(hi >> 8);   h *= 1099511628211ULL;
            h ^= (uint8_t)(lo & 0xFF); h *= 1099511628211ULL;
            h ^= (uint8_t)(lo >> 8);   h *= 1099511628211ULL;
        }
    }

    uint64_t state = seed ^ (h * 0x9E3779B97F4A7C15ULL);
    return state == 0 ? 0x9E3779B97F4A7C15ULL : state;
}

static void generate_name_bound_deltas(char **names, int m, double max_abs_delta, uint64_t seed, double *out_deltas) {
    if (m <= 1 || max_abs_delta <= 0.0) {
        for (int i = 0; i < m; i++) out_deltas[i] = 0.0;
        return;
    }

    double *raw = (double *)malloc((size_t)m * sizeof(double));
    double sum = 0.0;
    for (int i = 0; i < m; i++) {
        uint64_t st = mix_name_seed_utf8(seed, names[i]);
        double u = next_unit_double(&st) * 2.0 - 1.0;
        raw[i] = u;
        sum += u;
    }

    double mean = sum / (double)m;
    double max_abs = 0.0;
    for (int i = 0; i < m; i++) {
        raw[i] -= mean;
        double a = fabs(raw[i]);
        if (a > max_abs) max_abs = a;
    }

    double scale = max_abs > 1.0 ? (max_abs_delta / max_abs) : max_abs_delta;
    for (int i = 0; i < m; i++) {
        out_deltas[i] = raw[i] * scale;
    }
    free(raw);
}

static void compute_probabilities(const RollCallState *st, double *out_probs, long *out_clamp_hits) {
    int m = st->count;
    if (m <= 0) return;
    if (m == 1) {
        out_probs[0] = 1.0;
        if (out_clamp_hits) *out_clamp_hits = 0;
        return;
    }

    double base_prob = 1.0 / (double)m;
    double *deltas = (double *)malloc((size_t)m * sizeof(double));
    double *weights = (double *)malloc((size_t)m * sizeof(double));
    generate_name_bound_deltas(st->names, m, base_prob * PERTURBATION_RATIO, st->session_seed, deltas);

    double total_eff = 0.0;
    for (int i = 0; i < m; i++) {
        total_eff += (double)st->counts[i] + st->offsets[i];
    }
    double avg_eff = total_eff / (double)m;

    double total_w = 0.0;
    long clamps = 0;
    int hard_anti_repeat = (m > 1 && st->last_selected >= 0);

    for (int i = 0; i < m; i++) {
        double eff = (double)st->counts[i] + st->offsets[i];
        double raw_diff = eff - avg_eff;
        if (raw_diff < -MAX_BALANCE_DEV || raw_diff > MAX_BALANCE_DEV) clamps++;
        double diff = clamp_d(raw_diff, -MAX_BALANCE_DEV, MAX_BALANCE_DEV);
        double balance = exp(-BALANCE_BETA * diff);

        if (hard_anti_repeat && i == st->last_selected) {
            weights[i] = 0.0;
        } else {
            double cooldown = 1.0;
            if (st->total_draws > 0 && st->last_round[i] >= 0) {
                int gap = st->total_draws - st->last_round[i];
                if (gap < 1) gap = 1;
                double supp = COOLDOWN_AMP * pow(COOLDOWN_DECAY, (double)(gap - 1));
                cooldown = clamp_d(1.0 - supp, MIN_COOLDOWN, 1.0);
            }
            double p0 = base_prob + deltas[i];
            if (p0 < 0.0) p0 = 0.0;
            weights[i] = p0 * balance * cooldown;
            total_w += weights[i];
        }
    }

    if (total_w <= 0.0) {
        for (int i = 0; i < m; i++) out_probs[i] = base_prob;
    } else {
        for (int i = 0; i < m; i++) out_probs[i] = weights[i] / total_w;
    }

    if (out_clamp_hits) *out_clamp_hits = clamps;
    free(deltas);
    free(weights);
}

static int select_next(RollCallState *st, uint64_t *rng, double *probs_buf, long *clamp_hits) {
    compute_probabilities(st, probs_buf, clamp_hits);
    double u = next_unit_double(rng);
    double acc = 0.0;
    int winner = st->count - 1;
    for (int i = 0; i < st->count; i++) {
        acc += probs_buf[i];
        if (u < acc) {
            winner = i;
            break;
        }
    }
    st->total_draws++;
    st->last_selected = winner;
    st->counts[winner]++;
    st->last_round[winner] = st->total_draws;
    return winner;
}

static int cmp_int(const void *a, const void *b) {
    int x = *(const int *)a;
    int y = *(const int *)b;
    return (x > y) - (x < y);
}

typedef struct {
    int draws;
    double mean, std;
    int min_c, max_c, range, zeros;
    double h_m, h_m1;
    int repeats;
    double rep5_pct;
    int p50, p95, p99, gmax;
    double clamp_pct;
    long clamp_hits;
} RunStats;

static RunStats run_once(char **names, int m, int draws, uint64_t seed, int refresh_every, int print_cp) {
    RollCallState st;
    st.count = m;
    st.names = names;
    st.counts = (int *)calloc((size_t)m, sizeof(int));
    st.offsets = (double *)calloc((size_t)m, sizeof(double));
    st.last_round = (int *)malloc((size_t)m * sizeof(int));
    for (int i = 0; i < m; i++) st.last_round[i] = -1;
    st.total_draws = 0;
    st.last_selected = -1;

    uint64_t rng = mix_seed(seed, 0x123456789ABCDEF0ULL);
    uint64_t salt_rng = mix_seed(seed, 0xFEDCBA9876543210ULL);
    st.session_seed = next_u64(&salt_rng);
    if (st.session_seed == 0) st.session_seed = 1ULL;

    double *probs = (double *)malloc((size_t)m * sizeof(double));
    int *gaps = (int *)malloc((size_t)draws * sizeof(int));
    int *prev = (int *)malloc((size_t)m * sizeof(int));
    for (int i = 0; i < m; i++) prev[i] = -1;
    int recent5[5] = {-1, -1, -1, -1, -1};
    int gap_cnt = 0;
    int repeats = 0;
    int rep5_hits = 0;
    long total_clamps = 0;
    double h_sum = 0.0;
    int last_w = -1;

    for (int r = 1; r <= draws; r++) {
        int t = r - 1;
        if (refresh_every > 0 && t > 0 && (t % refresh_every) == 0) {
            st.session_seed = next_u64(&salt_rng);
            if (st.session_seed == 0) st.session_seed = 1ULL;
        }

        long c_hits = 0;
        int w = select_next(&st, &rng, probs, &c_hits);
        total_clamps += c_hits;

        double h = 0.0;
        for (int i = 0; i < m; i++) {
            if (probs[i] > 0.0) h -= probs[i] * log2(probs[i]);
        }
        h_sum += h;

        if (w == last_w) repeats++;
        for (int k = 0; k < 5; k++) {
            if (recent5[k] == w) {
                rep5_hits++;
                break;
            }
        }
        if (prev[w] >= 0) gaps[gap_cnt++] = r - prev[w];
        prev[w] = r;
        last_w = w;
        for (int k = 4; k > 0; k--) recent5[k] = recent5[k - 1];
        recent5[0] = w;

        if (print_cp && (r == 100 || r == 1000 || r == 5000 || r == 10000 || r == 100000 || r == draws)) {
            double avg = (double)r / (double)m;
            double var = 0.0;
            int mn = st.counts[0], mx = st.counts[0];
            for (int i = 0; i < m; i++) {
                double d = (double)st.counts[i] - avg;
                var += d * d;
                if (st.counts[i] < mn) mn = st.counts[i];
                if (st.counts[i] > mx) mx = st.counts[i];
            }
            printf("  T=%7d | mean=%7.2f | std=%6.4f | min=%4d | max=%4d | range=%2d\n",
                   r, avg, sqrt(var / (double)m), mn, mx, mx - mn);
        }
    }

    double mean = (double)draws / (double)m;
    double var = 0.0;
    int mn = st.counts[0], mx = st.counts[0], zeros = 0;
    for (int i = 0; i < m; i++) {
        double d = (double)st.counts[i] - mean;
        var += d * d;
        if (st.counts[i] < mn) mn = st.counts[i];
        if (st.counts[i] > mx) mx = st.counts[i];
        if (st.counts[i] == 0) zeros++;
    }

    qsort(gaps, (size_t)gap_cnt, sizeof(int), cmp_int);
    int p50 = 0, p95 = 0, p99 = 0, gmax = 0;
    if (gap_cnt > 0) {
        int i50 = (int)ceil(0.50 * gap_cnt) - 1;
        int i95 = (int)ceil(0.95 * gap_cnt) - 1;
        int i99 = (int)ceil(0.99 * gap_cnt) - 1;
        p50 = gaps[i50 < 0 ? 0 : (i50 >= gap_cnt ? gap_cnt - 1 : i50)];
        p95 = gaps[i95 < 0 ? 0 : (i95 >= gap_cnt ? gap_cnt - 1 : i95)];
        p99 = gaps[i99 < 0 ? 0 : (i99 >= gap_cnt ? gap_cnt - 1 : i99)];
        gmax = gaps[gap_cnt - 1];
    }

    double avg_h = h_sum / (double)draws;
    RunStats res;
    res.draws = draws;
    res.mean = mean;
    res.std = sqrt(var / (double)m);
    res.min_c = mn;
    res.max_c = mx;
    res.range = mx - mn;
    res.zeros = zeros;
    res.h_m = avg_h / log2((double)m);
    res.h_m1 = avg_h / log2((double)(m - 1));
    res.repeats = repeats;
    res.rep5_pct = 100.0 * (double)rep5_hits / (double)draws;
    res.p50 = p50;
    res.p95 = p95;
    res.p99 = p99;
    res.gmax = gmax;
    res.clamp_hits = total_clamps;
    res.clamp_pct = 100.0 * (double)total_clamps / ((double)draws * (double)m);

    free(st.counts);
    free(st.offsets);
    free(st.last_round);
    free(probs);
    free(gaps);
    free(prev);
    return res;
}

int main(int argc, char **argv) {
    int custom_draws = -1;
    int students = 38;
    uint64_t seed = 20261225ULL;
    int refresh_every = 20;
    int multi = 50;
    int check_deltas = 0;

    for (int i = 1; i < argc; i++) {
        if (strcmp(argv[i], "--draws") == 0 && i + 1 < argc) custom_draws = atoi(argv[++i]);
        else if (strcmp(argv[i], "--students") == 0 && i + 1 < argc) students = atoi(argv[++i]);
        else if (strcmp(argv[i], "--seed") == 0 && i + 1 < argc) seed = strtoull(argv[++i], NULL, 10);
        else if (strcmp(argv[i], "--refresh-every") == 0 && i + 1 < argc) refresh_every = atoi(argv[++i]);
        else if (strcmp(argv[i], "--multi") == 0 && i + 1 < argc) multi = atoi(argv[++i]);
        else if (strcmp(argv[i], "--check-deltas") == 0) check_deltas = 1;
    }

    if (students < 2) students = 2;
    if (refresh_every < 0) refresh_every = 0;
    if (multi < 1) multi = 1;

    char **names = (char **)malloc((size_t)students * sizeof(char *));
    for (int i = 0; i < students; i++) {
        names[i] = (char *)malloc(32);
        snprintf(names[i], 32, "同学%d", i + 1);
    }

    if (check_deltas) {
        double *deltas = (double *)malloc((size_t)students * sizeof(double));
        generate_name_bound_deltas(names, students, (1.0 / (double)students) * PERTURBATION_RATIO, seed, deltas);
        int limit = students < 5 ? students : 5;
        double sum = 0.0;
        for (int i = 0; i < students; i++) sum += deltas[i];
        for (int i = 0; i < limit; i++) {
            printf("%s: %+.12f\n", names[i], deltas[i]);
        }
        printf("sum=%+.12e\n", sum);
        free(deltas);
        for (int i = 0; i < students; i++) free(names[i]);
        free(names);
        return 0;
    }

    printf("Students: %d | Refresh every: %d | Seed: %llu\n", students, refresh_every, (unsigned long long)seed);
    if (custom_draws > 0) {
        RunStats r = run_once(names, students, custom_draws, seed, refresh_every, 1);
        printf("Custom(%d): std=%.4f min=%d max=%d range=%d H/Hmax=%.5f H/H(M-1)=%.5f rep1=%d rep5=%.2f%% gap=p50:%d/p95:%d/p99:%d/max:%d clamp=%.4f%%\n",
               custom_draws, r.std, r.min_c, r.max_c, r.range, r.h_m, r.h_m1, r.repeats, r.rep5_pct, r.p50, r.p95, r.p99, r.gmax, r.clamp_pct);
    } else {
        RunStats r100 = run_once(names, students, 100, seed, refresh_every, 0);
        printf("100 draws (single): mean=%.2f std=%.4f min=%d max=%d range=%d H/Hmax=%.5f H/H(M-1)=%.5f rep1=%d rep5=%.2f%%\n",
               r100.mean, r100.std, r100.min_c, r100.max_c, r100.range, r100.h_m, r100.h_m1, r100.repeats, r100.rep5_pct);

        double s_std = 0, s_rng = 0, s_hm = 0, s_r5 = 0;
        for (int t = 0; t < multi; t++) {
            RunStats rt = run_once(names, students, 100, seed + (uint64_t)t * 1009ULL, refresh_every, 0);
            s_std += rt.std; s_rng += rt.range; s_hm += rt.h_m; s_r5 += rt.rep5_pct;
        }
        printf("100 draws (%d-seed avg): std=%.4f range=%.2f H/Hmax=%.5f rep5=%.2f%%\n",
               multi, s_std / multi, s_rng / multi, s_hm / multi, s_r5 / multi);

        printf("10,000 draws checkpoints:\n");
        RunStats r10k = run_once(names, students, 10000, seed, refresh_every, 1);
        printf("10,000 draws summary: std=%.4f min=%d max=%d range=%d H/Hmax=%.5f H/H(M-1)=%.5f rep1=%d rep5=%.2f%% gap=p50:%d/p95:%d/p99:%d/max:%d clamp=%.4f%%\n",
               r10k.std, r10k.min_c, r10k.max_c, r10k.range, r10k.h_m, r10k.h_m1, r10k.repeats, r10k.rep5_pct, r10k.p50, r10k.p95, r10k.p99, r10k.gmax, r10k.clamp_pct);
    }

    for (int i = 0; i < students; i++) free(names[i]);
    free(names);
    return 0;
}

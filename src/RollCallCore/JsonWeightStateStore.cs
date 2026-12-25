using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
#if NET6_0_OR_GREATER
using System.Text.Json;
using System.Text.Json.Serialization;
#endif

namespace RollCallCore
{
    /// <summary>
    /// Atomic UTF-8 JSON persistence store for <see cref="DynamicWeightSnapshot"/>.
    /// Uses System.Text.Json on .NET 6/10 and a zero-dependency JSON codec on .NET Framework 4.0.
    /// </summary>
    public sealed class JsonWeightStateStore : IWeightStateStore
    {
#if NET6_0_OR_GREATER
        private static readonly JsonSerializerOptions SerializerOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };
#endif

        public DynamicWeightSnapshot Load(string filePath)
        {
            DynamicWeightSnapshot snapshot;
            bool ignoredCorrupt;
            string ignoredError;
            TryLoad(filePath, out snapshot, out ignoredCorrupt, out ignoredError);
            return snapshot;
        }

        public bool TryLoad(
            string filePath,
            out DynamicWeightSnapshot snapshot,
            out bool corruptBackedUp,
            out string errorMessage)
        {
            corruptBackedUp = false;
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                snapshot = new DynamicWeightSnapshot();
                return true;
            }

            string json = null;
            const int maxAttempts = 3;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(fs, Encoding.UTF8))
                    {
                        json = reader.ReadToEnd();
                    }

                    break;
                }
                catch (FileNotFoundException)
                {
                    snapshot = new DynamicWeightSnapshot();
                    return true;
                }
                catch (DirectoryNotFoundException)
                {
                    snapshot = new DynamicWeightSnapshot();
                    return true;
                }
                catch (IOException ex)
                {
                    if (attempt + 1 < maxAttempts)
                    {
                        System.Threading.Thread.Sleep(25 * (attempt + 1));
                        continue;
                    }

                    errorMessage = ex.Message;
                    snapshot = new DynamicWeightSnapshot();
                    return false;
                }
                catch (Exception ex)
                {
                    errorMessage = ex.Message;
                    snapshot = new DynamicWeightSnapshot();
                    return false;
                }
            }

            if (string.IsNullOrWhiteSpace(json))
            {
                snapshot = new DynamicWeightSnapshot();
                return true;
            }

            try
            {
#if NET6_0_OR_GREATER
                DynamicWeightSnapshot loaded = JsonSerializer.Deserialize<DynamicWeightSnapshot>(json, SerializerOptions);
                if (loaded != null)
                {
                    if (loaded.RecentDraws == null) loaded.RecentDraws = new List<string>();
                    if (loaded.ChenState == null) loaded.ChenState = new ChenEasterEggState();
                    if (loaded.LessonState == null) loaded.LessonState = new LessonState();
                    if (loaded.ScenarioState == null) loaded.ScenarioState = new ScenarioLearningState();
                    if (loaded.Students == null) loaded.Students = new List<StudentDrawRecord>();
                    snapshot = loaded;
                    return true;
                }
#else
                DynamicWeightSnapshot loaded;
                if (LegacyJsonCodec.TryDeserialize(json, out loaded))
                {
                    snapshot = loaded;
                    return true;
                }
#endif
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }

            corruptBackedUp = TryBackupCorruptFile(filePath);
            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = "权重记录文件格式损坏";
            }

            snapshot = new DynamicWeightSnapshot();
            return true;
        }

        public void Save(string filePath, DynamicWeightSnapshot snapshot)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path cannot be null or empty.", "filePath");
            }

            DynamicWeightSnapshot payload = snapshot ?? new DynamicWeightSnapshot();

#if NET6_0_OR_GREATER
            string json = JsonSerializer.Serialize(payload, SerializerOptions);
#else
            string json = LegacyJsonCodec.Serialize(payload);
#endif
            byte[] bytes = new UTF8Encoding(false).GetBytes(json);

            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = fullPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(fullPath))
                {
                    File.Replace(tempPath, fullPath, null, true);
                }
                else
                {
                    File.Move(tempPath, fullPath);
                }
            }
            catch (UnauthorizedAccessException) when (File.Exists(fullPath))
            {
                // Installed directory denies CreateFiles (temp files), while per-file ACL grants Modify on fullPath.
                using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.SetLength(bytes.Length);
                    fs.Flush(true);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        private static bool TryBackupCorruptFile(string filePath)
        {
            try
            {
                string backupPath = filePath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                if (!File.Exists(backupPath))
                {
                    File.Copy(filePath, backupPath, overwrite: false);
                    return true;
                }
            }
            catch
            {
            }

            return false;
        }

        internal static class LegacyJsonCodec
        {
            public static string Serialize(DynamicWeightSnapshot s)
            {
                DynamicWeightSnapshot payload = s ?? new DynamicWeightSnapshot();
                var sb = new StringBuilder(512);
                sb.AppendLine("{");
                sb.Append("  \"Version\": ").Append(payload.Version).AppendLine(",");
                sb.Append("  \"TotalDraws\": ").Append(payload.TotalDraws).AppendLine(",");
                sb.Append("  \"LastSelectedName\": ");
                AppendJsonString(sb, payload.LastSelectedName ?? string.Empty);
                sb.AppendLine(",");

                sb.Append("  \"RecentDraws\": [");
                if (payload.RecentDraws != null)
                {
                    bool firstRecent = true;
                    for (int i = 0; i < payload.RecentDraws.Count; i++)
                    {
                        string entry = payload.RecentDraws[i];
                        if (entry == null)
                        {
                            continue;
                        }

                        if (!firstRecent) sb.Append(", ");
                        firstRecent = false;
                        AppendJsonString(sb, entry);
                    }
                }
                sb.AppendLine("],");

                ChenEasterEggState c = payload.ChenState ?? new ChenEasterEggState();
                sb.AppendLine("  \"ChenState\": {");
                sb.Append("    \"IsEnabled\": ").Append(c.IsEnabled ? "true" : "false").AppendLine();
                sb.AppendLine("  },");

                LessonState l = payload.LessonState ?? new LessonState();
                sb.AppendLine("  \"LessonState\": {");
                sb.Append("    \"LessonId\": ");
                AppendJsonString(sb, l.LessonId ?? string.Empty);
                sb.AppendLine(",");
                sb.Append("    \"TotalDrawCount\": ").Append(l.TotalDrawCount).AppendLine(",");
                sb.Append("    \"CwjHasBeenSelected\": ").Append(l.CwjHasBeenSelected ? "true" : "false").AppendLine(",");
                sb.Append("    \"CwjMissCount\": ").Append(l.CwjMissCount).AppendLine(",");
                sb.Append("    \"LessonDrawTarget\": ").Append(l.LessonDrawTarget).AppendLine(",");
                sb.Append("    \"IsActive\": ").Append(l.IsActive ? "true" : "false").AppendLine();
                sb.AppendLine("  },");

                sb.Append("  \"LearnedLessonDrawTarget\": ").Append(payload.LearnedLessonDrawTarget.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("  \"CompletedLessonCount\": ").Append(payload.CompletedLessonCount).AppendLine(",");

                ScenarioLearningState sc = payload.ScenarioState ?? new ScenarioLearningState();
                sb.AppendLine("  \"ScenarioState\": {");
                sb.Append("    \"LearnedNormalIntervalSec\": ").Append(sc.LearnedNormalIntervalSec.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"LearnedBurstIntervalSec\": ").Append(sc.LearnedBurstIntervalSec.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"LearnedSmallPoolMaxCount\": ").Append(sc.LearnedSmallPoolMaxCount.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"LearnedSmallPoolMaxRatio\": ").Append(sc.LearnedSmallPoolMaxRatio.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"LearnedNormalActiveRatio\": ").Append(sc.LearnedNormalActiveRatio.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"NormalObservations\": ").Append(sc.NormalObservations).AppendLine(",");
                sb.Append("    \"SmallPoolObservations\": ").Append(sc.SmallPoolObservations).AppendLine(",");
                sb.Append("    \"BurstObservations\": ").Append(sc.BurstObservations).AppendLine(",");
                sb.Append("    \"CurrentScenario\": ").Append((int)sc.CurrentScenario).AppendLine(",");
                sb.Append("    \"NormalConfidence\": ").Append(sc.NormalConfidence.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"SmallPoolConfidence\": ").Append(sc.SmallPoolConfidence.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"BurstConfidence\": ").Append(sc.BurstConfidence.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"LastDrawUtc\": ");
                if (sc.LastDrawUtc.HasValue)
                {
                    AppendJsonString(sb, sc.LastDrawUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append("null");
                }
                sb.AppendLine(",");
                sb.Append("    \"BurstStreakCount\": ").Append(sc.BurstStreakCount).AppendLine(",");
                sb.Append("    \"RecentRosterEditBoost\": ").Append(sc.RecentRosterEditBoost.ToString("R", CultureInfo.InvariantCulture)).AppendLine();
                sb.AppendLine("  },");

                sb.AppendLine("  \"Students\": [");
                if (payload.Students != null)
                {
                    var validStudents = new List<StudentDrawRecord>(payload.Students.Count);
                    for (int i = 0; i < payload.Students.Count; i++)
                    {
                        if (payload.Students[i] != null)
                        {
                            validStudents.Add(payload.Students[i]);
                        }
                    }

                    for (int i = 0; i < validStudents.Count; i++)
                    {
                        StudentDrawRecord r = validStudents[i];
                        sb.Append("    { \"Name\": ");
                        AppendJsonString(sb, r.Name ?? string.Empty);
                        sb.Append(", \"DrawCount\": ").Append(r.DrawCount);
                        sb.Append(", \"EffectiveCountOffset\": ").Append(r.EffectiveCountOffset.ToString("R", CultureInfo.InvariantCulture));
                        sb.Append(", \"LastDrawRound\": ").Append(r.LastDrawRound);
                        sb.Append(", \"LastDrawUtc\": ");
                        if (r.LastDrawUtc.HasValue)
                        {
                            AppendJsonString(sb, r.LastDrawUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append("null");
                        }
                        sb.Append(i + 1 < validStudents.Count ? " }," : " }");
                        sb.AppendLine();
                    }
                }
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                return sb.ToString();
            }

            public static DynamicWeightSnapshot Deserialize(string json)
            {
                DynamicWeightSnapshot snap;
                TryDeserialize(json, out snap);
                return snap;
            }

            public static bool TryDeserialize(string json, out DynamicWeightSnapshot snapshot)
            {
                snapshot = new DynamicWeightSnapshot();
                if (string.IsNullOrWhiteSpace(json))
                {
                    return true;
                }

                int pos = 0;
                bool ok;
                object root = ParseValue(json, ref pos, out ok);
                SkipWs(json, ref pos);
                var dict = root as Dictionary<string, object>;
                if (!ok || dict == null || pos != json.Length)
                {
                    return false;
                }

                snapshot.Version = GetInt(dict, "Version", 1);
                snapshot.TotalDraws = GetInt(dict, "TotalDraws", 0);
                snapshot.LastSelectedName = GetString(dict, "LastSelectedName", string.Empty);

                var recent = GetList(dict, "RecentDraws");
                if (recent != null)
                {
                    foreach (object item in recent)
                    {
                        string str = item as string;
                        if (!string.IsNullOrEmpty(str)) snapshot.RecentDraws.Add(str);
                    }
                }

                var chenDict = GetDict(dict, "ChenState");
                if (chenDict != null)
                {
                    snapshot.ChenState = new ChenEasterEggState
                    {
                        IsEnabled = GetBool(chenDict, "IsEnabled", true)
                    };
                }

                var lessonDict = GetDict(dict, "LessonState");
                if (lessonDict != null)
                {
                    snapshot.LessonState = new LessonState
                    {
                        LessonId = GetString(lessonDict, "LessonId", string.Empty),
                        TotalDrawCount = GetInt(lessonDict, "TotalDrawCount", 0),
                        CwjHasBeenSelected = GetBool(lessonDict, "CwjHasBeenSelected", false),
                        CwjMissCount = GetInt(lessonDict, "CwjMissCount", 0),
                        LessonDrawTarget = GetInt(lessonDict, "LessonDrawTarget", 0),
                        IsActive = GetBool(lessonDict, "IsActive", false)
                    };
                }

                var scenarioDict = GetDict(dict, "ScenarioState");
                if (scenarioDict != null)
                {
                    int rawScenario = GetInt(scenarioDict, "CurrentScenario", 0);
                    DrawScenario parsedScenario = Enum.IsDefined(typeof(DrawScenario), rawScenario)
                        ? (DrawScenario)rawScenario
                        : DrawScenario.NormalClass;
                    snapshot.ScenarioState = new ScenarioLearningState
                    {
                        LearnedNormalIntervalSec = GetDouble(scenarioDict, "LearnedNormalIntervalSec", ScenarioLearningState.DefaultNormalIntervalSec),
                        LearnedBurstIntervalSec = GetDouble(scenarioDict, "LearnedBurstIntervalSec", ScenarioLearningState.DefaultBurstIntervalSec),
                        LearnedSmallPoolMaxCount = GetDouble(scenarioDict, "LearnedSmallPoolMaxCount", ScenarioLearningState.DefaultSmallPoolMaxCount),
                        LearnedSmallPoolMaxRatio = GetDouble(scenarioDict, "LearnedSmallPoolMaxRatio", ScenarioLearningState.DefaultSmallPoolMaxRatio),
                        LearnedNormalActiveRatio = GetDouble(scenarioDict, "LearnedNormalActiveRatio", ScenarioLearningState.DefaultNormalActiveRatio),
                        NormalObservations = GetInt(scenarioDict, "NormalObservations", 0),
                        SmallPoolObservations = GetInt(scenarioDict, "SmallPoolObservations", 0),
                        BurstObservations = GetInt(scenarioDict, "BurstObservations", 0),
                        CurrentScenario = parsedScenario,
                        NormalConfidence = GetDouble(scenarioDict, "NormalConfidence", 1.0),
                        SmallPoolConfidence = GetDouble(scenarioDict, "SmallPoolConfidence", 0.0),
                        BurstConfidence = GetDouble(scenarioDict, "BurstConfidence", 0.0),
                        LastDrawUtc = GetDateTime(scenarioDict, "LastDrawUtc"),
                        BurstStreakCount = GetInt(scenarioDict, "BurstStreakCount", 0),
                        RecentRosterEditBoost = GetDouble(scenarioDict, "RecentRosterEditBoost", 0.0)
                    }.Clone();
                }

                snapshot.LearnedLessonDrawTarget = GetDouble(
                    dict,
                    "LearnedLessonDrawTarget",
                    CwjDynamicWeightConfig.Default.DefaultLessonDrawTarget);
                snapshot.CompletedLessonCount = GetInt(dict, "CompletedLessonCount", 0);

                var students = GetList(dict, "Students");
                if (students != null)
                {
                    foreach (object item in students)
                    {
                        var sd = item as Dictionary<string, object>;
                        if (sd == null) continue;
                        string name = GetString(sd, "Name", string.Empty);
                        if (string.IsNullOrEmpty(name)) continue;
                        snapshot.Students.Add(new StudentDrawRecord(
                            name,
                            GetInt(sd, "DrawCount", 0),
                            GetDouble(sd, "EffectiveCountOffset", 0.0),
                            GetInt(sd, "LastDrawRound", -1),
                            GetDateTime(sd, "LastDrawUtc")));
                    }
                }

                return true;
            }

            private static void AppendJsonString(StringBuilder sb, string value)
            {
                sb.Append('"');
                for (int i = 0; i < value.Length; i++)
                {
                    char ch = value[i];
                    switch (ch)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (ch < 0x20)
                            {
                                sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                            }
                            else
                            {
                                sb.Append(ch);
                            }
                            break;
                    }
                }
                sb.Append('"');
            }

            private static void SkipWs(string s, ref int p)
            {
                while (p < s.Length && char.IsWhiteSpace(s[p])) p++;
            }

            private static object ParseValue(string s, ref int p, out bool ok)
            {
                SkipWs(s, ref p);
                if (p >= s.Length) { ok = false; return null; }
                char c = s[p];
                if (c == '{') return ParseObject(s, ref p, out ok);
                if (c == '[') return ParseArray(s, ref p, out ok);
                if (c == '"') return ParseString(s, ref p, out ok);
                if (c == 't' && p + 4 <= s.Length && string.CompareOrdinal(s, p, "true", 0, 4) == 0) { p += 4; ok = true; return true; }
                if (c == 'f' && p + 5 <= s.Length && string.CompareOrdinal(s, p, "false", 0, 5) == 0) { p += 5; ok = true; return false; }
                if (c == 'n' && p + 4 <= s.Length && string.CompareOrdinal(s, p, "null", 0, 4) == 0) { p += 4; ok = true; return null; }
                if (c == '-' || char.IsDigit(c)) return ParseNumber(s, ref p, out ok);
                ok = false;
                return null;
            }

            private static Dictionary<string, object> ParseObject(string s, ref int p, out bool ok)
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                p++; // '{'
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == '}') { p++; ok = true; return d; }
                while (p < s.Length)
                {
                    SkipWs(s, ref p);
                    bool keyOk;
                    string key = ParseString(s, ref p, out keyOk);
                    if (!keyOk || key == null) { ok = false; return d; }
                    SkipWs(s, ref p);
                    if (p >= s.Length || s[p] != ':') { ok = false; return d; }
                    p++; // ':'
                    bool valOk;
                    object val = ParseValue(s, ref p, out valOk);
                    if (!valOk) { ok = false; return d; }
                    d[key] = val;
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ',') { p++; continue; }
                    if (p < s.Length && s[p] == '}') { p++; ok = true; return d; }
                    ok = false;
                    return d;
                }

                ok = false;
                return d;
            }

            private static List<object> ParseArray(string s, ref int p, out bool ok)
            {
                var list = new List<object>();
                p++; // '['
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == ']') { p++; ok = true; return list; }
                while (p < s.Length)
                {
                    bool itemOk;
                    list.Add(ParseValue(s, ref p, out itemOk));
                    if (!itemOk) { ok = false; return list; }
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ',') { p++; continue; }
                    if (p < s.Length && s[p] == ']') { p++; ok = true; return list; }
                    ok = false;
                    return list;
                }

                ok = false;
                return list;
            }

            private static string ParseString(string s, ref int p, out bool ok)
            {
                if (p >= s.Length || s[p] != '"') { ok = false; return null; }
                p++;
                var sb = new StringBuilder();
                while (p < s.Length)
                {
                    char c = s[p++];
                    if (c == '"') { ok = true; return sb.ToString(); }
                    if (c == '\\')
                    {
                        if (p >= s.Length) { ok = false; return null; }
                        char e = s[p++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (p + 4 > s.Length) { ok = false; return null; }
                                int code;
                                if (!int.TryParse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    ok = false;
                                    return null;
                                }
                                sb.Append((char)code);
                                p += 4;
                                break;
                            default:
                                ok = false;
                                return null;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                ok = false;
                return null;
            }

            private static double ParseNumber(string s, ref int p, out bool ok)
            {
                int start = p;
                while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '-' || s[p] == '+' || s[p] == '.' || s[p] == 'e' || s[p] == 'E'))
                {
                    p++;
                }

                double val;
                if (p > start && double.TryParse(s.Substring(start, p - start), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                {
                    ok = true;
                    return val;
                }

                ok = false;
                return 0.0;
            }

            private static int GetInt(Dictionary<string, object> d, string k, int def)
            {
                object v;
                return d.TryGetValue(k, out v) && v is double ? (int)Math.Round((double)v) : def;
            }

            private static bool GetBool(Dictionary<string, object> d, string k, bool def)
            {
                object v;
                return d.TryGetValue(k, out v) && v is bool ? (bool)v : def;
            }

            private static double GetDouble(Dictionary<string, object> d, string k, double def)
            {
                object v;
                return d.TryGetValue(k, out v) && v is double ? (double)v : def;
            }

            private static string GetString(Dictionary<string, object> d, string k, string def)
            {
                object v;
                return d.TryGetValue(k, out v) && v is string ? (string)v : def;
            }

            private static List<object> GetList(Dictionary<string, object> d, string k)
            {
                object v;
                return d.TryGetValue(k, out v) ? v as List<object> : null;
            }

            private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string k)
            {
                object v;
                return d.TryGetValue(k, out v) ? v as Dictionary<string, object> : null;
            }

            private static DateTime? GetDateTime(Dictionary<string, object> d, string k)
            {
                string raw = GetString(d, k, null);
                DateTime dt;
                if (!string.IsNullOrEmpty(raw) &&
                    DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                {
                    return dt;
                }
                return null;
            }
        }
    }
}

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
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return new DynamicWeightSnapshot();
            }

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new DynamicWeightSnapshot();
                }

#if NET6_0_OR_GREATER
                DynamicWeightSnapshot loaded = JsonSerializer.Deserialize<DynamicWeightSnapshot>(json, SerializerOptions);
                return loaded ?? new DynamicWeightSnapshot();
#else
                return LegacyJsonCodec.Deserialize(json) ?? new DynamicWeightSnapshot();
#endif
            }
            catch
            {
                return new DynamicWeightSnapshot();
            }
        }

        public void Save(string filePath, DynamicWeightSnapshot snapshot)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("File path cannot be null or empty.", "filePath");
            }

            DynamicWeightSnapshot payload = snapshot ?? new DynamicWeightSnapshot();
            string fullPath = Path.GetFullPath(filePath);
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

#if NET6_0_OR_GREATER
            string json = JsonSerializer.Serialize(payload, SerializerOptions);
#else
            string json = LegacyJsonCodec.Serialize(payload);
#endif

            string tempPath = fullPath + ".tmp." + Guid.NewGuid().ToString("N");
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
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
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

#if !NET6_0_OR_GREATER
        private static class LegacyJsonCodec
        {
            public static string Serialize(DynamicWeightSnapshot s)
            {
                var sb = new StringBuilder(512);
                sb.AppendLine("{");
                sb.Append("  \"Version\": ").Append(s.Version).AppendLine(",");
                sb.Append("  \"TotalDraws\": ").Append(s.TotalDraws).AppendLine(",");
                sb.Append("  \"LastSelectedName\": ");
                AppendJsonString(sb, s.LastSelectedName ?? string.Empty);
                sb.AppendLine(",");

                sb.Append("  \"RecentDraws\": [");
                if (s.RecentDraws != null)
                {
                    for (int i = 0; i < s.RecentDraws.Count; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        AppendJsonString(sb, s.RecentDraws[i] ?? string.Empty);
                    }
                }
                sb.AppendLine("],");

                ChenEasterEggState c = s.ChenState ?? new ChenEasterEggState();
                sb.AppendLine("  \"ChenState\": {");
                sb.Append("    \"CurrentProbability\": ").Append(c.CurrentProbability.ToString("R", CultureInfo.InvariantCulture)).AppendLine(",");
                sb.Append("    \"ConsecutiveMisses\": ").Append(c.ConsecutiveMisses).AppendLine(",");
                sb.Append("    \"LastHitUtc\": ");
                if (c.LastHitUtc.HasValue)
                {
                    AppendJsonString(sb, c.LastHitUtc.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append("null");
                }
                sb.AppendLine();
                sb.AppendLine("  },");

                sb.AppendLine("  \"Students\": [");
                if (s.Students != null)
                {
                    for (int i = 0; i < s.Students.Count; i++)
                    {
                        StudentDrawRecord r = s.Students[i];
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
                        sb.Append(i + 1 < s.Students.Count ? " }," : " }");
                        sb.AppendLine();
                    }
                }
                sb.AppendLine("  ]");
                sb.AppendLine("}");
                return sb.ToString();
            }

            public static DynamicWeightSnapshot Deserialize(string json)
            {
                // Minimal fallback on net40: returns fresh state if malformed
                var snap = new DynamicWeightSnapshot();
                if (string.IsNullOrEmpty(json)) return snap;
                int pos = 0;
                object root = ParseValue(json, ref pos);
                var dict = root as Dictionary<string, object>;
                if (dict == null) return snap;

                snap.Version = GetInt(dict, "Version", DynamicWeightSnapshot.CurrentVersion);
                snap.TotalDraws = GetInt(dict, "TotalDraws", 0);
                snap.LastSelectedName = GetString(dict, "LastSelectedName", string.Empty);

                var recent = GetList(dict, "RecentDraws");
                if (recent != null)
                {
                    foreach (object item in recent)
                    {
                        string str = item as string;
                        if (!string.IsNullOrEmpty(str)) snap.RecentDraws.Add(str);
                    }
                }

                var chenDict = GetDict(dict, "ChenState");
                if (chenDict != null)
                {
                    snap.ChenState = new ChenEasterEggState
                    {
                        CurrentProbability = GetDouble(chenDict, "CurrentProbability", ChenEasterEggState.BaseProbability),
                        ConsecutiveMisses = GetInt(chenDict, "ConsecutiveMisses", 0),
                        LastHitUtc = GetDateTime(chenDict, "LastHitUtc")
                    };
                }

                var students = GetList(dict, "Students");
                if (students != null)
                {
                    foreach (object item in students)
                    {
                        var sd = item as Dictionary<string, object>;
                        if (sd == null) continue;
                        string name = GetString(sd, "Name", string.Empty);
                        if (string.IsNullOrEmpty(name)) continue;
                        snap.Students.Add(new StudentDrawRecord(
                            name,
                            GetInt(sd, "DrawCount", 0),
                            GetDouble(sd, "EffectiveCountOffset", 0.0),
                            GetInt(sd, "LastDrawRound", -1),
                            GetDateTime(sd, "LastDrawUtc")));
                    }
                }

                return snap;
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

            private static object ParseValue(string s, ref int p)
            {
                SkipWs(s, ref p);
                if (p >= s.Length) return null;
                char c = s[p];
                if (c == '{') return ParseObject(s, ref p);
                if (c == '[') return ParseArray(s, ref p);
                if (c == '"') return ParseString(s, ref p);
                if (c == 't' && p + 4 <= s.Length && s.Substring(p, 4) == "true") { p += 4; return true; }
                if (c == 'f' && p + 5 <= s.Length && s.Substring(p, 5) == "false") { p += 5; return false; }
                if (c == 'n' && p + 4 <= s.Length && s.Substring(p, 4) == "null") { p += 4; return null; }
                return ParseNumber(s, ref p);
            }

            private static Dictionary<string, object> ParseObject(string s, ref int p)
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                p++; // '{'
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == '}') { p++; return d; }
                while (p < s.Length)
                {
                    SkipWs(s, ref p);
                    string key = ParseString(s, ref p);
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ':') p++;
                    object val = ParseValue(s, ref p);
                    if (key != null) d[key] = val;
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ',') { p++; continue; }
                    if (p < s.Length && s[p] == '}') { p++; break; }
                    break;
                }
                return d;
            }

            private static List<object> ParseArray(string s, ref int p)
            {
                var list = new List<object>();
                p++; // '['
                SkipWs(s, ref p);
                if (p < s.Length && s[p] == ']') { p++; return list; }
                while (p < s.Length)
                {
                    list.Add(ParseValue(s, ref p));
                    SkipWs(s, ref p);
                    if (p < s.Length && s[p] == ',') { p++; continue; }
                    if (p < s.Length && s[p] == ']') { p++; break; }
                    break;
                }
                return list;
            }

            private static string ParseString(string s, ref int p)
            {
                if (p >= s.Length || s[p] != '"') return null;
                p++;
                var sb = new StringBuilder();
                while (p < s.Length)
                {
                    char c = s[p++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && p < s.Length)
                    {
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
                                if (p + 4 <= s.Length)
                                {
                                    int code;
                                    if (int.TryParse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    {
                                        sb.Append((char)code);
                                    }
                                    p += 4;
                                }
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }

            private static double ParseNumber(string s, ref int p)
            {
                int start = p;
                while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '-' || s[p] == '+' || s[p] == '.' || s[p] == 'e' || s[p] == 'E'))
                {
                    p++;
                }
                double val;
                if (double.TryParse(s.Substring(start, p - start), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                {
                    return val;
                }
                return 0.0;
            }

            private static int GetInt(Dictionary<string, object> d, string k, int def)
            {
                object v;
                return d.TryGetValue(k, out v) && v is double ? (int)Math.Round((double)v) : def;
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
#endif
    }
}

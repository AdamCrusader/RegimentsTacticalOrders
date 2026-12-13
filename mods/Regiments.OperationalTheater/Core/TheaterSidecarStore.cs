using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Regiments.OperationalTheater
{
    /// <summary>
    /// Review Focus #3 (Non-Invasive Sidecar Isolation):
    /// Pure System.* atomic JSON persistence store keyed by <c>slot_&lt;slotIndex&gt;_seed_&lt;rngSeed&gt;.json</c>.
    /// Overwriting a War Paths slot with a new <c>rngSeed</c> cleanly creates a fresh 1989 theater campaign
    /// while never touching vanilla <c>ProcOpSaveState</c> files.
    /// </summary>
    public static class TheaterSidecarStore
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        public static string GetSidecarPath(string dir, int slotIndex, int rngSeed)
        {
            if (string.IsNullOrWhiteSpace(dir))
                throw new ArgumentException("Sidecar directory is required.", nameof(dir));

            return Path.Combine(dir, $"slot_{slotIndex}_seed_{rngSeed}.json");
        }

        public static TheaterCampaignState LoadOrCreate(string dir, int slotIndex, int rngSeed, string coalition)
        {
            string path = GetSidecarPath(dir, slotIndex, rngSeed);
            if (File.Exists(path))
            {
                try
                {
                    string json = File.ReadAllText(path, Utf8NoBom);
                    TheaterCampaignState loaded = DeserializeState(json);
                    if (loaded != null
                        && loaded.SlotIndex == slotIndex
                        && loaded.RngSeed == rngSeed
                        && loaded.Sectors != null
                        && loaded.Sectors.Count == TheaterGraphEngine.SectorCount)
                    {
                        return loaded;
                    }
                }
                catch
                {
                    // Corrupted or truncated sidecar: regenerate cleanly below without touching vanilla saves.
                }
            }

            TheaterCampaignState created = TheaterGraphEngine.CreateForRun(rngSeed, coalition);
            created.SlotIndex = slotIndex;
            Save(dir, created);
            return created;
        }

        public static void Save(string dir, TheaterCampaignState state)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));

            string targetPath = GetSidecarPath(dir, state.SlotIndex, state.RngSeed);
            Directory.CreateDirectory(dir);

            string json = SerializeState(state);
            string tmpPath = targetPath + ".tmp." + Guid.NewGuid().ToString("N");

            try
            {
                File.WriteAllText(tmpPath, json, Utf8NoBom);
                if (File.Exists(targetPath))
                {
                    File.Replace(tmpPath, targetPath, destinationBackupFileName: null);
                }
                else
                {
                    File.Move(tmpPath, targetPath);
                }
            }
            catch
            {
                TryDeleteQuietly(tmpPath);
                throw;
            }
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort cleanup of temp file.
            }
        }

        internal static string SerializeState(TheaterCampaignState state)
        {
            var sb = new StringBuilder(4096);
            sb.Append("{\n");
            AppendIntField(sb, 1, "schemaVersion", state.SchemaVersion, true);
            AppendIntField(sb, 1, "slotIndex", state.SlotIndex, true);
            AppendIntField(sb, 1, "rngSeed", state.RngSeed, true);
            AppendStringField(sb, 1, "playerCoalition", state.PlayerCoalition, true);
            AppendIntField(sb, 1, "region", (int)state.Region, true);
            AppendStringField(sb, 1, "regionTitle", state.RegionTitle, true);
            AppendIntField(sb, 1, "currentPhaseIndex", state.CurrentPhaseIndex, true);
            AppendIntField(sb, 1, "activeSectorId", state.ActiveSectorId, true);

            // Sectors
            sb.Append("  \"sectors\": [\n");
            List<TheaterSectorNode> sectors = state.Sectors ?? new List<TheaterSectorNode>();
            for (int i = 0; i < sectors.Count; i++)
            {
                TheaterSectorNode s = sectors[i];
                sb.Append("    {\n");
                AppendIntField(sb, 3, "id", s.Id, true);
                AppendStringField(sb, 3, "name", s.Name, true);
                AppendIntField(sb, 3, "biome", (int)s.Biome, true);
                AppendStringField(sb, 3, "biomeLabel", s.BiomeLabel, true);
                AppendStringField(sb, 3, "syncedMapDescriptor", s.SyncedMapDescriptor, true);
                AppendIntField(sb, 3, "control", (int)s.Control, true);
                AppendIntField(sb, 3, "feature", (int)s.Feature, true);
                AppendFloatField(sb, 3, "mapX", s.MapX, true);
                AppendFloatField(sb, 3, "mapY", s.MapY, true);
                AppendIntArrayField(sb, 3, "neighborIds", s.NeighborIds, false);
                sb.Append(i + 1 < sectors.Count ? "    },\n" : "    }\n");
            }
            sb.Append("  ],\n");

            // Commanders
            sb.Append("  \"commanders\": [\n");
            List<PlatoonCommanderRecord> commanders = state.Commanders ?? new List<PlatoonCommanderRecord>();
            for (int i = 0; i < commanders.Count; i++)
            {
                PlatoonCommanderRecord c = commanders[i];
                sb.Append("    {\n");
                AppendStringField(sb, 3, "platoonKey", c.PlatoonKey, true);
                AppendStringField(sb, 3, "nationalityCode", c.NationalityCode, true);
                AppendStringField(sb, 3, "commanderName", c.CommanderName, true);
                AppendIntField(sb, 3, "battlesSurvived", c.BattlesSurvived, true);
                AppendIntField(sb, 3, "kills", c.Kills, true);
                AppendStringArrayField(sb, 3, "citations", c.Citations, false);
                sb.Append(i + 1 < commanders.Count ? "    },\n" : "    }\n");
            }
            sb.Append("  ]\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        internal static TheaterCampaignState DeserializeState(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;

            var parser = new MiniJsonParser(json);
            if (!(parser.ParseValue() is Dictionary<string, object> root))
                return null;

            var state = new TheaterCampaignState
            {
                SchemaVersion = GetInt(root, "schemaVersion", 1),
                SlotIndex = GetInt(root, "slotIndex", 0),
                RngSeed = GetInt(root, "rngSeed", 0),
                PlayerCoalition = GetString(root, "playerCoalition", "NATO"),
                Region = (eTheaterRegion)GetInt(root, "region", 0),
                RegionTitle = GetString(root, "regionTitle", string.Empty),
                CurrentPhaseIndex = GetInt(root, "currentPhaseIndex", 0),
                ActiveSectorId = GetInt(root, "activeSectorId", 0),
                Sectors = new List<TheaterSectorNode>(),
                Commanders = new List<PlatoonCommanderRecord>()
            };

            if (root.TryGetValue("sectors", out object sectorsObj) && sectorsObj is List<object> sectorList)
            {
                for (int i = 0; i < sectorList.Count; i++)
                {
                    if (!(sectorList[i] is Dictionary<string, object> map))
                        continue;

                    var node = new TheaterSectorNode
                    {
                        Id = GetInt(map, "id", i),
                        Name = GetString(map, "name", string.Empty),
                        Biome = (eTheaterBiome)GetInt(map, "biome", 0),
                        BiomeLabel = GetString(map, "biomeLabel", string.Empty),
                        SyncedMapDescriptor = GetString(map, "syncedMapDescriptor", string.Empty),
                        Control = (eSectorControl)GetInt(map, "control", 0),
                        Feature = (eSectorFeature)GetInt(map, "feature", 0),
                        MapX = GetFloat(map, "mapX", 0f),
                        MapY = GetFloat(map, "mapY", 0f),
                        NeighborIds = GetIntList(map, "neighborIds")
                    };
                    if (string.IsNullOrEmpty(node.BiomeLabel))
                        node.BiomeLabel = TheaterGraphEngine.GetBiomeLabel(node.Biome);
                    state.Sectors.Add(node);
                }
            }

            if (root.TryGetValue("commanders", out object cmdObj) && cmdObj is List<object> cmdList)
            {
                for (int i = 0; i < cmdList.Count; i++)
                {
                    if (!(cmdList[i] is Dictionary<string, object> map))
                        continue;

                    state.Commanders.Add(new PlatoonCommanderRecord
                    {
                        PlatoonKey = GetString(map, "platoonKey", string.Empty),
                        NationalityCode = GetString(map, "nationalityCode", "US"),
                        CommanderName = GetString(map, "commanderName", string.Empty),
                        BattlesSurvived = GetInt(map, "battlesSurvived", 0),
                        Kills = GetInt(map, "kills", 0),
                        Citations = GetStringList(map, "citations")
                    });
                }
            }

            return state;
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++)
                sb.Append("  ");
        }

        private static void AppendIntField(StringBuilder sb, int indent, string name, int value, bool comma)
        {
            AppendIndent(sb, indent);
            sb.Append('"').Append(name).Append("\": ").Append(value.ToString(CultureInfo.InvariantCulture));
            sb.Append(comma ? ",\n" : "\n");
        }

        private static void AppendFloatField(StringBuilder sb, int indent, string name, float value, bool comma)
        {
            AppendIndent(sb, indent);
            sb.Append('"').Append(name).Append("\": ").Append(value.ToString("R", CultureInfo.InvariantCulture));
            sb.Append(comma ? ",\n" : "\n");
        }

        private static void AppendStringField(StringBuilder sb, int indent, string name, string value, bool comma)
        {
            AppendIndent(sb, indent);
            sb.Append('"').Append(name).Append("\": ");
            AppendEscapedJsonString(sb, value ?? string.Empty);
            sb.Append(comma ? ",\n" : "\n");
        }

        private static void AppendIntArrayField(StringBuilder sb, int indent, string name, List<int> values, bool comma)
        {
            AppendIndent(sb, indent);
            sb.Append('"').Append(name).Append("\": [");
            if (values != null)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(values[i].ToString(CultureInfo.InvariantCulture));
                }
            }
            sb.Append(comma ? "],\n" : "]\n");
        }

        private static void AppendStringArrayField(StringBuilder sb, int indent, string name, List<string> values, bool comma)
        {
            AppendIndent(sb, indent);
            sb.Append('"').Append(name).Append("\": [");
            if (values != null)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    AppendEscapedJsonString(sb, values[i] ?? string.Empty);
                }
            }
            sb.Append(comma ? "],\n" : "]\n");
        }

        private static void AppendEscapedJsonString(StringBuilder sb, string text)
        {
            sb.Append('"');
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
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
                            sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(ch);
                        break;
                }
            }
            sb.Append('"');
        }

        private static int GetInt(Dictionary<string, object> map, string key, int fallback)
        {
            if (map.TryGetValue(key, out object val) && val != null)
            {
                if (val is double d) return (int)Math.Round(d);
                if (val is long l) return (int)l;
                if (val is int i) return i;
            }
            return fallback;
        }

        private static float GetFloat(Dictionary<string, object> map, string key, float fallback)
        {
            if (map.TryGetValue(key, out object val) && val != null)
            {
                if (val is double d) return (float)d;
                if (val is long l) return l;
                if (val is int i) return i;
            }
            return fallback;
        }

        private static string GetString(Dictionary<string, object> map, string key, string fallback)
        {
            if (map.TryGetValue(key, out object val) && val is string s)
                return s;
            return fallback;
        }

        private static List<int> GetIntList(Dictionary<string, object> map, string key)
        {
            var result = new List<int>();
            if (map.TryGetValue(key, out object val) && val is List<object> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is double d) result.Add((int)Math.Round(d));
                    else if (list[i] is long l) result.Add((int)l);
                    else if (list[i] is int n) result.Add(n);
                }
            }
            return result;
        }

        private static List<string> GetStringList(Dictionary<string, object> map, string key)
        {
            var result = new List<string>();
            if (map.TryGetValue(key, out object val) && val is List<object> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (list[i] is string s)
                        result.Add(s);
                }
            }
            return result;
        }

        /// <summary>
        /// Minimal zero-dependency RFC 8259 recursive-descent JSON parser.
        /// </summary>
        private sealed class MiniJsonParser
        {
            private readonly string _src;
            private int _pos;

            public MiniJsonParser(string src)
            {
                _src = src ?? string.Empty;
                _pos = 0;
            }

            public object ParseValue()
            {
                SkipWhitespace();
                if (_pos >= _src.Length)
                    return null;

                char ch = _src[_pos];
                if (ch == '{') return ParseObject();
                if (ch == '[') return ParseArray();
                if (ch == '"') return ParseString();
                if (ch == 't') { ExpectLiteral("true"); return true; }
                if (ch == 'f') { ExpectLiteral("false"); return false; }
                if (ch == 'n') { ExpectLiteral("null"); return null; }
                if (ch == '-' || (ch >= '0' && ch <= '9')) return ParseNumber();

                throw new FormatException($"Unexpected JSON character '{ch}' at index {_pos}.");
            }

            private Dictionary<string, object> ParseObject()
            {
                var obj = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == '}')
                {
                    _pos++;
                    return obj;
                }

                while (_pos < _src.Length)
                {
                    SkipWhitespace();
                    string key = ParseString();
                    SkipWhitespace();
                    if (_pos >= _src.Length || _src[_pos] != ':')
                        throw new FormatException($"Expected ':' at index {_pos}.");
                    _pos++;
                    object val = ParseValue();
                    obj[key] = val;
                    SkipWhitespace();
                    if (_pos < _src.Length && _src[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _src.Length && _src[_pos] == '}')
                    {
                        _pos++;
                        return obj;
                    }
                    throw new FormatException($"Expected ',' or '}}' at index {_pos}.");
                }

                throw new FormatException("Unterminated JSON object.");
            }

            private List<object> ParseArray()
            {
                var list = new List<object>();
                _pos++; // '['
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (_pos < _src.Length)
                {
                    list.Add(ParseValue());
                    SkipWhitespace();
                    if (_pos < _src.Length && _src[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _src.Length && _src[_pos] == ']')
                    {
                        _pos++;
                        return list;
                    }
                    throw new FormatException($"Expected ',' or ']' at index {_pos}.");
                }

                throw new FormatException("Unterminated JSON array.");
            }

            private string ParseString()
            {
                if (_pos >= _src.Length || _src[_pos] != '"')
                    throw new FormatException($"Expected '\"' at index {_pos}.");

                _pos++;
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    char ch = _src[_pos++];
                    if (ch == '"')
                        return sb.ToString();
                    if (ch == '\\')
                    {
                        if (_pos >= _src.Length)
                            throw new FormatException("Unterminated escape sequence.");
                        char esc = _src[_pos++];
                        switch (esc)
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
                                if (_pos + 4 > _src.Length)
                                    throw new FormatException("Invalid unicode escape.");
                                string hex = _src.Substring(_pos, 4);
                                _pos += 4;
                                sb.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                break;
                            default:
                                throw new FormatException($"Invalid escape '\\{esc}'.");
                        }
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }

                throw new FormatException("Unterminated JSON string.");
            }

            private object ParseNumber()
            {
                int start = _pos;
                if (_src[_pos] == '-') _pos++;
                while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;

                bool isFloat = false;
                if (_pos < _src.Length && _src[_pos] == '.')
                {
                    isFloat = true;
                    _pos++;
                    while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;
                }
                if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    isFloat = true;
                    _pos++;
                    if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    while (_pos < _src.Length && char.IsDigit(_src[_pos])) _pos++;
                }

                string token = _src.Substring(start, _pos - start);
                if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                    return l;
                return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private void ExpectLiteral(string literal)
            {
                if (_pos + literal.Length > _src.Length || string.CompareOrdinal(_src, _pos, literal, 0, literal.Length) != 0)
                    throw new FormatException($"Expected '{literal}' at index {_pos}.");
                _pos += literal.Length;
            }

            private void SkipWhitespace()
            {
                while (_pos < _src.Length && char.IsWhiteSpace(_src[_pos]))
                    _pos++;
            }
        }
    }
}

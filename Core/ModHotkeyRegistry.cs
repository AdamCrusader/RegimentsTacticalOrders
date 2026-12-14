using System;
using System.Collections.Generic;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Pure-C# registry of vanilla Regiments ControlsSettings keybinds, Steam reserved keys,
    /// existing Tactical Orders v2.5 hotkeys, and Designer's Cut v3.0 / Winds-of-Change suite hotkeys.
    /// Uses exact UnityEngine.KeyCode.ToString() names so conflict audits run headlessly outside Unity.
    /// </summary>
    internal static class ModHotkeyRegistry
    {
        public const string SteamScreenshotKey = "F12";

        public const string AirAssaultKey = "N";
        public const string ConvoyDrillKey = "Semicolon";
        public const string BacklightSnapKey = "M";
        public const string XoDoctrineKey = "F6";
        public const string BlackBoxTacViewKey = "F7";
        public const string RedStormRadioNetKey = "F9";
        /// <summary>
        /// Menu-scoped War Paths (ProcOp) Operational Theater Map toggle. Never binds inside 3D tactical battles.
        /// </summary>
        public const string OperationalTheaterMenuKey = "Tab";

        /// <summary>
        /// All 25 vanilla Regiments ControlsSettings default key names.
        /// </summary>
        public static readonly IReadOnlyList<string> VanillaControlsSettingsKeys = Array.AsReadOnly(new[]
        {
            "W", "A", "S", "D", "Minus", "Plus", "LeftControl", "Mouse2", "Mouse3", "Space",
            "Z", "R", "F", "Q", "X", "V", "C", "E", "H", "T",
            "B", "LeftAlt", "I", "O", "F1"
        });

        /// <summary>
        /// Platform / Steam overlay reserved keys.
        /// </summary>
        public static readonly IReadOnlyList<string> SteamReservedKeys = Array.AsReadOnly(new[]
        {
            SteamScreenshotKey
        });

        /// <summary>
        /// Existing Tactical Orders v2.5 non-vanilla default hotkeys.
        /// </summary>
        public static readonly IReadOnlyList<string> ExistingV25Keys = Array.AsReadOnly(new[]
        {
            "G", "J", "Y", "K", "L", "U", "F8", "LeftBracket", "RightBracket", "Backslash", "BackQuote"
        });

        /// <summary>
        /// Designer's Cut v3.0 &amp; Winds-of-Change suite default in-battle hotkeys (N, ;, M, F6, F7, F9).
        /// (Tab is strictly menu-scoped to War Paths ProcOp screens and is never consumed in tactical battles.)
        /// </summary>
        public static readonly IReadOnlyList<string> DesignersCutKeys = Array.AsReadOnly(new[]
        {
            AirAssaultKey,
            ConvoyDrillKey,
            BacklightSnapKey,
            XoDoctrineKey,
            BlackBoxTacViewKey,
            RedStormRadioNetKey
        });

        private static readonly HashSet<string> ReservedAndExistingLookup = BuildReservedLookup();

        private static HashSet<string> BuildReservedLookup()
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string k in VanillaControlsSettingsKeys)
                set.Add(k);
            foreach (string k in SteamReservedKeys)
                set.Add(k);
            foreach (string k in ExistingV25Keys)
                set.Add(k);
            return set;
        }

        public static bool IsReservedOrExistingKey(string keyCodeName)
        {
            if (string.IsNullOrWhiteSpace(keyCodeName))
                return false;
            return ReservedAndExistingLookup.Contains(keyCodeName);
        }

        public static IReadOnlyList<string> FindConflicts(IEnumerable<string> candidateKeys)
        {
            var conflicts = new List<string>();
            if (candidateKeys == null)
                return conflicts;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string key in candidateKeys)
            {
                if (string.IsNullOrWhiteSpace(key))
                {
                    conflicts.Add("<empty>");
                    continue;
                }

                if (!seen.Add(key))
                {
                    conflicts.Add($"Duplicate:{key}");
                    continue;
                }

                if (ReservedAndExistingLookup.Contains(key))
                {
                    conflicts.Add($"ReservedCollision:{key}");
                }
            }

            return conflicts;
        }

        public static bool ValidateDesignersCutHotkeys(out IReadOnlyList<string> conflicts)
        {
            conflicts = FindConflicts(DesignersCutKeys);
            return conflicts.Count == 0;
        }
    }
}

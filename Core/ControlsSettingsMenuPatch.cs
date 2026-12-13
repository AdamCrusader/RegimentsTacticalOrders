using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using birdseye.Localization;
using birdseye.Regiments;
using birdseye.Regiments.Menu.GUI;
using birdseye.Regiments.Menu.GUI.SettingsMenu;

namespace RegimentsTacticalOrders
{
    internal sealed class ModKeybindDescriptor
    {
        public string DisplayName;
        public string ShortDescription;
        public Func<ConfigEntry<KeyCode>> GetEntry;
        public KeyCode DefaultKey;
    }

    internal static class ModKeybindRegistry
    {
        public static readonly ModKeybindDescriptor[] Entries =
        {
            new ModKeybindDescriptor { DisplayName = "NATO Vision Map (Tap/Hold)", ShortDescription = "Cycle map / hold peek", GetEntry = () => Plugin.VisionOverlayHotkey, DefaultKey = KeyCode.U },
            new ModKeybindDescriptor { DisplayName = "Mod Settings & Keybinds", ShortDescription = "Open Settings & Keybinds", GetEntry = () => Plugin.VisionOverlayOptionsHotkey, DefaultKey = KeyCode.F8 },
            new ModKeybindDescriptor { DisplayName = "Spot & Pull Back", ShortDescription = "Spot enemy, then reverse", GetEntry = () => Plugin.SpotPullBackHotkey, DefaultKey = KeyCode.G },
            new ModKeybindDescriptor { DisplayName = "Masked Move (Covered Route)", ShortDescription = "Dead-ground safe route", GetEntry = () => Plugin.MaskedMoveHotkey, DefaultKey = KeyCode.J },
            new ModKeybindDescriptor { DisplayName = "Shoot & Scoot / Arty / AA", ShortDescription = "Volley / Arty / AA Ambush", GetEntry = () => Plugin.ShootAndScootHotkey, DefaultKey = KeyCode.Y },
            new ModKeybindDescriptor { DisplayName = "Bounding Overwatch (2+ Units)", ShortDescription = "3D LOS crest leapfrog", GetEntry = () => Plugin.BoundingOverwatchHotkey, DefaultKey = KeyCode.H },
            new ModKeybindDescriptor { DisplayName = "Resupply & Return", ShortDescription = "Refit on-map & return", GetEntry = () => Plugin.ResupplyReturnHotkey, DefaultKey = KeyCode.K },
            new ModKeybindDescriptor { DisplayName = "Time-on-Target (TOT) Sync", ShortDescription = "Sync to Smoke or HE", GetEntry = () => Plugin.TotSyncArmHotkey, DefaultKey = KeyCode.L },
            new ModKeybindDescriptor { DisplayName = "Air-Assault NOE Insertion", ShortDescription = "AA-masked LZ & RTB", GetEntry = () => Plugin.AirAssaultHotkey, DefaultKey = KeyCode.N },
            new ModKeybindDescriptor { DisplayName = "Convoy 300m & Scatter (2+)", ShortDescription = "300m road march & scatter", GetEntry = () => Plugin.ConvoyDrillHotkey, DefaultKey = KeyCode.Semicolon },
            new ModKeybindDescriptor { DisplayName = "Backlight Flare Aim-Snap", ShortDescription = "Offset illum behind enemy", GetEntry = () => Plugin.BacklightSnapHotkey, DefaultKey = KeyCode.M },
            new ModKeybindDescriptor { DisplayName = "Tactical Speed Down", ShortDescription = "Step speed down (0.5x)", GetEntry = () => Plugin.SpeedDownHotkey, DefaultKey = KeyCode.LeftBracket },
            new ModKeybindDescriptor { DisplayName = "Tactical Speed Up", ShortDescription = "Step speed up", GetEntry = () => Plugin.SpeedUpHotkey, DefaultKey = KeyCode.RightBracket },
            new ModKeybindDescriptor { DisplayName = "Tactical Slow-Mo Toggle", ShortDescription = "Toggle 0.50x <-> 1.00x", GetEntry = () => Plugin.SlowMoToggleHotkey, DefaultKey = KeyCode.Backslash },
            new ModKeybindDescriptor { DisplayName = "Jump to Latest Crisis Alert", ShortDescription = "Center on crisis alert", GetEntry = () => Plugin.CrisisJumpHotkey, DefaultKey = KeyCode.BackQuote }
        };

        public static string FormatKeyCode(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.None: return "Unbound";
                case KeyCode.LeftBracket: return "[";
                case KeyCode.RightBracket: return "]";
                case KeyCode.Backslash: return "\\";
                case KeyCode.BackQuote: return "` (Tilde)";
                case KeyCode.Semicolon: return ";";
                case KeyCode.Quote: return "'";
                case KeyCode.Comma: return ",";
                case KeyCode.Period: return ".";
                case KeyCode.Slash: return "/";
                case KeyCode.Minus: return "-";
                case KeyCode.Equals: return "=";
                default: return key.ToString();
            }
        }

        public static void ResetAllToDefaults()
        {
            for (int i = 0; i < Entries.Length; i++)
            {
                var entry = Entries[i].GetEntry?.Invoke();
                if (entry != null)
                    entry.Value = Entries[i].DefaultKey;
            }
            Plugin.SaveConfig();
        }
    }

    /// <summary>
    /// Injects a native "REGIMENTS TACTICAL ORDERS" keybinds section directly into the game's
    /// Settings -> Controls menu (Main Menu & In-Battle Esc -> Settings -> Controls), using
    /// Regiments' own KeyCodeController & KeyPollManager so every mod hotkey is readable and
    /// modifiable right alongside vanilla controls.
    /// </summary>
    internal static class NativeControlsSettingsInjector
    {
        private sealed class BoundRow
        {
            public ModKeybindDescriptor Descriptor;
            public KeyCodeController Controller;
        }

        private static readonly Dictionary<ControlsSettingsTab, List<BoundRow>> TabRows =
            new Dictionary<ControlsSettingsTab, List<BoundRow>>();

        private static readonly System.Reflection.FieldInfo HeaderPrefabField =
            AccessTools.Field(typeof(AbstractSettingsTab), "HeaderPrefab");
        private static readonly System.Reflection.FieldInfo KeyCodePrefabField =
            AccessTools.Field(typeof(AbstractSettingsTab), "KeyCodePrefab");
        private static readonly System.Reflection.FieldInfo ParentForElementsField =
            AccessTools.Field(typeof(AbstractSettingsTab), "parentForElements");
        private static readonly System.Reflection.MethodInfo ValueChangeHandlerMethod =
            AccessTools.Method(typeof(AbstractSettingsTab), "ValueChangeHandler");
        private static readonly System.Reflection.FieldInfo KeyLabelField =
            AccessTools.Field(typeof(KeyCodeController), "keyLabel");

        internal static void InjectRows(ControlsSettingsTab tab)
        {
            if (tab == null)
                return;

            try
            {
                var headerPrefab = HeaderPrefabField?.GetValue(tab) as GameObject;
                var keyCodePrefab = KeyCodePrefabField?.GetValue(tab) as GameObject;
                var parent = ParentForElementsField?.GetValue(tab) as Transform;
                if (headerPrefab == null || keyCodePrefab == null || parent == null)
                    return;

                if (TabRows.TryGetValue(tab, out var existing) && existing.Count > 0 && existing[0].Controller != null)
                    return;

                var rows = new List<BoundRow>(ModKeybindRegistry.Entries.Length);

                // Create native section header
                L10NTextReplacer headerL10n = SettingUtils.CreateHeaderElement(headerPrefab, parent, "");
                if (headerL10n != null)
                {
                    var hdrTmp = headerL10n.GetComponentInChildren<TextMeshProUGUI>(true);
                    UnityEngine.Object.DestroyImmediate(headerL10n);
                    if (hdrTmp != null)
                        hdrTmp.text = "REGIMENTS TACTICAL ORDERS (MOD)";
                }

                Action valueChangedAction = null;
                if (ValueChangeHandlerMethod != null)
                {
                    valueChangedAction = (Action)Delegate.CreateDelegate(typeof(Action), tab, ValueChangeHandlerMethod);
                }

                for (int i = 0; i < ModKeybindRegistry.Entries.Length; i++)
                {
                    var desc = ModKeybindRegistry.Entries[i];
                    var cfg = desc.GetEntry?.Invoke();
                    KeyCode curKey = cfg != null ? cfg.Value : desc.DefaultKey;

                    KeyCodeController kcc = SettingUtils.CreateKeyCodeElement(keyCodePrefab, parent, "", curKey, "");
                    if (kcc == null)
                        continue;

                    // Strip L10NTextReplacer so localization never overwrites our readable English label
                    var l10ns = kcc.GetComponentsInChildren<L10NTextReplacer>(true);
                    for (int l = 0; l < l10ns.Length; l++)
                    {
                        UnityEngine.Object.DestroyImmediate(l10ns[l]);
                    }

                    // Set the row's title label (the TMP that is NOT keyLabel)
                    var keyLbl = KeyLabelField?.GetValue(kcc) as TextMeshProUGUI;
                    var tmps = kcc.GetComponentsInChildren<TextMeshProUGUI>(true);
                    for (int t = 0; t < tmps.Length; t++)
                    {
                        if (tmps[t] != null && tmps[t] != keyLbl)
                        {
                            tmps[t].text = desc.DisplayName;
                            break;
                        }
                    }

                    if (valueChangedAction != null)
                        kcc.OnKeyChanged += valueChangedAction;

                    rows.Add(new BoundRow { Descriptor = desc, Controller = kcc });
                }

                TabRows[tab] = rows;
                Plugin.Log.LogInfo($"Injected {rows.Count} modifiable mod keybinds into native Settings -> Controls menu.");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not inject mod keybinds into native ControlsSettingsTab: {ex.Message}");
            }
        }

        internal static bool HasUnappliedModChanges(ControlsSettingsTab tab)
        {
            if (tab == null || !TabRows.TryGetValue(tab, out var rows))
                return false;

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Controller == null) continue;
                var cfg = row.Descriptor.GetEntry?.Invoke();
                if (cfg != null && row.Controller.GetValue() != cfg.Value)
                    return true;
            }
            return false;
        }

        internal static void ApplyModChanges(ControlsSettingsTab tab)
        {
            if (tab == null || !TabRows.TryGetValue(tab, out var rows))
                return;

            bool anyChanged = false;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Controller == null) continue;
                var cfg = row.Descriptor.GetEntry?.Invoke();
                if (cfg != null)
                {
                    KeyCode val = row.Controller.GetValue();
                    if (cfg.Value != val)
                    {
                        cfg.Value = val;
                        anyChanged = true;
                    }
                }
            }
            if (anyChanged)
                Plugin.SaveConfig();
        }

        internal static void SyncControllersFromConfig(ControlsSettingsTab tab)
        {
            if (tab == null || !TabRows.TryGetValue(tab, out var rows))
                return;

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Controller == null) continue;
                var cfg = row.Descriptor.GetEntry?.Invoke();
                if (cfg != null)
                    row.Controller.SetValue(cfg.Value);
            }
        }

        internal static void SyncAllTabsFromConfig()
        {
            foreach (var kv in TabRows)
            {
                if (kv.Key != null)
                    SyncControllersFromConfig(kv.Key);
            }
        }

        internal static void ResetControllersToDefaults(ControlsSettingsTab tab)
        {
            if (tab == null || !TabRows.TryGetValue(tab, out var rows))
                return;

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Controller != null)
                    row.Controller.SetValue(row.Descriptor.DefaultKey);
            }
        }
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "OnSettingsInitialized")]
    internal static class ControlsSettingsTab_InitPatch
    {
        private static void Postfix(ControlsSettingsTab __instance) => NativeControlsSettingsInjector.InjectRows(__instance);
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "HasUnappliedChanges")]
    internal static class ControlsSettingsTab_HasChangesPatch
    {
        private static void Postfix(ControlsSettingsTab __instance, ref bool __result)
        {
            if (!__result && NativeControlsSettingsInjector.HasUnappliedModChanges(__instance))
                __result = true;
        }
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "Apply")]
    internal static class ControlsSettingsTab_ApplyPatch
    {
        private static void Postfix(ControlsSettingsTab __instance) => NativeControlsSettingsInjector.ApplyModChanges(__instance);
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "Discard")]
    internal static class ControlsSettingsTab_DiscardPatch
    {
        private static void Postfix(ControlsSettingsTab __instance) => NativeControlsSettingsInjector.SyncControllersFromConfig(__instance);
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "RedrawSettings")]
    internal static class ControlsSettingsTab_RedrawPatch
    {
        private static void Postfix(ControlsSettingsTab __instance) => NativeControlsSettingsInjector.SyncControllersFromConfig(__instance);
    }

    [HarmonyPatch(typeof(ControlsSettingsTab), "ResetDefaults")]
    internal static class ControlsSettingsTab_ResetDefaultsPatch
    {
        private static void Postfix(ControlsSettingsTab __instance) => NativeControlsSettingsInjector.ResetControllersToDefaults(__instance);
    }
}

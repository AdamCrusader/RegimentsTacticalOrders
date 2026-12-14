using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Startup Harmony patch audit helper emitting a standardized SELF-CHECK PASS / SELF-CHECK FAIL line
    /// to BepInEx/LogOutput.log for Tier-1 autonomous boot verification.
    /// </summary>
    public static class HarmonyPatchSelfCheck
    {
        public static bool VerifyAndLog(Harmony harmony, ManualLogSource log, string pluginLabel, int expectedMinPatches)
        {
            string label = string.IsNullOrWhiteSpace(pluginLabel) ? "RegimentsPlugin" : pluginLabel;
            if (harmony == null)
            {
                log?.LogError($"[{label}] SELF-CHECK FAIL: Harmony instance is null (expected >= {expectedMinPatches} patched method(s)).");
                return false;
            }

            int patchedCount = 0;
            try
            {
                foreach (MethodBase method in harmony.GetPatchedMethods())
                {
                    if (method != null)
                        patchedCount++;
                }
            }
            catch (Exception ex)
            {
                log?.LogError($"[{label}] SELF-CHECK FAIL: Exception enumerating Harmony patches: {ex}");
                return false;
            }

            if (patchedCount < expectedMinPatches)
            {
                log?.LogError($"[{label}] SELF-CHECK FAIL: {patchedCount} Harmony patch target(s) active, expected >= {expectedMinPatches}.");
                return false;
            }

            log?.LogInfo($"[{label}] SELF-CHECK PASS: {patchedCount} Harmony patch target(s) active (expected >= {expectedMinPatches}).");
            return true;
        }
    }
}

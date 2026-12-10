using HarmonyLib;
using UnityEngine;
using birdseye;
using birdseye.Regiments;
using birdseye.Regiments.GUI.WorldGUI;
using birdseye.Regiments.Platoons;
using birdseye.Regiments.UserActions;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// When a platoon is selected and the player holds the LOS Tool hotkey (default C),
    /// carries the selected platoon's actual Vision circle and Weapon Range circles onto the
    /// cursor terrain position alongside the live terrain LOS preview.
    /// Zero per-frame heap allocations via precomputed unit circle table and shared scratch buffer.
    /// </summary>
    internal static class LOSToolRangeCarrier
    {
        private const int CircleSegments = 120;
        private static readonly Vector2[] UnitCircle = BuildUnitCircle();
        private static readonly Vector3[] CircleScratch = new Vector3[CircleSegments + 1];

        private static Vector2[] BuildUnitCircle()
        {
            var pts = new Vector2[CircleSegments + 1];
            float step = Mathf.PI * 2f / CircleSegments;
            for (int i = 0; i <= CircleSegments; i++)
            {
                float ang = i * step;
                pts[i] = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            }
            return pts;
        }

        private static Vector3[] FillCircleXZ(Vector3 center, float radius)
        {
            for (int i = 0; i <= CircleSegments; i++)
            {
                Vector2 u = UnitCircle[i];
                CircleScratch[i] = new Vector3(center.x + u.x * radius, center.y, center.z + u.y * radius);
            }
            return CircleScratch;
        }

        public static bool IsActiveWithSelectedUnit()
        {
            if (Plugin.CarryUnitRangesOnLOSTool != null && !Plugin.CarryUnitRangesOnLOSTool.Value)
                return false;

            if (SettingsManager.active == null || SettingsManager.active.controlsSettings == null)
                return false;

            if (InputStateController.active == null || InputStateController.active.isInputDisabled)
                return false;

            if (CursorData.active == null || !CursorData.active.isInPlayField)
                return false;

            if (GameQueries.activePlayer == null || GameQueries.activePlayer.selection == null || GameQueries.activePlayer.selection.Count == 0)
                return false;

            return Input.GetKey(SettingsManager.active.controlsSettings.Hotkey_LOSTool);
        }

        public static void DrawSelectedUnitRangesAt(DisplayRangesUserAction instance, Vector3 worldPos)
        {
            var selection = GameQueries.activePlayer.selection;
            if (selection == null || selection.Count == 0)
                return;

            float maxVisionRange = 0f;
            float maxLandRange = 0f;
            float minLandRange = float.PositiveInfinity;
            bool hasMinLand = false;
            float maxHeloRange = 0f;
            float maxAirRange = 0f;

            for (int i = 0; i < selection.Count; i++)
            {
                PlatoonCore plt = selection.list[i];
                if (plt == null || !plt.isNotNull)
                    continue;

                if (plt.vision != null && plt.vision.platoonSensor != null)
                {
                    maxVisionRange = Mathf.Max(maxVisionRange, plt.vision.platoonSensor.GetMaxVisionRange());
                }

                if (plt.weaponQueries != null)
                {
                    float land = Mathf.Max(
                        plt.weaponQueries.GetViableMaximumRange(eTargetType.Land),
                        plt.weaponQueries.GetViableMaximumRange(eTargetType.ArtyTarget));
                    maxLandRange = Mathf.Max(maxLandRange, land);

                    float min1 = plt.weaponQueries.GetViableMinimumRange(eTargetType.Land);
                    float min2 = plt.weaponQueries.GetViableMinimumRange(eTargetType.ArtyTarget);
                    min1 = (min1 == float.PositiveInfinity) ? 0f : min1;
                    min2 = (min2 == float.PositiveInfinity) ? 0f : min2;
                    float unitMin = Mathf.Max(min1, min2);
                    if (unitMin > 1f)
                    {
                        minLandRange = Mathf.Min(minLandRange, unitMin);
                        hasMinLand = true;
                    }

                    maxHeloRange = Mathf.Max(maxHeloRange, plt.weaponQueries.GetViableMaximumRange(eTargetType.Helo));
                    maxAirRange = Mathf.Max(maxAirRange, plt.weaponQueries.GetViableMaximumRange(eTargetType.Aircraft));
                }
            }

            Vector3 pos = MapHeightQueries.GetAlignedPosition(worldPos, onlyPositive: true);
            Camera mainCam = CameraMarkerManager.GetCamera(eCameraMarkers.Main);
            Quaternion camRot = (mainCam != null) ? mainCam.transform.rotation._Y() : Quaternion.identity;
            Quaternion labelRot = camRot * Quaternion.Euler(90f, 0f, 0f);

            instance.ifcg.FadeIn(0.15f);

            if (maxVisionRange > 0f)
            {
                instance.maxVisRangeLine.lineR.SetPositionsAndCount(FillCircleXZ(pos, maxVisionRange));
                instance.maxVisRangeLine.Show(pos, pos + camRot * Vector3.forward * (maxVisionRange - 25f), labelRot);
            }
            else
            {
                instance.maxVisRangeLine.Hide();
            }

            if (maxLandRange > 0f)
            {
                instance.maxRangeLandLine.lineR.SetPositionsAndCount(FillCircleXZ(pos, maxLandRange));
                instance.maxRangeLandLine.Show(pos, pos + camRot * Vector3.forward * (maxLandRange + 18f), labelRot);
            }
            else
            {
                instance.maxRangeLandLine.Hide();
            }

            if (hasMinLand && minLandRange != float.PositiveInfinity && minLandRange > 1f)
            {
                instance.minRangeLandLine.lineR.SetPositionsAndCount(FillCircleXZ(pos, minLandRange));
                instance.minRangeLandLine.Show(pos, pos + camRot * Vector3.forward * (minLandRange + 18f), labelRot);
            }
            else
            {
                instance.minRangeLandLine.Hide();
            }

            if (maxHeloRange > 0f && maxHeloRange != maxAirRange)
            {
                instance.maxRangeHeloLine.lineR.SetPositionsAndCount(FillCircleXZ(pos, maxHeloRange));
                float offset = Mathf.Approximately(maxHeloRange, maxLandRange) ? 25f : 0f;
                instance.maxRangeHeloLine.Show(pos, pos + camRot * Vector3.forward * (maxHeloRange + 18f + offset), labelRot);
            }
            else
            {
                instance.maxRangeHeloLine.Hide();
            }

            if (maxAirRange > 0f)
            {
                instance.maxRangeAirLine.lineR.SetPositionsAndCount(FillCircleXZ(pos, maxAirRange));
                float offset = Mathf.Approximately(maxAirRange, maxLandRange) ? 25f : 0f;
                instance.maxRangeAirLine.Show(pos, pos + camRot * Vector3.forward * (maxAirRange + 18f + offset), labelRot);
            }
            else
            {
                instance.maxRangeAirLine.Hide();
            }
        }
    }

    [HarmonyPatch(typeof(DisplayRangesUserAction), "SceneUpdate")]
    internal static class DisplayRangesCursorPatch
    {
        private static readonly System.Action<DisplayRangesUserAction, bool> SetIsDisplaying =
            CreateIsDisplayingSetter();

        private static System.Action<DisplayRangesUserAction, bool> CreateIsDisplayingSetter()
        {
            var setter = AccessTools.PropertySetter(typeof(DisplayRangesUserAction), "isDisplaying");
            if (setter == null)
                return null;
            return (System.Action<DisplayRangesUserAction, bool>)System.Delegate.CreateDelegate(
                typeof(System.Action<DisplayRangesUserAction, bool>),
                setter);
        }

        private static bool Prefix(DisplayRangesUserAction __instance)
        {
            if ((object)__instance == null)
                return true;

            if (LOSToolRangeCarrier.IsActiveWithSelectedUnit())
            {
                // Zero-boxing open delegate + Prefix skip so Shift+C never runs redundant vanilla 5x121 Vector3[] allocations!
                SetIsDisplaying?.Invoke(__instance, false);
                LOSToolRangeCarrier.DrawSelectedUnitRangesAt(__instance, CursorData.active.terrainPosition);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(DisplayRadialLOSUserAction), "Display")]
    internal static class DisplayRadialLOSRingsPatch
    {
        private static readonly System.Reflection.FieldInfo SnapPosField =
            AccessTools.Field(typeof(DisplayRadialLOSUserAction), "snapPos");

        private static void Prefix(DisplayRadialLOSUserAction __instance, ref Vector3 pos, ref bool showRangeRings)
        {
            if (!LOSToolRangeCarrier.IsActiveWithSelectedUnit())
                return;

            // Hide generic 100/300/500/700/1000m rings so the unit's actual Vision & Weapon Range circles are crisp
            if (Plugin.HideGenericLOSToolRingsWhenUnitSelected == null || Plugin.HideGenericLOSToolRingsWhenUnitSelected.Value)
            {
                showRangeRings = false;
            }

            // If a helicopter is selected, preview LOS from helicopter treetop altitude instead of ground 6m
            // (syncing snapPos.y as well so MeshUpdateCoroutine -> UpdateMesh actually raycasts from treetop altitude!)
            var sel = GameQueries.activePlayer?.selection;
            if (sel != null && sel.Count > 0 && (object)sel.list[0] != null && (object)sel.list[0].parameters != null && sel.list[0].parameters.isHelicopter)
            {
                Vector3 terrainBase = CursorData.active.terrainPosition.PositiveY();
                pos = terrainBase + Vector3.up * GLOBALS.TREETOP_FLY_LEVEL;
                if ((object)__instance != null && SnapPosField != null)
                {
                    SnapPosField.SetValue(__instance, pos.SnapToXZGrid(5, 5));
                }
            }
        }
    }
}

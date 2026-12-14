using System;
using System.Collections.Generic;
using birdseye.Fadeables;
using birdseye.Regiments.Menu.GUI;
using birdseye.Regiments.Menu.GUI.CampaignMenu;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Regiments.OperationalTheater
{
    /// <summary>
    /// 1989 Cold War Operational Theater Map UI &amp; Task Force Commander Dossier overlay.
    /// Review Focus #4 (Tab Menu Scope): Strictly gates the [1989 THEATER MAP (TAB)] button and Tab hotkey
    /// to active War Paths (ProcOp) menu screens (ProcOpPhaseIntroPanel / ProcOpRegimentManagerPanel).
    /// NEVER consumes Tab or renders inside 3D tactical battles or non-ProcOp menus.
    /// </summary>
    public sealed class TheaterMapMenuUI : MonoBehaviour
    {
        public static TheaterMapMenuUI Instance { get; private set; }

        private bool _isMapOpen;
        private int _selectedSectorId = -1;
        private Vector2 _dossierScroll;
        private static int _lastEscapeConsumedFrame = -1;

        private bool _stylesReady;
        private Texture2D _texBgPanel;
        private Texture2D _texBgCard;
        private Texture2D _texMapCanvas;
        private Texture2D _texBorder;
        private Texture2D _texButtonNormal;
        private Texture2D _texButtonHover;
        private Texture2D _texPixel;
        private Texture2D _texCursor;
        private Texture2D _mapRoadsTex;
        private GameObject _shieldCanvasGo;
        private int _cachedMapTexW;
        private int _cachedMapTexH;
        private int _cachedMapStateHash;

        private GUIStyle _styleHeader;
        private GUIStyle _styleSubheader;
        private GUIStyle _styleBody;
        private GUIStyle _styleSmall;
        private GUIStyle _styleToggleButton;
        private GUIStyle _styleSectorLabel;
        private GUIStyle _styleBadge;

        private static readonly Color ColBgPanel = new Color(0.06f, 0.08f, 0.09f, 0.96f);
        private static readonly Color ColBgCard = new Color(0.10f, 0.13f, 0.15f, 0.95f);
        private static readonly Color ColMapCanvas = new Color(0.08f, 0.11f, 0.10f, 0.98f);
        private static readonly Color ColBorder = new Color(0.32f, 0.44f, 0.48f, 0.90f);
        private static readonly Color ColNatoBlue = new Color(0.24f, 0.56f, 0.88f, 1.0f);
        private static readonly Color ColWpRed = new Color(0.84f, 0.25f, 0.24f, 1.0f);
        private static readonly Color ColContestedAmber = new Color(0.92f, 0.68f, 0.20f, 1.0f);
        private static readonly Color ColGridLine = new Color(0.20f, 0.28f, 0.26f, 0.35f);
        private static readonly Color ColButtonNormal = new Color(0.11f, 0.18f, 0.24f, 0.95f);
        private static readonly Color ColButtonHover = new Color(0.18f, 0.31f, 0.42f, 0.98f);

        private bool _cachedProcOpMenuActive;

        private void Awake()
        {
            useGUILayout = false;
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;

            DestroyTex(ref _texBgPanel);
            DestroyTex(ref _texBgCard);
            DestroyTex(ref _texMapCanvas);
            DestroyTex(ref _texBorder);
            DestroyTex(ref _texButtonNormal);
            DestroyTex(ref _texButtonHover);
            DestroyTex(ref _texPixel);
            DestroyTex(ref _texCursor);
            DestroyTex(ref _mapRoadsTex);
            if (_shieldCanvasGo != null)
            {
                Destroy(_shieldCanvasGo);
                _shieldCanvasGo = null;
            }
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null)
            {
                Destroy(tex);
                tex = null;
            }
        }

        /// <summary>
        /// Review Focus #4: Returns true ONLY while ProcOpPhaseIntroPanel or ProcOpRegimentManagerPanel
        /// is active, enabled, and visibly rendered (Canvas enabled &amp; CanvasGroup alpha &gt; 0.05),
        /// and NEVER on the main menu or inside a 3D tactical battle.
        /// </summary>
        internal static bool IsProcOpMenuActive()
        {
            if (TheaterBattleBridge.IsInProcOpBattle)
                return false;

            if (IsPanelVisiblyOpen(ProcOpPhaseIntroPanel.active))
                return true;

            if (IsPanelVisiblyOpen(ProcOpRegimentManagerPanel.active))
                return true;

            return false;
        }

        private static bool IsPanelVisiblyOpen(MonoBehaviour panel)
        {
            if (panel == null || !panel.isActiveAndEnabled)
                return false;

            Transform t = panel.transform;
            while (t != null)
            {
                if (!t.gameObject.activeSelf)
                    return false;

                FadeGroup fg = t.GetComponent<FadeGroup>();
                if (fg != null && (!fg.isVisible || fg.fadeT <= 0.05f))
                    return false;

                Canvas canvas = t.GetComponent<Canvas>();
                if (canvas != null && !canvas.enabled)
                    return false;

                CanvasGroup cg = t.GetComponent<CanvasGroup>();
                if (cg != null && (cg.alpha <= 0.05f || !cg.blocksRaycasts))
                    return false;

                t = t.parent;
            }

            return true;
        }

        private void Update()
        {
            _cachedProcOpMenuActive = IsProcOpMenuActive();
            if (!_cachedProcOpMenuActive)
            {
                if (_isMapOpen)
                    _isMapOpen = false;
                UpdateRaycastShield(false);
                return;
            }

            KeyCode toggleKey = TheaterPlugin.TheaterMapHotkey != null
                ? TheaterPlugin.TheaterMapHotkey.Value
                : KeyCode.Tab;

            if (Input.GetKeyDown(toggleKey))
            {
                _isMapOpen = !_isMapOpen;
                if (_isMapOpen && TheaterBattleBridge.CurrentCampaign != null)
                {
                    _selectedSectorId = TheaterBattleBridge.CurrentCampaign.ActiveSectorId;
                }
                TheaterPlugin.Log?.LogInfo($"[{TheaterPlugin.PluginName}] 1989 Theater Map overlay {(_isMapOpen ? "OPENED" : "CLOSED")} via {toggleKey}.");
            }
            else if (_isMapOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                _isMapOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
            }

            UpdateRaycastShield(_isMapOpen);
        }

        private void UpdateRaycastShield(bool active)
        {
            if (!active)
            {
                if (_shieldCanvasGo != null && _shieldCanvasGo.activeSelf)
                    _shieldCanvasGo.SetActive(false);
                return;
            }

            if (_shieldCanvasGo == null)
            {
                _shieldCanvasGo = new GameObject("Mod_TheaterMapRaycastShield");
                DontDestroyOnLoad(_shieldCanvasGo);
                var canvas = _shieldCanvasGo.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = 30000;
                _shieldCanvasGo.AddComponent<GraphicRaycaster>();

                var imgGo = new GameObject("ShieldFill", typeof(RectTransform), typeof(Image));
                imgGo.transform.SetParent(_shieldCanvasGo.transform, false);
                var rt = imgGo.GetComponent<RectTransform>();
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;

                var img = imgGo.GetComponent<Image>();
                img.color = new Color(0f, 0f, 0f, 0.004f);
                img.raycastTarget = true;
            }

            if (!_shieldCanvasGo.activeSelf)
                _shieldCanvasGo.SetActive(true);
        }

        internal static bool ShouldConsumeMenuEscape()
        {
            if (_lastEscapeConsumedFrame == Time.frameCount)
                return true;

            if (Input.GetKeyDown(KeyCode.Escape) && Instance != null && Instance._isMapOpen && IsProcOpMenuActive())
            {
                Instance._isMapOpen = false;
                _lastEscapeConsumedFrame = Time.frameCount;
                return true;
            }

            return false;
        }

        private void OnGUI()
        {
            if (!_cachedProcOpMenuActive)
                return;

            EnsureStyles();

            float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.5f, 2.5f);
            float viewW = Screen.width / uiScale;
            float viewH = Screen.height / uiScale;
            Matrix4x4 prevGuiMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));

            try
            {
                KeyCode toggleKey = TheaterPlugin.TheaterMapHotkey != null
                    ? TheaterPlugin.TheaterMapHotkey.Value
                    : KeyCode.Tab;

                // Toggle button on active ProcOp menu screens: bottom-right when closed (clears Operation Title), top-right when map is open
                if (TheaterPlugin.ShowMenuButton == null || TheaterPlugin.ShowMenuButton.Value)
                {
                    float btnW = 264f;
                    float btnH = 36f;
                    float btnY = _isMapOpen ? 16f : (viewH - btnH - 22f);
                    Rect btnRect = new Rect(viewW - btnW - 22f, btnY, btnW, btnH);
                    string btnLabel = _isMapOpen
                        ? $"[CLOSE THEATER MAP ({toggleKey.ToString().ToUpperInvariant()})]"
                        : $"[1989 THEATER MAP ({toggleKey.ToString().ToUpperInvariant()})]";

                    if (GUI.Button(btnRect, btnLabel, _styleToggleButton))
                    {
                        _isMapOpen = !_isMapOpen;
                        if (_isMapOpen && TheaterBattleBridge.CurrentCampaign != null)
                            _selectedSectorId = TheaterBattleBridge.CurrentCampaign.ActiveSectorId;
                    }
                }

                if (!_isMapOpen)
                    return;

                TheaterCampaignState campaign = TheaterBattleBridge.CurrentCampaign
                    ?? TheaterGraphEngine.CreateForRun(1989, "NATO");

                if (_selectedSectorId < 0 || _selectedSectorId >= campaign.Sectors.Count)
                    _selectedSectorId = campaign.ActiveSectorId;

                SingleBattleModifier modifier = TheaterBattleBridge.ActiveModifier
                    ?? TheaterGraphEngine.ResolveBalancedBattleModifier(campaign, campaign.ActiveSectorId);

                float marginX = Mathf.Max(24f, viewW * 0.04f);
                float marginY = 62f;
                float panelW = viewW - (marginX * 2f);
                float panelH = viewH - marginY - 28f;
                Rect panelRect = new Rect(marginX, marginY, panelW, panelH);

                DrawFilledRect(panelRect, _texBgPanel);
                DrawRectBorder(panelRect, 2f, ColBorder);

                // Header strip
                Rect headerRect = new Rect(panelRect.x + 16f, panelRect.y + 12f, panelRect.width - 32f, 38f);
                string headerText = $"1989 OPERATIONAL THEATER  |  {campaign.RegionTitle.ToUpperInvariant()}  |  {campaign.PlayerCoalition}  |  PHASE {campaign.CurrentPhaseIndex + 1}";
                GUI.Label(headerRect, headerText, _styleHeader);

                string subText = $"Slot {campaign.SlotIndex}  |  Seed {campaign.RngSeed}  |  18 Connected Autobahn Sectors  |  Non-Invasive Sidecar Save";
                GUI.Label(new Rect(panelRect.x + 16f, panelRect.y + 38f, panelRect.width - 32f, 20f), subText, _styleSmall);

                float contentY = panelRect.y + 66f;
                float contentH = panelRect.height - 82f;
                float rightPaneW = Mathf.Clamp(panelRect.width * 0.31f, 320f, 460f);
                float mapW = panelRect.width - rightPaneW - 44f;

                Rect mapRect = new Rect(panelRect.x + 16f, contentY, mapW, contentH);
                Rect rightRect = new Rect(mapRect.xMax + 12f, contentY, rightPaneW, contentH);

                DrawTheaterMap(mapRect, campaign);
                DrawIntelAndDossierPane(rightRect, campaign, modifier);

                // Draw crisp top-layer pointer cursor on top of IMGUI so Regiments' uGUI software cursor is never hidden behind the map
                if (Event.current.type == EventType.Repaint && _texCursor != null)
                {
                    float mx = Input.mousePosition.x / uiScale;
                    float my = (Screen.height - Input.mousePosition.y) / uiScale;
                    GUI.DrawTexture(new Rect(mx - 1f, my - 1f, 22f, 22f), _texCursor);
                }
            }
            finally
            {
                GUI.matrix = prevGuiMatrix;
            }
        }

        private void DrawTheaterMap(Rect mapRect, TheaterCampaignState campaign)
        {
            DrawFilledRect(mapRect, _texMapCanvas);
            DrawRectBorder(mapRect, 1.5f, ColBorder);

            float padX = 52f;
            float padY = 44f;
            float innerW = Mathf.Max(100f, mapRect.width - padX * 2f);
            float innerH = Mathf.Max(100f, mapRect.height - padY * 2f);

            // Procedural Texture2D rasterizer for grid + highway lines (100% immune to GUI.matrix scaling/pivot drift)
            int texW = Mathf.Clamp(Mathf.RoundToInt(mapRect.width), 64, 2048);
            int texH = Mathf.Clamp(Mathf.RoundToInt(mapRect.height), 64, 2048);
            int stateHash = ComputeMapStateHash(campaign);
            if (_mapRoadsTex == null || _cachedMapTexW != texW || _cachedMapTexH != texH || _cachedMapStateHash != stateHash)
            {
                RebuildMapRoadsTexture(texW, texH, campaign);
                _cachedMapTexW = texW;
                _cachedMapTexH = texH;
                _cachedMapStateHash = stateHash;
            }

            if (_mapRoadsTex != null)
            {
                GUI.DrawTexture(mapRect, _mapRoadsTex);
            }

            // Sector nodes
            List<TheaterSectorNode> sectors = campaign.Sectors;
            for (int i = 0; i < sectors.Count; i++)
            {
                TheaterSectorNode s = sectors[i];
                Vector2 center = new Vector2(mapRect.x + padX + s.MapX * innerW, mapRect.y + padY + s.MapY * innerH);
                bool isActive = s.Id == campaign.ActiveSectorId;
                bool isSelected = s.Id == _selectedSectorId;

                float nodeSize = isActive ? 26f : 20f;
                Rect nodeRect = new Rect(center.x - nodeSize * 0.5f, center.y - nodeSize * 0.5f, nodeSize, nodeSize);

                Color fill = s.Control == eSectorControl.Player
                    ? ColNatoBlue
                    : s.Control == eSectorControl.Enemy
                        ? ColWpRed
                        : ColContestedAmber;

                Rect hitRect = new Rect(nodeRect.x - 6f, nodeRect.y - 6f, nodeRect.width + 12f, nodeRect.height + 12f);
                bool isHovered = hitRect.Contains(Event.current.mousePosition);
                if (isActive || isSelected || isHovered)
                {
                    Rect ringRect = new Rect(nodeRect.x - 4f, nodeRect.y - 4f, nodeRect.width + 8f, nodeRect.height + 8f);
                    Color ringCol = isActive ? Color.white : (isHovered ? new Color(1f, 0.90f, 0.45f, 1f) : new Color(0.75f, 0.92f, 1f, 0.9f));
                    DrawRectBorder(ringRect, (isActive || isHovered) ? 2.5f : 1.5f, ringCol);
                }

                DrawColoredRect(nodeRect, fill);
                DrawRectBorder(nodeRect, 1.2f, Color.black);

                string badge = GetFeatureShortTag(s.Feature);
                if (!string.IsNullOrEmpty(badge))
                {
                    GUI.Label(new Rect(center.x - 24f, nodeRect.y - 16f, 48f, 15f), badge, _styleBadge);
                }

                string label = isActive ? $"* {s.Name}" : s.Name;
                GUI.Label(new Rect(center.x - 66f, nodeRect.yMax + 2f, 132f, 26f), label, _styleSectorLabel);

                if (GUI.Button(hitRect, GUIContent.none, GUIStyle.none))
                {
                    _selectedSectorId = s.Id;
                }
            }

            // Legend bar at bottom of map
            Rect legendRect = new Rect(mapRect.x + 12f, mapRect.yMax - 24f, mapRect.width - 24f, 20f);
            GUI.Label(
                legendRect,
                "LEGEND:  [BLUE] Friendly Sector   |   [AMBER] Contested Frontline (* Active Phase)   |   [RED] Enemy Sector   |   [HUB]=Supply  [AIR]=Airbase  [SIG]=SIGINT  [HWY]=Autobahn",
                _styleSmall);
        }

        private void DrawIntelAndDossierPane(Rect rightRect, TheaterCampaignState campaign, SingleBattleModifier modifier)
        {
            TheaterSectorNode selected = (_selectedSectorId >= 0 && _selectedSectorId < campaign.Sectors.Count)
                ? campaign.Sectors[_selectedSectorId]
                : campaign.Sectors[0];

            bool playerSupply = TheaterGraphEngine.HasSupplyLine(campaign, selected.Id, forPlayer: true);
            bool enemySupply = TheaterGraphEngine.HasSupplyLine(campaign, selected.Id, forPlayer: false);

            // Card 1: Sector Intel & Biome Sync
            Rect sectorCard = new Rect(rightRect.x, rightRect.y, rightRect.width, 148f);
            DrawFilledRect(sectorCard, _texBgCard);
            DrawRectBorder(sectorCard, 1f, ColBorder);

            float y = sectorCard.y + 8f;
            GUI.Label(new Rect(sectorCard.x + 10f, y, sectorCard.width - 20f, 22f), $"SECTOR #{selected.Id + 1}: {selected.Name.ToUpperInvariant()}", _styleSubheader);
            y += 24f;
            GUI.Label(new Rect(sectorCard.x + 10f, y, sectorCard.width - 20f, 18f), $"Biome: {selected.BiomeLabel}  |  Control: {selected.Control}", _styleBody);
            y += 20f;
            string mapSync = string.IsNullOrEmpty(selected.SyncedMapDescriptor) ? "(Standard Region Terrain)" : selected.SyncedMapDescriptor;
            GUI.Label(new Rect(sectorCard.x + 10f, y, sectorCard.width - 20f, 18f), $"3D Map Sync: {mapSync}", _styleSmall);
            y += 20f;
            GUI.Label(new Rect(sectorCard.x + 10f, y, sectorCard.width - 20f, 18f), $"Feature: {selected.Feature}  |  Highways: {selected.NeighborIds.Count} links", _styleSmall);
            y += 20f;
            GUI.Label(
                new Rect(sectorCard.x + 10f, y, sectorCard.width - 20f, 18f),
                $"Supply Lines: Friendly={(playerSupply ? "OPEN" : "CUT (ENCIRCLED)")}  |  Enemy={(enemySupply ? "OPEN" : "CUT")}",
                _styleSmall);

            // Card 2: Single Balanced Battle Modifier (1-Card Anti-Snowball Cap)
            Rect modCard = new Rect(rightRect.x, sectorCard.yMax + 10f, rightRect.width, 126f);
            DrawFilledRect(modCard, _texBgCard);
            DrawRectBorder(modCard, 1f, ColBorder);

            float my = modCard.y + 8f;
            GUI.Label(new Rect(modCard.x + 10f, my, modCard.width - 20f, 22f), "ACTIVE BATTLE MODIFIER (1-CARD CAP)", _styleSubheader);
            my += 24f;
            GUI.Label(new Rect(modCard.x + 10f, my, modCard.width - 20f, 20f), $"{modifier.Title}  [{modifier.SupplyMultiplier:0.00}x Supply]", _styleBody);
            my += 22f;
            GUI.Label(new Rect(modCard.x + 10f, my, modCard.width - 20f, 38f), modifier.Description, _styleSmall);
            my += 36f;
            GUI.Label(
                new Rect(modCard.x + 10f, my, modCard.width - 20f, 18f),
                $"Cap Enforced: {modifier.ActiveCardCount}/{SingleBattleModifier.MaxCards} card  |  Bounds: 0.80x - 1.20x",
                _styleSmall);

            // Card 3: Task Force Commander Dossier
            float dossierY = modCard.yMax + 10f;
            float dossierH = Mathf.Max(120f, rightRect.yMax - dossierY);
            Rect dossierCard = new Rect(rightRect.x, dossierY, rightRect.width, dossierH);
            DrawFilledRect(dossierCard, _texBgCard);
            DrawRectBorder(dossierCard, 1f, ColBorder);

            GUI.Label(
                new Rect(dossierCard.x + 10f, dossierCard.y + 8f, dossierCard.width - 20f, 22f),
                $"TASK FORCE COMMANDER DOSSIER ({campaign.Commanders.Count})",
                _styleSubheader);

            Rect viewRect = new Rect(dossierCard.x + 8f, dossierCard.y + 34f, dossierCard.width - 16f, dossierCard.height - 42f);
            float rowH = 44f;
            float contentHeight = Mathf.Max(viewRect.height, campaign.Commanders.Count * rowH + 8f);
            Rect innerRect = new Rect(0f, 0f, viewRect.width - 16f, contentHeight);

            _dossierScroll = GUI.BeginScrollView(viewRect, _dossierScroll, innerRect);
            if (campaign.Commanders.Count == 0)
            {
                GUI.Label(
                    new Rect(4f, 4f, innerRect.width - 8f, 54f),
                    "No battle citations logged yet. Complete a War Paths phase battle to record surviving 11-nationality platoon commanders and battle honors.",
                    _styleSmall);
            }
            else
            {
                for (int i = 0; i < campaign.Commanders.Count; i++)
                {
                    PlatoonCommanderRecord rec = campaign.Commanders[i];
                    float ry = i * rowH;
                    string topLine = $"[{rec.NationalityCode}] {rec.CommanderName}  ({rec.PlatoonKey})  -  {rec.Kills} kills, {rec.BattlesSurvived} battles";
                    string lastCite = (rec.Citations != null && rec.Citations.Count > 0)
                        ? rec.Citations[rec.Citations.Count - 1]
                        : "Active Duty";

                    GUI.Label(new Rect(4f, ry, innerRect.width - 8f, 18f), topLine, _styleBody);
                    GUI.Label(new Rect(10f, ry + 18f, innerRect.width - 14f, 18f), lastCite, _styleSmall);
                }
            }
            GUI.EndScrollView();
        }

        private static string GetFeatureShortTag(eSectorFeature feature)
        {
            switch (feature)
            {
                case eSectorFeature.SupplyHub: return "HUB";
                case eSectorFeature.Airbase: return "AIR";
                case eSectorFeature.SigintStation: return "SIG";
                case eSectorFeature.HighwayJunction: return "HWY";
                default: return string.Empty;
            }
        }

        private void EnsureStyles()
        {
            if (_stylesReady && _texBgPanel != null && _texPixel != null)
                return;

            _texBgPanel = MakeTex(ColBgPanel);
            _texBgCard = MakeTex(ColBgCard);
            _texMapCanvas = MakeTex(ColMapCanvas);
            _texBorder = MakeTex(ColBorder);
            _texButtonNormal = MakeTex(ColButtonNormal);
            _texButtonHover = MakeTex(ColButtonHover);
            _texPixel = MakeTex(Color.white);
            _texCursor = MakeCursorTex();

            _styleHeader = new GUIStyle(GUI.skin.label)
            {
                fontSize = 15,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.86f, 0.94f, 0.98f, 1f) }
            };

            _styleSubheader = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.62f, 0.84f, 0.96f, 1f) }
            };

            _styleBody = new GUIStyle(GUI.skin.label)
            {
                fontSize = 12,
                wordWrap = true,
                normal = { textColor = new Color(0.90f, 0.92f, 0.94f, 1f) }
            };

            _styleSmall = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                wordWrap = true,
                normal = { textColor = new Color(0.72f, 0.78f, 0.82f, 1f) }
            };

            _styleToggleButton = new GUIStyle(GUI.skin.button)
            {
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { background = _texButtonNormal, textColor = new Color(0.88f, 0.95f, 1f, 1f) },
                hover = { background = _texButtonHover, textColor = Color.white },
                active = { background = _texButtonHover, textColor = Color.white }
            };

            _styleSectorLabel = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                alignment = TextAnchor.UpperCenter,
                wordWrap = true,
                normal = { textColor = new Color(0.92f, 0.95f, 0.96f, 0.95f) }
            };

            _styleBadge = new GUIStyle(GUI.skin.label)
            {
                fontSize = 9,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = new Color(0.96f, 0.88f, 0.45f, 1f) }
            };

            _stylesReady = true;
        }

        private static Texture2D MakeTex(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private static Texture2D MakeCursorTex()
        {
            const int s = 24;
            var tex = new Texture2D(s, s, TextureFormat.RGBA32, false);
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[s * s];
            Color32 clear = new Color32(0, 0, 0, 0);
            Color32 outline = new Color32(10, 14, 18, 255);
            Color32 fill = new Color32(246, 248, 250, 255);

            for (int i = 0; i < px.Length; i++)
                px[i] = clear;

            // Classic sharp tactical arrow pointer (top-left tip at 1,1)
            for (int y = 0; y < s; y++)
            {
                for (int x = 0; x < s; x++)
                {
                    // Main arrowhead triangle: x >= 1, y >= 1, y <= 17, x <= y * 0.72 + 1
                    bool inHead = x >= 2 && y >= 2 && y <= 16 && x <= Mathf.RoundToInt((y - 1) * 0.78f) + 1 && (y <= 12 || x <= 6);
                    // Tail stem
                    bool inStem = y >= 12 && y <= 20 && x >= Mathf.RoundToInt(4 + (y - 12) * 0.45f) && x <= Mathf.RoundToInt(7 + (y - 12) * 0.45f);
                    if (inHead || inStem)
                    {
                        px[(s - 1 - y) * s + x] = fill;
                    }
                }
            }

            // 1px dark outline around filled pixels
            var outPx = (Color32[])px.Clone();
            for (int y = 1; y < s - 1; y++)
            {
                for (int x = 1; x < s - 1; x++)
                {
                    int idx = y * s + x;
                    if (px[idx].a != 0)
                        continue;
                    if (px[idx - 1].a != 0 || px[idx + 1].a != 0 || px[idx - s].a != 0 || px[idx + s].a != 0)
                        outPx[idx] = outline;
                }
            }

            tex.SetPixels32(outPx);
            tex.Apply(false, false);
            return tex;
        }

        private static void DrawFilledRect(Rect rect, Texture2D tex)
        {
            if (tex != null)
                GUI.DrawTexture(rect, tex);
        }

        private void DrawColoredRect(Rect rect, Color color)
        {
            if (_texPixel == null)
                return;
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _texPixel);
            GUI.color = prev;
        }

        private void DrawRectBorder(Rect rect, float thickness, Color color)
        {
            DrawColoredRect(new Rect(rect.x, rect.y, rect.width, thickness), color);
            DrawColoredRect(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            DrawColoredRect(new Rect(rect.x, rect.y, thickness, rect.height), color);
            DrawColoredRect(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }

        private static int ComputeMapStateHash(TheaterCampaignState campaign)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + campaign.RngSeed;
                hash = hash * 31 + campaign.CurrentPhaseIndex;
                hash = hash * 31 + campaign.ActiveSectorId;
                List<TheaterSectorNode> sectors = campaign.Sectors;
                if (sectors != null)
                {
                    hash = hash * 31 + sectors.Count;
                    for (int i = 0; i < sectors.Count; i++)
                    {
                        TheaterSectorNode s = sectors[i];
                        hash = hash * 31 + s.Id;
                        hash = hash * 31 + (int)s.Control;
                        hash = hash * 31 + Mathf.RoundToInt(s.MapX * 1000f);
                        hash = hash * 31 + Mathf.RoundToInt(s.MapY * 1000f);
                        hash = hash * 31 + (s.NeighborIds != null ? s.NeighborIds.Count : 0);
                    }
                }
                return hash;
            }
        }

        private void RebuildMapRoadsTexture(int texW, int texH, TheaterCampaignState campaign)
        {
            if (_mapRoadsTex == null || _mapRoadsTex.width != texW || _mapRoadsTex.height != texH)
            {
                DestroyTex(ref _mapRoadsTex);
                _mapRoadsTex = new Texture2D(texW, texH, TextureFormat.RGBA32, false)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
            }

            var pixels = new Color32[texW * texH];

            // 1. Tactical 6x4 grid lines
            const int cols = 6;
            const int rows = 4;
            for (int c = 1; c < cols; c++)
            {
                int gx = Mathf.Clamp(Mathf.RoundToInt(texW * (c / (float)cols)), 0, texW - 1);
                for (int py = 0; py < texH; py++)
                {
                    BlendPixel(pixels, py * texW + gx, ColGridLine, ColGridLine.a);
                }
            }
            for (int r = 1; r < rows; r++)
            {
                int gyTop = Mathf.Clamp(Mathf.RoundToInt(texH * (r / (float)rows)), 0, texH - 1);
                int py = (texH - 1) - gyTop;
                int rowOffset = py * texW;
                for (int px = 0; px < texW; px++)
                {
                    BlendPixel(pixels, rowOffset + px, ColGridLine, ColGridLine.a);
                }
            }

            // 2. Autobahn / highway supply edges (undirected, a < b)
            float padX = 52f;
            float padY = 44f;
            float innerW = Mathf.Max(100f, texW - padX * 2f);
            float innerH = Mathf.Max(100f, texH - padY * 2f);

            List<TheaterSectorNode> sectors = campaign.Sectors;
            for (int i = 0; i < sectors.Count; i++)
            {
                TheaterSectorNode a = sectors[i];
                float ax = padX + a.MapX * innerW;
                float ay = padY + a.MapY * innerH;
                for (int n = 0; n < a.NeighborIds.Count; n++)
                {
                    int j = a.NeighborIds[n];
                    if (j <= i || j < 0 || j >= sectors.Count)
                        continue;

                    TheaterSectorNode b = sectors[j];
                    float bx = padX + b.MapX * innerW;
                    float by = padY + b.MapY * innerH;

                    Color edgeCol = new Color(0.50f, 0.56f, 0.58f, 0.72f);
                    if (a.Control == eSectorControl.Player && b.Control == eSectorControl.Player)
                        edgeCol = new Color(0.28f, 0.62f, 0.92f, 0.80f);
                    else if (a.Control == eSectorControl.Enemy && b.Control == eSectorControl.Enemy)
                        edgeCol = new Color(0.86f, 0.30f, 0.28f, 0.80f);
                    else if (a.Control == eSectorControl.Contested || b.Control == eSectorControl.Contested)
                        edgeCol = new Color(0.92f, 0.72f, 0.24f, 0.84f);

                    RasterizeAaLine(pixels, texW, texH, ax, ay, bx, by, edgeCol, halfWidth: 1.25f);
                }
            }

            _mapRoadsTex.SetPixels32(pixels);
            _mapRoadsTex.Apply(false, false);
        }

        private static void RasterizeAaLine(
            Color32[] pixels,
            int texW,
            int texH,
            float ax,
            float ay,
            float bx,
            float by,
            Color color,
            float halfWidth)
        {
            float dx = bx - ax;
            float dy = by - ay;
            float lenSq = dx * dx + dy * dy;
            if (lenSq < 0.25f)
                return;

            float invLenSq = 1f / lenSq;
            float aaEdge = halfWidth + 0.85f;
            int minX = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ax, bx) - aaEdge), 0, texW - 1);
            int maxX = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ax, bx) + aaEdge), 0, texW - 1);
            int minY = Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(ay, by) - aaEdge), 0, texH - 1);
            int maxY = Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(ay, by) + aaEdge), 0, texH - 1);

            for (int ly = minY; ly <= maxY; ly++)
            {
                int py = (texH - 1) - ly;
                int rowOffset = py * texW;
                float pyDiff = ly - ay;

                for (int lx = minX; lx <= maxX; lx++)
                {
                    float pxDiff = lx - ax;
                    float t = Mathf.Clamp01((pxDiff * dx + pyDiff * dy) * invLenSq);
                    float cx = ax + dx * t;
                    float cy = ay + dy * t;
                    float dist = Mathf.Sqrt((lx - cx) * (lx - cx) + (ly - cy) * (ly - cy));
                    if (dist >= aaEdge)
                        continue;

                    float coverage = dist <= halfWidth
                        ? 1f
                        : Mathf.Clamp01((aaEdge - dist) / (aaEdge - halfWidth));
                    float alpha = color.a * coverage;
                    if (alpha > 0.004f)
                    {
                        BlendPixel(pixels, rowOffset + lx, color, alpha);
                    }
                }
            }
        }

        private static void BlendPixel(Color32[] pixels, int idx, Color src, float srcA)
        {
            Color32 dst = pixels[idx];
            float dstA = dst.a / 255f;
            float outA = srcA + dstA * (1f - srcA);
            if (outA <= 0.001f)
                return;

            float invOutA = 1f / outA;
            float r = (src.r * srcA + (dst.r / 255f) * dstA * (1f - srcA)) * invOutA;
            float g = (src.g * srcA + (dst.g / 255f) * dstA * (1f - srcA)) * invOutA;
            float b = (src.b * srcA + (dst.b / 255f) * dstA * (1f - srcA)) * invOutA;

            pixels[idx] = new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(b * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(outA * 255f), 0, 255));
        }
    }

    [HarmonyPatch(typeof(ESCKeyListener), "ListenForESC")]
    internal static class Patch_Theater_ESCKeyListener_ListenForESC
    {
        private static bool Prefix()
        {
            return !TheaterMapMenuUI.ShouldConsumeMenuEscape();
        }
    }
}

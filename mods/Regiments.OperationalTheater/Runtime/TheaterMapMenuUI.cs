using System;
using System.Collections.Generic;
using birdseye.Fadeables;
using birdseye.Regiments.Menu.GUI.CampaignMenu;
using UnityEngine;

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

        private bool _stylesReady;
        private Texture2D _texBgPanel;
        private Texture2D _texBgCard;
        private Texture2D _texMapCanvas;
        private Texture2D _texBorder;
        private Texture2D _texButtonNormal;
        private Texture2D _texButtonHover;
        private Texture2D _texPixel;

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

        private void Awake()
        {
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
            if (!IsProcOpMenuActive())
            {
                if (_isMapOpen)
                    _isMapOpen = false;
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
            }
        }

        private void OnGUI()
        {
            if (!IsProcOpMenuActive())
                return;

            EnsureStyles();

            float uiScale = Mathf.Clamp(Screen.height / 1080f, 1.0f, 2.5f);
            float viewW = Screen.width / uiScale;
            float viewH = Screen.height / uiScale;
            Matrix4x4 prevGuiMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(uiScale, uiScale, 1f));

            try
            {
                KeyCode toggleKey = TheaterPlugin.TheaterMapHotkey != null
                    ? TheaterPlugin.TheaterMapHotkey.Value
                    : KeyCode.Tab;

                // Top-right button on active ProcOp menu screens
                if (TheaterPlugin.ShowMenuButton == null || TheaterPlugin.ShowMenuButton.Value)
                {
                    float btnW = 264f;
                    float btnH = 36f;
                    Rect btnRect = new Rect(viewW - btnW - 22f, 16f, btnW, btnH);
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

            // Tactical grid lines
            int cols = 6;
            int rows = 4;
            for (int c = 1; c < cols; c++)
            {
                float gx = mapRect.x + (mapRect.width * c / cols);
                DrawLine(new Vector2(gx, mapRect.y), new Vector2(gx, mapRect.yMax), ColGridLine, 1f);
            }
            for (int r = 1; r < rows; r++)
            {
                float gy = mapRect.y + (mapRect.height * r / rows);
                DrawLine(new Vector2(mapRect.x, gy), new Vector2(mapRect.xMax, gy), ColGridLine, 1f);
            }

            float padX = 52f;
            float padY = 44f;
            float innerW = Mathf.Max(100f, mapRect.width - padX * 2f);
            float innerH = Mathf.Max(100f, mapRect.height - padY * 2f);

            // Autobahn / highway supply edges (draw undirected edge once for a < b)
            List<TheaterSectorNode> sectors = campaign.Sectors;
            for (int i = 0; i < sectors.Count; i++)
            {
                TheaterSectorNode a = sectors[i];
                Vector2 posA = new Vector2(mapRect.x + padX + a.MapX * innerW, mapRect.y + padY + a.MapY * innerH);
                for (int n = 0; n < a.NeighborIds.Count; n++)
                {
                    int j = a.NeighborIds[n];
                    if (j <= i || j < 0 || j >= sectors.Count)
                        continue;

                    TheaterSectorNode b = sectors[j];
                    Vector2 posB = new Vector2(mapRect.x + padX + b.MapX * innerW, mapRect.y + padY + b.MapY * innerH);

                    Color edgeCol = new Color(0.50f, 0.56f, 0.58f, 0.65f);
                    if (a.Control == eSectorControl.Player && b.Control == eSectorControl.Player)
                        edgeCol = new Color(0.28f, 0.62f, 0.92f, 0.72f);
                    else if (a.Control == eSectorControl.Enemy && b.Control == eSectorControl.Enemy)
                        edgeCol = new Color(0.86f, 0.30f, 0.28f, 0.72f);
                    else if (a.Control == eSectorControl.Contested || b.Control == eSectorControl.Contested)
                        edgeCol = new Color(0.92f, 0.72f, 0.24f, 0.75f);

                    DrawLine(posA, posB, edgeCol, 2.2f);
                }
            }

            // Sector nodes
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

                if (isActive || isSelected)
                {
                    Rect ringRect = new Rect(nodeRect.x - 4f, nodeRect.y - 4f, nodeRect.width + 8f, nodeRect.height + 8f);
                    DrawRectBorder(ringRect, isActive ? 2.5f : 1.5f, isActive ? Color.white : new Color(0.75f, 0.92f, 1f, 0.9f));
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

                if (GUI.Button(new Rect(nodeRect.x - 6f, nodeRect.y - 6f, nodeRect.width + 12f, nodeRect.height + 12f), GUIContent.none, GUIStyle.none))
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

        private void DrawLine(Vector2 a, Vector2 b, Color color, float width)
        {
            if (_texPixel == null)
                return;

            Vector2 delta = b - a;
            float len = delta.magnitude;
            if (len < 0.5f)
                return;

            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Matrix4x4 prevMatrix = GUI.matrix;
            Color prevColor = GUI.color;

            GUI.color = color;
            GUI.matrix = prevMatrix * Matrix4x4.TRS(
                new Vector3(a.x, a.y, 0f),
                Quaternion.Euler(0f, 0f, angle),
                Vector3.one);
            GUI.DrawTexture(new Rect(0f, -width * 0.5f, len, width), _texPixel);

            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }
    }
}

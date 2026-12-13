using System;
using System.Collections.Generic;

namespace Regiments.OperationalTheater
{
    public enum eTheaterBiome
    {
        OpenPlain = 0,
        ForestHills = 1,
        RiverCrossing = 2,
        Urban = 3
    }

    public enum eTheaterRegion
    {
        FuldaGap = 0,
        NorthGermanPlain = 1,
        HofCorridor = 2
    }

    public enum eSectorControl
    {
        Player = 0,
        Enemy = 1,
        Contested = 2
    }

    public enum eSectorFeature
    {
        None = 0,
        SupplyHub = 1,
        Airbase = 2,
        SigintStation = 3,
        HighwayJunction = 4
    }

    public enum eBattleModifierType
    {
        None = 0,
        EncircledSupplyCut = 1,
        EnemyEncircled = 2,
        FriendlyAirSuperiority = 3,
        EnemyAirSuperiority = 4,
        FriendlySigintAdvantage = 5,
        EnemySigintAdvantage = 6
    }

    /// <summary>
    /// Single sector node in an 18-sector 1989 Cold War operational theater highway graph.
    /// Pure System.* model with zero Unity dependencies.
    /// </summary>
    public sealed class TheaterSectorNode
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public eTheaterBiome Biome { get; set; }
        public string BiomeLabel { get; set; } = "Open Plain";
        public string SyncedMapDescriptor { get; set; } = string.Empty;
        public eSectorControl Control { get; set; }
        public eSectorFeature Feature { get; set; }
        public float MapX { get; set; }
        public float MapY { get; set; }
        public List<int> NeighborIds { get; set; } = new List<int>();

        public string DisplayLabel => string.IsNullOrEmpty(BiomeLabel)
            ? Name
            : $"{Name} ({BiomeLabel})";
    }

    /// <summary>
    /// Persistent named platoon commander &amp; battle citation record across a War Paths campaign.
    /// Supports all 11 Regiments nationalities (US, FRG, UK, BEL, NLD, CAN, FRA, USSR, GDR, POL, CSLA).
    /// </summary>
    public sealed class PlatoonCommanderRecord
    {
        public string PlatoonKey { get; set; } = string.Empty;
        public string NationalityCode { get; set; } = "US";
        public string CommanderName { get; set; } = string.Empty;
        public int BattlesSurvived { get; set; }
        public int Kills { get; set; }
        public List<string> Citations { get; set; } = new List<string>();
    }

    /// <summary>
    /// Root persisted operational theater state for one War Paths run (slot + rngSeed).
    /// </summary>
    public sealed class TheaterCampaignState
    {
        public int SchemaVersion { get; set; } = 1;
        public int SlotIndex { get; set; }
        public int RngSeed { get; set; }
        public string PlayerCoalition { get; set; } = "NATO";
        public eTheaterRegion Region { get; set; }
        public string RegionTitle { get; set; } = string.Empty;
        public int CurrentPhaseIndex { get; set; }
        public int ActiveSectorId { get; set; }
        public List<TheaterSectorNode> Sectors { get; set; } = new List<TheaterSectorNode>();
        public List<PlatoonCommanderRecord> Commanders { get; set; } = new List<PlatoonCommanderRecord>();

        public PlatoonCommanderRecord FindCommander(string platoonKey)
        {
            if (string.IsNullOrEmpty(platoonKey) || Commanders == null)
                return null;

            for (int i = 0; i < Commanders.Count; i++)
            {
                if (string.Equals(Commanders[i].PlatoonKey, platoonKey, StringComparison.OrdinalIgnoreCase))
                    return Commanders[i];
            }
            return null;
        }
    }

    /// <summary>
    /// Anti-snowball 1-card battle modifier output (Review Focus #2).
    /// Enforces MaxCards == 1 and clamps SupplyMultiplier strictly to [0.80f, 1.20f].
    /// </summary>
    public sealed class SingleBattleModifier
    {
        public const int MaxCards = 1;
        public const float MinSupplyMultiplier = 0.80f;
        public const float MaxSupplyMultiplier = 1.20f;

        public eBattleModifierType ModifierType { get; }
        public int ActiveCardCount { get; }
        public string Title { get; }
        public string Description { get; }
        public float SupplyMultiplier { get; }
        public bool PlayerEncircled { get; }
        public bool EnemyEncircled { get; }
        public bool PlayerHasAirSuperiority { get; }
        public bool EnemyHasAirSuperiority { get; }
        public bool PlayerHasSigintAdvantage { get; }
        public bool EnemyHasSigintAdvantage { get; }
        public int QualifyingCandidatesCount { get; }

        public SingleBattleModifier(
            eBattleModifierType modifierType,
            string title,
            string description,
            float supplyMultiplier,
            bool playerEncircled,
            bool enemyEncircled,
            bool playerHasAirSuperiority,
            bool enemyHasAirSuperiority,
            bool playerHasSigintAdvantage,
            bool enemyHasSigintAdvantage,
            int qualifyingCandidatesCount)
        {
            ModifierType = modifierType;
            ActiveCardCount = modifierType == eBattleModifierType.None ? 0 : MaxCards;
            Title = title ?? string.Empty;
            Description = description ?? string.Empty;
            SupplyMultiplier = ClampSupply(supplyMultiplier);
            PlayerEncircled = playerEncircled;
            EnemyEncircled = enemyEncircled;
            PlayerHasAirSuperiority = playerHasAirSuperiority;
            EnemyHasAirSuperiority = enemyHasAirSuperiority;
            PlayerHasSigintAdvantage = playerHasSigintAdvantage;
            EnemyHasSigintAdvantage = enemyHasSigintAdvantage;
            QualifyingCandidatesCount = qualifyingCandidatesCount < 0 ? 0 : qualifyingCandidatesCount;
        }

        public static float ClampSupply(float raw)
        {
            if (float.IsNaN(raw) || float.IsInfinity(raw))
                return 1.00f;
            if (raw < MinSupplyMultiplier)
                return MinSupplyMultiplier;
            if (raw > MaxSupplyMultiplier)
                return MaxSupplyMultiplier;
            return raw;
        }

        /// <summary>
        /// One-shot initial supply point scaling helper: ignores non-positive (&lt;= 0f) initialization
        /// resets so the modifier is only consumed on the first real positive starting SP assignment.
        /// </summary>
        public static bool TryScaleInitialSupplyValue(
            float rawValue,
            float supplyMultiplier,
            bool alreadyApplied,
            out float scaledValue)
        {
            scaledValue = rawValue;
            if (alreadyApplied || rawValue <= 0f || float.IsNaN(rawValue) || float.IsInfinity(rawValue))
                return false;

            float mult = ClampSupply(supplyMultiplier);
            if (Math.Abs(mult - 1.0f) > 0.001f)
            {
                scaledValue = Math.Max(0f, rawValue * mult);
            }
            return true;
        }
    }

    /// <summary>
    /// Pure System.* 1989 Cold War operational theater graph engine:
    /// - 18-sector connected highway graphs across Fulda Gap, North German Plain, and Hof Corridor
    /// - Review Focus #1: Biome fidelity sync against actual loaded ProcOpMapDescriptor name/tags
    /// - Review Focus #2: Highway BFS encirclement + Airbase + SIGINT 1-card anti-snowball resolver ([0.80f, 1.20f])
    /// - 11-nationality named platoon commanders &amp; citation tracker
    /// </summary>
    public static class TheaterGraphEngine
    {
        public const int SectorCount = 18;

        private static readonly int[] PhaseTrackOrder =
        {
            7, 8, 9, 10, 6, 11, 5, 12, 4, 13, 3, 14, 2, 15, 1, 16
        };

        private static readonly Dictionary<string, (string[] Ranks, string[] Surnames)> NationalityRoster =
            new Dictionary<string, (string[], string[])>(StringComparer.OrdinalIgnoreCase)
            {
                ["US"] = (new[] { "1LT", "CPT", "SFC" }, new[] { "Kowalski", "Miller", "Vance", "Delgado", "Callahan", "Hargrove", "Bates", "Sorensen" }),
                ["FRG"] = (new[] { "OLt", "Hptm", "OFw" }, new[] { "Bauer", "Vogel", "Richter", "Lindner", "Keller", "Brandt", "Hoffmann", "Seidel" }),
                ["UK"] = (new[] { "Lt", "Capt", "Sgt" }, new[] { "Whitaker", "Fletcher", "Galloway", "Bramwell", "Aldridge", "MacLeod", "Thornton", "Hawkins" }),
                ["BEL"] = (new[] { "Lt", "Capt", "Adj" }, new[] { "Peeters", "Vermeulen", "Dupont", "Claes", "Willems", "Lambert", "De Vries", "Maes" }),
                ["NLD"] = (new[] { "Elt", "Kapt", "Sgt1" }, new[] { "Bakker", "Visser", "De Jong", "Meijer", "Smit", "Van Dijk", "Mulder", "Koster" }),
                ["CAN"] = (new[] { "Lt", "Capt", "WO" }, new[] { "Tremblay", "MacDonald", "Bouchard", "Fraser", "Pelletier", "Campbell", "Gagnon", "Morrison" }),
                ["FRA"] = (new[] { "Lt", "Cne", "Adj" }, new[] { "Moreau", "Laurent", "Lefevre", "Girard", "Rousseau", "Mercier", "Blanc", "Chevalier" }),
                ["USSR"] = (new[] { "St.Lt", "Kpt", "Prap" }, new[] { "Volkov", "Sokolov", "Morozov", "Kuznetsov", "Orlov", "Petrov", "Fedorov", "Gromov" }),
                ["GDR"] = (new[] { "OLt", "Hptm", "Fw" }, new[] { "Krause", "Lehmann", "Schulze", "Zimmermann", "Kruger", "Hartmann", "Werner", "Neumann" }),
                ["POL"] = (new[] { "Por", "Kpt", "Sierz" }, new[] { "Nowak", "Zielinski", "Wojcik", "Kaminski", "Lewandowski", "Dabrowski", "Kozlowski", "Mazur" }),
                ["CSLA"] = (new[] { "Npor", "Kpt", "Rtm" }, new[] { "Novak", "Svoboda", "Dvorak", "Cerny", "Prochazka", "Kucera", "Vesely", "Horak" })
            };

        private static readonly string[] RiverKeywords =
        {
            "river", "bridge", "crossing", "canal", "ford", "pontoon", "dam",
            "weser", "elbe", "saale", "aller", "floodplain", "wetland", "werra"
        };

        private static readonly string[] UrbanKeywords =
        {
            "urban", "city", "town", "industrial", "factory", "suburb", "stadt",
            "metro", "bahnhof", "ruin", "depot", "downtown", "village", "dorf"
        };

        private static readonly string[] ForestHillsKeywords =
        {
            "forest", "wood", "hill", "ridge", "mountain", "highland", "wald",
            "berg", "rhon", "harz", "spessart", "taunus", "foothill", "pass", "thuring"
        };

        /// <summary>
        /// Creates a fresh 18-sector 1989 operational theater state deterministically from <paramref name="rngSeed"/>
        /// and <paramref name="playerCoalition"/>.
        /// Region is chosen by <c>Math.Abs((long)rngSeed) % 3</c>: 0=FuldaGap, 1=NorthGermanPlain, 2=HofCorridor.
        /// </summary>
        public static TheaterCampaignState CreateForRun(int rngSeed, string playerCoalition)
        {
            int regionIdx = (int)(Math.Abs((long)rngSeed) % 3L);
            eTheaterRegion region = (eTheaterRegion)regionIdx;
            string coalition = string.IsNullOrWhiteSpace(playerCoalition) ? "NATO" : playerCoalition.Trim();

            var state = new TheaterCampaignState
            {
                SchemaVersion = 1,
                SlotIndex = 0,
                RngSeed = rngSeed,
                PlayerCoalition = coalition,
                Region = region,
                RegionTitle = GetRegionTitle(region),
                CurrentPhaseIndex = 0,
                ActiveSectorId = PhaseTrackOrder[0],
                Sectors = BuildRegionSectors(region),
                Commanders = new List<PlatoonCommanderRecord>()
            };

            return state;
        }

        /// <summary>
        /// Review Focus #1 (Biome Fidelity):
        /// Classifies the loaded <c>ProcOpMapDescriptor</c> name/tags into Urban, RiverCrossing, ForestHills, or OpenPlain
        /// and aligns the active contested 2D theater sector's biome, label, and synced descriptor so 2D theater
        /// geography and loaded 3D map terrain never contradict.
        /// </summary>
        public static TheaterSectorNode SyncPhaseSectorWithMapDescriptor(
            TheaterCampaignState state,
            int phaseIndex,
            string mapDescriptorName)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (state.Sectors == null || state.Sectors.Count == 0)
                throw new InvalidOperationException("TheaterCampaignState has no sectors.");

            int safePhase = phaseIndex < 0 ? 0 : phaseIndex;
            int sectorId = PhaseTrackOrder[safePhase % PhaseTrackOrder.Length];
            if (sectorId < 0 || sectorId >= state.Sectors.Count)
                sectorId = safePhase % state.Sectors.Count;

            TheaterSectorNode sector = state.Sectors[sectorId];
            eTheaterBiome classified = ClassifyMapDescriptorBiome(mapDescriptorName);

            sector.Biome = classified;
            sector.BiomeLabel = GetBiomeLabel(classified);
            sector.SyncedMapDescriptor = mapDescriptorName ?? string.Empty;
            sector.Control = eSectorControl.Contested;

            state.CurrentPhaseIndex = safePhase;
            state.ActiveSectorId = sector.Id;

            return sector;
        }

        /// <summary>
        /// Classifies a Regiments ProcOpMapDescriptor name/tag string into one of the four operational biomes.
        /// </summary>
        public static eTheaterBiome ClassifyMapDescriptorBiome(string mapDescriptorName)
        {
            if (string.IsNullOrWhiteSpace(mapDescriptorName))
                return eTheaterBiome.OpenPlain;

            string lower = mapDescriptorName.ToLowerInvariant();

            if (ContainsAny(lower, RiverKeywords))
                return eTheaterBiome.RiverCrossing;
            if (ContainsAny(lower, UrbanKeywords))
                return eTheaterBiome.Urban;
            if (ContainsAny(lower, ForestHillsKeywords))
                return eTheaterBiome.ForestHills;

            return eTheaterBiome.OpenPlain;
        }

        public static string GetBiomeLabel(eTheaterBiome biome)
        {
            switch (biome)
            {
                case eTheaterBiome.Urban:
                    return "Urban";
                case eTheaterBiome.RiverCrossing:
                    return "River Crossing";
                case eTheaterBiome.ForestHills:
                    return "Forest & Hills";
                default:
                    return "Open Plain";
            }
        }

        public static string GetRegionTitle(eTheaterRegion region)
        {
            switch (region)
            {
                case eTheaterRegion.NorthGermanPlain:
                    return "North German Plain (NORTHAG / 3rd Shock Army)";
                case eTheaterRegion.HofCorridor:
                    return "Hof Corridor (VII Corps / 1st Guards Tank Army)";
                default:
                    return "Fulda Gap (V Corps / 8th Guards Army)";
            }
        }

        /// <summary>
        /// Review Focus #2 (Anti-Snowball 1-Card Balance Cap):
        /// Evaluates highway BFS supply-line encirclement, Airbase superiority, and SIGINT station superiority
        /// for <paramref name="sectorId"/>, selects AT MOST 1 highest-priority tactical modifier card
        /// (<c>MaxCards == 1</c>), and strictly clamps <c>SupplyMultiplier</c> within <c>[0.80f, 1.20f]</c>.
        /// </summary>
        public static SingleBattleModifier ResolveBalancedBattleModifier(TheaterCampaignState state, int sectorId)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (state.Sectors == null || sectorId < 0 || sectorId >= state.Sectors.Count)
                throw new ArgumentOutOfRangeException(nameof(sectorId));

            bool playerHasSupply = HasSupplyLine(state, sectorId, forPlayer: true);
            bool enemyHasSupply = HasSupplyLine(state, sectorId, forPlayer: false);
            bool playerEncircled = !playerHasSupply;
            bool enemyEncircled = !enemyHasSupply;

            int playerAirbases = 0;
            int enemyAirbases = 0;
            int playerSigint = 0;
            int enemySigint = 0;

            for (int i = 0; i < state.Sectors.Count; i++)
            {
                TheaterSectorNode s = state.Sectors[i];
                if (s.Feature == eSectorFeature.Airbase)
                {
                    if (s.Control == eSectorControl.Player) playerAirbases++;
                    else if (s.Control == eSectorControl.Enemy) enemyAirbases++;
                }
                else if (s.Feature == eSectorFeature.SigintStation)
                {
                    if (s.Control == eSectorControl.Player) playerSigint++;
                    else if (s.Control == eSectorControl.Enemy) enemySigint++;
                }
            }

            bool playerAirSup = playerAirbases > enemyAirbases;
            bool enemyAirSup = enemyAirbases > playerAirbases;
            bool playerSigintAdv = playerSigint > enemySigint;
            bool enemySigintAdv = enemySigint > playerSigint;

            int qualifying = 0;
            if (playerEncircled ^ enemyEncircled) qualifying++;
            if (playerAirSup || enemyAirSup) qualifying++;
            if (playerSigintAdv || enemySigintAdv) qualifying++;

            // Strict 1-card priority hierarchy: Logistics Encirclement > Air Superiority > SIGINT.
            // Never stack multiple cards; SupplyMultiplier is always clamped inside [0.80f, 1.20f].
            if (playerEncircled && !enemyEncircled)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.EncircledSupplyCut,
                    "Pocket Supply Cut",
                    "Highway supply line severed; emergency airlift caps logistics penalty at 0.80x.",
                    0.80f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            if (enemyEncircled && !playerEncircled)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.EnemyEncircled,
                    "Enemy Pocket Isolated",
                    "Enemy highway corridor severed; operational supply advantage capped at 1.20x.",
                    1.20f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            if (playerAirSup)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.FriendlyAirSuperiority,
                    "Forward Air Superiority",
                    "Friendly forward airbase control secures convoy corridors (+15% operational supply).",
                    1.15f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            if (enemyAirSup)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.EnemyAirSuperiority,
                    "Contested Airspace",
                    "Enemy forward airbase interdicts rear convoys (-15% operational supply).",
                    0.85f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            if (playerSigintAdv)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.FriendlySigintAdvantage,
                    "SIGINT Intercept Edge",
                    "Theater ELINT/SIGINT dominance improves logistics routing (+10% operational supply).",
                    1.10f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            if (enemySigintAdv)
            {
                return new SingleBattleModifier(
                    eBattleModifierType.EnemySigintAdvantage,
                    "Enemy SIGINT Jamming",
                    "Enemy electronic warfare degrades convoy coordination (-10% operational supply).",
                    0.90f,
                    playerEncircled, enemyEncircled,
                    playerAirSup, enemyAirSup,
                    playerSigintAdv, enemySigintAdv,
                    qualifying);
            }

            return new SingleBattleModifier(
                eBattleModifierType.None,
                "Operational Parity",
                "Balanced theater logistics; standard 1.00x operational supply.",
                1.00f,
                playerEncircled, enemyEncircled,
                playerAirSup, enemyAirSup,
                playerSigintAdv, enemySigintAdv,
                qualifying);
        }

        /// <summary>
        /// Highway BFS reachability check from any friendly (or enemy) SupplyHub to <paramref name="targetSectorId"/>
        /// traversing only sectors not sealed off by the opposing side (own-controlled or contested sectors).
        /// </summary>
        public static bool HasSupplyLine(TheaterCampaignState state, int targetSectorId, bool forPlayer)
        {
            if (state == null || state.Sectors == null || targetSectorId < 0 || targetSectorId >= state.Sectors.Count)
                return false;

            eSectorControl requiredControl = forPlayer ? eSectorControl.Player : eSectorControl.Enemy;
            eSectorControl blockingControl = forPlayer ? eSectorControl.Enemy : eSectorControl.Player;
            var visited = new bool[state.Sectors.Count];
            var queue = new Queue<int>();

            for (int i = 0; i < state.Sectors.Count; i++)
            {
                TheaterSectorNode node = state.Sectors[i];
                if (node.Feature == eSectorFeature.SupplyHub && node.Control == requiredControl)
                {
                    if (node.Id == targetSectorId)
                        return true;
                    visited[node.Id] = true;
                    queue.Enqueue(node.Id);
                }
            }

            while (queue.Count > 0)
            {
                int currentId = queue.Dequeue();
                List<int> neighbors = state.Sectors[currentId].NeighborIds;
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int nextId = neighbors[i];
                    if (nextId < 0 || nextId >= state.Sectors.Count || visited[nextId])
                        continue;

                    if (nextId == targetSectorId)
                        return true;

                    if (state.Sectors[nextId].Control != blockingControl)
                    {
                        visited[nextId] = true;
                        queue.Enqueue(nextId);
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Verifies that all sectors in the operational graph form a single connected component.
        /// </summary>
        public static bool IsGraphConnected(TheaterCampaignState state)
        {
            if (state == null || state.Sectors == null || state.Sectors.Count == 0)
                return false;

            var visited = new bool[state.Sectors.Count];
            var queue = new Queue<int>();
            visited[0] = true;
            queue.Enqueue(0);
            int count = 1;

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                List<int> neighbors = state.Sectors[current].NeighborIds;
                for (int i = 0; i < neighbors.Count; i++)
                {
                    int next = neighbors[i];
                    if (next >= 0 && next < state.Sectors.Count && !visited[next])
                    {
                        visited[next] = true;
                        count++;
                        queue.Enqueue(next);
                    }
                }
            }

            return count == state.Sectors.Count;
        }

        /// <summary>
        /// Deterministically generates a Cold War rank + surname for any of the 11 Regiments nationalities.
        /// </summary>
        public static string GenerateCommanderName(string nationalityCode, int seed)
        {
            string code = string.IsNullOrWhiteSpace(nationalityCode) ? "US" : nationalityCode.Trim().ToUpperInvariant();
            if (!NationalityRoster.TryGetValue(code, out var roster))
                roster = NationalityRoster["US"];

            uint h = (uint)Math.Abs((long)seed);
            string rank = roster.Ranks[h % (uint)roster.Ranks.Length];
            string surname = roster.Surnames[(h / 3u) % (uint)roster.Surnames.Length];
            return $"{rank} {surname}";
        }

        /// <summary>
        /// Records or updates a named platoon commander and appends an optional battle citation.
        /// </summary>
        public static PlatoonCommanderRecord RecordPlatoonCitation(
            TheaterCampaignState state,
            string platoonKey,
            string nationalityCode,
            string citationText,
            int battlesSurvivedDelta = 1,
            int killsDelta = 0)
        {
            if (state == null)
                throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrWhiteSpace(platoonKey))
                throw new ArgumentException("Platoon key is required.", nameof(platoonKey));

            string normalizedNation = string.IsNullOrWhiteSpace(nationalityCode)
                ? "US"
                : nationalityCode.Trim().ToUpperInvariant();

            PlatoonCommanderRecord rec = state.FindCommander(platoonKey);
            if (rec == null)
            {
                int nameSeed = ComputeStableHash(state.RngSeed, platoonKey);
                rec = new PlatoonCommanderRecord
                {
                    PlatoonKey = platoonKey,
                    NationalityCode = normalizedNation,
                    CommanderName = GenerateCommanderName(normalizedNation, nameSeed),
                    BattlesSurvived = 0,
                    Kills = 0,
                    Citations = new List<string>()
                };
                state.Commanders.Add(rec);
            }

            if (battlesSurvivedDelta > 0)
                rec.BattlesSurvived += battlesSurvivedDelta;
            if (killsDelta > 0)
                rec.Kills += killsDelta;
            if (!string.IsNullOrWhiteSpace(citationText))
                rec.Citations.Add(citationText.Trim());

            return rec;
        }

        private static int ComputeStableHash(int seed, string text)
        {
            unchecked
            {
                int hash = 17 * 31 + seed;
                for (int i = 0; i < text.Length; i++)
                    hash = hash * 31 + text[i];
                return hash;
            }
        }

        private static bool ContainsAny(string haystack, string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (haystack.IndexOf(needles[i], StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static List<TheaterSectorNode> BuildRegionSectors(eTheaterRegion region)
        {
            (string Name, eTheaterBiome Biome, eSectorControl Control, eSectorFeature Feature, float X, float Y)[] specs;

            switch (region)
            {
                case eTheaterRegion.NorthGermanPlain:
                    specs = new[]
                    {
                        ("Hannover Depot",       eTheaterBiome.Urban,         eSectorControl.Player,    eSectorFeature.SupplyHub,       0.06f, 0.50f),
                        ("Wunstorf Airfield",    eTheaterBiome.OpenPlain,     eSectorControl.Player,    eSectorFeature.Airbase,         0.16f, 0.25f),
                        ("Hildesheim Ridge",     eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.None,            0.18f, 0.76f),
                        ("Celle Aller Crossing", eTheaterBiome.RiverCrossing, eSectorControl.Player,    eSectorFeature.HighwayJunction, 0.28f, 0.36f),
                        ("Peine Industrial",     eTheaterBiome.Urban,         eSectorControl.Player,    eSectorFeature.None,            0.29f, 0.62f),
                        ("Soltau ELINT Post",    eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.SigintStation,   0.38f, 0.18f),
                        ("Luneberg Heath",       eTheaterBiome.OpenPlain,     eSectorControl.Player,    eSectorFeature.None,            0.42f, 0.42f),
                        ("Braunschweig North",   eTheaterBiome.Urban,         eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.48f, 0.58f),
                        ("Gifhorn Canal",        eTheaterBiome.RiverCrossing, eSectorControl.Contested, eSectorFeature.None,            0.50f, 0.34f),
                        ("Wolfsburg Approaches", eTheaterBiome.OpenPlain,     eSectorControl.Contested, eSectorFeature.None,            0.56f, 0.48f),
                        ("Helmstedt Autobahn",   eTheaterBiome.OpenPlain,     eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.58f, 0.72f),
                        ("Uelzen Woods",         eTheaterBiome.ForestHills,   eSectorControl.Enemy,     eSectorFeature.None,            0.64f, 0.22f),
                        ("Salzwedel Plain",      eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.None,            0.70f, 0.38f),
                        ("Haldensleben Crossing",eTheaterBiome.RiverCrossing, eSectorControl.Enemy,     eSectorFeature.HighwayJunction, 0.72f, 0.62f),
                        ("Brocken North SIGINT", eTheaterBiome.ForestHills,   eSectorControl.Enemy,     eSectorFeature.SigintStation,   0.76f, 0.82f),
                        ("Stendal Forward Strip",eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.Airbase,         0.84f, 0.28f),
                        ("Burg Elbe Bridgehead", eTheaterBiome.RiverCrossing, eSectorControl.Enemy,     eSectorFeature.None,            0.85f, 0.60f),
                        ("Magdeburg Logistics",  eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.SupplyHub,       0.94f, 0.48f)
                    };
                    break;

                case eTheaterRegion.HofCorridor:
                    specs = new[]
                    {
                        ("Nuremberg Railhead",   eTheaterBiome.Urban,         eSectorControl.Player,    eSectorFeature.SupplyHub,       0.06f, 0.52f),
                        ("Bamberg Airfield",     eTheaterBiome.OpenPlain,     eSectorControl.Player,    eSectorFeature.Airbase,         0.16f, 0.26f),
                        ("Amberg Forest",        eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.None,            0.18f, 0.78f),
                        ("Bayreuth Junction",    eTheaterBiome.Urban,         eSectorControl.Player,    eSectorFeature.HighwayJunction, 0.29f, 0.48f),
                        ("Kulmbach Main Bridge", eTheaterBiome.RiverCrossing, eSectorControl.Player,    eSectorFeature.None,            0.30f, 0.24f),
                        ("Ochsenkopf ELINT",     eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.SigintStation,   0.40f, 0.68f),
                        ("Coburg Approaches",    eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.None,            0.42f, 0.22f),
                        ("Munchberg Pass",       eTheaterBiome.ForestHills,   eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.48f, 0.46f),
                        ("Hof Industrial",       eTheaterBiome.Urban,         eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.54f, 0.34f),
                        ("Saale Crossing",       eTheaterBiome.RiverCrossing, eSectorControl.Contested, eSectorFeature.None,            0.55f, 0.60f),
                        ("Selb Highlands",       eTheaterBiome.ForestHills,   eSectorControl.Contested, eSectorFeature.None,            0.60f, 0.78f),
                        ("Schleiz Plain",        eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.None,            0.66f, 0.22f),
                        ("Plauen Rail Yard",     eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.HighwayJunction, 0.70f, 0.44f),
                        ("Oelsnitz Valley",      eTheaterBiome.RiverCrossing, eSectorControl.Enemy,     eSectorFeature.None,            0.72f, 0.66f),
                        ("Klingenthal SIGINT",   eTheaterBiome.ForestHills,   eSectorControl.Enemy,     eSectorFeature.SigintStation,   0.78f, 0.82f),
                        ("Gera Forward Strip",   eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.Airbase,         0.84f, 0.26f),
                        ("Zwickau Mulde Bridge", eTheaterBiome.RiverCrossing, eSectorControl.Enemy,     eSectorFeature.None,            0.85f, 0.58f),
                        ("Chemnitz Army Depot",  eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.SupplyHub,       0.94f, 0.48f)
                    };
                    break;

                default: // FuldaGap
                    specs = new[]
                    {
                        ("Frankfurt V Corps Hub",eTheaterBiome.Urban,         eSectorControl.Player,    eSectorFeature.SupplyHub,       0.06f, 0.50f),
                        ("Giessen Air Strip",    eTheaterBiome.OpenPlain,     eSectorControl.Player,    eSectorFeature.Airbase,         0.16f, 0.24f),
                        ("Hanau Main Crossing",  eTheaterBiome.RiverCrossing, eSectorControl.Player,    eSectorFeature.None,            0.17f, 0.76f),
                        ("Alsfeld Autobahn",     eTheaterBiome.OpenPlain,     eSectorControl.Player,    eSectorFeature.HighwayJunction, 0.28f, 0.34f),
                        ("Gelnhausen Valley",    eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.None,            0.29f, 0.66f),
                        ("Wasserkuppe ELINT",    eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.SigintStation,   0.39f, 0.82f),
                        ("Schluchtern Pass",     eTheaterBiome.ForestHills,   eSectorControl.Player,    eSectorFeature.None,            0.41f, 0.60f),
                        ("Fulda River Crossing", eTheaterBiome.RiverCrossing, eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.48f, 0.48f),
                        ("Bad Hersfeld",         eTheaterBiome.Urban,         eSectorControl.Contested, eSectorFeature.HighwayJunction, 0.50f, 0.26f),
                        ("Hunfeld Open Plain",   eTheaterBiome.OpenPlain,     eSectorControl.Contested, eSectorFeature.None,            0.56f, 0.44f),
                        ("Point Alpha Heights",  eTheaterBiome.ForestHills,   eSectorControl.Contested, eSectorFeature.None,            0.58f, 0.68f),
                        ("Bebra Werra Bridge",   eTheaterBiome.RiverCrossing, eSectorControl.Enemy,     eSectorFeature.None,            0.65f, 0.22f),
                        ("Bad Salzungen",        eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.HighwayJunction, 0.70f, 0.42f),
                        ("Meiningen Corridor",   eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.None,            0.71f, 0.68f),
                        ("Inselsberg SIGINT",    eTheaterBiome.ForestHills,   eSectorControl.Enemy,     eSectorFeature.SigintStation,   0.77f, 0.82f),
                        ("Nohra Forward Strip",  eTheaterBiome.OpenPlain,     eSectorControl.Enemy,     eSectorFeature.Airbase,         0.84f, 0.26f),
                        ("Eisenach Approaches",  eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.HighwayJunction, 0.85f, 0.54f),
                        ("Erfurt 8th Guards Hub",eTheaterBiome.Urban,         eSectorControl.Enemy,     eSectorFeature.SupplyHub,       0.94f, 0.48f)
                    };
                    break;
            }

            var nodes = new List<TheaterSectorNode>(SectorCount);
            for (int i = 0; i < SectorCount; i++)
            {
                var spec = specs[i];
                nodes.Add(new TheaterSectorNode
                {
                    Id = i,
                    Name = spec.Name,
                    Biome = spec.Biome,
                    BiomeLabel = GetBiomeLabel(spec.Biome),
                    SyncedMapDescriptor = string.Empty,
                    Control = spec.Control,
                    Feature = spec.Feature,
                    MapX = spec.X,
                    MapY = spec.Y,
                    NeighborIds = new List<int>()
                });
            }

            // Connected 18-sector highway topology (symmetric undirected edges, West 0 -> Frontline 7..10 -> East 17)
            int[,] edges =
            {
                { 0, 1 }, { 0, 2 }, { 0, 3 }, { 0, 4 },
                { 1, 3 }, { 1, 5 },
                { 2, 4 }, { 2, 5 },
                { 3, 6 }, { 3, 8 }, { 3, 7 },
                { 4, 6 }, { 4, 7 },
                { 5, 6 }, { 5, 10 },
                { 6, 7 }, { 6, 10 },
                { 7, 8 }, { 7, 9 }, { 7, 10 },
                { 8, 9 }, { 8, 11 },
                { 9, 10 }, { 9, 12 }, { 9, 13 },
                { 10, 13 }, { 10, 14 },
                { 11, 12 }, { 11, 15 },
                { 12, 13 }, { 12, 15 }, { 12, 16 },
                { 13, 14 }, { 13, 16 },
                { 14, 16 },
                { 15, 17 },
                { 16, 17 }
            };

            for (int e = 0; e < edges.GetLength(0); e++)
            {
                int a = edges[e, 0];
                int b = edges[e, 1];
                if (!nodes[a].NeighborIds.Contains(b))
                    nodes[a].NeighborIds.Add(b);
                if (!nodes[b].NeighborIds.Contains(a))
                    nodes[b].NeighborIds.Add(a);
            }

            for (int i = 0; i < nodes.Count; i++)
                nodes[i].NeighborIds.Sort();

            return nodes;
        }
    }
}

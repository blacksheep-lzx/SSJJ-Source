using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// 服务端人机导演系统：按 ServerConfig 与真实 BSP 出生点生成友方/敌方或个人竞技 Bot
    /// </summary>
    public sealed class BotDirector
    {
        public const int FirstBotId = 200;

        public static readonly string[] DefaultBotPreloadWeapons =
        [
            "m4a1", "ak47", "awp", "mp5", "rpk", "deagle", "glock", "usp45"
        ];

        private static readonly string[] CamperPrimaryPool = ["awp", "awp", "m4a1", "rpk"];
        private static readonly string[] RusherPrimaryPool = ["mp5", "mp5", "ak47", "deagle", "glock"];
        private static readonly string[] SpawnCamperPrimaryPool = ["rpk", "ak47", "mp5", "m4a1"];
        private static readonly string[] BalancedPrimaryPool = ["m4a1", "ak47", "rpk", "mp5", "awp", "deagle", "usp45", "glock"];
        private static readonly string[] SecondaryPistolPool = ["deagle", "glock", "usp45"];
        private static readonly string[] WildcardPrimaryPool = ["m4a1", "ak47", "awp", "mp5", "rpk", "spas12", "m3", "aug", "famas", "scar", "p90", "xm1014"];
        private static readonly string[] WildcardSecondaryPool = ["deagle", "usp45", "glock", "92fs"];
        private static readonly string[] WildcardMeleePool = ["dagger"];

        private readonly List<BotAgent> _agents = new List<BotAgent>();
        private readonly HashSet<string> _preloadWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _preloadWeaponSkins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _warnedInvalidWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ServerConfig _cfg;
        private readonly GameTables _tables;
        private readonly BspMapData _bsp;
        private readonly OfficialPhysicsWorld _officialPhysics;
        private readonly BspNavGraph _navGraph = new BspNavGraph();
        private readonly BotTacticalCoordinator _coordinator = new BotTacticalCoordinator();
        private readonly MapHints _mapHints;
        private readonly BotTemplateStore _templateStore;
        private readonly Random _rng;

        public BotDirector(ServerConfig cfg, GameTables tables, BspMapData bsp, OfficialPhysicsWorld officialPhysics)
        {
            _cfg = cfg;
            _tables = tables;
            _bsp = bsp;
            _officialPhysics = officialPhysics;
            _rng = new Random(cfg.Seed);
            _mapHints = MapHintsLoader.Load(bsp.MapId);
            _templateStore = BotTemplateStore.Load(cfg.ProjectRoot);
            var industrialSeeds = ServerConfig.IsPve(cfg.EffectiveRaceType)
                ? GameModes.Industrial01.GetLayout(cfg.EffectiveRaceType).Stages.SelectMany(s => s).SelectMany(w => w)
                    .Select(p => new Vector3f(p.X, p.Y, p.Z)).Distinct()
                : null;
            _navGraph.Build(bsp, officialPhysics, industrialSeeds, _mapHints);
            _coordinator.Initialize(bsp, officialPhysics, _navGraph, _mapHints, ServerConfig.IsFreeForAll(cfg.EffectiveRaceType));
        }

        public BspNavGraph NavGraph => _navGraph;
        public BotTacticalCoordinator Coordinator => _coordinator;

        public IReadOnlyList<BotAgent> Agents => _agents;

        public IReadOnlyCollection<string> CollectPreloadWeapons() => _preloadWeapons;
        public IReadOnlyCollection<string> CollectPreloadWeaponSkins() => _preloadWeaponSkins;

        public void BeginTick(List<PlayerBasicInfo> allEntities, int serverTimeMs)
        {
            _coordinator.BeginTick(allEntities, serverTimeMs);
        }

        public void RecordCombatHotspot(int serverTimeMs, float x, float y, float z, float weight = 1.0f)
        {
            _coordinator.RecordCombatEvent(serverTimeMs, x, y, z, weight);
        }

        public void SpawnAll()
        {
            _agents.Clear();
            _preloadWeapons.Clear();
            _preloadWeaponSkins.Clear();
            foreach (string w in DefaultBotPreloadWeapons)
            {
                if (_tables.HasWeaponDefinition(w)) _preloadWeapons.Add(w);
            }

            int raceType = _cfg.EffectiveRaceType;
            if (ServerConfig.IsPve(raceType) || _cfg.BotMode == "off") return;
            bool ffa = ServerConfig.IsFreeForAll(raceType);
            bool meleeOnly = _cfg.MeleeOnly;

            var humanBags = _cfg.GetHumanBags(0);
            var activeBag = humanBags[Math.Clamp(_cfg.GetHumanActiveBag(0) - 1, 0, Math.Max(0, humanBags.Count - 1))];
            string meleeWpn = string.IsNullOrWhiteSpace(activeBag.Melee) ? "dagger" : activeBag.Melee;
            if (meleeOnly && _tables.HasWeaponDefinition(meleeWpn))
            {
                _preloadWeapons.Add(meleeWpn);
            }
            if (raceType == 74 && _tables.HasWeaponDefinition("dagger"))
            {
                _preloadWeapons.Add("dagger");
            }

            int botIdx = 0;
            int team1RosterIndex = 0;
            int team2RosterIndex = 0;
            var placedSpawns = new List<(float X, float Y, float Z, int Team)>();
            var spawnRng = _cfg.Seed == 12345 ? Random.Shared : _rng;
            var nameCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            bool useTemplates = _templateStore.HasTemplates;
            List<BotTemplate> poolTeam1 = useTemplates ? _templateStore.GetEnabledTemplatesForTeam(1, isFreeForAll: false) : new();
            List<BotTemplate> poolTeam2 = useTemplates ? _templateStore.GetEnabledTemplatesForTeam(2, isFreeForAll: false) : new();
            List<BotTemplate> poolFfa = useTemplates ? _templateStore.GetEnabledTemplatesForTeam(1, isFreeForAll: true) : new();
            List<BotTemplate> remainingTeam1 = new(poolTeam1);
            List<BotTemplate> remainingTeam2 = new(poolTeam2);
            List<BotTemplate> remainingFfa = new(poolFfa);

            BotRosterPreset? activeRoster = null;
            if (useTemplates && string.Equals(_cfg.StudioRoster.SelectionMode, "roster_preset", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(_cfg.StudioRoster.ActiveRosterId))
                {
                    activeRoster = _templateStore.GetRoster(_cfg.StudioRoster.ActiveRosterId);
                    if (activeRoster == null)
                    {
                        Console.WriteLine($"[BotTemplates] WARNING: active_roster_id '{_cfg.StudioRoster.ActiveRosterId}' not found, falling back to weighted_random");
                    }
                }
                else
                {
                    Console.WriteLine("[BotTemplates] WARNING: selection_mode=roster_preset with empty active_roster_id, falling back to weighted_random");
                }
            }

            Queue<string>? presetQueue1 = activeRoster != null ? new Queue<string>(activeRoster.Team1TemplateIds) : null;
            Queue<string>? presetQueue2 = activeRoster != null ? new Queue<string>(activeRoster.Team2TemplateIds) : null;
            Queue<string>? presetQueueFfa = activeRoster != null ? new Queue<string>(activeRoster.FfaTemplateIds) : null;

            string DeduplicateName(string rawName)
            {
                string clean = string.IsNullOrWhiteSpace(rawName) ? "AI" : rawName.Trim();
                int next = nameCounts.TryGetValue(clean, out int c) ? c + 1 : 1;
                nameCounts[clean] = next;
                return next == 1 ? clean : $"{clean}#{next}";
            }

            void AddBot(int team, string fallbackLabel, int num)
            {
                int id = FirstBotId + botIdx++;
                var sp = _bsp.PickDispersedSpawn(team, ffa, placedSpawns, spawnRng);
                float x = sp.X;
                float y = sp.Y;
                float z = sp.Z;
                if (_officialPhysics.IsReady && _officialPhysics.SampleGround(x, y, z, out float gz))
                {
                    z = gz + 2f;
                }
                placedSpawns.Add((x, y, z, team));

                int botSeed = _cfg.Seed == 12345
                    ? unchecked(Environment.TickCount ^ (id * 265443576))
                    : unchecked(_cfg.Seed ^ (id * 265443576));
                var botRng = new Random(botSeed);

                int lineupTeam = team is 1 or 2 ? team : ((id & 1) == 0 ? 1 : 2);
                string preferredCareer = ffa
                    ? (botIdx % 2 == 0 ? _cfg.Career : _cfg.BotCareer)
                    : (team == _cfg.PlayerTeam ? _cfg.Career : _cfg.BotCareer);
                int rosterIndex = lineupTeam == 1 ? team1RosterIndex++ : team2RosterIndex++;

                BotTemplate? tpl = null;
                if (useTemplates)
                {
                    tpl = ffa
                        ? PickNextTemplate(presetQueueFfa, remainingFfa, poolFfa, botRng)
                        : (team == 1
                            ? PickNextTemplate(presetQueue1, remainingTeam1, poolTeam1, botRng)
                            : PickNextTemplate(presetQueue2, remainingTeam2, poolTeam2, botRng));
                }

                string label;
                string career;
                BotStyleProfile style;
                BotProfile? profileOverride = null;
                int armor = 100;
                bool hasDefuser = false;
                BotResolvedLoadout loadout;
                Func<BotAgent, Random, BotResolvedLoadout?>? rerollResolver = null;

                if (tpl != null)
                {
                    label = DeduplicateName(tpl.Name);
                    career = ResolveTemplateCareer(tpl, preferredCareer, lineupTeam, rosterIndex, botRng);
                    var fallbackStyle = BotStyleProfile.BuiltInRotation[(botIdx - 1) % BotStyleProfile.BuiltInRotation.Length];
                    style = _templateStore.GetStyle(tpl.StyleId, fallbackStyle);
                    profileOverride = BotProfile.ApplyOverride(BotProfile.For(_cfg.BotDifficulty), tpl.DifficultyOverride);
                    armor = tpl.Armor;
                    hasDefuser = tpl.HasDefuser;
                    loadout = ResolveTemplateLoadout(tpl, lineupTeam, meleeOnly, raceType, meleeWpn, botRng);
                    RegisterTemplatePreload(tpl, lineupTeam, meleeOnly, raceType, meleeWpn);
                    if (!meleeOnly && raceType != 74 && tpl.HasRerollVariance())
                    {
                        var capturedTpl = tpl;
                        int capturedTeam = lineupTeam;
                        rerollResolver = (_, r) => ResolveTemplateLoadout(capturedTpl, capturedTeam, meleeOnly: false, raceType, meleeWpn, r);
                    }
                }
                else
                {
                    label = fallbackLabel;
                    career = ResolveTeamRosterCareer(preferredCareer, lineupTeam, rosterIndex);
                    style = BotStyleProfile.BuiltInRotation[(botIdx - 1) % BotStyleProfile.BuiltInRotation.Length];
                    if (meleeOnly)
                    {
                        loadout = new BotResolvedLoadout(meleeWpn, "", null, "", meleeWpn, "");
                    }
                    else if (raceType == 74)
                    {
                        loadout = new BotResolvedLoadout("dagger", "", null, "", "dagger", "");
                    }
                    else
                    {
                        var (w, sec) = PickBotLoadout(style, botRng);
                        loadout = new BotResolvedLoadout(w, "", sec, "", "dagger", "");
                    }
                }

                var agent = new BotAgent(
                    id: id,
                    team: team,
                    name: label,
                    career: career,
                    weapon: loadout.Primary,
                    weaponSkin: loadout.PrimarySkin,
                    x: x,
                    y: y,
                    z: z,
                    yaw: sp.Yaw,
                    tables: _tables,
                    officialPhysics: _officialPhysics,
                    navGraph: _navGraph,
                    freeForAll: ffa,
                    isMeleeOnly: meleeOnly,
                    quality: _cfg.BotDifficulty == "hard" ? 3 : (_cfg.BotDifficulty == "easy" ? 0 : 1),
                    difficulty: _cfg.BotDifficulty,
                    botMode: _cfg.BotMode,
                    seed: _cfg.Seed,
                    style: style,
                    coordinator: _coordinator,
                    spawnResolver: PickRespawnForBot,
                    profileOverride: profileOverride,
                    armor: armor,
                    hasDefuser: hasDefuser,
                    template: tpl,
                    secondaryWeaponSkin: loadout.SecondarySkin,
                    meleeWeaponSkin: loadout.MeleeSkin,
                    loadoutRerollResolver: rerollResolver,
                    globalRerollOnRespawn: _cfg.StudioRoster.GlobalRerollOnRespawn,
                    globalRerollChance: _cfg.StudioRoster.GlobalRerollChance);
                agent.SecondaryWeapon = loadout.Secondary;
                agent.MeleeWeapon = loadout.Melee;

                _officialPhysics.RegisterEntity(id, team, career, true, x, y, z);
                _officialPhysics.SetSpawnGhost(id, 1200);
                _agents.Add(agent);
            }

            if (ffa)
            {
                int totalBots = Math.Max(0, _cfg.AllyBots + _cfg.EnemyBots);
                for (int i = 0; i < totalBots; i++)
                {
                    // 个人竞技给每个 Bot 分配唯一 Team ID >= 10，便于客户端差异化阵营判断
                    AddBot(10 + i, $"战友AI_{i + 1}", i + 1);
                }
            }
            else
            {
                for (int i = 0; i < _cfg.AllyBots; i++)
                {
                    AddBot(_cfg.PlayerTeam, $"友方AI_{i + 1}", i + 1);
                }
                int enemyTeam = _cfg.PlayerTeam == 1 ? 2 : 1;
                for (int i = 0; i < _cfg.EnemyBots; i++)
                {
                    AddBot(enemyTeam, $"敌方AI_{i + 1}", i);
                }
            }

            Console.WriteLine($"[SSJJ-Server][BOT-DIRECTOR] Spawned {_agents.Count} bots (ally={_cfg.AllyBots}, enemy={_cfg.EnemyBots}, raceType={raceType}, map={_cfg.MapId}, highGroundSpots={_coordinator.HighGroundSpotCount}, defensiveSpots={_coordinator.DefensiveSpotCount}, preloadWeapons={_preloadWeapons.Count}, preloadSkins={_preloadWeaponSkins.Count})");
            for (int i = 0; i < _agents.Count; i++)
            {
                var a = _agents[i];
                Console.WriteLine($"[Bot] Spawned P{a.Id} {a.Name} T{a.Team} tpl={a.Template?.Id ?? "builtin"} style={a.Style.Id} armor={a.Snap.Zhuangjia} defuser={a.HasDefuser} primary={a.Snap.CurrentWeaponName} secondary={a.SecondaryWeapon ?? "none"} melee={a.MeleeWeapon}");
            }
        }

        private BotTemplate? PickNextTemplate(Queue<string>? presetQueue, List<BotTemplate> remainingPool, IReadOnlyList<BotTemplate> fullPool, Random rng)
        {
            while (presetQueue != null && presetQueue.Count > 0)
            {
                string id = presetQueue.Dequeue();
                var tpl = _templateStore.GetTemplate(id);
                if (tpl is { Enabled: true })
                {
                    return tpl;
                }
                Console.WriteLine($"[BotTemplates] WARNING: roster entry '{id}' missing or disabled, falling back to pool");
            }

            if (fullPool.Count == 0) return null;
            if (remainingPool.Count == 0)
            {
                remainingPool.AddRange(fullPool);
            }

            float totalWeight = 0f;
            for (int i = 0; i < remainingPool.Count; i++)
            {
                totalWeight += Math.Max(0.01f, remainingPool[i].Weight);
            }

            double roll = rng.NextDouble() * totalWeight;
            int chosen = remainingPool.Count - 1;
            float acc = 0f;
            for (int i = 0; i < remainingPool.Count; i++)
            {
                acc += Math.Max(0.01f, remainingPool[i].Weight);
                if (roll <= acc)
                {
                    chosen = i;
                    break;
                }
            }

            var picked = remainingPool[chosen];
            remainingPool.RemoveAt(chosen);
            return picked;
        }

        private string ResolveTemplateCareer(BotTemplate tpl, string preferredCareer, int lineupTeam, int rosterIndex, Random rng)
        {
            var factionList = lineupTeam == 1 ? tpl.CareersTeam1 : tpl.CareersTeam2;
            if (factionList.Count > 0)
            {
                int start = rng.Next(factionList.Count);
                for (int i = 0; i < factionList.Count; i++)
                {
                    string raw = factionList[(start + i) % factionList.Count];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    return ResolveSafeBotCareer(raw, lineupTeam);
                }
            }
            if (tpl.Careers.Count > 0)
            {
                int start = rng.Next(tpl.Careers.Count);
                for (int i = 0; i < tpl.Careers.Count; i++)
                {
                    string raw = tpl.Careers[(start + i) % tpl.Careers.Count];
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    return ResolveSafeBotCareer(raw, lineupTeam);
                }
            }
            return ResolveTeamRosterCareer(preferredCareer, lineupTeam, rosterIndex);
        }

        private BotResolvedLoadout ResolveTemplateLoadout(
            BotTemplate tpl,
            int lineupTeam,
            bool meleeOnly,
            int raceType,
            string modeMeleeWeapon,
            Random rng)
        {
            if (meleeOnly)
            {
                var (m, mSkin) = PickTemplateWeaponChoice(tpl.Loadouts.SelectMany(l => l.Melee).ToList(), WildcardMeleePool, lineupTeam, modeMeleeWeapon, rng);
                return new BotResolvedLoadout(m, mSkin, null, "", m, mSkin);
            }
            if (raceType == 74)
            {
                return new BotResolvedLoadout("dagger", "", null, "", "dagger", "");
            }

            BotLoadout? chosenLoadout = PickWeightedLoadout(tpl.Loadouts, rng);
            if (chosenLoadout == null)
            {
                var style = _templateStore.GetStyle(tpl.StyleId);
                var (fp, fsec) = PickBotLoadout(style, rng);
                return new BotResolvedLoadout(fp, "", fsec, "", "dagger", "");
            }

            var (melee, meleeSkin) = PickTemplateWeaponChoice(chosenLoadout.Melee, WildcardMeleePool, lineupTeam, "dagger", rng);
            var (sec, secSkin) = chosenLoadout.Secondary.Count > 0
                ? PickTemplateWeaponChoice(chosenLoadout.Secondary, WildcardSecondaryPool, lineupTeam, "deagle", rng)
                : ((string?)null, "");

            string primary;
            string primarySkin;
            if (chosenLoadout.Primary.Count > 0)
            {
                (primary, primarySkin) = PickTemplateWeaponChoice(chosenLoadout.Primary, WildcardPrimaryPool, lineupTeam, "m4a1", rng);
            }
            else if (!string.IsNullOrWhiteSpace(sec))
            {
                primary = sec;
                primarySkin = secSkin;
                sec = null;
                secSkin = "";
            }
            else
            {
                primary = melee;
                primarySkin = meleeSkin;
            }

            var pDef = _tables.GetWeapon(primary);
            if (pDef.WeaponType == 0)
            {
                sec = null;
                secSkin = "";
            }

            return new BotResolvedLoadout(primary, primarySkin, sec, secSkin, melee, meleeSkin);
        }

        private static BotLoadout? PickWeightedLoadout(IReadOnlyList<BotLoadout> loadouts, Random rng)
        {
            if (loadouts.Count == 0) return null;
            if (loadouts.Count == 1) return loadouts[0];
            float total = 0f;
            for (int i = 0; i < loadouts.Count; i++) total += Math.Max(0.01f, loadouts[i].Weight);
            double roll = rng.NextDouble() * total;
            float acc = 0f;
            for (int i = 0; i < loadouts.Count; i++)
            {
                acc += Math.Max(0.01f, loadouts[i].Weight);
                if (roll <= acc) return loadouts[i];
            }
            return loadouts[^1];
        }

        private (string Weapon, string Skin) PickTemplateWeaponChoice(
            IReadOnlyList<WeaponChoice> choices,
            string[] wildcardPool,
            int lineupTeam,
            string fallbackWeapon,
            Random rng)
        {
            if (choices.Count == 0)
            {
                string fb = _tables.HasWeaponDefinition(fallbackWeapon) ? fallbackWeapon : "m4a1";
                return (fb, "");
            }

            var choice = choices[rng.Next(choices.Count)];
            string rawWeapon = choice.Weapon?.Trim() ?? "";
            if (rawWeapon == "*")
            {
                var valid = wildcardPool.Where(_tables.HasWeaponDefinition).ToArray();
                if (valid.Length > 0)
                {
                    return (valid[rng.Next(valid.Length)], "");
                }
                string fb = _tables.HasWeaponDefinition(fallbackWeapon) ? fallbackWeapon : "m4a1";
                return (fb, "");
            }

            string resolved = _tables.ResolveWeaponName(rawWeapon, lineupTeam);
            if (string.IsNullOrWhiteSpace(resolved) || !_tables.HasWeaponDefinition(resolved))
            {
                if (_warnedInvalidWeapons.Add(rawWeapon))
                {
                    Console.WriteLine($"[BotTemplates] WARNING: unknown weapon '{rawWeapon}' in template, falling back to '{fallbackWeapon}'");
                }
                string fb = _tables.HasWeaponDefinition(fallbackWeapon) ? fallbackWeapon : "m4a1";
                return (fb, "");
            }

            string skin = "";
            if (!string.IsNullOrWhiteSpace(choice.Skin))
            {
                string rawSkin = choice.Skin.Trim();
                if (_tables.GetSkin(rawSkin) != null)
                {
                    skin = rawSkin;
                }
                else if (_warnedInvalidWeapons.Add($"skin:{rawSkin}"))
                {
                    Console.WriteLine($"[BotTemplates] WARNING: unknown weapon skin '{rawSkin}', stripping skin");
                }
            }
            return (resolved, skin);
        }

        private void RegisterTemplatePreload(BotTemplate tpl, int lineupTeam, bool meleeOnly, int raceType, string modeMeleeWeapon)
        {
            if (raceType == 74)
            {
                if (_tables.HasWeaponDefinition("dagger")) _preloadWeapons.Add("dagger");
                return;
            }
            if (meleeOnly && _tables.HasWeaponDefinition(modeMeleeWeapon))
            {
                _preloadWeapons.Add(modeMeleeWeapon);
            }

            foreach (var lo in tpl.Loadouts)
            {
                if (!meleeOnly)
                {
                    AddPreloadSlotChoices(lo.Primary, WildcardPrimaryPool, lineupTeam);
                    AddPreloadSlotChoices(lo.Secondary, WildcardSecondaryPool, lineupTeam);
                }
                AddPreloadSlotChoices(lo.Melee, WildcardMeleePool, lineupTeam);
            }
        }

        private void AddPreloadSlotChoices(IReadOnlyList<WeaponChoice> choices, string[] wildcardPool, int lineupTeam)
        {
            foreach (var ch in choices)
            {
                string raw = ch.Weapon?.Trim() ?? "";
                if (string.IsNullOrEmpty(raw)) continue;
                if (raw == "*")
                {
                    foreach (string w in wildcardPool)
                    {
                        if (_tables.HasWeaponDefinition(w)) _preloadWeapons.Add(w);
                    }
                    continue;
                }

                string resolved = _tables.ResolveWeaponName(raw, lineupTeam);
                if (!string.IsNullOrWhiteSpace(resolved) && _tables.HasWeaponDefinition(resolved))
                {
                    _preloadWeapons.Add(resolved);
                    if (!string.IsNullOrWhiteSpace(ch.Skin) && _tables.GetSkin(ch.Skin.Trim()) != null)
                    {
                        _preloadWeaponSkins.Add(ch.Skin.Trim());
                    }
                }
            }
        }

        private (string Primary, string? Secondary) PickBotLoadout(BotStyleProfile style, Random rng)
        {
            string[] pool = style.Id switch
            {
                "camper" => CamperPrimaryPool,
                "rusher" => RusherPrimaryPool,
                "spawn_camper" => SpawnCamperPrimaryPool,
                _ => BalancedPrimaryPool
            };

            string primary = pool[rng.Next(pool.Length)];
            if (!_tables.HasWeaponDefinition(primary))
            {
                primary = "m4a1";
            }

            var pDef = _tables.GetWeapon(primary);
            if (pDef.WeaponType == 0)
            {
                return (primary, null);
            }

            string secondary = SecondaryPistolPool[rng.Next(SecondaryPistolPool.Length)];
            if (!_tables.HasWeaponDefinition(secondary))
            {
                secondary = _tables.HasWeaponDefinition("deagle") ? "deagle" : "glock";
            }
            return (primary, _tables.HasWeaponDefinition(secondary) ? secondary : null);
        }

        public void Tick(float dt, List<PlayerBasicInfo> allEntities, bool allowRespawn, float[]? objectivePoint = null, int serverTimeMs = 0, bool isBiohazardMode = false)
        {
            _coordinator.BeginTick(allEntities, serverTimeMs);
            for (int i = 0; i < _agents.Count; i++)
            {
                _agents[i].Tick(dt, allEntities, allowRespawn, objectivePoint, serverTimeMs, isBiohazardMode);
            }
        }

        public BspSpawnPoint PickRespawnForBot(int botId, int team, List<PlayerBasicInfo> allEntities)
        {
            var occupied = new List<(float X, float Y, float Z, int Team)>(allEntities.Count);
            for (int i = 0; i < allEntities.Count; i++)
            {
                var p = allEntities[i];
                if (p.IsDead || p.Id == botId) continue;
                occupied.Add((p.PosX, p.PosY, p.PosZ, p.Team));
            }
            return _bsp.PickDispersedSpawn(team, ServerConfig.IsFreeForAll(_cfg.EffectiveRaceType), occupied, Random.Shared);
        }

        public void RespawnAll()
        {
            int raceType = _cfg.EffectiveRaceType;
            bool ffa = ServerConfig.IsFreeForAll(raceType);
            var placed = new List<(float X, float Y, float Z, int Team)>(_agents.Count);
            var spawnRng = _cfg.Seed == 12345 ? Random.Shared : _rng;
            for (int i = 0; i < _agents.Count; i++)
            {
                var a = _agents[i];
                var sp = _bsp.PickDispersedSpawn(a.Team, ffa, placed, spawnRng);
                float x = sp.X;
                float y = sp.Y;
                float z = sp.Z;
                if (_officialPhysics.IsReady && _officialPhysics.SampleGround(x, y, z, out float gz))
                {
                    z = gz + 2f;
                }
                placed.Add((x, y, z, a.Team));
                a.Respawn(x, y, z, sp.Yaw);
            }
        }

        private int _nextIndustrialId = FirstBotId;

        internal BotAgent SpawnIndustrial(GameModes.Industrial01.Spawn spawn, Vector3f point)
        {
            int id = _nextIndustrialId++;
            var agent = new BotAgent(id, 2, spawn.Name, spawn.Career, "botweapon", "",
                point.X, point.Y, point.Z, spawn.Yaw, _tables, _officialPhysics, _navGraph,
                freeForAll: false, isMeleeOnly: true,
                difficulty: _cfg.BotDifficulty, botMode: _cfg.BotMode, seed: _cfg.Seed,
                encounterBehavior: true);
            agent.Snap.Hp = agent.Snap.MaxHp = spawn.Hp;
            agent.Snap.Zhuangjia = 0;
            agent.Snap.ExtraLife = spawn.ExtraLife;
            _officialPhysics.RegisterEntity(id, 2, spawn.Career, true, point.X, point.Y, point.Z);
            _agents.Add(agent);
            return agent;
        }

        internal void RetireIndustrial(BotAgent agent)
        {
            _officialPhysics.UnregisterEntity(agent.Id);
            _agents.Remove(agent);
        }

        private static string ResolveSafeBotCareer(string? career, int team)
        {
            if (string.IsNullOrWhiteSpace(career)) return team == 1 ? "police" : "pandora_t";
            string trimmed = career.Trim();
            // ct_knight1_2 is a melee transformation form without third-person gun anims; map to base ct_knight1 (uses fixed playeranim/woman).
            if (trimmed.Equals("ct_knight1_2", StringComparison.OrdinalIgnoreCase))
            {
                return "ct_knight1";
            }
            // Bare "pandora" / "woman" have no standalone player/ bundle; map to real team/female bundles (fixed playeranim/woman in gateway).
            if (trimmed.Equals("pandora", StringComparison.OrdinalIgnoreCase))
            {
                return team == 1 ? "pandora_t" : "pandora_ct";
            }
            if (trimmed.Equals("woman", StringComparison.OrdinalIgnoreCase))
            {
                return "feihuwoman";
            }
            return trimmed;
        }

        private string ResolveTeamRosterCareer(string? preferredCareer, int lineupTeam, int rosterIndex)
        {
            IReadOnlyList<string> roster = _tables.GetBotTeamCareerRoster(lineupTeam);
            if (roster.Count == 0)
            {
                return ResolveSafeBotCareer(preferredCareer, lineupTeam);
            }
            string safe = ResolveSafeBotCareer(preferredCareer, lineupTeam);
            int startIdx = -1;
            if (_tables.IsFemaleCareer(safe))
            {
                for (int i = 0; i < roster.Count; i++)
                {
                    if (string.Equals(roster[i], safe, StringComparison.OrdinalIgnoreCase))
                    {
                        startIdx = i;
                        break;
                    }
                }
            }
            if (startIdx < 0) startIdx = 0;
            for (int j = 0; j < roster.Count; j++)
            {
                string candidate = roster[(startIdx + Math.Max(0, rosterIndex) + j) % roster.Count];
                if (_tables.IsFemaleCareer(candidate))
                {
                    return candidate;
                }
            }
            return lineupTeam != 1 ? "pandora_ct" : "pandora_t";
        }

        public BotAgent? FindBot(int id)
        {
            for (int i = 0; i < _agents.Count; i++)
            {
                if (_agents[i].Id == id) return _agents[i];
            }
            return null;
        }

        public void NotifyBotDamaged(int serverTimeMs, int victimId, PlayerBasicInfo? attacker)
        {
            if (attacker == null) return;
            var bot = FindBot(victimId);
            if (bot == null) return;
            _coordinator.RecordCombatEvent(serverTimeMs, bot.Snap.PosX, bot.Snap.PosY, bot.Snap.PosZ, 0.6f);
            bot.NotifyDamaged(bot.Snap.ClientTime > 0 ? bot.Snap.ClientTime : serverTimeMs, attacker);
        }
    }
}

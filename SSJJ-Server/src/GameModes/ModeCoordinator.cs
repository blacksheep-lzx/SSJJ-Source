using System;
using System.Collections.Generic;
using NetData;
using SSJJ.Server.Bots;
using SSJJ.Server.Config;
using SSJJ.Server.Network;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;
using SSJJUserCmd;

namespace SSJJ.Server.GameModes
{
    public enum ExplodeRoundPhase
    {
        Playing,
        RoundEndFreeze
    }

    /// <summary>
    /// 全模式玩法协调器：
    /// 统一接管 团队(2003/3)、刀战(15/2041)、爆破(2)、个人/死斗(5/12)、武器大师(64)、飞刀(74)、大头(2019)
    /// </summary>
    public sealed class ModeCoordinator
    {
        private static readonly string[] WeaponMasterLadder =
        {
            "m4a1", "ak47", "scar", "mp5", "p90", "xm1014", "awp", "deagle", "usp", "dagger"
        };

        private readonly ServerConfig _cfg;
        private readonly GameTables _tables;
        private readonly BspMapData _bsp;
        private readonly OfficialPhysicsWorld _officialPhysics;

        public int RaceType { get; }
        public BiohazardRound? Biohazard { get; }
        internal KingOfGunMatch? KingOfGun { get; }
        internal BladeRound? Blade { get; }
        public bool IsExplode => RaceType == 2;
        public bool IsFreeForAll => ServerConfig.IsFreeForAll(RaceType);
        public bool IsMeleeOnly => _cfg.MeleeOnly;
        public bool IsWeaponMaster => RaceType == 64;
        public bool IsFlyKnife => RaceType == 74;
        public bool IsBigHead => RaceType == 2019;
        public bool IsPve => ServerConfig.IsPve(RaceType);
        public bool AllowRespawn => !IsExplode && !IsPve && Biohazard == null && Blade == null;

        internal Industrial01? Industrial { get; }
        public int PveWinStage => IsPve ? Industrial01.GetLayout(RaceType).Stages.Length : 0;
        public int PveStage => Industrial?.Stage ?? 1;
        public int PveStageRemaining => Industrial?.Alive ?? 0;
        public int PveTaskNow => Industrial?.Task ?? 0;
        private BotDirector? _bots;

        public int Team1Score { get; set; }
        public int Team2Score { get; set; }
        public int Team1Kills { get; set; }
        public int Team2Kills { get; set; }
        public int WinScore { get; }
        private bool _matchOver;
        public bool MatchOver { get => _matchOver || Industrial?.Finished == true; private set => _matchOver = value; }
        public bool IsWarmup { get; private set; }
        internal bool CanUseWeaponSkills => !IsWarmup && !MatchOver
            && (!IsExplode || _explodePhase == ExplodeRoundPhase.Playing)
            && Blade?.InIntermission != true && Biohazard?.InIntermission != true;
        public float MatchRemainingSec => Math.Max(0f, TcpBattleGateway.GetSectionTimeMs(RaceType) / 1000f - _matchElapsedSec);
        public bool HasSpawnProtection => AllowRespawn && !IsExplode && !IsPve && Biohazard == null;

        private float _matchElapsedSec = 0f;
        public event Action? OnRoundEnded;
        public event Action? OnExplodeRoundStarted;
        public event Action<PlayerBasicInfo, BspSpawnPoint, float>? OnExplodeHumanSpawned;

        internal static LastMvpData BuildRoundMvp(IReadOnlyList<PlayerBasicInfo> players,
            IReadOnlyDictionary<int, int> damage, IReadOnlyDictionary<int, int> kills, IReadOnlyDictionary<int, int> revives)
        {
            (string Name, int Amount) Top(IReadOnlyDictionary<int, int> counts)
            {
                var player = players.Where(p => counts.GetValueOrDefault(p.Id) > 0)
                    .OrderByDescending(p => counts[p.Id]).ThenBy(p => p.Id).FirstOrDefault();
                return player == null ? ("", 0) : (player.PlayerName, counts[player.Id]);
            }
            var topDamage = Top(damage);
            var topKills = Top(kills);
            var topRevives = Top(revives);
            return new LastMvpData
            {
                DamagePlayerName = topDamage.Name, DamageData = topDamage.Amount,
                KillPlayerName = topKills.Name, KillData = topKills.Amount,
                RelivePlayerName = topRevives.Name, ReliveData = topRevives.Amount
            };
        }

        internal bool TryBroadcastModeResult(TcpBattleGateway tcp, out bool sentWin)
        {
            sentWin = false;
            if (!MatchOver) return false;
            if (KingOfGun?.WinnerName is { } gunKing)
            {
                tcp.BroadcastMissionResult(true, gunKing);
                return true;
            }
            if (Blade == null && !IsPve && !_cfg.IsKnifeSubMode && !_cfg.CapturedExplode) return false;
            if (IsPve)
            {
                tcp.BroadcastPveScore(0f, PveWinStage, PveStage);
                tcp.BroadcastMissionResult(true, "");
            }
            tcp.BroadcastWin();
            sentWin = true;
            return true;
        }

        public int RemainingSectionTimeMs
        {
            get
            {
                if (IsWarmup || _cfg.IsKnifeSubMode) return 0;
                if (Blade != null) return Blade.RemainingMs;
                int total = IsExplode ? ExplodeRules.RoundMs : (_cfg.Biohazard?.RoundMs ?? TcpBattleGateway.GetSectionTimeMs(RaceType));
                float elapsed = IsExplode ? _roundElapsedSec : _matchElapsedSec;
                return Math.Max(1000, total - (int)(elapsed * 1000f));
            }
        }

        // 爆破模式 C4 与回合状态
        public bool C4Planted { get; private set; }
        public bool C4Dropped { get; private set; }
        public float C4X { get; private set; }
        public float C4Y { get; private set; }
        public float C4Z { get; private set; }
        public float C4ElapsedSec { get; private set; }
        public const float C4DetonateSec = 40.0f;
        private ExplodeMatchConfig ExplodeRules => _cfg.Explode ?? throw new InvalidOperationException("Missing explode rules");

        private ExplodeRoundPhase _explodePhase = ExplodeRoundPhase.Playing;
        private float _roundEndTimer;
        private float _roundElapsedSec;
        private float _plantProgressSec;
        private float _defuseProgressSec;
        private float _botPlantProgressSec;
        private float _botDefuseProgressSec;
        private float _c4BroadcastAcc;
        private float _c4DropCooldownSec;
        private int _c4DropperId;
        private int _plantActorId;
        private int _defuseActorId;
        private int _botPlantActorId;
        private int _botDefuseActorId;
        private string _plantActorName = "";
        private string _defuseActorName = "";
        private int _c4PlanterId;
        private bool _plantProgressActive;
        private bool _defuseProgressActive;
        private bool _botPlantProgressActive;
        private bool _botDefuseProgressActive;
        private readonly List<SceneWeaponDrop> _sceneDrops = new List<SceneWeaponDrop>();
        private readonly int _c4DropEntityId = 49999;

        // 武器大师 & 大头进度追踪
        private readonly Dictionary<int, int> _weaponTier = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _bigHeadXp = new Dictionary<int, int>();

        public ModeCoordinator(ServerConfig cfg, GameTables tables, BspMapData bsp, OfficialPhysicsWorld officialPhysics)
        {
            _cfg = cfg;
            _tables = tables;
            _bsp = bsp;
            _officialPhysics = officialPhysics;
            RaceType = cfg.EffectiveRaceType;
            if (IsPve) Industrial = new Industrial01(cfg, officialPhysics);
            if (RaceType == 9) KingOfGun = new KingOfGunMatch(tables, cfg.KingOfGunKillsPerStage);
            if (RaceType == 15) Blade = new BladeRound(bsp, cfg.BladeReviveMs);
            if (ServerConfig.IsBiohazard(RaceType))
            {
                Biohazard = new BiohazardRound(cfg.Biohazard!, cfg.Seed, capturedRules: cfg.MapId == 129);
            }
            WinScore = IsPve ? (RaceType == 1001 ? 1 : Industrial01.GetLayout(RaceType).Stages.Length) : cfg.WinScoreOverride > 0 ? cfg.WinScoreOverride : ((IsExplode ? cfg.Explode?.WinScore : cfg.ModeRules?.WinScore) ?? TcpBattleGateway.GetWinScore(RaceType, cfg.MapId));
        }

        public IReadOnlyList<SceneWeaponDrop> GetSceneDrops() => _sceneDrops;
        public IReadOnlyList<PveTowerEntityData> GetPveTowers() => Industrial?.Towers ?? Array.Empty<PveTowerEntityData>();

        public List<int> DrainDeletedEntityIds()
        {
            var result = new List<int>();
            Industrial?.DrainDeleted(result);
            return result;
        }

        public void InitializeMatch(PlayerBasicInfo localPlayer, BotDirector bots)
            => InitializeMatch(new[] { localPlayer }, bots);

        public void InitializeMatch(IReadOnlyList<PlayerBasicInfo> humanPlayers, BotDirector bots)
        {
            _bots = bots;
            for (int i = 0; i < humanPlayers.Count; i++)
            {
                var h = humanPlayers[i];
                _weaponTier[h.Id] = 0;
                _bigHeadXp[h.Id] = 0;
            }
            foreach (var b in bots.Agents)
            {
                _weaponTier[b.Id] = 0;
                _bigHeadXp[b.Id] = 0;
            }

            if (IsPve)
            {
                IsWarmup = false;
                for (int i = 0; i < humanPlayers.Count; i++)
                {
                    humanPlayers[i].Hp = 1000;
                    humanPlayers[i].MaxHp = 1000;
                }
                Industrial!.Initialize(bots);
                return;
            }

            var initialEntities = new List<PlayerBasicInfo>(humanPlayers.Count + bots.Agents.Count);
            initialEntities.AddRange(humanPlayers);
            foreach (var b in bots.Agents) initialEntities.Add(b.Snap);
            IsWarmup = !_cfg.Headless && !_cfg.JumpPractice && !HasOpponentsPresent(initialEntities);
            _matchElapsedSec = 0f;
            KingOfGun?.Reset(initialEntities);

            if (IsExplode)
            {
                SetupExplodeRound(humanPlayers, bots, broadcast: false, tcp: null);
            }
            else if (IsWeaponMaster)
            {
                for (int i = 0; i < humanPlayers.Count; i++) EquipWeaponForEntity(humanPlayers[i], WeaponMasterLadder[0]);
                foreach (var b in bots.Agents) EquipWeaponForEntity(b.Snap, WeaponMasterLadder[0]);
            }
            else if (IsFlyKnife)
            {
                for (int i = 0; i < humanPlayers.Count; i++) EquipHumanFlyKnife(humanPlayers[i]);
                var bag = _cfg.Bags[Math.Clamp(_cfg.ActiveBag - 1, 0, _cfg.Bags.Count - 1)];
                string knife = string.IsNullOrWhiteSpace(bag.Melee) ? "dagger" : bag.Melee;
                foreach (var b in bots.Agents) EquipWeaponForEntity(b.Snap, knife);
            }
        }

        public void InitializeJoiningHuman(PlayerBasicInfo joiningPlayer, IReadOnlyList<PlayerBasicInfo>? existingHumans = null)
        {
            existingHumans ??= Array.Empty<PlayerBasicInfo>();
            _weaponTier[joiningPlayer.Id] = 0;
            _bigHeadXp[joiningPlayer.Id] = 0;
            KingOfGun?.Equip(joiningPlayer, playRaise: false);

            if (IsPve)
            {
                joiningPlayer.Hp = 1000;
                joiningPlayer.MaxHp = 1000;
                return;
            }

            if (IsExplode)
            {
                if (_explodePhase == ExplodeRoundPhase.Playing && joiningPlayer.Team == 1 && !C4Planted && !C4Dropped)
                {
                    bool humanHasC4 = false;
                    for (int i = 0; i < existingHumans.Count; i++)
                    {
                        if (existingHumans[i].Id != joiningPlayer.Id && existingHumans[i].HasC4)
                        {
                            humanHasC4 = true;
                            break;
                        }
                    }

                    bool botPlanting = false;
                    if (_bots != null)
                    {
                        foreach (var b in _bots.Agents)
                        {
                            if (!b.Snap.IsDead && b.Snap.HasC4 && IsInsideAnyBombSite(b.Snap.PosX, b.Snap.PosY, b.Snap.PosZ, out _))
                            {
                                botPlanting = true;
                                break;
                            }
                        }
                    }

                    if (!humanHasC4 && !botPlanting)
                    {
                        if (_bots != null)
                        {
                            foreach (var b in _bots.Agents) b.Snap.HasC4 = false;
                        }
                        joiningPlayer.HasC4 = true;
                    }
                }
                return;
            }

            if (IsWeaponMaster)
            {
                EquipWeaponForEntity(joiningPlayer, WeaponMasterLadder[0]);
            }
            else if (IsFlyKnife)
            {
                EquipHumanFlyKnife(joiningPlayer);
            }
        }

        public void OnHumanRemoved(PlayerBasicInfo player, TcpBattleGateway tcp)
        {
            KingOfGun?.Remove(player.Id);
            Blade?.Remove(player, tcp);
            if (_plantActorId == player.Id) CancelPlantProgress(tcp);
            if (_defuseActorId == player.Id) CancelDefuseProgress(tcp);
            if (IsExplode && player.HasC4 && !C4Planted)
            {
                DropC4At(player.PosX, player.PosY, player.PosZ, player, tcp);
            }
        }

        public bool IsPlayerDefusingC4(PlayerBasicInfo p, DecodedUserCmd cmd)
        {
            if (!IsExplode || !C4Planted || p.Team != 2 || p.IsDead) return false;
            if ((cmd.Buttons & ButtonConstant.Demolition) == 0) return false;
            return Dist2D(p.PosX, p.PosY, C4X, C4Y) <= 160f && Math.Abs(p.PosZ - C4Z) <= 140f;
        }

        public void HandlePlayerExplodeCommand(PlayerBasicInfo p, DecodedUserCmd cmd, int prevButtons, float dt, TcpBattleGateway tcp)
        {
            if (!IsExplode || _explodePhase != ExplodeRoundPhase.Playing) return;
            if (p.IsDead)
            {
                if (_plantActorId == p.Id) CancelPlantProgress(tcp);
                if (_defuseActorId == p.Id) CancelDefuseProgress(tcp);
                return;
            }

            bool dropPressed = (cmd.Buttons & ButtonConstant.ThrowWeapon) != 0 && (prevButtons & ButtonConstant.ThrowWeapon) == 0;
            if (dropPressed && p.HasC4 && !C4Planted)
            {
                if (_plantActorId == p.Id) CancelPlantProgress(tcp);
                DropC4At(p.PosX, p.PosY, p.PosZ, p, tcp);
                return;
            }

            // Team 1 持包者按左键下包
            bool canPlant = p.Team == 1 && p.HasC4 && !C4Planted && p.CurrentWeapon == 5 &&
                (cmd.Buttons & ButtonConstant.Attack) != 0 &&
                IsInsideAnyBombSite(p.PosX, p.PosY, p.PosZ, out _);
            if (canPlant && (_plantActorId == 0 || _plantActorId == p.Id))
            {
                if (!_plantProgressActive || _plantActorId != p.Id)
                {
                    if (_botPlantActorId != 0) CancelBotPlantProgress(tcp, restoreWeapon: true);
                    _plantProgressActive = true;
                    _plantActorId = p.Id;
                    _plantActorName = p.PlayerName;
                    // The captured C4 weapon plays TORSO_ATTACK (15) for 3999 ms,
                    // then the normal c4 TORSO_PULL_CHARGER (18) clip before idle.
                    CombatAnimation.StartAttack(p, _tables, _tables.GetWeapon("c4"), secondary: false);
                    tcp.BroadcastC4Progress(ProgressType.ACTIVE, ExplodeRules.PlantMs);
                }
                _plantProgressSec += dt;
                if (_plantProgressSec * 1000f >= ExplodeRules.PlantMs)
                {
                    PlantC4At(p, tcp);
                }
                return;
            }
            if (_plantActorId == p.Id)
            {
                CancelPlantProgress(tcp);
            }

            // Team 2 靠近已安放 C4 按 E 拆包
            bool canDefuse = p.Team == 2 && C4Planted && (cmd.Buttons & ButtonConstant.Demolition) != 0 &&
                Dist2D(p.PosX, p.PosY, C4X, C4Y) <= 160f && Math.Abs(p.PosZ - C4Z) <= 140f;
            if (canDefuse && (_defuseActorId == 0 || _defuseActorId == p.Id))
            {
                if (!_defuseProgressActive || _defuseActorId != p.Id)
                {
                    if (_botDefuseActorId != 0) CancelBotDefuseProgress(tcp);
                    _defuseProgressActive = true;
                    _defuseActorId = p.Id;
                    _defuseActorName = p.PlayerName;
                    // The client source maps DEMOLITION to the C4 progress UI only;
                    // there is no dedicated defuse pose handler. Keep the equipped pose.
                    tcp.BroadcastC4Progress(ProgressType.DEMOLITION, ExplodeRules.DefuseMs);
                }
                _defuseProgressSec += dt;
                if (_defuseProgressSec * 1000f >= ExplodeRules.DefuseMs)
                {
                    DefuseC4(p, tcp);
                }
            }
            else if (_defuseActorId == p.Id)
            {
                CancelDefuseProgress(tcp);
            }
        }

        private void CancelPlantProgress(TcpBattleGateway? tcp)
        {
            _plantActorId = 0;
            _plantProgressSec = 0f;
            if (_plantProgressActive)
            {
                _plantProgressActive = false;
                tcp?.BroadcastC4Progress(ProgressType.ACTIVE, 0);
                _plantActorName = "";
            }
        }

        private void CancelDefuseProgress(TcpBattleGateway? tcp)
        {
            _defuseActorId = 0;
            _defuseProgressSec = 0f;
            if (_defuseProgressActive)
            {
                _defuseProgressActive = false;
                tcp?.BroadcastC4Progress(ProgressType.DEMOLITION, 0);
                _defuseActorName = "";
            }
        }

        private void CancelBotPlantProgress(TcpBattleGateway? tcp, bool restoreWeapon)
        {
            int actorId = _botPlantActorId;
            _botPlantActorId = 0;
            _botPlantProgressSec = 0f;
            if (_botPlantProgressActive)
            {
                _botPlantProgressActive = false;
                tcp?.BroadcastC4Progress(ProgressType.ACTIVE, 0);
            }
            if (restoreWeapon && actorId != 0 && _bots?.FindBot(actorId) is { } bot)
                bot.RestoreAfterC4(playRaise: true);
        }

        private void CancelBotDefuseProgress(TcpBattleGateway? tcp)
        {
            _botDefuseActorId = 0;
            _botDefuseProgressSec = 0f;
            if (_botDefuseProgressActive)
            {
                _botDefuseProgressActive = false;
                tcp?.BroadcastC4Progress(ProgressType.DEMOLITION, 0);
            }
        }

        private void CancelActiveProgress(TcpBattleGateway? tcp)
        {
            CancelPlantProgress(tcp);
            CancelDefuseProgress(tcp);
            CancelBotPlantProgress(tcp, restoreWeapon: true);
            CancelBotDefuseProgress(tcp);
        }

        public bool TryFlyKnifeAttack(PlayerBasicInfo shooter, bool attack1, bool attack2, IReadOnlyList<PlayerBasicInfo> targets,
            float damageMultiplier = 1f)
        {
            if (!IsFlyKnife || (!attack1 && !attack2) || shooter.IsDead) return false;
            // 飞刀模式允许远程投掷飞刀命中（射线 2600cm + BSP 遮挡检验）
            float muzzleX = shooter.PosX;
            float muzzleY = shooter.PosY;
            float muzzleZ = shooter.PosZ + (shooter.ViewHeight - 4f);
            float yawRad = shooter.ViewYaw * (float)Math.PI / 180f;
            float pitchRad = shooter.ViewPitch * (float)Math.PI / 180f;
            float cosP = (float)Math.Cos(pitchRad);
            float fwdX = (float)Math.Cos(yawRad) * cosP;
            float fwdY = (float)Math.Sin(yawRad) * cosP;
            float fwdZ = (float)Math.Sin(pitchRad);

            PlayerBasicInfo? best = null;
            float bestProj = 2600f;
            int bestPart = 2;
            for (int i = 0; i < targets.Count; i++)
            {
                var t = targets[i];
                if (t.Id == shooter.Id || t.IsDead) continue;
                float tx = t.PosX - muzzleX, ty = t.PosY - muzzleY, tz = (t.PosZ + 100f) - muzzleZ;
                float proj = tx * fwdX + ty * fwdY + tz * fwdZ;
                if (proj <= 0f || proj >= bestProj) continue;
                float px = muzzleX + fwdX * proj, py = muzzleY + fwdY * proj, pz = muzzleZ + fwdZ * proj;
                if (Dist2D(px, py, t.PosX, t.PosY) <= 34f && pz >= t.PosZ && pz <= t.PosZ + 178f)
                {
                    if (_officialPhysics.IsReady && !_officialPhysics.TraceRayClear(muzzleX, muzzleY, muzzleZ, px, py, pz, out _)) continue;
                    bestProj = proj;
                    best = t;
                    bestPart = pz >= t.PosZ + 135f ? 1 : 2;
                }
            }
            if (best != null)
            {
                G_Combat.ApplyDamage(best, shooter, (int)MathF.Round(110 * damageMultiplier), bestPart, shooter.CurrentWeaponName, ignoreArmor: true);
                return true;
            }
            return false;
        }

        public void OnEntityKilled(PlayerBasicInfo? killer, PlayerBasicInfo? victim, TcpBattleGateway tcp, IReadOnlyList<PlayerBasicInfo> allPlayers, string weaponName = "")
        {
            if (MatchOver) return;

            if (IsPve)
            {
                Industrial!.RecordKill(victim, tcp);
                Team1Kills = Industrial.Kills;
                Team2Score = Industrial.Alive;
                return;
            }

            if (Biohazard is { } bio)
            {
                if (victim != null && bio.RecordKill(killer, victim,
                    !string.IsNullOrEmpty(weaponName) && _tables.GetWeapon(weaponName).IsMelee) is { } message)
                {
                    if (bio.HumanSide == 1) Team1Kills++;
                    else Team2Kills++;
                    tcp.BroadcastBioGrowth(bio.GrowthLevel);
                    tcp.BroadcastBioMessage(message, killer!.PlayerName, victim.PlayerName);
                    if (bio.AdvanceDeathLevel(victim) is { } evolution)
                        tcp.SendBioLvUp(victim.Id, evolution.Level, evolution.ExtraHp, deadLvUp: true);
                }
                return;
            }

            if (victim != null && IsExplode)
            {
                if (_plantActorId == victim.Id) CancelPlantProgress(tcp);
                if (_botPlantActorId == victim.Id) CancelBotPlantProgress(tcp, restoreWeapon: false);
                if (_botDefuseActorId == victim.Id) CancelBotDefuseProgress(tcp);
                if (_defuseActorId == victim.Id) CancelDefuseProgress(tcp);
                if (victim.HasC4 && !C4Planted)
                    DropC4At(victim.PosX, victim.PosY, victim.PosZ, victim, tcp);
            }

            if (IsWarmup)
            {
                return;
            }

            if (KingOfGun is { } kingOfGun)
            {
                kingOfGun.RecordKill(killer, victim, allPlayers, tcp);
                MatchOver = kingOfGun.WinnerName != null;
                return;
            }
            if (Blade != null)
            {
                if (killer != null && killer.Id != victim?.Id && killer.Team != victim?.Team)
                {
                    if (killer.Team == 1) Team1Kills++;
                    else if (killer.Team == 2) Team2Kills++;
                }
                return;
            }

            if (killer != null)
            {
                if (!IsExplode)
                {
                    if (killer.Team == 1) { Team1Kills++; Team1Score++; }
                    else if (killer.Team == 2) { Team2Kills++; Team2Score++; }
                }
                else
                {
                    if (killer.Team == 1) Team1Kills++;
                    else Team2Kills++;
                }

                // 武器大师升级
                if (IsWeaponMaster && killer.Id != victim?.Id)
                {
                    int tier = _weaponTier.TryGetValue(killer.Id, out int cur) ? cur + 1 : 1;
                    _weaponTier[killer.Id] = tier;
                    if (tier < WeaponMasterLadder.Length)
                    {
                        EquipWeaponForEntity(killer, WeaponMasterLadder[tier]);
                        if (!killer.IsBot)
                        {
                            var flags = new List<bool>(WeaponMasterLadder.Length);
                            for (int i = 0; i < WeaponMasterLadder.Length; i++) flags.Add(i <= tier);
                            tcp.BroadcastWeaponMaster(flags, targetPlayerId: killer.Id);
                        }
                    }
                    else
                    {
                        Team1Score = Math.Max(Team1Score, killer.Team == 1 ? WinScore : Team1Score);
                        if (!killer.IsBot || IsFreeForAll) MatchOver = true;
                    }
                }

                // 大头英雄模式体型放大
                if (IsBigHead && killer.Id != victim?.Id)
                {
                    int xp = (_bigHeadXp.TryGetValue(killer.Id, out int cur) ? cur : 0) + 1;
                    _bigHeadXp[killer.Id] = xp;
                    int lv = Math.Clamp(xp / 2 + 1, 1, 4);
                    float scale = (lv - 1) * 0.35f;
                    killer.HeadEnlarge = scale;
                    killer.OtherHeadEnlarge = scale;
                    if (!killer.IsBot)
                    {
                        tcp.BroadcastBigHeadProgress(lv, (xp % 2) * 50, targetPlayerId: killer.Id);
                    }
                }
            }

            if (!IsExplode && !IsWeaponMaster && !MatchOver)
            {
                if (IsFreeForAll && _cfg.IsKnifeSubMode ? killer?.Kills >= WinScore
                    : Team1Score >= WinScore || Team2Score >= WinScore || (IsFreeForAll && killer != null && killer.Kills >= WinScore))
                {
                    MatchOver = true;
                }
            }
        }

        public IReadOnlyList<SceneBufEntityData> GetBioSceneBuffs()
        {
            if (Blade != null) return Blade.SupplyPoints;
            if (Biohazard is not { } bio || bio.SupplyCrates.Count == 0)
                return Array.Empty<SceneBufEntityData>();
            var list = new List<SceneBufEntityData>(bio.SupplyCrates.Count);
            foreach (var c in bio.SupplyCrates)
            {
                list.Add(new SceneBufEntityData
                {
                    Id = c.Id,
                    EType = 9,
                    X = c.X,
                    Y = c.Y,
                    Z = c.Z,
                    BufName = c.BufName,
                    Show = true,
                    Scale = new Vector3DData { X = 1.5f, Y = 1.5f, Z = 1.5f }
                });
            }
            return list;
        }

        public bool HasOpponentsPresent(IReadOnlyList<PlayerBasicInfo> entities)
        {
            if (IsPve || _cfg.JumpPractice || RaceType == 30) return true;
            if (IsFreeForAll || Biohazard != null) return entities.Count >= 2;
            bool hasT1 = false, hasT2 = false;
            for (int i = 0; i < entities.Count; i++)
            {
                if (entities[i].Team == 1) hasT1 = true;
                else if (entities[i].Team == 2) hasT2 = true;
                if (hasT1 && hasT2) return true;
            }
            return false;
        }

        public bool CheckAndTransitionWarmup(
            IReadOnlyList<PlayerBasicInfo> allEntities,
            IReadOnlyList<PlayerBasicInfo> humanPlayers,
            BotDirector bots,
            TcpBattleGateway tcp,
            Action resetHumansForMatch)
        {
            if (!IsWarmup || !HasOpponentsPresent(allEntities)) return false;

            IsWarmup = false;
            Team1Score = 0;
            Team2Score = 0;
            Team1Kills = 0;
            Team2Kills = 0;
            MatchOver = false;
            _matchElapsedSec = 0f;
            _roundElapsedSec = 0f;

            for (int i = 0; i < allEntities.Count; i++)
            {
                var e = allEntities[i];
                e.Kills = 0;
                e.Deaths = 0;
                e.Assists = 0;
                e.Score = 0;
                _weaponTier[e.Id] = 0;
                _bigHeadXp[e.Id] = 0;
                e.HeadEnlarge = 0f;
                e.OtherHeadEnlarge = 0f;
            }

            resetHumansForMatch();
            bots.RespawnAll();

            if (IsExplode)
            {
                SetupExplodeRound(humanPlayers, bots, broadcast: true, tcp: tcp);
            }
            else if (Biohazard != null)
            {
                Biohazard.Begin(QuakeServer.G_Combat.CurrentServerTimeMs);
                tcp.BroadcastClearForNewSection();
                tcp.BroadcastBioGrowth(Biohazard.UsesCapturedRules ? -2 : 0);
                tcp.BroadcastTeamScore(0, 0, WinScore, 0, 0);
                tcp.BroadcastScoreBoard(allEntities);
                tcp.BroadcastStartNewSection(tcp.GetConfiguredSectionTimeMs());
            }
            else if (KingOfGun != null)
            {
                KingOfGun.Reset(allEntities);
            }
            else
            {
                tcp.BroadcastClearForNewSection();
                tcp.BroadcastTeamScore(0, 0, WinScore, 0, 0);
                tcp.BroadcastScoreBoard(allEntities);
                tcp.BroadcastStartNewSection(tcp.GetConfiguredSectionTimeMs());
            }
            Console.WriteLine($"[SSJJ-Server] Warmup ended -> Full match started! (players={allEntities.Count}, mode={RaceType})");
            return true;
        }

        public void TickTeamClock(float dt, TcpBattleGateway tcp)
        {
            if (IsWarmup || _cfg.IsKnifeSubMode || IsPve || IsExplode || Biohazard != null || KingOfGun != null || Blade != null || MatchOver) return;
            _matchElapsedSec += dt;
            float limitSec = TcpBattleGateway.GetSectionTimeMs(RaceType) / 1000f;
            if (limitSec > 0f && _matchElapsedSec >= limitSec)
            {
                MatchOver = true;
            }
        }

        internal void TickBlade(int elapsedMs, IReadOnlyList<PlayerBasicInfo> players, TcpBattleGateway tcp, Action resetPlayers)
        {
            if (Blade == null || IsWarmup || MatchOver) return;
            int winner = Blade.Tick(elapsedMs, players, tcp, () =>
            {
                tcp.BroadcastClearForNewSection();
                OnRoundEnded?.Invoke();
                resetPlayers();
                tcp.BroadcastScoreBoard(players);
                tcp.BroadcastStartNewSection(BladeRound.RoundMs);
            });
            if (winner == 0) return;
            if (winner == 1) Team1Score++;
            else if (winner == 2) Team2Score++;
            tcp.BroadcastTeamScore(Team1Score, Team2Score, WinScore, Team1Kills, Team2Kills);
            if (winner == -1)
            {
                foreach (var session in tcp.Sessions.Snapshot().Where(s => s.IsSpawned))
                    tcp.SendMissionResult(session, win: false, "平局");
            }
            else
            {
                string winnerName = winner == 1 ? "风暴联盟" : "雷霆战警";
                foreach (var session in tcp.Sessions.Snapshot().Where(s => s.IsSpawned))
                    tcp.SendMissionResult(session, session.Team == winner, winnerName);
            }
            MatchOver = Team1Score >= WinScore || Team2Score >= WinScore;
            if (MatchOver) OnRoundEnded?.Invoke();
        }

        public void TickBiohazard(int now, IReadOnlyList<PlayerBasicInfo> players, TcpBattleGateway tcp,
            Action<PlayerBasicInfo> changeRole, Action resetRound, float dt = 0.033f)
        {
            if (Biohazard is not { } bio || MatchOver || IsWarmup) return;
            if (!bio.HasStarted)
            {
                bio.Begin(now);
                return;
            }
            if (bio.IntermissionComplete(now))
            {
                if (Team1Score >= WinScore || Team2Score >= WinScore)
                {
                    MatchOver = true;
                    return;
                }
                resetRound();
                bio.Begin(now);
                tcp.BroadcastClearForNewSection();
                tcp.BroadcastBioGrowth(bio.UsesCapturedRules ? -2 : 0);
                tcp.BroadcastStartNewSection(tcp.GetConfiguredSectionTimeMs());
                return;
            }
            if (bio.SelectMother(now, players) is { } mother)
            {
                changeRole(mother);
                if (bio.UsesCapturedRules) tcp.BroadcastBioGrowth(0);
                tcp.BroadcastBioMessage(BioMessageType.DOUNCHANGED, mother.PlayerName);
            }

            // 变异体脱战自然回血、补给箱随机刷新/拾取、终结者英雄变身
            bio.TickRegen(dt, now, players);
            bio.TickSupplySpawns(dt, _bsp.Spawns);
            foreach (var p in players)
            {
                if (bio.TryPickUpSupply(p, _tables) != null)
                {
                    tcp.BroadcastBioMessage(BioMessageType.GETBIOITEM, p.PlayerName);
                }
            }
            foreach (var hero in bio.TryPromoteHeroes(players))
            {
                var def = _tables.GetWeapon(BiohazardRound.HeroWeapon);
                PlayerLoadout.Equip(hero, hero.CurrentBagId, 3, CarriedWeapon.FromConfig(BiohazardRound.HeroWeapon, "", def), def);
                changeRole(hero);
                tcp.BroadcastBioMessage(BioMessageType.CHANGEHERO, hero.PlayerName);
            }

            if (bio.TryFinish(now, players) is int winner)
            {
                if (winner == 1) Team1Score++;
                else Team2Score++;
                OnRoundEnded?.Invoke();
                tcp.BroadcastTeamScore(Team1Score, Team2Score, WinScore, Team1Kills, Team2Kills);
                tcp.BroadcastMissionResult(winner == bio.HumanSide, "");
            }
        }

        public void Tick(
            float dt,
            PlayerBasicInfo localPlayer,
            BotDirector bots,
            List<PlayerBasicInfo> allEntities,
            TcpBattleGateway tcp,
            List<GrenadeExplosionEventData> explosionsOut)
            => Tick(dt, new[] { localPlayer }, bots, allEntities, tcp, explosionsOut);

        public void Tick(
            float dt,
            IReadOnlyList<PlayerBasicInfo> humanPlayers,
            BotDirector bots,
            List<PlayerBasicInfo> allEntities,
            TcpBattleGateway tcp,
            List<GrenadeExplosionEventData> explosionsOut)
        {
            if (!IsExplode || IsWarmup || MatchOver) return;

            if (_explodePhase == ExplodeRoundPhase.RoundEndFreeze)
            {
                _roundEndTimer -= dt;
                if (_roundEndTimer <= 0f)
                {
                    if (_cfg.CapturedExplode)
                    {
                        tcp.BroadcastClearForNewSection();
                        OnRoundEnded?.Invoke();
                        tcp.BroadcastTeamScore(Team1Score, Team2Score, WinScore, Team1Kills, Team2Kills);
                    }
                    if (Team1Score >= WinScore || Team2Score >= WinScore)
                    {
                        MatchOver = true;
                        return;
                    }
                    SetupExplodeRound(humanPlayers, bots, broadcast: true, tcp: tcp);
                }
                return;
            }

            _roundElapsedSec += dt;

            // 捡起地上掉落的 C4（丢包者 1.2 秒内不会瞬间原地吸回）
            if (_c4DropCooldownSec > 0f) _c4DropCooldownSec = Math.Max(0f, _c4DropCooldownSec - dt);
            if (C4Dropped && !C4Planted)
            {
                for (int i = 0; i < allEntities.Count; i++)
                {
                    var p = allEntities[i];
                    if (p.IsDead || p.Team != 1) continue;
                    if (p.Id == _c4DropperId && _c4DropCooldownSec > 0f) continue;
                    if (Dist2D(p.PosX, p.PosY, C4X, C4Y) <= SceneWeaponDrop.PickupRadius
                        && Math.Abs(p.PosZ - C4Z) <= SceneWeaponDrop.PickupHeight)
                    {
                        C4Dropped = false;
                        _c4DropperId = 0;
                        _sceneDrops.Clear();
                        p.HasC4 = true;
                        tcp.BroadcastC4Message(C4MessageType.PICKUP, p.PlayerName, p.PosX, p.PosY, p.PosZ);
                        Console.WriteLine($"[SSJJ-Server][EXPLODE] {p.PlayerName} picked up C4!");
                        break;
                    }
                }
            }

            // 人机 AI 爆破目标逻辑（C4 携带者寻路下包 / CT 拆包）
            TickExplodeBotObjectives(dt, bots, tcp);

            // Wait briefly for remaining human seats on first round before evaluating team wipe
            bool waitingForHumans = !_cfg.Headless && Team1Score == 0 && Team2Score == 0 &&
                humanPlayers.Count < _cfg.MaxHumanPlayers && _roundElapsedSec < 15.0f;

            // C4 倒计时推进
            if (C4Planted)
            {
                C4ElapsedSec += dt;
                _c4BroadcastAcc += dt;
                if (_c4BroadcastAcc >= 1.0f && C4ElapsedSec * 1000f < ExplodeRules.FuseMs)
                {
                    _c4BroadcastAcc = 0f;
                    tcp.BroadcastC4State(true, (int)(C4ElapsedSec * 1000f));
                }
                if (C4ElapsedSec * 1000f >= ExplodeRules.FuseMs)
                {
                    explosionsOut.Add(new GrenadeExplosionEventData
                    {
                        ThrowerId = _c4PlanterId > 0 ? _c4PlanterId : (humanPlayers.Count > 0 ? humanPlayers[0].Id : 1),
                        WeaponTid = 10,
                        PosX = C4X,
                        PosY = C4Y,
                        PosZ = C4Z
                    });
                    // Inferred from the client's C4Active and explosion handlers. Awaiting a detonation capture.
                    C4Planted = false;
                    _sceneDrops.Clear();
                    tcp.BroadcastC4State(false, 0);
                    EndExplodeRound(winnerTeam: 1, reason: "C4 爆炸", tcp: tcp);
                    return;
                }
            }

            if (waitingForHumans) return;

            // 回合胜负判定（歼灭 / 超时）
            int aliveT = 0, aliveCt = 0, team1Members = 0, team2Members = 0;
            for (int i = 0; i < allEntities.Count; i++)
            {
                var p = allEntities[i];
                if (p.Team == 1)
                {
                    team1Members++;
                    if (!p.IsDead) aliveT++;
                }
                else if (p.Team == 2)
                {
                    team2Members++;
                    if (!p.IsDead) aliveCt++;
                }
            }

            bool bothSidesPresent = _cfg.Headless || (team1Members > 0 && team2Members > 0);
            if (bothSidesPresent && aliveT == 0 && !C4Planted)
            {
                EndExplodeRound(winnerTeam: 2, reason: "CT 全歼 T", tcp: tcp);
            }
            else if (bothSidesPresent && aliveCt == 0)
            {
                EndExplodeRound(winnerTeam: 1, reason: "T 全歼 CT", tcp: tcp);
            }
            else if (!C4Planted && _roundElapsedSec * 1000f >= ExplodeRules.RoundMs)
            {
                EndExplodeRound(winnerTeam: 2, reason: "回合时间耗尽", tcp: tcp);
            }
        }

        public float[]? GetBotObjectiveFor(BotAgent bot)
        {
            if (Biohazard is { IsActive: true } bio && !BiohazardRound.IsInfected(bot.Snap) && bio.SupplyCrates.Count > 0)
            {
                bool lowAmmo = bot.Snap.MaxClip > 0 && bot.Snap.CurrentCarryClip <= bot.Snap.MaxClip;
                if (lowAmmo || bot.Snap.Hp < bot.Snap.MaxHp * 0.6f)
                {
                    var crate = bio.SupplyCrates[0];
                    return new[] { crate.X, crate.Y, crate.Z, 0f };
                }
            }
            if (!IsExplode) return null;
            if (bot.Team == 1)
            {
                if (C4Dropped && !C4Planted) return new[] { C4X, C4Y, C4Z, 0f };
                if (bot.Snap.HasC4 && !C4Planted)
                {
                    var site = PickNearestBombSite(bot.Snap.PosX, bot.Snap.PosY);
                    float hold = IsInsideAnyBombSite(bot.Snap.PosX, bot.Snap.PosY, bot.Snap.PosZ, out _) ? 1f : 0f;
                    return new[] { site.X, site.Y, site.Z, hold };
                }
                if (C4Planted) return new[] { C4X, C4Y, C4Z, 0f };
            }
            else if (bot.Team == 2)
            {
                if (C4Planted)
                {
                    float hold = Dist2D(bot.Snap.PosX, bot.Snap.PosY, C4X, C4Y) <= 130f ? 1f : 0f;
                    return new[] { C4X, C4Y, C4Z, hold };
                }
                var site = PickSiteByIndex(bot.Id);
                return new[] { site.X, site.Y, site.Z, 0f };
            }
            return null;
        }

        private void TickExplodeBotObjectives(float dt, BotDirector bots, TcpBattleGateway tcp)
        {
            BotAgent? bestPlanter = null;
            float bestPlantDistSq = float.MaxValue;
            BotAgent? bestDefuser = null;
            float bestDefuseDistSq = float.MaxValue;

            for (int i = 0; i < bots.Agents.Count; i++)
            {
                var b = bots.Agents[i];
                if (b.Snap.IsDead || b.IsStatic) continue;

                if (_plantActorId == 0 && b.Team == 1 && b.Snap.HasC4 && !C4Planted)
                {
                    if (IsInsideAnyBombSite(b.Snap.PosX, b.Snap.PosY, b.Snap.PosZ, out var site))
                    {
                        float dx = b.Snap.PosX - site.X;
                        float dy = b.Snap.PosY - site.Y;
                        float dSq = dx * dx + dy * dy;
                        if (dSq < bestPlantDistSq)
                        {
                            bestPlantDistSq = dSq;
                            bestPlanter = b;
                        }
                    }
                }
                else if (_defuseActorId == 0 && b.Team == 2 && C4Planted)
                {
                    float dx = b.Snap.PosX - C4X;
                    float dy = b.Snap.PosY - C4Y;
                    float dSq = dx * dx + dy * dy;
                    if (dSq <= 140f * 140f && Math.Abs(b.Snap.PosZ - C4Z) <= 140f && dSq < bestDefuseDistSq)
                    {
                        bestDefuseDistSq = dSq;
                        bestDefuser = b;
                    }
                }
            }

            // 单帧最多仅取最近 1 名有效安/拆包 Bot 推进进度，避免多 Bot 叠加速度
            if (bestPlanter == null)
            {
                CancelBotPlantProgress(tcp, restoreWeapon: true);
            }
            else
            {
                if (_botPlantActorId != bestPlanter.Id)
                {
                    CancelBotPlantProgress(tcp, restoreWeapon: true);
                    _botPlantActorId = bestPlanter.Id;
                    _botPlantProgressActive = true;
                    bestPlanter.BeginC4Planting();
                    tcp.BroadcastC4Progress(ProgressType.ACTIVE, ExplodeRules.PlantMs);
                }

                _botPlantProgressSec += dt;
                if (_botPlantProgressSec * 1000f >= ExplodeRules.PlantMs)
                {
                    PlantC4At(bestPlanter.Snap, tcp);
                    return;
                }
            }

            if (bestDefuser == null)
            {
                CancelBotDefuseProgress(tcp);
            }
            else
            {
                int defuseMs = bestDefuser.HasDefuser ? Math.Max(2000, ExplodeRules.DefuseMs / 2) : ExplodeRules.DefuseMs;
                if (_botDefuseActorId != bestDefuser.Id)
                {
                    CancelBotDefuseProgress(tcp);
                    _botDefuseActorId = bestDefuser.Id;
                    _botDefuseProgressActive = true;
                    tcp.BroadcastC4Progress(ProgressType.DEMOLITION, defuseMs);
                }

                _botDefuseProgressSec += dt;
                if (_botDefuseProgressSec * 1000f >= defuseMs)
                    DefuseC4(bestDefuser.Snap, tcp);
            }
        }

        private void PlantC4At(PlayerBasicInfo planter, TcpBattleGateway tcp)
        {
            C4Planted = true;
            C4Dropped = false;
            planter.HasC4 = false;
            _c4PlanterId = planter.Id;
            if (planter.IsBot) CancelBotPlantProgress(tcp, restoreWeapon: false);
            else CancelPlantProgress(tcp);
            C4X = planter.PosX;
            C4Y = planter.PosY;
            C4Z = planter.PosZ;
            C4ElapsedSec = 0f;

            _sceneDrops.Clear();
            _sceneDrops.Add(new SceneWeaponDrop
            {
                Id = _c4DropEntityId,
                WeaponName = "c4",
                WeaponType = 3,
                X = C4X,
                Y = C4Y,
                Z = C4Z
            });

            if (planter.CurrentWeapon == 5)
            {
                RestorePrimaryAfterC4(planter);
            }

            tcp.BroadcastC4State(true, 0);
            if (_cfg.CapturedExplode) tcp.BroadcastC4Message(C4MessageType.ACTIVE, planter.PlayerName);
            else tcp.BroadcastC4Message(C4MessageType.ACTIVE, planter.PlayerName, C4X, C4Y, C4Z);
            var msg = new SimpleProto { Key = 1 };
            msg.Ss.Add($"{planter.PlayerName} 已安放 C4！倒计时 {ExplodeRules.FuseMs / 1000f:g} 秒");
            tcp.BroadcastSimpleProto(msg);
            Console.WriteLine($"[SSJJ-Server][EXPLODE] C4 planted by {planter.PlayerName} at ({C4X:F0},{C4Y:F0},{C4Z:F0})");
        }

        private void DefuseC4(PlayerBasicInfo defuser, TcpBattleGateway tcp)
        {
            // DEMOLITIONSUCCESS is handled by the client. Awaiting a completed defusal capture.
            C4Planted = false;
            if (defuser.IsBot) CancelBotDefuseProgress(tcp);
            else CancelDefuseProgress(tcp);
            _sceneDrops.Clear();
            tcp.BroadcastC4State(false, 0);
            tcp.BroadcastC4Message(C4MessageType.DEMOLITIONSUCCESS, defuser.PlayerName, C4X, C4Y, C4Z);
            EndExplodeRound(winnerTeam: 2, reason: $"{defuser.PlayerName} 成功拆除 C4", tcp: tcp);
        }

        private void DropC4At(float x, float y, float z, PlayerBasicInfo? carrier, TcpBattleGateway? tcp = null)
        {
            if (carrier != null)
            {
                tcp?.BroadcastC4Message(C4MessageType.FALLING, carrier.PlayerName, x, y, z);
                carrier.HasC4 = false;
                if (carrier.CurrentWeapon == 5)
                {
                    RestorePrimaryAfterC4(carrier, playRaise: !carrier.IsDead);
                }
            }
            _c4DropperId = carrier?.Id ?? 0;
            _c4DropCooldownSec = 1.2f;
            C4Dropped = true;
            C4X = x;
            C4Y = y;
            C4Z = z;
            _sceneDrops.Clear();
            _sceneDrops.Add(new SceneWeaponDrop
            {
                Id = _c4DropEntityId,
                WeaponName = "c4",
                WeaponType = 3,
                X = x,
                Y = y,
                Z = z
            });
            Console.WriteLine($"[SSJJ-Server][EXPLODE] C4 dropped at ({x:F0},{y:F0},{z:F0})");
        }

        private void EndExplodeRound(int winnerTeam, string reason, TcpBattleGateway tcp)
        {
            if (_explodePhase == ExplodeRoundPhase.RoundEndFreeze) return;
            CancelActiveProgress(tcp);
            _explodePhase = ExplodeRoundPhase.RoundEndFreeze;
            _roundEndTimer = ExplodeRules.RoundResetMs / 1000f;

            if (winnerTeam == 1) Team1Score++;
            else Team2Score++;
            if (_cfg.CapturedExplode)
            {
                if (C4Planted) tcp.BroadcastC4State(true, (int)(C4ElapsedSec * 1000f));
                tcp.SendExplodeRoundResult(winnerTeam);
            }
            else
            {
                OnRoundEnded?.Invoke();
                tcp.BroadcastTeamScore(Team1Score, Team2Score, WinScore, Team1Kills, Team2Kills);
            }
            var msg = new SimpleProto { Key = 1 };
            msg.Ss.Add($"第 {Team1Score + Team2Score} 回合结束：Team {winnerTeam} 胜 ({reason})");
            tcp.BroadcastSimpleProto(msg);
            Console.WriteLine($"[SSJJ-Server][EXPLODE] Round End: Winner=Team{winnerTeam} ({reason}) Score={Team1Score}:{Team2Score}");
        }

        private void SetupExplodeRound(IReadOnlyList<PlayerBasicInfo> humanPlayers, BotDirector bots, bool broadcast, TcpBattleGateway? tcp)
        {
            _explodePhase = ExplodeRoundPhase.Playing;
            _roundElapsedSec = 0f;
            _plantProgressSec = 0f;
            _defuseProgressSec = 0f;
            _botPlantProgressSec = 0f;
            _botDefuseProgressSec = 0f;
            _plantActorId = 0;
            _defuseActorId = 0;
            _botPlantActorId = 0;
            _botDefuseActorId = 0;
            _plantActorName = "";
            _defuseActorName = "";
            _c4PlanterId = 0;
            _plantProgressActive = false;
            _defuseProgressActive = false;
            _botPlantProgressActive = false;
            _botDefuseProgressActive = false;
            C4Planted = false;
            C4Dropped = false;
            C4ElapsedSec = 0f;
            _sceneDrops.Clear();

            bool c4Assigned = false;
            int team1Index = 0;
            int team2Index = 0;
            for (int i = 0; i < humanPlayers.Count; i++)
            {
                var hp = humanPlayers[i];
                int spawnIdx = hp.Team == 1 ? team1Index++ : team2Index++;
                var sp = _bsp.PickSpawn(hp.Team, spawnIdx, false);
                float lz = sp.Z;
                if (_officialPhysics.IsReady && _officialPhysics.SampleGround(sp.X, sp.Y, sp.Z, out float gz)) lz = gz + 2f;

                G_Combat.ResetSpawnAnimation(hp);
                hp.Hp = hp.MaxHp;
                hp.Zhuangjia = 100;
                hp.Hudun = 0;
                hp.LifeBarSeq++;
                hp.CanChangeBag = true;
                hp.PunchYaw = hp.PunchPitch = hp.DecayTime = 0;
                hp.RecoilRunUpMax = false;
                hp.Fov = hp.LastFov = 90;
                hp.ResumeZoom = false;
                hp.BurstShotsRemaining = 0;
                hp.BurstNextShotTime = 0;
                hp.PendingPostThrowSwitchTime = 0;
                hp.BlindRemainSec = 0f;
                hp.InvincibleTime = 0;
                hp.PosX = sp.X; hp.PosY = sp.Y; hp.PosZ = lz;
                hp.VelX = 0f; hp.VelY = 0f; hp.VelZ = 0f;
                hp.Velocity2D = 0f; hp.Moving = false; hp.OnGround = true;
                hp.DuckState = 3; hp.DuckTime = 0; hp.ViewHeight = 150f;
                hp.Stamina = 0f; hp.PlayerStateFlag = 0; hp.StateFlag = 0; hp.GroundEntityNum = -1;
                hp.ViewYaw = sp.Yaw; hp.MoveYaw = sp.Yaw;

                if (!hp.IsBot)
                {
                    var bags = _cfg.GetHumanBags(hp.CharacterId);
                    hp.Loadout = new PlayerLoadout(bags, _tables, hp.Team);
                    int bagId = Math.Clamp(hp.CurrentBagId, 1, bags.Count);
                    if (!hp.Loadout.Switch(hp, bagId, 1, 1, 1, _tables, playRaise: false, savePrevious: false) &&
                        !hp.Loadout.Switch(hp, bagId, 2, 2, 2, _tables, playRaise: false, savePrevious: false))
                    {
                        hp.Loadout.Switch(hp, bagId, 3, 3, 3, _tables, playRaise: false, savePrevious: false);
                    }
                }

                hp.HasC4 = false;
                if (!c4Assigned && hp.Team == 1)
                {
                    hp.HasC4 = true;
                    c4Assigned = true;
                }
                _officialPhysics.SetPlayerPosition(hp.Id, sp.X, sp.Y, lz);
                _officialPhysics.SetPlayerDead(hp.Id, false);
                OnExplodeHumanSpawned?.Invoke(hp, sp, lz);
            }

            bots.RespawnAll();
            foreach (var b in bots.Agents)
            {
                _officialPhysics.SetPlayerDead(b.Id, false);
                b.Snap.HasC4 = false;
                if (!c4Assigned && b.Team == 1)
                {
                    b.Snap.HasC4 = true;
                    c4Assigned = true;
                }
            }

            OnExplodeRoundStarted?.Invoke();

            if (broadcast && tcp != null)
            {
                tcp.BroadcastC4Progress(ProgressType.ACTIVE, 0);
                tcp.BroadcastC4State(false, 0);
                if (!_cfg.CapturedExplode) tcp.BroadcastClearForNewSection();
                tcp.BroadcastStartNewSection(ExplodeRules.RoundMs);
                if (!_cfg.CapturedExplode)
                    tcp.BroadcastTeamScore(Team1Score, Team2Score, WinScore, Team1Kills, Team2Kills);
            }
        }

        private void RestorePrimaryAfterC4(PlayerBasicInfo player, bool playRaise = true)
        {
            if (player.IsBot && _bots?.FindBot(player.Id) is { } bot && bot.RestoreAfterC4(playRaise))
                return;

            int savedTorsoAnim = player.TorsoAnim;
            float savedTorsoStart = player.TorsoAnimStartTime;
            int savedTorsoRemain = player.TorsoAnimRemainMs;
            int savedViewAnim = player.ViewAnim;
            int savedViewRemain = player.ViewAnimRemainMs;
            float savedViewSpeed = player.ViewAnimSpeed;
            int savedLeftViewAnim = player.LeftViewAnim;
            float savedLeftViewSpeed = player.LeftViewAnimSpeed;
            bool preserveDeathPose = player.IsDead;
            var bags = player.IsBot ? _cfg.Bags : _cfg.GetHumanBags(player.CharacterId);
            int bagIdx = Math.Clamp(player.CurrentBagId - 1, 0, bags.Count - 1);
            var bag = bags[bagIdx];
            string weaponName = string.IsNullOrWhiteSpace(bag.Primary) ? "m4a1" : bag.Primary;
            if (player.Loadout != null && player.Loadout.Switch(player, bagIdx + 1, 1, 1, 1, _tables, playRaise: false))
            {
                if (!playRaise)
                {
                    if (preserveDeathPose)
                    {
                        player.TorsoAnim = savedTorsoAnim;
                        player.TorsoAnimStartTime = savedTorsoStart;
                        player.TorsoAnimRemainMs = savedTorsoRemain;
                        player.ViewAnim = savedViewAnim;
                        player.ViewAnimRemainMs = savedViewRemain;
                        player.ViewAnimSpeed = savedViewSpeed;
                        player.LeftViewAnim = savedLeftViewAnim;
                        player.LeftViewAnimSpeed = savedLeftViewSpeed;
                    }
                    return;
                }
                var def = _tables.GetWeapon(player.CurrentWeaponName);
                int raiseMs = Math.Max(350, PlayerPredictionEngine.GetDefaultViewAnimDurationMs(def, 16));
                player.ViewAnim = player.LeftViewAnim = 16;
                player.ViewAnimRemainMs = raiseMs;
                player.NextAttackTimer = player.NextSecondaryAttackTimer = player.ClientTime + raiseMs;
                player.PunchYaw = player.PunchPitch = player.DecayTime = 0;
                return;
            }
            EquipWeaponForEntity(player, weaponName, bag.PrimarySkin);
        }

        private void EquipHumanFlyKnife(PlayerBasicInfo human)
        {
            var bags = _cfg.GetHumanBags(human.CharacterId);
            int bagIdx = Math.Clamp(human.CurrentBagId - 1, 0, bags.Count - 1);
            var bag = bags[bagIdx];
            string knife = string.IsNullOrWhiteSpace(bag.Melee) ? "dagger" : bag.Melee;
            if (human.Loadout != null && human.Loadout.Switch(human, bagIdx + 1, 3, 3, 3, _tables, playRaise: false))
            {
                return;
            }
            EquipWeaponForEntity(human, knife, bag.MeleeSkin);
        }

        private void EquipWeaponForEntity(PlayerBasicInfo p, string weaponName, string skin = "")
        {
            var def = _tables.GetWeapon(weaponName);
            int slot = def.IsMelee ? 3 : (def.WeaponType == 0 ? 2 : 1);
            p.CurrentWeapon = slot;
            p.CurrentWeaponIndex = slot;
            p.CurrentWeaponName = weaponName;
            p.CurrentWeaponSkinName = skin;
            p.MaxClip = def.MaxClip;
            p.CurrentClip = def.MaxClip;
            p.CurrentCarryClip = def.MaxCarryClip;
        }

        private bool IsInsideAnyBombSite(float x, float y, float z, out BspBombSite site)
        {
            if (_bsp.BombSites.Count > 0)
            {
                for (int i = 0; i < _bsp.BombSites.Count; i++)
                {
                    var s = _bsp.BombSites[i];
                    if (Dist2D(x, y, s.X, s.Y) <= Math.Max(s.Radius, 180f) && Math.Abs(z - s.Z) <= 180f)
                    {
                        site = s;
                        return true;
                    }
                }
            }
            site = new BspBombSite { X = 3700f, Y = 3300f, Z = z, Radius = 240f };
            return _bsp.BombSites.Count == 0 && Dist2D(x, y, site.X, site.Y) <= site.Radius;
        }

        private BspBombSite PickNearestBombSite(float x, float y)
        {
            if (_bsp.BombSites.Count == 0) return new BspBombSite { X = 3700f, Y = 3300f, Z = 120f };
            var best = _bsp.BombSites[0];
            float bestD = Dist2D(x, y, best.X, best.Y);
            for (int i = 1; i < _bsp.BombSites.Count; i++)
            {
                float d = Dist2D(x, y, _bsp.BombSites[i].X, _bsp.BombSites[i].Y);
                if (d < bestD) { bestD = d; best = _bsp.BombSites[i]; }
            }
            return best;
        }

        private BspBombSite PickSiteByIndex(int idx)
        {
            if (_bsp.BombSites.Count == 0) return new BspBombSite { X = 3700f, Y = 3300f, Z = 120f };
            return _bsp.BombSites[Math.Abs(idx) % _bsp.BombSites.Count];
        }

        private static float Dist2D(float x1, float y1, float x2, float y2)
        {
            float dx = x1 - x2, dy = y1 - y2;
            return (float)Math.Sqrt(dx * dx + dy * dy);
        }
    }
}

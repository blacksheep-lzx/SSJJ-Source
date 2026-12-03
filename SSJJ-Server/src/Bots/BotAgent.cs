using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.GameModes;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    public readonly record struct BotResolvedLoadout(
        string Primary,
        string PrimarySkin,
        string? Secondary,
        string SecondarySkin,
        string Melee,
        string MeleeSkin);

    /// <summary>
    /// 服务端权威人机 AI（融合 S1 拟人决策大脑 PlayerBotBrain、掩体换弹、巡逻寻路，
    /// 以及本地 static/peaceful 模式、闪光/烟雾视线、近战延迟挥砍与受击减速同步）
    /// </summary>
    public sealed class BotAgent
    {
        // Distances used by bot decisions only. Damage and ballistics use WeaponDef.
        internal const float CloseEngagementDistance = 650f;
        internal const float MaxEngagementDistance = 6500f;

        // Keep the normal torso aim point; use the lower native eye height
        // when the opponent crouches so the sight ray stays inside the hull.
        internal static float BodyAimZ(PlayerBasicInfo player) => player.PosZ + Math.Min(120f, player.ViewHeight);

        public int Id { get; }
        public int Team { get; set; }
        public string Name { get; }
        public PlayerBasicInfo Snap { get; }
        public PlayerPhysicsState Physics { get; }
        public G_Weapon Weapon { get; }

        private readonly GameTables _tables;
        private readonly OfficialPhysicsWorld? _officialPhysics;
        private readonly BspNavGraph? _navGraph;
        private readonly bool _freeForAll;
        private readonly bool _isMeleeOnly;
        private readonly string _difficulty;
        private readonly string _botMode;
        private readonly bool _encounterBehavior;
        private readonly float _spawnX;
        private readonly float _spawnY;
        private readonly float _spawnZ;
        private readonly float _spawnYaw;
        private readonly int _spawnArmor;
        private readonly Func<BotAgent, Random, BotResolvedLoadout?>? _loadoutRerollResolver;
        private readonly bool? _globalRerollOnRespawn;
        private readonly float? _globalRerollChance;

        internal GameTables Tables => _tables;
        internal OfficialPhysicsWorld? OfficialPhysics => _officialPhysics;
        internal BspNavGraph? NavGraph => _navGraph;
        internal bool FreeForAll => _freeForAll;
        internal string Difficulty => _difficulty;
        internal bool EncounterBehavior => _encounterBehavior;
        internal Random Rng => _rng;
        internal float WallFollowSign
        {
            get => _wallFollowSign;
            set => _wallFollowSign = value;
        }

        public BotStyleProfile Style { get; set; }
        public BotTemplate? Template { get; }
        public bool HasDefuser { get; set; }
        public string? SecondaryWeapon { get; set; }
        public string SecondaryWeaponSkin { get; set; } = "";
        public string MeleeWeapon { get; set; } = "dagger";
        public string MeleeWeaponSkin { get; set; } = "";

        public string BotMode => _botMode;
        public bool IsStatic => _botMode == "static";
        public bool IsPeaceful => _botMode == "peaceful";

        internal int ContactId => (_brain?.Target?.Id).GetValueOrDefault();
        internal int ContactAgeMs => _brain != null && ContactId != 0 ? Snap.ClientTime - _brain.SeenAt : 0;
        internal int BurstNumber => _brain?.BurstNumber ?? 0;
        internal bool ShotThisTick { get; private set; }
        internal int RecoveryCount { get; private set; }
        internal void IncrementRecoveryCount() => RecoveryCount++;

        private float _wallFollowSign;
        private readonly Random _rng;
        private readonly PlayerBotBrain? _brain;
        private readonly BotTacticalBrain? _tacticalBrain;
        private readonly EncounterBotBrain? _encounterBrain;
        private readonly BotTacticalCoordinator? _coordinator;
        private readonly Func<int, int, List<PlayerBasicInfo>, BspSpawnPoint>? _spawnResolver;
        private Func<float, float, float, float, float, float, bool>? _isSmokeBlocked;
        private (string Name, string Skin, int Slot, int Index, int Clip)? _emptyGun;
        private (string Name, string Skin, int Slot, int Index, int Clip, int Carry, int MaxClip, float Accuracy)? _savedPrimary;
        private (int Clip, int Carry, int MaxClip)? _secondaryAmmo;
        private bool _usingSecondary;
        private (string Name, string Skin, int Slot, int Index, int Clip, int Carry, int MaxClip, float Accuracy)? _c4SavedWeapon;

        public BotAgent(
            int id,
            int team,
            string name,
            string career,
            string weapon,
            string weaponSkin,
            float x,
            float y,
            float z,
            float yaw,
            GameTables tables,
            OfficialPhysicsWorld? officialPhysics,
            BspNavGraph? navGraph,
            bool freeForAll = false,
            bool isMeleeOnly = false,
            int quality = 1,
            string difficulty = "normal",
            string botMode = "combat",
            int seed = 12345,
            bool encounterBehavior = false,
            BotStyleProfile? style = null,
            BotTacticalCoordinator? coordinator = null,
            Func<int, int, List<PlayerBasicInfo>, BspSpawnPoint>? spawnResolver = null,
            BotProfile? profileOverride = null,
            int armor = 100,
            bool hasDefuser = false,
            BotTemplate? template = null,
            string? secondaryWeaponSkin = null,
            string? meleeWeaponSkin = null,
            Func<BotAgent, Random, BotResolvedLoadout?>? loadoutRerollResolver = null,
            bool? globalRerollOnRespawn = null,
            float? globalRerollChance = null)
        {
            Id = id;
            Team = team;
            Name = name;
            _tables = tables;
            _officialPhysics = officialPhysics;
            _navGraph = navGraph;
            _freeForAll = freeForAll;
            _isMeleeOnly = isMeleeOnly;
            _difficulty = ServerConfig.NormalizeBotDifficulty(difficulty) ?? "normal";
            _botMode = ServerConfig.NormalizeBotMode(botMode) ?? "combat";
            _encounterBehavior = encounterBehavior;
            _spawnX = x;
            _spawnY = y;
            _spawnZ = z;
            _spawnYaw = yaw;
            _spawnArmor = Math.Clamp(armor, 0, 100);
            _wallFollowSign = (id & 1) == 0 ? 1f : -1f;
            _coordinator = coordinator;
            _spawnResolver = spawnResolver;
            _loadoutRerollResolver = loadoutRerollResolver;
            _globalRerollOnRespawn = globalRerollOnRespawn;
            _globalRerollChance = globalRerollChance;
            Template = template;
            HasDefuser = hasDefuser;
            SecondaryWeaponSkin = secondaryWeaponSkin ?? "";
            MeleeWeaponSkin = meleeWeaponSkin ?? "";
            Style = (style ?? BotStyleProfile.Balanced).Clamped();

            int botSeed = unchecked(seed ^ (id * 265443576));
            _rng = new Random(botSeed);
            if (!encounterBehavior)
            {
                _brain = new PlayerBotBrain(id, _rng, profileOverride ?? BotProfile.For(_difficulty));
                _brain.Reset(0);
                _tacticalBrain = new BotTacticalBrain(this, _brain, _coordinator);
            }
            else
            {
                _encounterBrain = new EncounterBotBrain(this, x, y);
            }

            var wDef = tables.GetWeapon(weapon);
            int slot = (isMeleeOnly || (wDef?.IsMelee ?? false))
                ? 3
                : (wDef?.WeaponType == 0 ? 2 : 1);
            int maxClip = slot == 3 ? 0 : (wDef?.MaxClip ?? 30);

            Snap = new PlayerBasicInfo
            {
                Id = id,
                Team = team,
                PlayerName = name,
                Career = career,
                Hp = 100,
                MaxHp = 100,
                Zhuangjia = _spawnArmor,
                Hudun = 0,
                IsBot = true,
                BotQuality = quality,
                CurrentBagId = 1,
                CurrentWeapon = slot,
                CurrentWeaponName = weapon,
                CurrentWeaponSkinName = weaponSkin ?? "",
                CurrentWeaponIndex = slot,
                CurrentClip = maxClip,
                MaxClip = maxClip,
                CurrentCarryClip = maxClip > 0 ? Math.Max(wDef?.MaxCarryClip ?? 0, maxClip * 4) : 0,
                PosX = x,
                PosY = y,
                PosZ = z,
                DuckState = 3,
                ViewHeight = 150f,
                ViewYaw = yaw,
                MoveYaw = yaw,
                ViewPitch = 0f,
                MovePitch = 0f,
                WeaponAccuracy = wDef?.DefaultAccuracy ?? 0.2f,
                LegsAnim = 7,
                TorsoAnim = 13,
                ViewAnim = 13
            };
            Physics = new PlayerPhysicsState
            {
                Position = new Vector3f(x, y, z),
                Velocity = new Vector3f(0f, 0f, 0f),
                ViewYaw = yaw,
                ViewPitch = 0f,
                IsOnGround = true
            };
            Weapon = new G_Weapon(encounterBehavior ? null : new Random(botSeed ^ 0x1E79158D));
        }

        public void SwitchToMeleeForCelebration(string meleeWeapon = "dagger")
        {
            if (IsStatic || Snap.IsDead || Snap.CurrentWeapon == 3) return;
            _brain?.Reset(Snap.ClientTime);
            _emptyGun = null;
            _c4SavedWeapon = null;
            Weapon.ResetPendingMelee();
            var def = _tables.GetWeapon(meleeWeapon);
            string resolvedMelee = string.IsNullOrWhiteSpace(def.Name) ? "dagger" : def.Name;
            Snap.CurrentWeapon = 3;
            Snap.CurrentWeaponIndex = 3;
            Snap.CurrentWeaponName = resolvedMelee;
            Snap.CurrentWeaponSkinName = string.Equals(resolvedMelee, MeleeWeapon, StringComparison.OrdinalIgnoreCase) ? MeleeWeaponSkin : "";
            Snap.MaxClip = 0;
            Snap.CurrentClip = 0;
            Snap.CurrentCarryClip = 0;
            Snap.IsStartReload = false;
            Snap.ReloadEndTime = 0;
            Snap.Fov = Snap.LastFov = 90;
            Snap.ResumeZoom = false;
            Snap.InvincibleTime = 0;
            Snap.BlindRemainSec = 0f;
            Snap.ViewAnim = 16;
            Snap.LeftViewAnim = 13;
            Snap.ViewAnimRemainMs = 500;
            Snap.TorsoAnim = 16;
            Snap.TorsoAnimRemainMs = 500;
        }

        public void BeginC4Planting()
        {
            Weapon.ResetPendingMelee();
            if (!_c4SavedWeapon.HasValue)
            {
                _c4SavedWeapon = (
                    Snap.CurrentWeaponName,
                    Snap.CurrentWeaponSkinName,
                    Snap.CurrentWeapon,
                    Snap.CurrentWeaponIndex,
                    Snap.CurrentClip,
                    Snap.CurrentCarryClip,
                    Snap.MaxClip,
                    Snap.WeaponAccuracy);
            }
            var weapon = _tables.GetWeapon("c4");
            Snap.CurrentWeapon = 5;
            Snap.CurrentWeaponIndex = 5;
            Snap.CurrentWeaponName = "c4";
            Snap.CurrentWeaponSkinName = "";
            Snap.MaxClip = weapon.MaxClip;
            Snap.CurrentClip = weapon.MaxClip;
            Snap.CurrentCarryClip = weapon.MaxCarryClip;
            Snap.WeaponAccuracy = weapon.DefaultAccuracy;
            int plantViewMs = Math.Max(0, _tables.GetViewAnimationDuration("c4", "TORSO_ATTACK"));
            Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + plantViewMs;
            CombatAnimation.StartAttack(Snap, _tables, weapon, secondary: false);
            Snap.FireAnimEndTime = (Snap.ClientTime + Snap.ViewAnimRemainMs) / 1000f;
        }

        public bool RestoreAfterC4(bool playRaise = true)
        {
            if (!_c4SavedWeapon.HasValue) return false;

            var saved = _c4SavedWeapon.Value;
            _c4SavedWeapon = null;
            Weapon.ResetPendingMelee();

            (Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName, Snap.CurrentWeapon, Snap.CurrentWeaponIndex,
                Snap.CurrentClip, Snap.CurrentCarryClip, Snap.MaxClip, Snap.WeaponAccuracy) = saved;
            Snap.IsStartReload = false;
            Snap.ReloadEndTime = 0L;
            Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime;
            Snap.PunchYaw = Snap.PunchPitch = Snap.DecayTime = 0;

            if (playRaise)
            {
                var wDef = _tables.GetWeapon(Snap.CurrentWeaponName);
                int raiseMs = Math.Max(350, PlayerPredictionEngine.GetDefaultViewAnimDurationMs(wDef, 16));
                Snap.ViewAnim = Snap.LeftViewAnim = 16;
                Snap.ViewAnimRemainMs = raiseMs;
                Snap.ViewAnimSpeed = Snap.LeftViewAnimSpeed = 1f;
                Snap.TorsoAnim = 16;
                Snap.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
                Snap.TorsoAnimRemainMs = Math.Max(raiseMs, _tables.GetTorsoAnimationDuration(Snap.Career, wDef, "TORSO_RAISE"));
                Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + raiseMs;
            }
            return true;
        }

        internal bool UsingSecondary => _usingSecondary;

        internal bool HasUsableSecondary
        {
            get
            {
                if (string.IsNullOrWhiteSpace(SecondaryWeapon)) return false;
                if (_secondaryAmmo.HasValue) return _secondaryAmmo.Value.Clip > 0;
                return _tables.HasWeaponDefinition(SecondaryWeapon);
            }
        }

        internal bool HasSavedPrimaryAmmo => _savedPrimary.HasValue && (_savedPrimary.Value.Clip > 0 || _savedPrimary.Value.Carry > 0);
        internal bool IsSavedPrimarySniper => _savedPrimary.HasValue && _tables.GetWeapon(_savedPrimary.Value.Name).WeaponType == 5;

        internal bool SwitchToSecondary()
        {
            if (_usingSecondary || string.IsNullOrWhiteSpace(SecondaryWeapon) || !_tables.HasWeaponDefinition(SecondaryWeapon))
            {
                return false;
            }
            var secDef = _tables.GetWeapon(SecondaryWeapon);
            _savedPrimary = (
                Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName,
                Snap.CurrentWeapon, Snap.CurrentWeaponIndex,
                Snap.CurrentClip, Snap.CurrentCarryClip, Snap.MaxClip, Snap.WeaponAccuracy);
            if (!_secondaryAmmo.HasValue)
            {
                int maxClip = secDef.MaxClip > 0 ? secDef.MaxClip : 12;
                int maxCarry = secDef.MaxCarryClip > 0 ? secDef.MaxCarryClip : maxClip * 3;
                _secondaryAmmo = (maxClip, maxCarry, maxClip);
            }

            Weapon.ResetPendingMelee();
            Snap.CurrentWeapon = 2;
            Snap.CurrentWeaponIndex = 2;
            Snap.CurrentWeaponName = secDef.Name;
            Snap.CurrentWeaponSkinName = SecondaryWeaponSkin;
            Snap.MaxClip = _secondaryAmmo.Value.MaxClip;
            Snap.CurrentClip = _secondaryAmmo.Value.Clip;
            Snap.CurrentCarryClip = _secondaryAmmo.Value.Carry;
            Snap.WeaponAccuracy = secDef.DefaultAccuracy;
            Snap.IsStartReload = false;
            Snap.ReloadEndTime = 0;
            Snap.Fov = Snap.LastFov = 90;
            Snap.ResumeZoom = false;
            Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + 250;
            _usingSecondary = true;
            return true;
        }

        internal bool SwitchBackToPrimary()
        {
            if (!_usingSecondary || !_savedPrimary.HasValue) return false;
            _secondaryAmmo = (Snap.CurrentClip, Snap.CurrentCarryClip, Snap.MaxClip);
            var p = _savedPrimary.Value;
            Weapon.ResetPendingMelee();
            Snap.CurrentWeaponName = p.Name;
            Snap.CurrentWeaponSkinName = p.Skin;
            Snap.CurrentWeapon = p.Slot;
            Snap.CurrentWeaponIndex = p.Index;
            Snap.CurrentClip = p.Clip;
            Snap.CurrentCarryClip = p.Carry;
            Snap.MaxClip = p.MaxClip;
            Snap.WeaponAccuracy = p.Accuracy;
            Snap.IsStartReload = false;
            Snap.ReloadEndTime = 0;
            Snap.Fov = Snap.LastFov = 90;
            Snap.ResumeZoom = false;
            Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + 250;
            _savedPrimary = null;
            _usingSecondary = false;
            return true;
        }

        internal bool SwitchToFallbackMelee()
        {
            string meleeName = _tables.HasWeaponDefinition(MeleeWeapon) ? MeleeWeapon : "dagger";
            if (!_tables.HasWeaponDefinition(meleeName)) return false;
            if (Snap.CurrentWeapon == 3 && string.Equals(Snap.CurrentWeaponName, meleeName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (_usingSecondary)
            {
                SwitchBackToPrimary();
            }
            _emptyGun = (Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName, Snap.CurrentWeapon, Snap.CurrentWeaponIndex, Snap.MaxClip);
            Weapon.ResetPendingMelee();
            Snap.CurrentWeapon = Snap.CurrentWeaponIndex = 3;
            Snap.CurrentWeaponName = meleeName;
            Snap.CurrentWeaponSkinName = string.Equals(meleeName, MeleeWeapon, StringComparison.OrdinalIgnoreCase) ? MeleeWeaponSkin : "";
            Snap.MaxClip = 0;
            Snap.CurrentClip = 0;
            Snap.CurrentCarryClip = 0;
            Snap.IsStartReload = false;
            Snap.ReloadEndTime = 0;
            Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + 250;
            Snap.Fov = Snap.LastFov = 90;
            Snap.ResumeZoom = false;
            return true;
        }

        public void NotifyDamaged(int clientTime, PlayerBasicInfo attacker)
        {
            _brain?.NotifyDamaged(clientTime, Snap, attacker);
            _tacticalBrain?.OnDamaged(clientTime, attacker);
        }

        public void Respawn(float? x = null, float? y = null, float? z = null, float? yaw = null, int invincibleMs = 0)
        {
            RestoreAfterC4(playRaise: false);
            _c4SavedWeapon = null;

            float sx = x ?? _spawnX;
            float sy = y ?? _spawnY;
            float sz = z ?? _spawnZ;
            float syaw = yaw ?? _spawnYaw;

            G_Combat.ResetSpawnAnimation(Snap);
            Snap.Hp = Snap.MaxHp > 0 ? Snap.MaxHp : 100;
            Snap.Zhuangjia = _spawnArmor;
            Snap.Hudun = 0;
            Snap.BlindRemainSec = 0f;
            Snap.InvincibleTime = Math.Max(0, invincibleMs);
            Snap.LifeBarSeq++;

            Physics.Position = new Vector3f(sx, sy, sz);
            Physics.Velocity = new Vector3f(0f, 0f, 0f);
            Physics.ViewYaw = syaw;
            Physics.ViewPitch = 0f;
            Physics.IsOnGround = true;

            _officialPhysics?.SetPlayerPosition(Id, sx, sy, sz);
            _officialPhysics?.SetSpawnGhost(Id, 1200);

            Snap.PosX = sx;
            Snap.PosY = sy;
            Snap.PosZ = sz;
            Snap.ViewYaw = syaw;
            Snap.MoveYaw = syaw;
            Snap.ViewPitch = 0f;
            Snap.MovePitch = 0f;
            Snap.Stamina = 0f;
            Snap.TorsoAnimStartTime = 0f;
            Snap.WeaponAccuracy = _tables.GetWeapon(Snap.CurrentWeaponName).DefaultAccuracy;
            Snap.RecoilDirection = Snap.RecoilRunUpMax = false;
            Snap.PunchYaw = Snap.PunchPitch = Snap.DecayTime = 0;
            Snap.Fov = Snap.LastFov = 90;
            Snap.ResumeZoom = false;

            if (_usingSecondary)
            {
                SwitchBackToPrimary();
            }
            _secondaryAmmo = null;

            string fallbackMelee = _tables.HasWeaponDefinition(MeleeWeapon) ? MeleeWeapon : "dagger";
            if (_emptyGun.HasValue && (Snap.CurrentWeapon == 3 || string.Equals(Snap.CurrentWeaponName, fallbackMelee, StringComparison.OrdinalIgnoreCase)))
            {
                (Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName, Snap.CurrentWeapon, Snap.CurrentWeaponIndex, Snap.MaxClip) = _emptyGun.Value;
                Snap.WeaponAccuracy = _tables.GetWeapon(Snap.CurrentWeaponName).DefaultAccuracy;
            }
            _emptyGun = null;

            bool rerolled = false;
            if (!_isMeleeOnly && Template != null && _loadoutRerollResolver != null && Template.HasRerollVariance())
            {
                bool rerollEnabled = _globalRerollOnRespawn ?? Template.RerollOnRespawn;
                float rerollChance = Math.Clamp(_globalRerollChance ?? Template.RerollChance, 0f, 1f);
                if (rerollEnabled && rerollChance > 0f && _rng.NextDouble() < rerollChance)
                {
                    var next = _loadoutRerollResolver(this, _rng);
                    if (next.HasValue)
                    {
                        var r = next.Value;
                        var newDef = _tables.GetWeapon(r.Primary);
                        int slot = newDef.IsMelee ? 3 : (newDef.WeaponType == 0 ? 2 : 1);
                        int maxClip = slot == 3 ? 0 : (newDef.MaxClip > 0 ? newDef.MaxClip : 30);
                        Snap.CurrentWeapon = slot;
                        Snap.CurrentWeaponIndex = slot;
                        Snap.CurrentWeaponName = r.Primary;
                        Snap.CurrentWeaponSkinName = r.PrimarySkin;
                        Snap.MaxClip = maxClip;
                        Snap.CurrentClip = maxClip;
                        Snap.CurrentCarryClip = maxClip > 0 ? Math.Max(newDef.MaxCarryClip, maxClip * 4) : 0;
                        Snap.WeaponAccuracy = newDef.DefaultAccuracy;
                        SecondaryWeapon = r.Secondary;
                        SecondaryWeaponSkin = r.SecondarySkin;
                        MeleeWeapon = r.Melee;
                        MeleeWeaponSkin = r.MeleeSkin;
                        Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = Snap.ClientTime + 250;
                        rerolled = true;
                        Console.WriteLine(
                            $"[Bot] P{Id} ({Name}) respawn reroll -> primary={r.Primary}{(string.IsNullOrEmpty(r.PrimarySkin) ? "" : $"[{r.PrimarySkin}]")} secondary={r.Secondary ?? "none"} melee={r.Melee}");
                    }
                }
            }

            if (!rerolled && Snap.MaxClip > 0)
            {
                Snap.CurrentClip = Snap.MaxClip;
                Snap.CurrentCarryClip = Math.Max(Snap.CurrentCarryClip, Snap.MaxClip * 4);
            }
            Snap.FireAnimEndTime = 0f;
            Weapon.ResetPendingMelee();
            _brain?.Reset(Snap.ClientTime);
            _tacticalBrain?.OnRespawn(Snap.ClientTime);
            _encounterBrain?.Reset();
        }

        public void Tick(
            float dt,
            List<PlayerBasicInfo> allEntities,
            bool allowRespawn,
            float[]? objectivePoint = null,
            int serverTimeMs = 0,
            bool isBiohazardMode = false,
            Func<float, float, float, float, float, float, bool>? isSmokeBlocked = null,
            int respawnInvincibleMs = 0)
        {
            int frameMs = Math.Max(1, (int)(dt * 1000f));
            ShotThisTick = false;
            _isSmokeBlocked = isSmokeBlocked;
            Snap.ClientTime += frameMs;
            if (Snap.BlindRemainSec > 0f) Snap.BlindRemainSec = Math.Max(0f, Snap.BlindRemainSec - dt);
            if (Snap.InvincibleTime > 0) Snap.InvincibleTime = Math.Max(0, Snap.InvincibleTime - frameMs);

            if (Snap.IsDead)
            {
                if (ContactId != 0)
                {
                    _brain?.Reset(Snap.ClientTime);
                    _tacticalBrain?.Reset(Snap.ClientTime);
                }
                if (serverTimeMs > 0) G_Combat.AdvanceDeathClock(Snap, serverTimeMs);
                else Snap.DeadTimerMs += frameMs;
                _officialPhysics?.StepCorpse(Snap, frameMs);
                if (allowRespawn && Snap.DeadTimer >= G_Combat.RESPAWN_DELAY)
                {
                    if (_spawnResolver != null)
                    {
                        var sp = _spawnResolver(Id, Team, allEntities);
                        float rz = sp.Z;
                        if (_officialPhysics != null && _officialPhysics.IsReady &&
                            _officialPhysics.SampleGround(sp.X, sp.Y, sp.Z, out float gz))
                        {
                            rz = gz + 2f;
                        }
                        Respawn(sp.X, sp.Y, rz, sp.Yaw, invincibleMs: respawnInvincibleMs);
                    }
                    else
                    {
                        Respawn(invincibleMs: respawnInvincibleMs);
                    }
                }
                return;
            }

            Weapon.Tick(dt);
            Weapon.TickPendingMelee(frameMs, Snap, _officialPhysics, allEntities);
            CombatAnimation.Advance(Snap, frameMs, _tables);
            PlayerPredictionEngine.StepPunchAndDecay(Snap, frameMs);

            var wDef = _tables.GetWeapon(Snap.CurrentWeaponName);
            bool isBioInfected = isBiohazardMode && BiohazardRound.IsInfected(Snap);
            bool isBioHuman = isBiohazardMode && !isBioInfected;
            bool isMelee = isBioInfected || Snap.CurrentWeapon == 3 || wDef.IsMelee;

            UserCmd cmd = default;
            bool botFired = false;
            bool botHeavyMelee = false;

            if (IsStatic)
            {
                // 无 AI 站定测试靶子模式：跳过索敌、转身、移动、开火、换弹与跳跃，仅保留物理贴地、受击、死亡与重生
                _encounterBrain?.ResetStaticLock();
                Snap.ViewPitch = 0f;
                Snap.MovePitch = 0f;
                Snap.MoveYaw = Snap.ViewYaw;
                cmd.Yaw = Snap.ViewYaw;
                cmd.Pitch = 0f;
            }
            else
            {
                PlayerPredictionEngine.StepReload(Snap, wDef, reloadPressed: false, attackDown: false, _tables);
                PlayerPredictionEngine.StepSniperZoom(Snap, wDef, secondaryPressed: false, fired: false);

                cmd = _tacticalBrain != null
                    ? _tacticalBrain.Decide(wDef, dt, allEntities, objectivePoint, serverTimeMs, isMelee, isBioHuman, out botFired, out botHeavyMelee)
                    : _encounterBrain!.Decide(dt, allEntities, objectivePoint, wDef, isBioInfected, isBioHuman, isMelee, out botFired, out botHeavyMelee);
            }

            ShotThisTick = botFired;
            cmd.Yaw = Snap.ViewYaw;
            cmd.Pitch = Snap.ViewPitch;
            Snap.MovePitch = Snap.ViewPitch;
            bool isFwd = cmd.ForwardMove > 0.1f;
            bool isBwd = cmd.ForwardMove < -0.1f;
            bool isLeft = cmd.RightMove < -0.1f;
            bool isRight = cmd.RightMove > 0.1f;
            PlayerPredictionEngine.UpdateMoveYaw(Snap, Snap.ViewYaw, isFwd, isBwd, isLeft, isRight);

            float travelYaw = cmd.Yaw + MathF.Atan2(-cmd.RightMove, cmd.ForwardMove) * (180f / MathF.PI);
            if (!IsStatic &&
                cmd.ForwardMove * cmd.ForwardMove + cmd.RightMove * cmd.RightMove > 0.25f &&
                Snap.OnGround && !cmd.Jump &&
                !IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 52f, travelYaw, 75f) &&
                IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 125f, travelYaw, 120f) &&
                IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 170f, travelYaw, 100f))
            {
                cmd.Jump = true;
            }

            if (_officialPhysics != null && _officialPhysics.IsReady)
            {
                var moveWeapon = Snap.CurrentWeaponName == wDef.Name ? wDef : _tables.GetWeapon(Snap.CurrentWeaponName);
                int maxSpd = moveWeapon.GetMoveSpeed(Snap.Fov);
                var pyCmd = new ServerPyCmd
                {
                    Sequence = ++Snap.CmdSequence,
                    FrameInterval = frameMs,
                    MoveForward = 1014f * cmd.ForwardMove,
                    MoveRight = 1014f * cmd.RightMove,
                    IsForward = isFwd,
                    IsBackward = isBwd,
                    IsLeft = isLeft,
                    IsRight = isRight,
                    IsJump = cmd.Jump,
                    IsDuck = cmd.Duck,
                    CameraYaw = Snap.ViewYaw,
                    CameraPitch = Snap.ViewPitch
                };
                _officialPhysics.SyncPlayerBeingHit(Id, Snap.BeingHitTime);
                _officialPhysics.StepPlayer(Id, pyCmd, maxSpd);
                if (_officialPhysics.TryGetFullState(
                    Id,
                    out float px, out float py, out float pz,
                    out float vx, out float vy, out float vz,
                    out double vh, out int ds, out int dtime,
                    out bool og, out int gNum, out int v2d, out float stamina))
                {
                    Snap.PosX = px;
                    Snap.PosY = py;
                    Snap.PosZ = pz;
                    Snap.VelX = vx;
                    Snap.VelY = vy;
                    Snap.VelZ = vz;
                    Snap.ViewHeight = (float)vh;
                    Snap.DuckState = ds;
                    Snap.DuckTime = dtime;
                    Snap.OnGround = og;
                    Snap.GroundEntityNum = gNum;
                    Snap.Velocity2D = v2d;
                    Snap.Stamina = stamina;
                    Snap.BeingHitTime = _officialPhysics.GetPlayerBeingHitTime(Id);
                    Snap.Moving = v2d > 10;
                    PlayerPredictionEngine.UpdateLegsAnimAndSpeedTime(Snap, og, ds, v2d, false, isBwd, frameMs);
                }
            }
            else
            {
                if (Snap.BeingHitTime > 0) Snap.BeingHitTime = Math.Max(0, Snap.BeingHitTime - frameMs);
                G_Active.ClientThink(Physics, Snap, cmd, dt);
            }

            if (Snap.IsDead)
            {
                return;
            }

            if (botFired)
            {
                Snap.InvincibleTime = 0;
                // 驱动客户端 EventsPlaySystem 播放第三人称 3D 开火/挥刀音效与枪口火焰
                Snap.QueueEvent(botHeavyMelee ? 11 : 1);

                if (Snap.CurrentWeaponName == wDef.Name)
                {
                    int savedView = Snap.ViewAnim;
                    int savedViewRem = Snap.ViewAnimRemainMs;
                    float savedViewSpd = Snap.ViewAnimSpeed;
                    int savedLeftView = Snap.LeftViewAnim;
                    float savedLeftSpd = Snap.LeftViewAnimSpeed;
                    int savedTorso = Snap.TorsoAnim;
                    float savedTorsoStart = Snap.TorsoAnimStartTime;
                    int savedTorsoRem = Snap.TorsoAnimRemainMs;
                    float savedNextAtk = Snap.NextAttackTimer;
                    float savedNextSecAtk = Snap.NextSecondaryAttackTimer;
                    int savedShots = Snap.ShotsFired;
                    bool savedDelayFire = Snap.DelayFire;

                    Snap.ShotsFired = Math.Max(0, savedShots - 1);
                    PlayerPredictionEngine.StepWeaponIdleAndAccuracy(Snap, wDef, cmd.Attack, fired: true, isSecondary: botHeavyMelee, skipPistolAccuracy: true);

                    Snap.ShotsFired = savedShots;
                    Snap.DelayFire = savedDelayFire;
                    Snap.ViewAnim = savedView;
                    Snap.ViewAnimRemainMs = savedViewRem;
                    Snap.ViewAnimSpeed = savedViewSpd;
                    Snap.LeftViewAnim = savedLeftView;
                    Snap.LeftViewAnimSpeed = savedLeftSpd;
                    Snap.TorsoAnim = savedTorso;
                    Snap.TorsoAnimStartTime = savedTorsoStart;
                    Snap.TorsoAnimRemainMs = savedTorsoRem;
                    Snap.NextAttackTimer = savedNextAtk;
                    Snap.NextSecondaryAttackTimer = savedNextSecAtk;
                }
            }
            else if (Snap.CurrentWeaponName == wDef.Name)
            {
                PlayerPredictionEngine.StepWeaponIdleAndAccuracy(Snap, wDef, cmd.Attack, fired: false, isSecondary: false);
            }

            int animClockMs = serverTimeMs > 0 ? serverTimeMs : Snap.ClientTime;
            float nowSec = animClockMs / 1000f;
            if (botFired)
            {
                bool useSecondary = botHeavyMelee;
                string torsoAction = useSecondary ? "TORSO_SECONDARY_ATTACK" : "TORSO_ATTACK";
                int minDurMs = useSecondary ? 850 : (isMelee ? 400 : 240);
                int viewAnimMs = PlayerPredictionEngine.GetDefaultViewAnimDurationMs(wDef,
                    useSecondary ? 20 : (isMelee ? 31 : 15));
                int torsoAnimMs = _tables.GetTorsoAnimationDuration(Snap.Career, wDef, torsoAction);
                int durMs = Math.Max(minDurMs, torsoAnimMs > 0 ? torsoAnimMs : viewAnimMs);
                Snap.TorsoAnim = useSecondary ? 20 : 15;
                Snap.TorsoAnimStartTime = animClockMs;
                Snap.TorsoAnimRemainMs = durMs;
                Snap.FireAnimEndTime = nowSec + durMs / 1000f;
            }
            else if (Snap.IsStartReload)
            {
                int remainReloadMs = Snap.ReloadEndTime > Snap.ClientTime ? (int)(Snap.ReloadEndTime - Snap.ClientTime) : 0;
                if (Snap.TorsoAnim != 17 || Snap.TorsoAnimRemainMs <= 0)
                {
                    int torsoReloadMs = _tables.GetTorsoAnimationDuration(Snap.Career, wDef, "TORSO_RELOAD");
                    Snap.TorsoAnim = 17;
                    Snap.TorsoAnimStartTime = animClockMs;
                    Snap.TorsoAnimRemainMs = Math.Max(200, remainReloadMs > 0 ? remainReloadMs : (torsoReloadMs > 0 ? torsoReloadMs : 1500));
                }
                else
                {
                    Snap.TorsoAnimRemainMs = Math.Max(Snap.TorsoAnimRemainMs, Math.Max(200, remainReloadMs));
                }
                Snap.FireAnimEndTime = nowSec + 0.2f;
            }
            else if (Snap.TorsoAnimRemainMs <= 0 && nowSec >= Snap.FireAnimEndTime && Snap.TorsoAnim != 13)
            {
                Snap.TorsoAnim = 13;
                Snap.TorsoAnimStartTime = animClockMs;
                Snap.TorsoAnimRemainMs = 0;
            }
        }

        internal bool HasDirectSight(Vector3f from, Vector3f to)
        {
            if (Snap.BlindRemainSec > 0f) return false;
            if (_officialPhysics != null && _officialPhysics.IsReady
                && (!_officialPhysics.TraceRayClear(from.X, from.Y, from.Z, to.X, to.Y, to.Z, out _)
                    || _officialPhysics.Industrial?.BlocksRay(from, to) == true))
            {
                return false;
            }
            if (_isSmokeBlocked != null && _isSmokeBlocked(from.X, from.Y, from.Z, to.X, to.Y, to.Z))
            {
                return false;
            }
            return true;
        }

        internal bool IsRayClear2D(float x, float y, float z, float yawDeg, float dist)
        {
            if (_officialPhysics == null || !_officialPhysics.IsReady) return true;
            float rad = yawDeg * (float)Math.PI / 180f;
            float tx = x + (float)Math.Cos(rad) * dist;
            float ty = y + (float)Math.Sin(rad) * dist;
            return _officialPhysics.TraceRayClear(x, y, z, tx, ty, z, out _);
        }

        internal float FindClearSteerOffset(float baseYaw, bool forceChange)
        {
            float sign = _wallFollowSign;
            float[] candidates = forceChange
                ? new[] { 90f * sign, 125f * sign, 55f * sign, -90f * sign, -125f * sign, 180f }
                : new[] { 40f * sign, 75f * sign, 110f * sign, -40f * sign, -75f * sign, -110f * sign, 145f * sign, -145f * sign, 180f };

            float bestOffset = candidates[0];
            float bestScore = -1f;
            foreach (float off in candidates)
            {
                float yaw = baseYaw + off;
                float rad = yaw * (float)Math.PI / 180f;
                float tx = Snap.PosX + (float)Math.Cos(rad) * 380f;
                float ty = Snap.PosY + (float)Math.Sin(rad) * 380f;
                float frac = 1f;
                bool clear = _officialPhysics == null || !_officialPhysics.IsReady ||
                             _officialPhysics.TraceRayClear(Snap.PosX, Snap.PosY, Snap.PosZ + 70f, tx, ty, Snap.PosZ + 70f, out frac);
                if (clear) return off;
                if (frac > bestScore)
                {
                    bestScore = frac;
                    bestOffset = off;
                }
            }
            return bestOffset;
        }

        internal static float NormalizeAngle(float angle)
        {
            while (angle > 180f) angle -= 360f;
            while (angle < -180f) angle += 360f;
            return angle;
        }
    }
}

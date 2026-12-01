using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.GameModes;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// 服务端权威人机 AI（融合 S1 拟人决策大脑 PlayerBotBrain、掩体换弹、巡逻寻路，
    /// 以及本地 static/peaceful 模式、闪光/烟雾视线、近战延迟挥砍与受击减速同步）
    /// </summary>
    public sealed class BotAgent
    {
        // Distances used by bot decisions only. Damage and ballistics use WeaponDef.
        private const float CloseEngagementDistance = 650f;
        private const float MaxEngagementDistance = 6500f;

        // Keep the normal torso aim point; use the lower native eye height
        // when the opponent crouches so the sight ray stays inside the hull.
        private static float BodyAimZ(PlayerBasicInfo player) => player.PosZ + Math.Min(120f, player.ViewHeight);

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
        private readonly string _difficulty;
        private readonly string _botMode;
        private readonly bool _encounterBehavior;
        private readonly float _spawnX;
        private readonly float _spawnY;
        private readonly float _spawnZ;
        private readonly float _spawnYaw;

        public string BotMode => _botMode;
        public bool IsStatic => _botMode == "static";
        public bool IsPeaceful => _botMode == "peaceful";

        internal int ContactId => (_brain?.Target?.Id).GetValueOrDefault();
        internal int ContactAgeMs => _brain != null && ContactId != 0 ? Snap.ClientTime - _brain.SeenAt : 0;
        internal int BurstNumber => _brain?.BurstNumber ?? 0;
        internal bool ShotThisTick { get; private set; }
        internal int RecoveryCount { get; private set; }

        private float _targetLockTime;
        private int _visibleTargetId;
        private float _strafeTimer;
        private float _strafeDuration = 0.65f;
        private float _strafeDir = 1f;
        private float _burstTimer;
        private float _burstCooldown;
        private float _stuckTimer;
        private float _lastCheckX;
        private float _lastCheckY;
        private float _steerYawOffset;
        private float _steerHoldTimer;
        private float _wallFollowSign;
        private List<int> _navPath = new List<int>();
        private int _navPathIdx;
        private float _navRecalcTimer;

        private readonly Random _rng;
        private readonly PlayerBotBrain? _brain;
        private readonly Func<Vector3f, Vector3f, bool> _lineOfSight;
        private Func<float, float, float, float, float, float, bool>? _isSmokeBlocked;
        private Vector3f? _patrolGoal;
        private int _lastPatrolNode = -1;
        private int _newGoalAt;
        private int _lastProgressAt;
        private Vector3f _lastProgress;
        private Vector3f? _cover;
        private Vector3f _pathGoal;
        private float _steeringFromYaw;
        private float _steeringToYaw;
        private int _steeringUntil;
        private int _nextCoverCheck;
        private readonly float _rifleDistance;
        private (string Name, string Skin, int Slot, int Index, int Clip)? _emptyGun;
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
            bool encounterBehavior = false)
        {
            Id = id;
            Team = team;
            Name = name;
            _tables = tables;
            _officialPhysics = officialPhysics;
            _navGraph = navGraph;
            _freeForAll = freeForAll;
            _difficulty = ServerConfig.NormalizeBotDifficulty(difficulty) ?? "normal";
            _botMode = ServerConfig.NormalizeBotMode(botMode) ?? "combat";
            _encounterBehavior = encounterBehavior;
            _spawnX = x;
            _spawnY = y;
            _spawnZ = z;
            _spawnYaw = yaw;
            _lastCheckX = x;
            _lastCheckY = y;
            _wallFollowSign = (id & 1) == 0 ? 1f : -1f;

            int botSeed = unchecked(seed ^ (id * 265443576));
            _rng = new Random(botSeed);
            if (!encounterBehavior)
            {
                _brain = new PlayerBotBrain(id, _rng, BotProfile.For(_difficulty));
                _brain.Reset(0);
                _rifleDistance = 1400 + _rng.Next(801);
            }
            _lineOfSight = HasDirectSight;

            var wDef = tables.GetWeapon(weapon);
            int slot = (isMeleeOnly || (wDef?.IsMelee ?? false)) ? 3 : 1;
            int maxClip = wDef?.MaxClip ?? (slot == 3 ? 0 : 30);

            Snap = new PlayerBasicInfo
            {
                Id = id,
                Team = team,
                PlayerName = name,
                Career = career,
                Hp = 100,
                MaxHp = 100,
                Zhuangjia = 100,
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
                CurrentCarryClip = maxClip * 4,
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
            Snap.CurrentWeapon = 3;
            Snap.CurrentWeaponIndex = 3;
            Snap.CurrentWeaponName = string.IsNullOrWhiteSpace(def.Name) ? "dagger" : def.Name;
            Snap.CurrentWeaponSkinName = "";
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

        public void NotifyDamaged(int clientTime, PlayerBasicInfo attacker)
        {
            _brain?.NotifyDamaged(clientTime, Snap, attacker);
            if (!Snap.IsStartReload && _brain?.Target == null)
            {
                _cover = null;
            }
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
            Snap.Zhuangjia = 100;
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

            if (_emptyGun.HasValue && Snap.CurrentWeaponName == "dagger")
            {
                (Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName, Snap.CurrentWeapon, Snap.CurrentWeaponIndex, Snap.MaxClip) = _emptyGun.Value;
                Snap.WeaponAccuracy = _tables.GetWeapon(Snap.CurrentWeaponName).DefaultAccuracy;
            }
            _emptyGun = null;

            if (Snap.MaxClip > 0)
            {
                Snap.CurrentClip = Snap.MaxClip;
                Snap.CurrentCarryClip = Math.Max(Snap.CurrentCarryClip, Snap.MaxClip * 4);
            }
            Snap.FireAnimEndTime = 0f;
            Weapon.ResetPendingMelee();
            _brain?.Reset(Snap.ClientTime);
            _cover = null;
            _patrolGoal = null;
            _lastPatrolNode = -1;
            _newGoalAt = 0;
            _lastProgressAt = 0;
            _nextCoverCheck = 0;
            _steeringUntil = 0;
            _steerHoldTimer = 0f;
            _navPath.Clear();
            _navPathIdx = 0;
            _navRecalcTimer = 0f;
            _targetLockTime = 0f;
            _visibleTargetId = 0;
            _burstTimer = 0f;
            _burstCooldown = 0f;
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
                }
                if (serverTimeMs > 0) G_Combat.AdvanceDeathClock(Snap, serverTimeMs);
                else Snap.DeadTimerMs += frameMs;
                _officialPhysics?.StepCorpse(Snap, frameMs);
                if (allowRespawn && Snap.DeadTimer >= G_Combat.RESPAWN_DELAY)
                {
                    Respawn(invincibleMs: respawnInvincibleMs);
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
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                _burstTimer = 0f;
                _burstCooldown = 0f;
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

                cmd = _brain != null
                    ? DecidePlayerBot(_brain, wDef, dt, allEntities, objectivePoint, isMelee, isBioHuman, out botFired, out botHeavyMelee)
                    : DecideEncounter(dt, allEntities, objectivePoint, wDef, isBioInfected, isBioHuman, isMelee, out botFired, out botHeavyMelee);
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

        private UserCmd DecidePlayerBot(
            PlayerBotBrain brain,
            Config.WeaponDef weapon,
            float dt,
            List<PlayerBasicInfo> players,
            float[]? objective,
            bool melee,
            bool bioHuman,
            out bool fired,
            out bool heavy)
        {
            int clientTime = Snap.ClientTime;
            UserCmd cmd = default;
            fired = false;
            heavy = false;

            if (objective != null && objective.Length >= 4 && objective[3] > 0.5f)
            {
                brain.Lose(clientTime);
                _lastProgressAt = 0;
                return cmd;
            }

            brain.Observe(clientTime, Snap, players, _freeForAll, _lineOfSight);
            bool hasTarget = brain.Target != null;
            Vector3f here = PlayerBotBrain.Feet(Snap);
            float dist2D = (brain.LastKnownPosition - here).Length2D();
            bool isSniper = !melee && weapon.WeaponType == 5;
            bool isShotgun = !melee && weapon.WeaponType == 6;
            float engagementRange = Math.Min(weapon.ShotDistance, isShotgun ? CloseEngagementDistance : MaxEngagementDistance);
            bool lowAmmo = !melee && Snap.MaxClip > 0 && Snap.CurrentClip <= Math.Max(2, Snap.MaxClip / 6) && Snap.CurrentCarryClip > 0;

            _strafeTimer += dt;
            if (_strafeTimer >= _strafeDuration)
            {
                _strafeTimer = 0f;
                _strafeDir = -_strafeDir;
                _strafeDuration = 0.5f + _rng.NextSingle() * 0.55f;
            }

            if (!lowAmmo && !Snap.IsStartReload)
            {
                _cover = null;
            }
            else if (hasTarget && !_cover.HasValue && clientTime >= _nextCoverCheck)
            {
                _nextCoverCheck = clientTime + 600;
                _cover = FindLocalCover(here, brain.LastKnownPosition);
            }

            if (lowAmmo)
            {
                bool shouldReload = !hasTarget
                    || (_cover.HasValue && (_cover.Value - here).Length2D() < 85f)
                    || (dist2D > 500f && Snap.CurrentClip == 0);
                if (shouldReload)
                {
                    PlayerPredictionEngine.StepReload(Snap, weapon, reloadPressed: true, attackDown: false, _tables);
                }
            }

            if (!melee && Snap.CurrentClip == 0 && Snap.CurrentCarryClip == 0 && weapon.MaxClip > 0 && _tables.HasWeaponDefinition("dagger"))
            {
                _emptyGun = (Snap.CurrentWeaponName, Snap.CurrentWeaponSkinName, Snap.CurrentWeapon, Snap.CurrentWeaponIndex, Snap.MaxClip);
                Weapon.ResetPendingMelee();
                Snap.CurrentWeapon = 3;
                Snap.CurrentWeaponIndex = 3;
                Snap.CurrentWeaponName = "dagger";
                Snap.CurrentWeaponSkinName = "";
                Snap.MaxClip = 0;
                Snap.NextAttackTimer = Snap.NextSecondaryAttackTimer = clientTime + 250;
                Snap.Fov = Snap.LastFov = 90;
                Snap.ResumeZoom = false;
                return cmd;
            }

            Vector3f? goal = null;
            float moveScale = 0.8f;
            float desiredRange = isSniper
                ? engagementRange
                : Math.Min(engagementRange, isShotgun ? engagementRange * 0.84f : _rifleDistance);

            if (_cover.HasValue)
            {
                goal = _cover.Value;
            }
            else if (hasTarget && ((melee && dist2D > 100f) || (!melee && dist2D > desiredRange)))
            {
                goal = brain.LastKnownPosition;
            }
            else if (!hasTarget && brain.HasMemory(clientTime))
            {
                goal = brain.LastKnownPosition;
                moveScale = 0.72f;
            }
            else if (!hasTarget && objective != null && objective.Length >= 3)
            {
                goal = new Vector3f(objective[0], objective[1], objective[2]);
            }
            else if (!hasTarget)
            {
                goal = Patrol(here, clientTime);
            }

            float? walkYaw = goal.HasValue
                ? WalkYaw(here, goal.Value, clientTime, dt, !hasTarget || _cover.HasValue)
                : null;
            if (!walkYaw.HasValue)
            {
                _lastProgressAt = 0;
            }

            float aimYaw;
            float aimPitch;
            if (hasTarget)
            {
                (aimYaw, aimPitch) = brain.Aim(clientTime, Snap);
            }
            else if (brain.HasMemory(clientTime))
            {
                Vector3f threatPos = brain.LastKnownPosition + new Vector3f(0f, 0f, Math.Min(120f, Snap.ViewHeight));
                (aimYaw, aimPitch) = PlayerBotBrain.Angles(threatPos - PlayerBotBrain.Eye(Snap));
                aimPitch = Math.Clamp(aimPitch, -45f, 45f);
            }
            else
            {
                aimYaw = walkYaw ?? (Snap.ViewYaw + _strafeDir * 45f);
                aimPitch = 0f;
            }
            brain.Turn(Snap, aimYaw, aimPitch, dt);

            if (walkYaw.HasValue)
            {
                float relRad = PlayerBotBrain.Wrap(walkYaw.Value - Snap.ViewYaw) * (MathF.PI / 180f);
                cmd.ForwardMove = MathF.Cos(relRad) * moveScale;
                cmd.RightMove = -MathF.Sin(relRad) * moveScale;
            }
            else if (hasTarget && !isSniper && !Snap.IsStartReload)
            {
                bool steady = !melee && !isShotgun && dist2D > 900f && brain.SteadyForBurst(clientTime);
                cmd.RightMove = steady ? 0f : _strafeDir * (melee ? 0.26f : 0.52f);
                if (bioHuman && dist2D < 380f)
                {
                    cmd.ForwardMove = -0.8f;
                }
            }

            if (IsPeaceful || !hasTarget || _cover.HasValue || Snap.IsStartReload || Weapon.HasPendingMelee)
            {
                return cmd;
            }
            if (melee ? dist2D > 195f : dist2D > engagementRange)
            {
                return cmd;
            }
            if (isSniper)
            {
                bool grounded = _officialPhysics?.IsReady == true ? Snap.OnGround : Physics.IsOnGround;
                float speed2D = _officialPhysics?.IsReady == true ? Snap.Velocity2D : Physics.Velocity.Length2D();
                if (!grounded || speed2D > 10f)
                {
                    return cmd;
                }
            }

            if (!brain.PullTrigger(clientTime)
                || (!melee && clientTime < Snap.NextAttackTimer)
                || (melee && clientTime < Math.Min(Snap.NextAttackTimer, Snap.NextSecondaryAttackTimer))
                || !brain.Ready(clientTime, Snap, aimYaw, aimPitch, melee ? 10f : (isSniper ? 1.5f : 3f), _lineOfSight))
            {
                return cmd;
            }

            if (isSniper && Snap.Fov >= 90 && Snap.CurrentClip > 0)
            {
                if (!Snap.ResumeZoom)
                {
                    PlayerPredictionEngine.StepSniperZoom(Snap, weapon, secondaryPressed: true, fired: false);
                    brain.Scoped(clientTime);
                }
                return cmd;
            }

            bool singleShot = melee || isSniper || isShotgun || weapon.UsesPistolTrigger || (weapon.Ballistics?.SingleShot ?? false);
            heavy = melee && _rng.NextSingle() < 0.3f;
            cmd.Attack = !heavy;
            cmd.Attack2 = heavy;
            Weapon.TryFireEx(
                Snap,
                Physics,
                cmd.Attack,
                cmd.Attack2,
                _tables,
                _officialPhysics,
                _freeForAll,
                players,
                out fired,
                out _,
                requireDirectSight: !_encounterBehavior);
            if (fired)
            {
                G_Weapon.ApplyPostFireState(Snap, _tables, weapon, weapon.Name, melee, heavy);
                brain.Fired(clientTime, singleShot);
                if (isSniper && Snap.CurrentWeaponName == weapon.Name)
                {
                    PlayerPredictionEngine.StepSniperZoom(Snap, weapon, secondaryPressed: false, fired: true);
                }
            }
            return cmd;
        }

        private bool HasDirectSight(Vector3f from, Vector3f to)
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

        private Vector3f? FindLocalCover(Vector3f here, Vector3f threat)
        {
            if (_navGraph == null || !_navGraph.TryGetNode(_navGraph.FindNearestNode(here.X, here.Y, here.Z), out var node))
            {
                return null;
            }
            Vector3f threatEye = threat + new Vector3f(0f, 0f, 120f);
            foreach (int neighbor in node.Neighbors)
            {
                if (_navGraph.TryGetNode(neighbor, out var neighborNode))
                {
                    var candidate = new Vector3f(neighborNode.X, neighborNode.Y, neighborNode.Z);
                    if (HasDirectSight(here + new Vector3f(0f, 0f, 70f), candidate + new Vector3f(0f, 0f, 70f))
                        && !HasDirectSight(threatEye, candidate + new Vector3f(0f, 0f, 125f)))
                    {
                        return candidate;
                    }
                }
            }
            return null;
        }

        private Vector3f Patrol(Vector3f here, int now)
        {
            if (_patrolGoal.HasValue && now < _newGoalAt && (here - _patrolGoal.Value).Length2D() > 90f)
            {
                return _patrolGoal.Value;
            }
            _newGoalAt = now + 2000 + _rng.Next(1000);
            if (_navGraph != null)
            {
                int currentNodeId = _navGraph.FindNearestNode(here.X, here.Y, here.Z);
                if (_navGraph.TryGetNode(currentNodeId, out var node) && node.Neighbors.Count > 0)
                {
                    var forwardNeighbors = new List<int>(node.Neighbors.Count);
                    var nonBackNeighbors = new List<int>(node.Neighbors.Count);
                    for (int i = 0; i < node.Neighbors.Count; i++)
                    {
                        int nid = node.Neighbors[i];
                        if (nid == _lastPatrolNode || !_navGraph.TryGetNode(nid, out var candidate)) continue;
                        nonBackNeighbors.Add(nid);
                        float candidateYaw = PlayerBotBrain.Angles(new Vector3f(candidate.X - here.X, candidate.Y - here.Y, 0f)).Yaw;
                        if (Math.Abs(PlayerBotBrain.Wrap(candidateYaw - Snap.ViewYaw)) <= 105f)
                        {
                            forwardNeighbors.Add(nid);
                        }
                    }

                    int chosenId = forwardNeighbors.Count > 0
                        ? forwardNeighbors[_rng.Next(forwardNeighbors.Count)]
                        : nonBackNeighbors.Count > 0
                            ? nonBackNeighbors[_rng.Next(nonBackNeighbors.Count)]
                            : node.Neighbors[_rng.Next(node.Neighbors.Count)];

                    if (_navGraph.TryGetNode(chosenId, out var nextNode))
                    {
                        _lastPatrolNode = currentNodeId;
                        _patrolGoal = new Vector3f(nextNode.X, nextNode.Y, nextNode.Z);
                        return _patrolGoal.Value;
                    }
                }
            }
            {
                float yaw = Snap.ViewYaw + _rng.Next(-70, 71);
                if (!IsRayClear2D(here.X, here.Y, here.Z + 70f, yaw, 420f))
                {
                    yaw += FindClearSteerOffset(yaw, forceChange: false);
                }
                float rad = yaw * (MathF.PI / 180f);
                _patrolGoal = here + new Vector3f(MathF.Cos(rad), MathF.Sin(rad), 0f) * 540f;
            }
            return _patrolGoal.Value;
        }

        private float? WalkYaw(Vector3f here, Vector3f goal, int now, float dt, bool needsPath)
        {
            Vector3f offset = goal - here;
            if (offset.Length2D() < 85f && Math.Abs(offset.Z) < 160f)
            {
                return null;
            }
            float directYaw = PlayerBotBrain.Angles(offset).Yaw;
            if (now - _lastProgressAt >= 700)
            {
                bool stuck = _lastProgressAt != 0 && (here - _lastProgress).Length2D() < 45f;
                _lastProgressAt = now;
                _lastProgress = here;
                if (stuck)
                {
                    RecoveryCount++;
                    _patrolGoal = null;
                    _cover = null;
                    _navPath.Clear();
                    _steerYawOffset = FindClearSteerOffset(directYaw, forceChange: true);
                    _steerHoldTimer = 0.65f;
                }
            }
            if (_steerHoldTimer > 0f)
            {
                _steerHoldTimer -= dt;
                return directYaw + _steerYawOffset;
            }
            if (needsPath && _navGraph != null && _navGraph.NodeCount > 0)
            {
                _navRecalcTimer -= dt;
                if (_navRecalcTimer <= 0f || (_pathGoal - goal).Length() > 260f)
                {
                    _navRecalcTimer = 0.75f + (Id % 7) * 0.05f;
                    _pathGoal = goal;
                    if (offset.Length2D() <= 420f && Math.Abs(offset.Z) < 65f
                        && HasDirectSight(here + new Vector3f(0f, 0f, 70f), goal + new Vector3f(0f, 0f, 70f)))
                    {
                        _navPath.Clear();
                    }
                    else
                    {
                        _navPath = _navGraph.FindPath(here.X, here.Y, here.Z, goal.X, goal.Y, goal.Z);
                    }
                    _navPathIdx = 0;
                }
                while (_navPathIdx < _navPath.Count && _navGraph.TryGetNode(_navPath[_navPathIdx], out var node))
                {
                    Vector3f wpOffset = new Vector3f(node.X, node.Y, node.Z) - here;
                    if (wpOffset.Length2D() >= 95f || Math.Abs(wpOffset.Z) >= 150f)
                    {
                        return PlayerBotBrain.Angles(wpOffset).Yaw;
                    }
                    _navPathIdx++;
                }
            }
            if (now >= _steeringUntil || Math.Abs(PlayerBotBrain.Wrap(directYaw - _steeringFromYaw)) > 22f)
            {
                _steeringFromYaw = directYaw;
                _steeringToYaw = IsRayClear2D(here.X, here.Y, here.Z + 70f, directYaw, 200f)
                    ? 0f
                    : FindClearSteerOffset(directYaw, forceChange: false);
                _steeringUntil = now + 110 + (Id % 5) * 7;
            }
            return directYaw + _steeringToYaw;
        }

        private UserCmd DecideEncounter(
            float dt,
            List<PlayerBasicInfo> allEntities,
            float[]? objectivePoint,
            Config.WeaponDef wDef,
            bool isBioInfected,
            bool isBioHuman,
            bool isMelee,
            out bool botFired,
            out bool botHeavyMelee)
        {
            PlayerBasicInfo? bestVisibleTarget = null;
            float bestVisibleDistSq = float.MaxValue;
            PlayerBasicInfo? bestAnyTarget = null;
            float bestAnyDistSq = float.MaxValue;
            float muzzleZ = Snap.PosZ + Snap.ViewHeight;
            var eyePos = new Vector3f(Snap.PosX, Snap.PosY, muzzleZ);

            for (int i = 0; i < allEntities.Count; i++)
            {
                var e = allEntities[i];
                if (e.Id == Id || e.IsDead) continue;
                if (!_freeForAll && e.Team == Team) continue;

                float dx = e.PosX - Snap.PosX;
                float dy = e.PosY - Snap.PosY;
                float dz = e.PosZ - Snap.PosZ;
                float distSq = dx * dx + dy * dy + dz * dz;

                if (distSq < bestAnyDistSq)
                {
                    bestAnyDistSq = distSq;
                    bestAnyTarget = e;
                }

                if (distSq < bestVisibleDistSq && HasDirectSight(eyePos, new Vector3f(e.PosX, e.PosY, BodyAimZ(e))))
                {
                    bestVisibleDistSq = distSq;
                    bestVisibleTarget = e;
                }
            }

            PlayerBasicInfo? bestTarget = bestVisibleTarget ?? bestAnyTarget;

            if (!wDef.IsMelee && Snap.CurrentCarryClip <= 0)
            {
                Snap.CurrentCarryClip = Math.Max(30, Snap.MaxClip * 4);
            }

            bool isSniper = !isMelee && wDef.WeaponType == 5;
            bool isShotgun = !isMelee && wDef.WeaponType == 6;
            UserCmd cmd = default;
            botFired = false;
            botHeavyMelee = false;

            bool holdObjective = objectivePoint != null && objectivePoint.Length >= 4 && objectivePoint[3] > 0.5f;
            if (holdObjective)
            {
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                cmd.ForwardMove = 0f;
                cmd.RightMove = 0f;
                return cmd;
            }

            if (bestTarget != null)
            {
                float dx = bestTarget.PosX - Snap.PosX;
                float dy = bestTarget.PosY - Snap.PosY;
                float targetZ = BodyAimZ(bestTarget);
                float dz = targetZ - muzzleZ;
                float dist2D = (float)Math.Sqrt(dx * dx + dy * dy);

                float desiredYaw = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                float desiredPitch = (float)(Math.Atan2(dz, Math.Max(1f, dist2D)) * 180.0 / Math.PI);

                bool hasLos = HasDirectSight(eyePos, new Vector3f(bestTarget.PosX, bestTarget.PosY, targetZ));
                if (!hasLos || bestTarget.Id != _visibleTargetId)
                {
                    _visibleTargetId = hasLos ? bestTarget.Id : 0;
                    _targetLockTime = 0f;
                }

                float engagementRange = Math.Min(wDef.ShotDistance,
                    isShotgun ? CloseEngagementDistance : MaxEngagementDistance);
                bool holdSniperPosition = isSniper && hasLos && dist2D < engagementRange && objectivePoint == null;

                _strafeTimer += dt;
                if (_strafeTimer >= _strafeDuration)
                {
                    _strafeTimer = 0f;
                    _strafeDir = -_strafeDir;
                    _strafeDuration = 0.45f + (float)_rng.NextDouble() * 0.50f;
                }

                if (_steerHoldTimer > 0f) _steerHoldTimer = Math.Max(0f, _steerHoldTimer - dt);

                _stuckTimer += dt;
                if (_stuckTimer >= 0.75f)
                {
                    float moved = Math.Abs(Snap.PosX - _lastCheckX) + Math.Abs(Snap.PosY - _lastCheckY);
                    _lastCheckX = Snap.PosX;
                    _lastCheckY = Snap.PosY;
                    _stuckTimer = 0f;
                    if (!holdSniperPosition && moved < 55f && dist2D > 160f)
                    {
                        _wallFollowSign = -_wallFollowSign;
                        _steerYawOffset = FindClearSteerOffset(desiredYaw, forceChange: true);
                        _steerHoldTimer = 2.4f;
                        cmd.Jump = _rng.NextDouble() < 0.45;
                    }
                }

                float goalX = bestTarget.PosX, goalY = bestTarget.PosY, goalZ = bestTarget.PosZ;
                if (objectivePoint != null && objectivePoint.Length >= 3 && !hasLos && dist2D > 600f)
                {
                    goalX = objectivePoint[0];
                    goalY = objectivePoint[1];
                    goalZ = objectivePoint[2];
                }
                float goalYaw = (float)(Math.Atan2(goalY - Snap.PosY, goalX - Snap.PosX) * 180.0 / Math.PI);

                float navYaw = goalYaw;
                bool usedNavNode = false;
                bool steeringAroundObstacle = false;
                if (_steerHoldTimer > 1.2f)
                {
                    navYaw = goalYaw + _steerYawOffset;
                    usedNavNode = true;
                    steeringAroundObstacle = true;
                }
                else if (_navGraph != null && _navGraph.NodeCount > 0 && !hasLos)
                {
                    _navRecalcTimer -= dt;
                    if (_navRecalcTimer <= 0f || _navPathIdx >= _navPath.Count)
                    {
                        _navRecalcTimer = 0.85f + (Id % 5) * 0.12f;
                        _navPath = _navGraph.FindPath(Snap.PosX, Snap.PosY, Snap.PosZ, goalX, goalY, goalZ);
                        _navPathIdx = 0;
                    }
                    while (_navPathIdx < _navPath.Count && _navGraph.TryGetNode(_navPath[_navPathIdx], out var wp))
                    {
                        float wdx = wp.X - Snap.PosX, wdy = wp.Y - Snap.PosY;
                        if (wdx * wdx + wdy * wdy < 130f * 130f && Math.Abs(wp.Z - Snap.PosZ) < 160f)
                        {
                            _navPathIdx++;
                            continue;
                        }
                        navYaw = (float)(Math.Atan2(wdy, wdx) * 180.0 / Math.PI);
                        usedNavNode = true;
                        break;
                    }
                }

                if (!usedNavNode && (!hasLos || dist2D > 260f))
                {
                    if (_steerHoldTimer > 0f && !IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 70f, goalYaw, 420f))
                    {
                        float curFollow = goalYaw + _steerYawOffset;
                        if (!IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 70f, curFollow, 140f))
                        {
                            _steerYawOffset = FindClearSteerOffset(goalYaw, forceChange: false);
                        }
                        navYaw = goalYaw + _steerYawOffset;
                        steeringAroundObstacle = true;
                    }
                    else if (!IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 70f, goalYaw, 200f))
                    {
                        _steerYawOffset = FindClearSteerOffset(goalYaw, forceChange: false);
                        _steerHoldTimer = 2.2f;
                        navYaw = goalYaw + _steerYawOffset;
                        steeringAroundObstacle = true;
                    }
                }

                float aimTargetYaw = hasLos ? desiredYaw : navYaw;
                float deltaAimYaw = NormalizeAngle(aimTargetYaw - Snap.ViewYaw);
                float turnSpeed = _difficulty == "hard" ? 720f : (_difficulty == "easy" ? 240f : 460f);
                float maxStepYaw = turnSpeed * dt;
                Snap.ViewYaw = Math.Abs(deltaAimYaw) <= maxStepYaw
                    ? aimTargetYaw
                    : Snap.ViewYaw + Math.Sign(deltaAimYaw) * maxStepYaw;

                float aimPitch = hasLos ? desiredPitch : 0f;
                float deltaPitch = aimPitch - Snap.ViewPitch;
                float maxStepPitch = (turnSpeed * 0.7f) * dt;
                Snap.ViewPitch = Math.Abs(deltaPitch) <= maxStepPitch
                    ? aimPitch
                    : Snap.ViewPitch + Math.Sign(deltaPitch) * maxStepPitch;
                Snap.MoveYaw = Snap.ViewYaw;
                Snap.MovePitch = Snap.ViewPitch;

                float losYawDiff = Math.Abs(NormalizeAngle(desiredYaw - Snap.ViewYaw));

                if (isMelee)
                {
                    if (!IsPeaceful && !Weapon.HasPendingMelee && dist2D <= 195f && losYawDiff < 38f && hasLos)
                    {
                        bool heavy = _rng.NextDouble() < (_difficulty == "hard" ? 0.50 : 0.35);
                        cmd.Attack = !heavy;
                        cmd.Attack2 = heavy;
                        Weapon.TryFireEx(
                            Snap,
                            Physics,
                            !heavy,
                            heavy,
                            _tables,
                            _officialPhysics,
                            _freeForAll,
                            allEntities,
                            out botFired,
                            out _,
                            requireDirectSight: !_encounterBehavior);
                        botHeavyMelee = heavy && botFired;
                        if (botFired)
                        {
                            G_Weapon.ApplyPostFireState(Snap, _tables, wDef, wDef.Name, true, botHeavyMelee);
                        }
                    }
                    cmd.ForwardMove = (!hasLos || dist2D > 95f) ? 1.0f : 0.2f;
                    cmd.RightMove = hasLos ? (_strafeDir * 0.25f) : (_strafeDir * 0.15f);
                }
                else
                {
                    if (hasLos) _targetLockTime += dt;

                    if (_burstCooldown > 0f)
                    {
                        _burstCooldown = Math.Max(0f, _burstCooldown - dt);
                    }

                    bool lowAmmo = Snap.MaxClip > 0 && Snap.CurrentClip <= Math.Max(3, Snap.MaxClip / 6) && Snap.CurrentCarryClip > 0;
                    if (lowAmmo && !hasLos && !Snap.IsStartReload)
                    {
                        PlayerPredictionEngine.StepReload(Snap, wDef, reloadPressed: true, attackDown: false, _tables);
                    }

                    float reqLock = _difficulty == "hard" ? 0.06f : (_difficulty == "easy" ? 0.40f : 0.28f);
                    float aimCone = _difficulty == "hard" ? 12f : (_difficulty == "easy" ? 28f : 18f);
                    bool inAim = losYawDiff < aimCone;
                    bool canEngage = !IsPeaceful && !Weapon.HasPendingMelee && hasLos && inAim && _targetLockTime >= reqLock
                        && dist2D < engagementRange && !Snap.IsStartReload;

                    if (isSniper)
                    {
                        float speed2D = _officialPhysics?.IsReady == true ? Snap.Velocity2D : Physics.Velocity.Length2D();
                        bool grounded = _officialPhysics?.IsReady == true ? Snap.OnGround : Physics.IsOnGround;
                        if (holdSniperPosition && canEngage && grounded && speed2D <= 10f)
                        {
                            if (Snap.CurrentClip == 0 || Snap.Fov < 90)
                            {
                                cmd.Attack = true;
                                Weapon.TryFireEx(
                                    Snap,
                                    Physics,
                                    primaryDown: true,
                                    secondaryDown: false,
                                    _tables,
                                    _officialPhysics,
                                    _freeForAll,
                                    allEntities,
                                    out botFired,
                                    out _,
                                    requireDirectSight: !_encounterBehavior);
                                if (botFired)
                                {
                                    G_Weapon.ApplyPostFireState(Snap, _tables, wDef, wDef.Name, false, false);
                                    if (Snap.CurrentWeaponName == wDef.Name)
                                    {
                                        PlayerPredictionEngine.StepSniperZoom(Snap, wDef, secondaryPressed: false, fired: true);
                                    }
                                }
                            }
                            else if (!Snap.ResumeZoom)
                            {
                                PlayerPredictionEngine.StepSniperZoom(Snap, wDef, secondaryPressed: true, fired: false);
                            }
                        }
                    }
                    else if (canEngage && _burstCooldown <= 0f && !(wDef.Ballistics?.SingleShot == true && Snap.ShotsFired > 0))
                    {
                        cmd.Attack = true;
                        Weapon.TryFireEx(
                            Snap,
                            Physics,
                            primaryDown: true,
                            secondaryDown: false,
                            _tables,
                            _officialPhysics,
                            _freeForAll,
                            allEntities,
                            out botFired,
                            out _,
                            requireDirectSight: !_encounterBehavior);
                        if (botFired)
                        {
                            G_Weapon.ApplyPostFireState(Snap, _tables, wDef, wDef.Name, false, false);
                        }
                        _burstTimer += dt;
                        float maxBurst = _difficulty == "hard" ? 0.70f : (_difficulty == "easy" ? 0.35f : 0.50f);
                        if (_burstTimer >= maxBurst)
                        {
                            _burstTimer = 0f;
                            _burstCooldown = _difficulty == "hard" ? 0.12f : (_difficulty == "easy" ? 0.40f : 0.35f);
                        }
                    }
                    else
                    {
                        _burstTimer = 0f;
                    }

                    if (holdSniperPosition)
                    {
                        cmd.ForwardMove = 0f;
                        cmd.RightMove = 0f;
                        steeringAroundObstacle = false;
                    }
                    else if (isBioHuman && hasLos && dist2D < 380f)
                    {
                        cmd.ForwardMove = -0.80f;
                        cmd.RightMove = _strafeDir * 0.65f;
                        if (_strafeTimer < 0.05f && _rng.NextDouble() < 0.35) cmd.Jump = true;
                    }
                    else if (!hasLos || dist2D > CloseEngagementDistance)
                    {
                        cmd.ForwardMove = 1.0f;
                        cmd.RightMove = hasLos ? (_strafeDir * 0.35f) : 0f;
                    }
                    else
                    {
                        cmd.ForwardMove = dist2D > 350f ? 0.25f : -0.15f;
                        cmd.RightMove = _strafeDir * 0.85f;
                        if (hasLos && _strafeTimer < 0.05f && _rng.NextDouble() < 0.25)
                        {
                            cmd.Jump = true;
                        }
                        else if (hasLos && _strafeDir < 0f && dist2D > 250f && _difficulty != "easy")
                        {
                            cmd.Duck = _rng.NextDouble() < 0.35;
                        }
                    }
                }

                if (isBioInfected && dist2D > 160f && dist2D < 500f && _strafeTimer < 0.04f && _rng.NextDouble() < 0.30)
                {
                    cmd.Jump = true;
                }
                if (steeringAroundObstacle)
                {
                    float relativeYaw = NormalizeAngle(navYaw - Snap.ViewYaw) * (MathF.PI / 180f);
                    cmd.ForwardMove = MathF.Cos(relativeYaw);
                    cmd.RightMove = -MathF.Sin(relativeYaw);
                }
            }
            else if (objectivePoint != null && objectivePoint.Length >= 2)
            {
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                float dx = objectivePoint[0] - Snap.PosX;
                float dy = objectivePoint[1] - Snap.PosY;
                float yaw = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                Snap.ViewYaw = yaw;
                Snap.MoveYaw = yaw;
                Snap.ViewPitch = 0f;
                Snap.MovePitch = 0f;
                cmd.ForwardMove = 1.0f;
            }
            else
            {
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                float baseYaw = Snap.ViewYaw;
                if (!IsRayClear2D(Snap.PosX, Snap.PosY, Snap.PosZ + 70f, baseYaw, 200f))
                {
                    baseYaw += FindClearSteerOffset(baseYaw, forceChange: false);
                }
                Snap.ViewYaw = baseYaw;
                Snap.MoveYaw = baseYaw;
                Snap.ViewPitch = 0f;
                Snap.MovePitch = 0f;
                cmd.ForwardMove = 1.0f;
            }

            return cmd;
        }

        private bool IsRayClear2D(float x, float y, float z, float yawDeg, float dist)
        {
            if (_officialPhysics == null || !_officialPhysics.IsReady) return true;
            float rad = yawDeg * (float)Math.PI / 180f;
            float tx = x + (float)Math.Cos(rad) * dist;
            float ty = y + (float)Math.Sin(rad) * dist;
            return _officialPhysics.TraceRayClear(x, y, z, tx, ty, z, out _);
        }

        private float FindClearSteerOffset(float baseYaw, bool forceChange)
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

        private static float NormalizeAngle(float angle)
        {
            while (angle > 180f) angle -= 360f;
            while (angle < -180f) angle += 360f;
            return angle;
        }
    }
}

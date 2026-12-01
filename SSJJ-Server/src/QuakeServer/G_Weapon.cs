using System;
using System.Collections.Generic;
using System.Linq;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.QuakeServer
{
    /// <summary>
    /// 权威武器系统：接入 Weapon.json 数据表 + WeEngine BSP 掩体遮挡校验 + 弹道/HitBox/穿墙/距离衰减判定
    /// </summary>
    public class G_Weapon
    {
        private static readonly Random _rng = new Random();
        private readonly Random? _shotRandom;

        public G_Weapon(Random? shotRandom = null)
        {
            _shotRandom = shotRandom;
        }

        public static readonly Dictionary<string, Snapshot.WeaponDef> WeaponDefs = new Dictionary<string, Snapshot.WeaponDef>(StringComparer.OrdinalIgnoreCase)
        {
            ["m4a1"] = new Snapshot.WeaponDef { Name = "m4a1", BaseDamage = 31, FireInterval = 0.09f, Spread = 0.012f, MaxClip = 35 },
            ["ak47"] = new Snapshot.WeaponDef { Name = "ak47", BaseDamage = 36, FireInterval = 0.10f, Spread = 0.018f, MaxClip = 35 },
            ["awp"] = new Snapshot.WeaponDef { Name = "awp", BaseDamage = 115, FireInterval = 1.30f, Spread = 0.001f, MaxClip = 10 },
            ["deagle"] = new Snapshot.WeaponDef { Name = "deagle", BaseDamage = 45, FireInterval = 0.22f, Spread = 0.020f, MaxClip = 7 },
            ["dagger"] = new Snapshot.WeaponDef { Name = "dagger", BaseDamage = 55, FireInterval = 0.45f, Spread = 0.0f, MaxClip = 0 },
            ["bat"] = new Snapshot.WeaponDef { Name = "bat", BaseDamage = 65, FireInterval = 0.60f, Spread = 0.0f, MaxClip = 0 }
        };

        private float _fireCooldown = 0f;
        public int CurrentAmmo { get; private set; } = 35;
        public event Action<WeaponFireEventData>? OnWeaponFired;

        private struct PendingMeleeAttack
        {
            public bool Active;
            public int RemainMs;
            public bool IsSecondaryHeavy;
            public int WeaponSlot;
            public string WeaponName;
            public Config.WeaponDef? WeaponDef;
            public bool FreeForAll;
            public float DamageMultiplier;
        }

        private PendingMeleeAttack _pendingMelee;

        public bool HasPendingMelee => _pendingMelee.Active;

        public void ResetPendingMelee()
        {
            _pendingMelee.Active = false;
            _pendingMelee.RemainMs = 0;
        }

        private static bool IsMeleeAttackViewAnim(int viewAnim) => viewAnim is
            15 or 19 or 20 or 29 or 30 or 31 or 32 or 40 or 69 or 70 or 71 or 72
            or 122 or 124 or 126 or 169 or 170 or 172 or 174 or 176 or 199 or 200 or 201;

        public bool TickPendingMelee(
            int frameMs,
            PlayerBasicInfo shooter,
            OfficialPhysicsWorld? physicsWorld,
            IReadOnlyList<PlayerBasicInfo> targets)
        {
            if (!_pendingMelee.Active) return false;

            if (shooter.IsDead
                || shooter.CurrentWeapon != _pendingMelee.WeaponSlot
                || !string.Equals(shooter.CurrentWeaponName, _pendingMelee.WeaponName, StringComparison.OrdinalIgnoreCase)
                || !IsMeleeAttackViewAnim(shooter.ViewAnim))
            {
                ResetPendingMelee();
                return false;
            }

            _pendingMelee.RemainMs -= Math.Max(1, frameMs);
            if (_pendingMelee.RemainMs > 0) return false;

            var pending = _pendingMelee;
            ResetPendingMelee();
            bool hit = TryMeleeAttack(shooter, pending.WeaponDef, pending.IsSecondaryHeavy, physicsWorld, pending.FreeForAll, targets, pending.DamageMultiplier);
            if (hit)
            {
                // 对齐官方 KnifeLeftAction / KnifeRightAction 命中玩家后的攻击硬直追加
                if (pending.IsSecondaryHeavy)
                {
                    shooter.NextAttackTimer += 100f;
                    shooter.NextSecondaryAttackTimer += 100f;
                }
                else
                {
                    shooter.NextAttackTimer += 50f;
                }
            }
            return hit;
        }

        public void Tick(float dt)
        {
            if (_fireCooldown > 0f)
            {
                _fireCooldown -= dt;
                if (_fireCooldown < 0f) _fireCooldown = 0f;
            }
        }

        public bool TryFire(PlayerBasicInfo shooter, PlayerPhysicsState? shooterPhysics, bool isTriggerDown, List<PlayerBasicInfo> targets)
        {
            return TryFire(shooter, shooterPhysics, isTriggerDown, false, null, null, false, targets);
        }

        public bool TryFire(
            PlayerBasicInfo shooter,
            PlayerPhysicsState? shooterPhysics,
            bool primaryDown,
            bool secondaryDown,
            GameTables? tables,
            OfficialPhysicsWorld? physicsWorld,
            bool freeForAll,
            IReadOnlyList<PlayerBasicInfo> targets)
        {
            TryFireEx(shooter, shooterPhysics, primaryDown, secondaryDown, tables, physicsWorld, freeForAll, targets, out _, out bool anyHit);
            return anyHit;
        }

        internal bool TryFire(
            PlayerBasicInfo shooter,
            PlayerPhysicsState? shooterPhysics,
            bool primaryDown,
            bool secondaryDown,
            GameTables? tables,
            OfficialPhysicsWorld? physicsWorld,
            bool freeForAll,
            IReadOnlyList<PlayerBasicInfo> targets,
            out bool fired)
        {
            bool ok = TryFireEx(shooter, shooterPhysics, primaryDown, secondaryDown, tables, physicsWorld, freeForAll, targets, out fired, out bool anyHit);
            if (!ok || !fired) return false;

            string wName = string.IsNullOrWhiteSpace(shooter.CurrentWeaponName) ? "m4a1" : shooter.CurrentWeaponName;
            var tblDef = tables?.GetWeapon(wName);
            bool isMelee = shooter.CurrentWeapon == 3 || IsMeleeName(wName, tblDef);
            bool secondary = secondaryDown && (isMelee || tblDef?.HasMeleeSecondary == true);
            ApplyPostFireState(shooter, tables, tblDef, wName, isMelee || secondary, secondary);
            return anyHit;
        }

        internal static void ApplyPostFireState(
            PlayerBasicInfo shooter,
            GameTables? tables,
            Config.WeaponDef? tblDef,
            string wName,
            bool isMeleeOrSecondary,
            bool secondary,
            int? overrideIntervalMs = null,
            bool isMeleeCombo = false)
        {
            if (isMeleeOrSecondary)
            {
                if (tables != null && tblDef != null) CombatAnimation.StartAttack(shooter, tables, tblDef, secondary, isMeleeCombo);
                int cooldownMs = CombatAnimation.GetMeleeAttackCooldownMs(tables, tblDef, shooter.ViewAnim, secondary);
                shooter.NextAttackTimer = shooter.ClientTime + cooldownMs;
                shooter.NextSecondaryAttackTimer = shooter.ClientTime + cooldownMs;
                return;
            }

            int intervalMs = overrideIntervalMs
                ?? tblDef?.AttackIntervalMs
                ?? (WeaponDefs.TryGetValue(wName, out var wd) ? (int)(wd.FireInterval * 1000f) : 100);
            shooter.NextAttackTimer = shooter.ClientTime + intervalMs;
            shooter.ShotsFired++;
            shooter.DelayFire = tblDef?.AttackType != "Pistol"
                && tblDef?.IsColt1873 != true
                && !(tblDef?.AttackType == "BurstPistol" && !shooter.SpecialMode);
            if (tables != null && tblDef != null) CombatAnimation.StartAttack(shooter, tables, tblDef, secondary: false);
        }

        public bool TryFireEx(
            PlayerBasicInfo shooter,
            PlayerPhysicsState? shooterPhysics,
            bool primaryDown,
            bool secondaryDown,
            GameTables? tables,
            OfficialPhysicsWorld? physicsWorld,
            bool freeForAll,
            IReadOnlyList<PlayerBasicInfo> targets,
            out bool didFire,
            out bool anyHit,
            PlayerPositionHistory? positionHistory = null,
            int? shotTimeMs = null,
            float damageMultiplier = 1f,
            float attackIntervalScale = 1f,
            bool isBurstFollowup = false,
            bool requireDirectSight = false,
            bool bypassFireCooldown = false)
        {
            didFire = false;
            anyHit = false;
            bool hasNativeCooldownTimer = shooter.ClientTime > 0
                && (shooter.NextAttackTimer > 0 || shooter.NextSecondaryAttackTimer > 0);
            if ((!isBurstFollowup && (!primaryDown && !secondaryDown))
                || (!isBurstFollowup && !bypassFireCooldown && !hasNativeCooldownTimer && _fireCooldown > 0f)
                || shooter.IsDead || shooter.IsStartReload || shooter.ReloadEndTime > 0)
                return false;

            string wName = string.IsNullOrWhiteSpace(shooter.CurrentWeaponName) ? "m4a1" : shooter.CurrentWeaponName;
            var tblDef = tables?.GetWeapon(wName);

            bool isMelee = !isBurstFollowup && (shooter.CurrentWeapon == 3 || IsMeleeName(wName, tblDef));
            bool isRifleMeleeSecondary = !isBurstFollowup && !isMelee && secondaryDown && (tblDef?.HasMeleeSecondary ?? false);
            bool isThrowable = shooter.CurrentWeapon == 4 || (tblDef?.IsThrowable ?? false);
            if (isThrowable || wName.Equals("c4", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            bool isMeleeCombo = isMelee && primaryDown && !secondaryDown && !_pendingMelee.Active
                && CombatAnimation.CanTriggerMeleeCombo(shooter, tables);
            if (!isBurstFollowup && !bypassFireCooldown && shooter.ClientTime > 0 && !isMeleeCombo)
            {
                if ((isMelee || isRifleMeleeSecondary) && secondaryDown)
                {
                    if (shooter.ClientTime <= shooter.NextSecondaryAttackTimer) return false;
                }
                else if (shooter.ClientTime <= shooter.NextAttackTimer)
                {
                    return false;
                }
            }

            if (isMelee || isRifleMeleeSecondary)
            {
                if (_pendingMelee.Active) return false;
                float slashSec = tblDef != null ? Math.Max(0.25f, tblDef.SlashSlashMs / 1000f) : 0.40f;
                float stabSec = tblDef != null ? Math.Max(0.55f, tblDef.StabStabMs / 1000f) : 0.85f;
                _fireCooldown = secondaryDown ? stabSec : slashSec;
                didFire = true;

                int delayMs = 0;
                if (tblDef != null)
                {
                    delayMs = secondaryDown
                        ? tblDef.DelayStabMs
                        : (isMeleeCombo && tblDef.DelaySlash2Ms > 0 ? tblDef.DelaySlash2Ms : tblDef.DelaySlashMs);
                }

                if (delayMs > 0)
                {
                    _pendingMelee = new PendingMeleeAttack
                    {
                        Active = true,
                        RemainMs = delayMs,
                        IsSecondaryHeavy = secondaryDown,
                        WeaponSlot = shooter.CurrentWeapon,
                        WeaponName = wName,
                        WeaponDef = tblDef,
                        FreeForAll = freeForAll,
                        DamageMultiplier = damageMultiplier
                    };
                    anyHit = false;
                }
                else
                {
                    anyHit = TryMeleeAttack(shooter, tblDef, secondaryDown, physicsWorld, freeForAll, targets, damageMultiplier);
                }
                return true;
            }

            if (!isBurstFollowup && !shooter.IsBot && tblDef?.IsColt1873 == true && (!primaryDown || !secondaryDown))
            {
                return false;
            }

            var ballistics = tblDef?.Ballistics;
            if (!isBurstFollowup
                && (ballistics?.SingleShot == true || tblDef?.AttackType == "Pistol"
                    || tblDef?.IsColt1873 == true
                    || (tblDef?.AttackType == "BurstPistol" && !shooter.SpecialMode))
                && shooter.ShotsFired > 0)
            {
                return false;
            }

            float fireInterval = (tblDef != null ? Math.Max(0.04f, tblDef.AttackIntervalMs / 1000f)
                : (WeaponDefs.TryGetValue(wName, out var wd) ? wd.FireInterval : 0.10f)) * Math.Clamp(attackIntervalScale, 0.35f, 2.0f);
            float baseDmg = tblDef != null ? tblDef.BaseDamage
                : (WeaponDefs.TryGetValue(wName, out var wd2) ? wd2.BaseDamage : 33f);
            int maxClip = tblDef != null && tblDef.MaxClip > 0 ? tblDef.MaxClip
                : (WeaponDefs.TryGetValue(wName, out var wd3) ? wd3.MaxClip : 30);
            int pellets = tblDef != null ? Math.Max(1, tblDef.FireBullets) : 1;
            // 对齐官方 PistolAccuracyLogic.BeforeFire：手枪精度在开火前基于上一枪 NextAttackTimer 结算（停顿 >=0.3s 恢复至 MaxAccuracy）
            if (ballistics?.IsPistolAccuracy == true)
            {
                ballistics.UpdateAccuracy(shooter, tblDef?.AttackIntervalMs ?? 225);
            }
            float spread = ballistics?.Spread(shooter) ?? (tblDef?.WeaponType == 5
                ? ((shooter.Velocity2D > 10 || !shooter.OnGround) ? 0.085f : (shooter.Fov < 90 ? 0.0005f : 0.025f))
                : (tblDef?.WeaponType == 6 ? 0.055f : Math.Clamp(shooter.WeaponAccuracy * 0.08f, 0.004f, 0.07f)));
            float maxRange = tblDef != null ? Math.Min(tblDef.ShotDistance, 20000f) : 12000f;

            if (shooter.MaxClip <= 0) shooter.MaxClip = maxClip;
            if (shooter.CurrentClip <= 0)
            {
                if (shooter.IsBot && shooter.CurrentCarryClip > 0 && tblDef != null)
                {
                    PlayerPredictionEngine.StepReload(shooter, tblDef, reloadPressed: true, attackDown: false, tables);
                }
                return false;
            }
            int clipCost = Math.Max(1, tblDef?.ClipPerShot ?? 1);
            shooter.CurrentClip = Math.Max(0, shooter.CurrentClip - clipCost);
            _fireCooldown = fireInterval;
            didFire = true;

            float muzzleX = shooter.PosX;
            float muzzleY = shooter.PosY;
            float muzzleZ = shooter.PosZ + shooter.ViewHeight;

            float yawRad = shooter.ViewYaw * (float)Math.PI / 180f;
            float pitchRad = shooter.ViewPitch * (float)Math.PI / 180f;
            float cosPitch = (float)Math.Cos(pitchRad);
            float baseFwdX = (float)Math.Cos(yawRad) * cosPitch;
            float baseFwdY = (float)Math.Sin(yawRad) * cosPitch;
            // 官方 SSJJ 约定（ComputeUserCommandSystem / FireUtility / AngleUtils）：+ViewPitch 抬头向上（+Z）
            float baseFwdZ = (float)Math.Sin(pitchRad);

            OnWeaponFired?.Invoke(new WeaponFireEventData
            {
                ShooterId = shooter.Id,
                WeaponName = wName,
                MuzzleX = muzzleX,
                MuzzleY = muzzleY,
                MuzzleZ = muzzleZ,
                DirYaw = shooter.ViewYaw,
                DirPitch = shooter.ViewPitch
            });

            var rng = _shotRandom ?? _rng;
            for (int p = 0; p < pellets; p++)
            {
                Vector3f forward = ballistics?.ShotDirection(shooter, p, spread) ?? new Vector3f(
                    baseFwdX + (float)(rng.NextDouble() * 2.0 - 1.0) * spread,
                    baseFwdY + (float)(rng.NextDouble() * 2.0 - 1.0) * spread,
                    baseFwdZ + (float)(rng.NextDouble() * 2.0 - 1.0) * spread).Normalized();

                PlayerBasicInfo? bestHitTarget = null;
                float minHitDistance = maxRange;
                float bestDamageScale = 1f;
                int hitPart = 2;
                var rayOrigin = new Vector3f(muzzleX, muzzleY, muzzleZ);

                foreach (var target in targets)
                {
                    if (target.Id == shooter.Id || target.IsDead) continue;
                    if (!freeForAll && target.Team == shooter.Team) continue;

                    PlayerTargetState targetState;
                    if (positionHistory != null && shotTimeMs is int timestamp)
                    {
                        if (!positionHistory.TryGetTarget(target.Id, timestamp, out targetState)) continue;
                    }
                    else
                    {
                        targetState = PlayerTargetState.Capture(target);
                    }

                    if (!PlayerHitboxSystem.RaycastTarget(rayOrigin, forward, minHitDistance, targetState,
                        out float hitDist, out Vector3f hitPt, out _, out int candidatePart))
                    {
                        continue;
                    }

                    float wallScale = 1f;
                    if (physicsWorld != null && physicsWorld.IsReady)
                    {
                        if (requireDirectSight)
                        {
                            if (!physicsWorld.TraceRayClear(muzzleX, muzzleY, muzzleZ, hitPt.X, hitPt.Y, hitPt.Z, out _))
                            {
                                continue;
                            }
                        }
                        else
                        {
                            float maxWall = tblDef?.MaxWallThicknessCm ?? 60f;
                            float penPow = tblDef?.WallPenetrationPower ?? 0.65f;
                            if (!physicsWorld.TraceWallbang(muzzleX, muzzleY, muzzleZ, hitPt.X, hitPt.Y, hitPt.Z,
                                maxWall, penPow, out wallScale))
                            {
                                continue;
                            }
                        }
                    }

                    minHitDistance = hitDist;
                    bestHitTarget = target;
                    hitPart = candidatePart;
                    bestDamageScale = wallScale;
                }

                if (!shooter.IsBot && physicsWorld?.Industrial?.TryHitWall(shooter, rayOrigin, forward, minHitDistance,
                    Math.Max(1, (int)MathF.Round(baseDmg * damageMultiplier)), wName) == true)
                {
                    anyHit = true;
                }
                else if (bestHitTarget != null)
                {
                    float rangeMeters = minHitDistance / 100f;
                    float falloffPerMeter = tblDef?.RangeFalloffPerMeter ?? 0.996f;
                    float falloffStartM = tblDef?.RangeFalloffStartM ?? 5.0f;
                    float falloffMinScale = tblDef?.RangeFalloffMinScale ?? 0.35f;
                    float distScale = Math.Clamp(MathF.Pow(falloffPerMeter, Math.Max(0f, rangeMeters - falloffStartM)), falloffMinScale, 1.0f);
                    int scaledDmg = Math.Max(1, (int)MathF.Round(baseDmg * bestDamageScale * distScale * Math.Max(0.1f, damageMultiplier)));
                    float armorPen = tblDef?.ArmorPenetration ?? 0.65f;
                    float? partMul = tblDef?.GetGunPartMultiplier(hitPart);
                    float armorCostRatio = tblDef?.CombatDefaults.ArmorCostRatio ?? 0.5f;
                    int hpBefore = bestHitTarget.Hp;
                    int acBefore = bestHitTarget.Zhuangjia;
                    G_Combat.ApplyDamage(bestHitTarget, shooter, scaledDmg, hitPart, wName,
                        ignoreArmor: false,
                        armorPenetration: armorPen,
                        partMultiplierOverride: partMul,
                        armorCostRatio: armorCostRatio);
                    if (!shooter.IsBot)
                    {
                        Console.WriteLine(
                            $"[SSJJ-Server][HIT] wpn={wName} vic={bestHitTarget.Id}({bestHitTarget.Career}) part={hitPart} dist={rangeMeters:F1}m wall={bestDamageScale:F2} base={baseDmg:F1} distMul={distScale:F2} raw={scaledDmg} hp={hpBefore}->{bestHitTarget.Hp} ac={acBefore}->{bestHitTarget.Zhuangjia} spread={spread:F4} punchP={shooter.PunchPitch:F2}");
                    }
                    anyHit = true;
                }
                else if (IsExplosiveLauncher(tblDef) && physicsWorld != null && physicsWorld.IsReady)
                {
                    float endX = muzzleX + forward.X * maxRange;
                    float endY = muzzleY + forward.Y * maxRange;
                    float endZ = muzzleZ + forward.Z * maxRange;
                    if (physicsWorld.TraceRayWithNormal(muzzleX, muzzleY, muzzleZ, endX, endY, endZ,
                        out _, out float hitX, out float hitY, out float hitZ, out _, out _, out _))
                    {
                        foreach (var target in targets)
                        {
                            if (target.Id == shooter.Id || target.IsDead) continue;
                            if (!freeForAll && target.Team == shooter.Team) continue;
                            float dx = target.PosX - hitX;
                            float dy = target.PosY - hitY;
                            float dz = target.PosZ + 90f - hitZ;
                            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                            if (dist > 260f) continue;
                            if (!physicsWorld.TraceRayClear(hitX, hitY, hitZ + 12f, target.PosX, target.PosY, target.PosZ + 100f, out _))
                                continue;
                            int splashDmg = Math.Max(15, (int)MathF.Round(95f * (1f - dist / 260f) * Math.Max(0.1f, damageMultiplier)));
                            G_Combat.ApplyDamage(target, shooter, splashDmg, 2, wName);
                            anyHit = true;
                        }
                    }
                }
            }

            return true;
        }

        private static bool IsExplosiveLauncher(Config.WeaponDef? tblDef) => tblDef != null && tblDef.AttackType is
            "GrenadeRifle" or "GrenadeRifleSpecial" or "Rpg7Rocket" or "P28Cannon" or "M249Rocket";

        internal bool TryStepM4a1LegendBayonet(
            PlayerBasicInfo p,
            Config.WeaponDef tblDef,
            GameTables tables,
            bool secondaryDown,
            OfficialPhysicsWorld? physicsWorld,
            bool freeForAll,
            IReadOnlyList<PlayerBasicInfo> targets)
        {
            bool inBayonetAnim = p.ViewAnim is 20 or 30 or 31 or 169 or 170;
            if (!inBayonetAnim && !secondaryDown) return false;
            if (_pendingMelee.Active) return false;

            ReadOnlySpan<(int PrevAnim, string PrevAction, int ViewState, string ViewAction, string RaiseAction, int FixedTailMs, int DelayMs)> stages =
            [
                (-1, "", 31, "TORSO_KNIFE_ATTACK", "TORSO_ATTACK_RAISE", -1, 270),
                (30, "TORSO_ATTACK_RAISE", 170, "TORSO_KNIFE_ATTACK1", "TORSO_ATTACK_RAISE1", -1, 300),
                (169, "TORSO_ATTACK_RAISE1", 20, "TORSO_SECONDARY_ATTACK", "", 50, 270)
            ];

            for (int i = 0; i < stages.Length; i++)
            {
                var stage = stages[i];
                if (i == 0 && (!secondaryDown || p.ClientTime <= p.NextSecondaryAttackTimer)) continue;
                if (stage.PrevAnim > 0)
                {
                    if (p.ViewAnim != stage.PrevAnim) continue;
                    int prevDur = tables.GetViewAnimationDuration(tblDef.Name, stage.PrevAction);
                    if (prevDur - p.ViewAnimRemainMs >= 50) continue;
                }

                int viewDur = tables.GetViewAnimationDuration(tblDef.Name, stage.ViewAction);
                if (viewDur <= 0) continue;

                int tailDur = stage.FixedTailMs > 0
                    ? stage.FixedTailMs
                    : tables.GetViewAnimationDuration(tblDef.Name, stage.RaiseAction);
                p.NextSecondaryAttackTimer = p.ClientTime + viewDur + Math.Max(0, tailDur);
                p.NextAttackTimer = p.NextSecondaryAttackTimer;
                CombatAnimation.StartM4a1LegendBayonetStage(p, tables, tblDef, stage.ViewState, stage.ViewAction);

                float stabSec = Math.Max(0.55f, tblDef.StabStabMs / 1000f);
                _fireCooldown = stabSec;
                if (stage.DelayMs > 0)
                {
                    _pendingMelee = new PendingMeleeAttack
                    {
                        Active = true,
                        RemainMs = stage.DelayMs,
                        IsSecondaryHeavy = true,
                        WeaponSlot = p.CurrentWeapon,
                        WeaponName = tblDef.Name,
                        WeaponDef = tblDef,
                        FreeForAll = freeForAll,
                        DamageMultiplier = 1f
                    };
                }
                else
                {
                    TryMeleeAttack(p, tblDef, isSecondaryHeavy: true, physicsWorld, freeForAll, targets);
                }
                return true;
            }

            return false;
        }

        private static bool IsMeleeName(string wName, Config.WeaponDef? tblDef) =>
            tblDef?.IsMelee ?? (wName.Contains("dagger", StringComparison.OrdinalIgnoreCase)
                || wName.Contains("knife", StringComparison.OrdinalIgnoreCase)
                || wName.Contains("bat", StringComparison.OrdinalIgnoreCase)
                || wName.Contains("sword", StringComparison.OrdinalIgnoreCase));

        private bool TryMeleeAttack(
            PlayerBasicInfo shooter,
            Config.WeaponDef? tblDef,
            bool isSecondaryHeavy,
            OfficialPhysicsWorld? physicsWorld,
            bool freeForAll,
            IReadOnlyList<PlayerBasicInfo> targets,
            float damageMultiplier = 1f)
        {
            float slashSec = tblDef != null ? Math.Max(0.25f, tblDef.SlashSlashMs / 1000f) : 0.40f;
            float stabSec = tblDef != null ? Math.Max(0.55f, tblDef.StabStabMs / 1000f) : 0.85f;
            _fireCooldown = isSecondaryHeavy ? stabSec : slashSec;

            // 对齐官方 FireUtility.Fire(knife: true) + AbstractKnifeFireAction (Mins=(-40,-40,-45), Maxs=(40,40,45))
            // 使用 3D 眼高起点 + 3D 俯仰射线（含站在/蹲在敌人头顶向下挥刀），同时保留近战盒体扫掠容错
            float meleeRange = tblDef != null
                ? Math.Clamp(tblDef.MeleeShotDistance > 0f ? tblDef.MeleeShotDistance : tblDef.ShotDistance, 90f, 240f)
                : 130f;
            float baseMeleeDmg = isSecondaryHeavy
                ? (tblDef?.MeleeHeavyDamage ?? 112f)
                : (tblDef?.BaseDamage ?? 46f);

            float muzzleX = shooter.PosX;
            float muzzleY = shooter.PosY;
            float muzzleZ = shooter.PosZ + shooter.ViewHeight;

            float yawRad = shooter.ViewYaw * MathF.PI / 180f;
            float pitchRad = shooter.ViewPitch * MathF.PI / 180f;
            float cosPitch = MathF.Cos(pitchRad);
            float fwdX = MathF.Cos(yawRad) * cosPitch;
            float fwdY = MathF.Sin(yawRad) * cosPitch;
            float fwdZ = MathF.Sin(pitchRad);
            var rayOrigin = new Vector3f(muzzleX, muzzleY, muzzleZ);
            var forward = new Vector3f(fwdX, fwdY, fwdZ).Normalized();

            OnWeaponFired?.Invoke(new WeaponFireEventData
            {
                ShooterId = shooter.Id,
                WeaponName = shooter.CurrentWeaponName,
                MuzzleX = muzzleX,
                MuzzleY = muzzleY,
                MuzzleZ = muzzleZ,
                DirYaw = shooter.ViewYaw,
                DirPitch = shooter.ViewPitch
            });

            // 盒体半宽/半高（匹配官方 ±40 / ±45 cm 扫掠容错，射线延长 +45 cm 覆盖扫掠前端）
            const float sweepHalfXY = 32f;
            const float sweepHalfZ = 42f;
            float rayReach = meleeRange + 45f;

            PlayerBasicInfo? best = null;
            float bestDist = float.MaxValue;
            int bestPart = 2;

            foreach (var target in targets)
            {
                if (target.Id == shooter.Id || target.IsDead) continue;
                if (!freeForAll && target.Team == shooter.Team) continue;

                var targetState = PlayerTargetState.Capture(target);
                bool hitTarget = false;
                float candDist = float.MaxValue;
                Vector3f candPt = default;
                int candPart = 2;

                // Pass 1: 精确 3D 17 骨骼 Hitbox 射线判定（自然识别头/胸/腹/臂/腿及头顶向下攻击）
                if (PlayerHitboxSystem.RaycastTarget(rayOrigin, forward, rayReach, targetState,
                    out float hbDist, out Vector3f hbPt, out _, out int hbPart))
                {
                    hitTarget = true;
                    candDist = hbDist;
                    candPt = hbPt;
                    candPart = hbPart;
                }
                else
                {
                    // Pass 2: 3D 扫掠盒体 AABB 兜底（匹配客户端 Mins/Maxs 近战挥砍容错，支持斜上/斜下/头顶）
                    float minX = target.PosX - 45f - sweepHalfXY;
                    float maxX = target.PosX + 45f + sweepHalfXY;
                    float minY = target.PosY - 45f - sweepHalfXY;
                    float maxY = target.PosY + 45f + sweepHalfXY;
                    float minZ = target.PosZ + targetState.MinZ - sweepHalfZ;
                    float maxZ = target.PosZ + targetState.MaxZ + sweepHalfZ;

                    if (IntersectRayAabb(rayOrigin, forward, minX, maxX, minY, maxY, minZ, maxZ, meleeRange, out float boxT))
                    {
                        hitTarget = true;
                        candDist = boxT;
                        candPt = rayOrigin + forward * boxT;
                        // 沿射线推进到实际躯干轴线附近采样高度，避免在膨胀包围盒前端过早判成胸/头
                        float projT = Vector3f.Dot(
                            new Vector3f(target.PosX - rayOrigin.X, target.PosY - rayOrigin.Y, target.PosZ + (targetState.MaxZ * 0.5f) - rayOrigin.Z),
                            forward);
                        float sampleT = Math.Clamp(projT, boxT, Math.Min(meleeRange, boxT + 65f));
                        float sampleZ = (rayOrigin + forward * sampleT).Z;
                        float relZ = Math.Clamp(sampleZ - target.PosZ, targetState.MinZ, targetState.MaxZ);
                        float headCut = target.DuckState == 0 ? 82f : 138f;
                        float chestCut = target.DuckState == 0 ? 55f : 102f;
                        float stomachCut = target.DuckState == 0 ? 35f : 72f;
                        candPart = relZ >= headCut ? 1 : (relZ >= chestCut ? 2 : (relZ >= stomachCut ? 3 : 6));
                    }
                }

                if (!hitTarget || candDist >= bestDist) continue;

                if (physicsWorld != null && physicsWorld.IsReady &&
                    !physicsWorld.TraceRayClear(muzzleX, muzzleY, muzzleZ, candPt.X, candPt.Y, candPt.Z, out _))
                {
                    continue;
                }

                bestDist = candDist;
                best = target;
                bestPart = candPart;
            }

            if (!shooter.IsBot && physicsWorld?.Industrial?.TryHitWall(shooter, rayOrigin, forward,
                Math.Min(bestDist, meleeRange), Math.Max(1, (int)MathF.Round(baseMeleeDmg * Math.Max(0.1f, damageMultiplier))), shooter.CurrentWeaponName) == true)
            {
                return true;
            }

            if (best != null)
            {
                // 对齐官方近战实测部位倍率：头 4.0x、胸 1.0x、腹 1.25x、臂 1.0x、腿脚 0.75x
                float meleePartMul = tblDef != null
                    ? tblDef.GetMeleePartMultiplier(bestPart)
                    : bestPart switch
                    {
                        1 => 4.0f,
                        2 => 1.0f,
                        3 => 1.25f,
                        4 or 5 => 1.0f,
                        6 or 7 => 0.75f,
                        _ => 1.0f
                    };

                // 背刺加成（官方实测背部击中 = 1.25x，仅作用在胸部/躯干正背面命中，不与爆头/腹部叠加）
                float targetYawRad = best.ViewYaw * MathF.PI / 180f;
                float tFwdX = MathF.Cos(targetYawRad);
                float tFwdY = MathF.Sin(targetYawRad);
                float atkDot = MathF.Cos(yawRad) * tFwdX + MathF.Sin(yawRad) * tFwdY;
                float backstabMul = (bestPart == 2 && atkDot > 0.5f)
                    ? (tblDef?.MeleeBackstabMultiplier ?? 1.25f)
                    : 1.0f;

                // 实测近战与步枪刺刀护甲修正均为 0%（纯近战武器可由 weapon_balance.json 覆盖，步枪刺刀不套用子弹穿甲系数）
                float armorMul = (bestPart is 1 or 2 or 3 && best.Zhuangjia > 0 && (tblDef?.IsMelee ?? true))
                    ? (tblDef?.ArmorPenetration ?? 1.00f)
                    : 1.0f;

                int finalMeleeDmg = Math.Max(1, (int)MathF.Round(baseMeleeDmg * meleePartMul * backstabMul * armorMul * Math.Max(0.1f, damageMultiplier)));

                // 已在上方精确结算近战部位倍率与背刺/护甲，传入 ignoreArmor: true 避免 G_Combat 重复乘算
                G_Combat.ApplyDamage(best, shooter, finalMeleeDmg, bestPart, shooter.CurrentWeaponName, ignoreArmor: true);
                return true;
            }
            return false;
        }

        private static bool IntersectRayAabb(
            Vector3f orig, Vector3f dir,
            float minX, float maxX, float minY, float maxY, float minZ, float maxZ,
            float maxT, out float tEnter)
        {
            tEnter = 0f;
            float tMin = 0f;
            float tMax = maxT;

            static bool Slab(float o, float d, float lo, float hi, ref float t0, ref float t1)
            {
                if (MathF.Abs(d) < 1e-6f) return o >= lo && o <= hi;
                float inv = 1f / d;
                float a = (lo - o) * inv;
                float b = (hi - o) * inv;
                if (a > b) (a, b) = (b, a);
                if (a > t0) t0 = a;
                if (b < t1) t1 = b;
                return t0 <= t1;
            }

            if (!Slab(orig.X, dir.X, minX, maxX, ref tMin, ref tMax)) return false;
            if (!Slab(orig.Y, dir.Y, minY, maxY, ref tMin, ref tMax)) return false;
            if (!Slab(orig.Z, dir.Z, minZ, maxZ, ref tMin, ref tMax)) return false;

            tEnter = Math.Max(0f, tMin);
            return tMax >= 0f && tEnter <= maxT;
        }
    }
}

using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// 团队死斗类 PvP 战术大脑：
    /// 5 态宏观状态机 (Advance / Engage / RetreatCover / HoldOrCamp / FlankSweep)
    /// + 4 项战斗微操原语 (武器分类节奏 / CrouchBurst / JumpPeek / PeekShoot &amp; 空夹切副武器)
    /// + 出生 3 秒无敌预瞄停火与不可达边界黑名单
    /// </summary>
    internal sealed class BotTacticalBrain
    {
        private enum TacticalState
        {
            Advance,
            Engage,
            RetreatCover,
            HoldOrCamp,
            FlankSweep
        }

        private enum CoverReason
        {
            Reload,
            LowHp,
            PeekHide,
            InvincibleWait
        }

        private readonly struct EffectiveStyle
        {
            public readonly float Aggression;
            public readonly float SpawnCampPreference;
            public readonly float HoldAnglePreference;
            public readonly float HoldTimeoutSec;
            public readonly float RetreatHpRatio;
            public readonly float PeekHideChance;
            public readonly float PeekHideDurationSec;
            public readonly float CrouchStopChance;
            public readonly float JumpPeekChance;
            public readonly float StrafeIntensity;
            public readonly float BurstScale;
            public readonly float FlankChance;
            public readonly float SecondarySwitchRange;
            public readonly float DesiredEngageMin;
            public readonly float DesiredEngageMax;
            public readonly float MaxEngagementRange;
            public readonly bool IsSniper;
            public readonly bool IsShotgun;
            public readonly bool IsSmg;
            public readonly bool IsPistol;
            public readonly bool IsMelee;
            public readonly bool DisableLongRangeSteady;
            public readonly bool DisableHoldOrCamp;

            public EffectiveStyle(BotStyleProfile baseStyle, Config.WeaponDef weapon, bool meleeOnly, int currentSlot)
            {
                Aggression = baseStyle.Aggression;
                SpawnCampPreference = baseStyle.SpawnCampPreference;
                HoldAnglePreference = baseStyle.HoldAnglePreference;
                HoldTimeoutSec = baseStyle.HoldTimeoutSec;
                RetreatHpRatio = baseStyle.RetreatHpRatio;
                PeekHideChance = baseStyle.PeekHideChance;
                PeekHideDurationSec = baseStyle.PeekHideDurationSec;
                CrouchStopChance = baseStyle.CrouchStopChance;
                JumpPeekChance = baseStyle.JumpPeekChance;
                StrafeIntensity = baseStyle.StrafeIntensity;
                BurstScale = baseStyle.BurstScale;
                FlankChance = baseStyle.FlankChance;
                SecondarySwitchRange = baseStyle.SecondarySwitchRange;

                IsMelee = meleeOnly || weapon.IsMelee || currentSlot == 3;
                IsSniper = !IsMelee && weapon.WeaponType == 5;
                IsShotgun = !IsMelee && weapon.WeaponType == 6;
                IsSmg = !IsMelee && (weapon.WeaponType == 12 ||
                    (weapon.WeaponType == 1 && (weapon.AttackType?.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ?? false)));
                IsPistol = !IsMelee && weapon.WeaponType == 0;

                DisableLongRangeSteady = false;
                DisableHoldOrCamp = false;
                DesiredEngageMin = 0f;
                MaxEngagementRange = Math.Min(weapon.ShotDistance, BotAgent.MaxEngagementDistance);

                if (IsMelee)
                {
                    DesiredEngageMax = 195f;
                    MaxEngagementRange = 195f;
                    PeekHideChance = 0f;
                    CrouchStopChance = 0f;
                    DisableHoldOrCamp = true;
                    Aggression = 1.0f;
                }
                else if (IsSniper)
                {
                    DesiredEngageMin = 1600f;
                    DesiredEngageMax = Math.Min(weapon.ShotDistance, 4500f);
                    JumpPeekChance = 0f;
                    PeekHideChance = Math.Max(PeekHideChance, 0.65f);
                    HoldTimeoutSec *= 1.4f;
                }
                else if (IsShotgun)
                {
                    DesiredEngageMax = 650f;
                    MaxEngagementRange = Math.Min(weapon.ShotDistance, BotAgent.CloseEngagementDistance);
                    Aggression = Math.Max(Aggression, 0.75f);
                    DisableLongRangeSteady = true;
                }
                else if (IsSmg)
                {
                    DesiredEngageMax = 1100f;
                    Aggression = Math.Min(1f, Aggression + 0.15f);
                    StrafeIntensity = Math.Min(1f, StrafeIntensity * 1.25f);
                    CrouchStopChance *= 0.5f;
                    DisableLongRangeSteady = true;
                }
                else if (IsPistol)
                {
                    DesiredEngageMax = 1200f;
                    StrafeIntensity = Math.Max(StrafeIntensity, 0.45f);
                }
                else
                {
                    // 步枪 / 机枪：1200~2200cm
                    DesiredEngageMax = 2200f - Aggression * 1000f;
                }
            }
        }

        private readonly BotAgent _owner;
        private readonly PlayerBotBrain _brain;
        private readonly BotTacticalCoordinator? _coordinator;

        private TacticalState _state = TacticalState.Advance;
        private TacticalGoal _goal;
        private bool _hasGoal;
        private bool _cameFromHold;

        // HoldOrCamp timers
        private int _holdStartMs;
        private int _holdDurationMs;
        private int _holdLastAlertMs;

        // RetreatCover / PeekShoot state
        private Vector3f? _coverGoal;
        private Vector3f? _peekOriginPos;
        private CoverReason _coverReason;
        private int _coverStartMs;
        private int _peekHideUntilMs;
        private int _lastLowHpRetreatMs = -10000;
        private int _lastPeekBurstNumber;
        private bool _boltRetreatedForShot;
        private bool _enteredEngageFromCoverOrAdvance;

        // Micro-primitive timers
        private float _strafeTimer;
        private float _strafeDuration = 0.65f;
        private float _strafeDir = 1f;
        private int _crouchUntilMs;
        private int _crouchCooldownUntilMs;
        private int _jumpPeekCooldownUntilMs;

        // Navigation, pathfinding & blacklist
        private readonly List<int> _navPath = new List<int>();
        private int _navPathIdx;
        private Vector3f _pathGoal;
        private bool _lastPathReachedGoal = true;
        private int _navRecalcAtMs;
        private float _steerYawOffset;
        private int _steerUntilMs;
        private int _lastProgressAtMs;
        private Vector3f _lastProgressPos;
        private int _stuckStreakMs;
        private readonly Dictionary<int, int> _blacklistedNodes = new Dictionary<int, int>();
        private readonly HashSet<int> _activeBlacklistScratch = new HashSet<int>();

        public BotTacticalBrain(BotAgent owner, PlayerBotBrain brain, BotTacticalCoordinator? coordinator)
        {
            _owner = owner;
            _brain = brain;
            _coordinator = coordinator;
        }

        public void Reset(int nowClientMs)
        {
            _coordinator?.ReleaseAssignment(_owner.Id);
            _state = TacticalState.Advance;
            _hasGoal = false;
            _cameFromHold = false;
            _holdStartMs = 0;
            _holdDurationMs = 0;
            _holdLastAlertMs = 0;
            _coverGoal = null;
            _peekOriginPos = null;
            _coverStartMs = 0;
            _peekHideUntilMs = 0;
            _lastLowHpRetreatMs = -10000;
            _lastPeekBurstNumber = 0;
            _boltRetreatedForShot = false;
            _enteredEngageFromCoverOrAdvance = false;
            _strafeTimer = 0f;
            _strafeDuration = 0.65f;
            _strafeDir = (_owner.Id & 1) == 0 ? 1f : -1f;
            _crouchUntilMs = 0;
            _crouchCooldownUntilMs = 0;
            _jumpPeekCooldownUntilMs = 0;
            _navPath.Clear();
            _navPathIdx = 0;
            _lastPathReachedGoal = true;
            _navRecalcAtMs = 0;
            _steerUntilMs = 0;
            _lastProgressAtMs = 0;
            _stuckStreakMs = 0;
            _blacklistedNodes.Clear();
        }

        public void OnDamaged(int nowClientMs, PlayerBasicInfo attacker)
        {
            if (_state == TacticalState.HoldOrCamp)
            {
                _holdLastAlertMs = nowClientMs;
            }
        }

        public UserCmd Decide(
            Config.WeaponDef weapon,
            float dt,
            List<PlayerBasicInfo> players,
            float[]? objective,
            int serverTimeMs,
            bool melee,
            bool bioHuman,
            out bool fired,
            out bool heavy)
        {
            fired = false;
            heavy = false;

            var snap = _owner.Snap;
            int clientTime = snap.ClientTime;
            int coordTime = serverTimeMs > 0 ? serverTimeMs : clientTime;

            // 1. 最高优先级外部覆写：爆破下包/拆包读条站桩
            if (objective != null && objective.Length >= 4 && objective[3] > 0.5f)
            {
                _brain.Lose(clientTime);
                _lastProgressAtMs = 0;
                _stuckStreakMs = 0;
                return default;
            }

            // 武器类别自动调制风格参数
            var eff = new EffectiveStyle(_owner.Style, weapon, melee, snap.CurrentWeapon);
            _brain.BurstScale = eff.BurstScale;

            // 横移节拍更新
            _strafeTimer += dt;
            if (_strafeTimer >= _strafeDuration)
            {
                _strafeTimer = 0f;
                _strafeDir = -_strafeDir;
                _strafeDuration = 0.45f + _owner.Rng.NextSingle() * 0.55f;
            }

            // 2. 感知更新（保留全部 S1 视野、烟雾、闪光、记忆核心）
            _brain.Observe(clientTime, snap, players, _owner.FreeForAll, _owner.HasDirectSight);
            if (_owner.IsPeaceful && _brain.Target != null)
            {
                _brain.Lose(clientTime);
            }

            bool hasTarget = !_owner.IsPeaceful && _brain.Target != null;
            bool hasMemory = !_owner.IsPeaceful && !hasTarget && _brain.HasMemory(clientTime);
            bool targetInvincible = hasTarget && _brain.IsTargetInvincible;

            var here = new Vector3f(snap.PosX, snap.PosY, snap.PosZ);
            float distToTarget = hasTarget ? (_brain.Target!.PosX - here.X) * (_brain.Target.PosX - here.X) + (_brain.Target.PosY - here.Y) * (_brain.Target.PosY - here.Y) : 0f;
            distToTarget = hasTarget ? MathF.Sqrt(distToTarget) : 0f;

            // 脱战后恢复主武器并触发自动换弹
            if (!eff.IsMelee && _owner.UsingSecondary && !hasTarget && !hasMemory && !snap.IsStartReload)
            {
                if (_owner.HasSavedPrimaryAmmo)
                {
                    if (_owner.SwitchBackToPrimary())
                    {
                        weapon = _owner.Tables.GetWeapon(snap.CurrentWeaponName);
                        eff = new EffectiveStyle(_owner.Style, weapon, melee, snap.CurrentWeapon);
                    }
                }
            }

            bool hasObjective = objective != null && objective.Length >= 3;
            Vector3f? forcedObjectivePos = hasObjective ? new Vector3f(objective![0], objective[1], objective[2]) : null;

            // 3. 宏观 5 态 FSM 更新
            PruneBlacklist(clientTime);

            // 初始化推进目标
            if (!hasObjective && !_hasGoal && _state == TacticalState.Advance)
            {
                AssignNewGoal(here, eff, isFlankSweep: false, avoidPos: null, coordTime);
            }

            // 状态转移
            switch (_state)
            {
                case TacticalState.Advance:
                    if (hasTarget)
                    {
                        EnterEngage(fromHold: false);
                    }
                    else if (!hasObjective)
                    {
                        float goalDist = Dist2D(here, _goal.Position);
                        float goalDz = Math.Abs(here.Z - _goal.Position.Z);
                        bool arrivedGoal = goalDist < 110f && goalDz < 160f;
                        bool stuckAtPartialEnd = !_lastPathReachedGoal && (_navPath.Count == 0 || _navPathIdx >= _navPath.Count) && goalDist < 380f;

                        if (arrivedGoal || stuckAtPartialEnd)
                        {
                            if (!_lastPathReachedGoal)
                            {
                                BlacklistGoalNode(clientTime, 15_000);
                                _state = TacticalState.FlankSweep;
                            }
                            else if (_goal.IsHoldable && !eff.DisableHoldOrCamp &&
                                     (_goal.Kind == TacticalGoalKind.SpawnCamp || _owner.Rng.NextSingle() < eff.HoldAnglePreference))
                            {
                                EnterHoldOrCamp(clientTime, eff);
                            }
                            else
                            {
                                _state = TacticalState.FlankSweep;
                            }
                        }
                    }
                    break;

                case TacticalState.HoldOrCamp:
                    if (hasTarget)
                    {
                        EnterEngage(fromHold: true);
                    }
                    else if (hasObjective)
                    {
                        _state = TacticalState.Advance;
                    }
                    else if (_brain.LastDamagedAt > _holdLastAlertMs)
                    {
                        _holdLastAlertMs = _brain.LastDamagedAt;
                        if (eff.RetreatHpRatio > 0f && snap.MaxHp > 0 && (float)snap.Hp / snap.MaxHp <= eff.RetreatHpRatio)
                        {
                            if (TryEnterRetreatCover(here, _brain.LastDamageOrigin, CoverReason.LowHp, clientTime, eff))
                            {
                                _lastLowHpRetreatMs = clientTime;
                            }
                        }
                    }
                    else
                    {
                        int silenceMs = clientTime - Math.Max(_holdStartMs, _holdLastAlertMs);
                        if (silenceMs >= _holdDurationMs || (_coordinator?.IsSlotReleased(_owner.Id) ?? false))
                        {
                            _cameFromHold = false;
                            _state = TacticalState.FlankSweep;
                        }
                    }
                    break;

                case TacticalState.Engage:
                    // 空夹切副武器 / 换弹 / 切近战
                    if (!eff.IsMelee && snap.CurrentClip == 0 && !snap.IsStartReload)
                    {
                        if (!_owner.UsingSecondary && _owner.HasUsableSecondary && hasTarget && distToTarget < eff.SecondarySwitchRange)
                        {
                            if (_owner.SwitchToSecondary())
                            {
                                weapon = _owner.Tables.GetWeapon(snap.CurrentWeaponName);
                                eff = new EffectiveStyle(_owner.Style, weapon, melee, snap.CurrentWeapon);
                                _brain.BurstScale = eff.BurstScale;
                            }
                        }
                        else if (_owner.UsingSecondary)
                        {
                            if (_owner.HasSavedPrimaryAmmo)
                            {
                                if (_owner.SwitchBackToPrimary())
                                {
                                    weapon = _owner.Tables.GetWeapon(snap.CurrentWeaponName);
                                    eff = new EffectiveStyle(_owner.Style, weapon, melee, snap.CurrentWeapon);
                                    _brain.BurstScale = eff.BurstScale;
                                }
                            }
                            else if (_owner.SwitchToFallbackMelee())
                            {
                                weapon = _owner.Tables.GetWeapon(snap.CurrentWeaponName);
                                melee = true;
                                eff = new EffectiveStyle(_owner.Style, weapon, true, snap.CurrentWeapon);
                            }
                        }
                        else if (snap.CurrentCarryClip > 0)
                        {
                            PlayerPredictionEngine.StepReload(snap, weapon, reloadPressed: true, attackDown: false, _owner.Tables);
                        }
                        else if (_owner.SwitchToFallbackMelee())
                        {
                            weapon = _owner.Tables.GetWeapon(snap.CurrentWeaponName);
                            melee = true;
                            eff = new EffectiveStyle(_owner.Style, weapon, true, snap.CurrentWeapon);
                        }
                    }

                    // 掩体退避判定（仅非近战武器）
                    if (!eff.IsMelee)
                    {
                        CoverReason? wantCover = null;
                        bool lowAmmo = snap.MaxClip > 0 && snap.CurrentClip <= Math.Max(2, snap.MaxClip / 6) && snap.CurrentCarryClip > 0;
                        if (snap.IsStartReload || (snap.CurrentClip == 0 && snap.CurrentCarryClip > 0))
                        {
                            wantCover = CoverReason.Reload;
                        }
                        else if (lowAmmo && (!hasTarget || distToTarget > 500f))
                        {
                            PlayerPredictionEngine.StepReload(snap, weapon, reloadPressed: true, attackDown: false, _owner.Tables);
                            wantCover = CoverReason.Reload;
                        }
                        else if (hasTarget && eff.RetreatHpRatio > 0f && snap.MaxHp > 0 &&
                                 (float)snap.Hp / snap.MaxHp <= eff.RetreatHpRatio &&
                                 clientTime >= _lastLowHpRetreatMs + 3500)
                        {
                            wantCover = CoverReason.LowHp;
                        }
                        else if (targetInvincible && distToTarget < 450f && eff.Aggression < 0.7f)
                        {
                            wantCover = CoverReason.InvincibleWait;
                        }
                        else if (hasTarget && eff.PeekHideChance > 0f)
                        {
                            if (eff.IsSniper && snap.NextAttackTimer - clientTime > 300f && !_boltRetreatedForShot)
                            {
                                _boltRetreatedForShot = true;
                                if (_owner.Rng.NextSingle() < eff.PeekHideChance)
                                {
                                    wantCover = CoverReason.PeekHide;
                                }
                            }
                            else if (_brain.BurstNumber > 0 && _brain.BurstNumber != _lastPeekBurstNumber)
                            {
                                _lastPeekBurstNumber = _brain.BurstNumber;
                                if (_owner.Rng.NextSingle() < eff.PeekHideChance)
                                {
                                    wantCover = CoverReason.PeekHide;
                                }
                            }
                        }

                        if (wantCover.HasValue)
                        {
                            var threatPos = hasTarget ? PlayerBotBrain.Feet(_brain.Target!) : _brain.LastKnownPosition;
                            if (TryEnterRetreatCover(here, threatPos, wantCover.Value, clientTime, eff))
                            {
                                if (wantCover.Value == CoverReason.LowHp) _lastLowHpRetreatMs = clientTime;
                                break;
                            }
                        }
                    }

                    if (!hasTarget && !hasMemory)
                    {
                        if (_cameFromHold && _hasGoal && !hasObjective && Dist2D(here, _goal.Position) < 600f)
                        {
                            EnterHoldOrCamp(clientTime, eff);
                        }
                        else
                        {
                            _cameFromHold = false;
                            _state = TacticalState.Advance;
                        }
                    }
                    break;

                case TacticalState.RetreatCover:
                    // 若换弹前还有余弹但未启动换弹，抵达掩体途中即可触发换弹
                    if (!eff.IsMelee && _coverReason == CoverReason.Reload && !snap.IsStartReload &&
                        snap.MaxClip > 0 && snap.CurrentClip < snap.MaxClip && snap.CurrentCarryClip > 0)
                    {
                        PlayerPredictionEngine.StepReload(snap, weapon, reloadPressed: true, attackDown: false, _owner.Tables);
                    }

                    bool coverExposed = hasTarget && distToTarget < 400f;
                    bool coverTimeout = clientTime - _coverStartMs > 3500;
                    bool invincibleEnded = _coverReason == CoverReason.InvincibleWait && (!hasTarget || !targetInvincible);
                    bool hideReady = _coverReason != CoverReason.PeekHide || clientTime >= _peekHideUntilMs;
                    bool underLowHpFire = _coverReason == CoverReason.LowHp && clientTime - _brain.LastDamagedAt < 600;
                    bool reloadDone = !snap.IsStartReload && (snap.CurrentClip > 0 || snap.CurrentCarryClip == 0);

                    if (coverExposed || coverTimeout || invincibleEnded || (reloadDone && hideReady && !underLowHpFire && (_coverReason != CoverReason.Reload || _coverGoal == null)))
                    {
                        ExitRetreatCover(here, hasTarget, hasMemory, hasObjective, clientTime, eff);
                    }
                    else if (_coverGoal.HasValue && Dist2D(here, _coverGoal.Value) < 75f && !snap.IsStartReload && hideReady && !underLowHpFire)
                    {
                        ExitRetreatCover(here, hasTarget, hasMemory, hasObjective, clientTime, eff);
                    }
                    break;

                case TacticalState.FlankSweep:
                    // 下方瞬时决策处理
                    break;
            }

            if (_state == TacticalState.FlankSweep)
            {
                _coordinator?.ReleaseAssignment(_owner.Id);
                if (!hasObjective)
                {
                    AssignNewGoal(here, eff, isFlankSweep: true, avoidPos: here, coordTime);
                }
                _state = TacticalState.Advance;
            }

            _coordinator?.SetBotCombatState(_owner.Id, hasTarget || _state == TacticalState.Engage || _state == TacticalState.RetreatCover);

            // 4. 移动规划 (Advance / HoldOrCamp / RetreatCover / Engage)
            Vector3f? walkGoal = null;
            bool walkNeedsPath = true;
            float moveScale = 0.85f;

            if (_state == TacticalState.RetreatCover && _coverGoal.HasValue)
            {
                walkGoal = _coverGoal.Value;
                moveScale = 0.92f;
            }
            else if (hasObjective && (!hasTarget || _state == TacticalState.Advance))
            {
                walkGoal = forcedObjectivePos;
                moveScale = 0.88f;
            }
            else if (_state == TacticalState.Advance && _hasGoal)
            {
                walkGoal = _goal.Position;
                moveScale = 0.80f + eff.Aggression * 0.14f;
            }
            else if (_state == TacticalState.HoldOrCamp && _hasGoal)
            {
                if (Dist2D(here, _goal.Position) > 135f)
                {
                    walkGoal = _goal.Position;
                    moveScale = 0.72f;
                }
            }
            else if (_state == TacticalState.Engage)
            {
                if (hasTarget)
                {
                    var targetPos = PlayerBotBrain.Feet(_brain.Target!);
                    if (eff.IsMelee)
                    {
                        if (distToTarget > 100f)
                        {
                            walkGoal = targetPos;
                            walkNeedsPath = distToTarget > 450f;
                            moveScale = 0.94f;
                        }
                    }
                    else if (targetInvincible && distToTarget < 450f && eff.Aggression < 0.7f)
                    {
                        // 目标处于 3 秒出生无敌期且过近：后撤拉扯待无敌结束
                        walkGoal = null;
                    }
                    else if (distToTarget > eff.DesiredEngageMax && !_cameFromHold)
                    {
                        walkGoal = targetPos;
                        walkNeedsPath = distToTarget > 550f;
                        moveScale = 0.78f + eff.Aggression * 0.16f;
                    }
                    else if ((eff.IsShotgun || eff.IsSmg) && distToTarget > 280f && eff.Aggression >= 0.55f && !_cameFromHold)
                    {
                        walkGoal = targetPos;
                        walkNeedsPath = false;
                        moveScale = 0.82f;
                    }
                    else if (eff.IsSniper && distToTarget < 850f && !_cameFromHold)
                    {
                        // 狙击手被贴近时暂不前压
                        walkGoal = null;
                    }
                }
                else if (hasMemory)
                {
                    walkGoal = _brain.LastKnownPosition;
                    moveScale = 0.75f;
                }
            }

            float? walkYaw = walkGoal.HasValue ? WalkYaw(here, walkGoal.Value, clientTime, dt, walkNeedsPath) : null;
            if (!walkYaw.HasValue)
            {
                _lastProgressAtMs = 0;
                _stuckStreakMs = 0;
            }

            // 5. 瞄准朝向（永不无故背对敌人）
            float aimYaw;
            float aimPitch;
            if (hasTarget || hasMemory)
            {
                (aimYaw, aimPitch) = _brain.Aim(clientTime, snap);
            }
            else if (_state == TacticalState.HoldOrCamp && _hasGoal)
            {
                Vector3f watchOff = _goal.WatchPos - here;
                float baseWatch = watchOff.Length2D() > 30f
                    ? MathF.Atan2(watchOff.Y, watchOff.X) * (180f / MathF.PI)
                    : snap.ViewYaw;
                float sweep = MathF.Sin(clientTime * 0.0014f + _owner.Id * 0.7f) * 14f;
                aimYaw = PlayerBotBrain.Wrap(baseWatch + sweep);
                aimPitch = 0f;
            }
            else
            {
                aimYaw = walkYaw ?? PlayerBotBrain.Wrap(snap.ViewYaw + _strafeDir * 35f);
                aimPitch = 0f;
            }
            _brain.Turn(snap, aimYaw, aimPitch, dt);

            // 6. 输出 ForwardMove / RightMove
            UserCmd cmd = default;
            if (walkYaw.HasValue)
            {
                float relRad = PlayerBotBrain.Wrap(walkYaw.Value - snap.ViewYaw) * (MathF.PI / 180f);
                cmd.ForwardMove = MathF.Cos(relRad) * moveScale;
                cmd.RightMove = -MathF.Sin(relRad) * moveScale;
            }

            if (hasTarget && !eff.IsSniper && !snap.IsStartReload && _state == TacticalState.Engage)
            {
                if (targetInvincible && distToTarget < 450f && eff.Aggression < 0.7f)
                {
                    cmd.ForwardMove = -0.65f;
                    cmd.RightMove = _strafeDir * Math.Max(0.45f, eff.StrafeIntensity * 0.8f);
                }
                else if (!walkYaw.HasValue)
                {
                    bool steady = !eff.DisableLongRangeSteady && !eff.IsMelee && distToTarget > 900f && _brain.SteadyForBurst(clientTime);
                    cmd.RightMove = steady ? 0f : _strafeDir * (eff.IsMelee ? 0.28f : Math.Clamp(eff.StrafeIntensity * 0.85f, 0.20f, 0.85f));
                    if (bioHuman && distToTarget < 380f)
                    {
                        cmd.ForwardMove = -0.8f;
                    }
                }
            }

            // 7. 微操原语：JumpPeek（不干扰 Tick 内的低障翻越自动跳）
            bool grounded = _owner.OfficialPhysics?.IsReady == true ? snap.OnGround : _owner.Physics.IsOnGround;
            if (_enteredEngageFromCoverOrAdvance && hasTarget)
            {
                _enteredEngageFromCoverOrAdvance = false;
                if (!eff.IsSniper && grounded && distToTarget < 550f && clientTime >= _jumpPeekCooldownUntilMs)
                {
                    _jumpPeekCooldownUntilMs = clientTime + 2500;
                    if (_owner.Rng.NextSingle() < eff.JumpPeekChance)
                    {
                        cmd.Jump = true;
                    }
                }
            }

            // 8. 微操原语：CrouchBurst 下蹲急停
            if (eff.IsMelee || !grounded || snap.IsStartReload)
            {
                _crouchUntilMs = 0;
            }
            else if (clientTime < _crouchUntilMs)
            {
                cmd.Duck = true;
            }
            else if (_state == TacticalState.Engage && hasTarget && !targetInvincible &&
                     _brain.SteadyForBurst(clientTime) && clientTime >= _crouchCooldownUntilMs)
            {
                _crouchCooldownUntilMs = clientTime + 1800;
                if (_owner.Rng.NextSingle() < eff.CrouchStopChance)
                {
                    _crouchUntilMs = clientTime + 250 + _owner.Rng.Next(201);
                    cmd.Duck = true;
                }
            }

            // 9. 开火门控（严守和平模式 / 3 秒出生无敌停火 / 掩体 / 换弹 / 狙击急停开镜）
            if (_owner.IsPeaceful || !hasTarget || targetInvincible || _state == TacticalState.RetreatCover ||
                snap.IsStartReload || _owner.Weapon.HasPendingMelee)
            {
                return cmd;
            }

            if (distToTarget > eff.MaxEngagementRange) return cmd;

            float speed2D = _owner.OfficialPhysics?.IsReady == true ? snap.Velocity2D : _owner.Physics.Velocity.Length2D();
            if (eff.IsSniper && (!grounded || speed2D > 10f)) return cmd;

            if (!_brain.PullTrigger(clientTime) ||
                (!eff.IsMelee && clientTime < snap.NextAttackTimer) ||
                (eff.IsMelee && clientTime < Math.Min(snap.NextAttackTimer, snap.NextSecondaryAttackTimer)) ||
                !_brain.Ready(clientTime, snap, aimYaw, aimPitch, eff.IsMelee ? 10f : (eff.IsSniper ? 1.5f : 3f), _owner.HasDirectSight))
            {
                return cmd;
            }

            if (eff.IsSniper && snap.Fov >= 90 && snap.CurrentClip > 0)
            {
                if (!snap.ResumeZoom)
                {
                    PlayerPredictionEngine.StepSniperZoom(snap, weapon, secondaryPressed: true, fired: false);
                    _brain.Scoped(clientTime);
                }
                return cmd;
            }

            bool singleShot = eff.IsMelee || eff.IsSniper || eff.IsShotgun || weapon.UsesPistolTrigger || (weapon.Ballistics?.SingleShot ?? false);
            float heavyChance = Math.Clamp(0.25f + eff.Aggression * 0.25f, 0.25f, 0.50f);
            heavy = eff.IsMelee && _owner.Rng.NextSingle() < heavyChance;
            cmd.Attack = !heavy;
            cmd.Attack2 = heavy;

            _owner.Weapon.TryFireEx(
                snap, _owner.Physics, cmd.Attack, cmd.Attack2,
                _owner.Tables, _owner.OfficialPhysics, _owner.FreeForAll, players,
                out fired, out _, requireDirectSight: !_owner.EncounterBehavior);

            if (fired)
            {
                G_Weapon.ApplyPostFireState(snap, _owner.Tables, weapon, weapon.Name, eff.IsMelee, heavy);
                _brain.Fired(clientTime, singleShot);
                _boltRetreatedForShot = false;
                if (eff.IsSniper && snap.CurrentWeaponName == weapon.Name)
                {
                    PlayerPredictionEngine.StepSniperZoom(snap, weapon, secondaryPressed: false, fired: true);
                }
            }

            return cmd;
        }

        private void EnterEngage(bool fromHold)
        {
            _state = TacticalState.Engage;
            _cameFromHold = fromHold;
            _lastPeekBurstNumber = _brain.BurstNumber;
            _boltRetreatedForShot = false;
            _enteredEngageFromCoverOrAdvance = true;
            _coverGoal = null;
        }

        private void EnterHoldOrCamp(int clientTime, EffectiveStyle eff)
        {
            _state = TacticalState.HoldOrCamp;
            _holdStartMs = clientTime;
            _holdLastAlertMs = clientTime;
            float jitter = 0.8f + _owner.Rng.NextSingle() * 0.4f;
            _holdDurationMs = Math.Clamp((int)(eff.HoldTimeoutSec * jitter * 1000f), 1500, 36000);
        }

        private bool TryEnterRetreatCover(Vector3f here, Vector3f threatPos, CoverReason reason, int clientTime, EffectiveStyle eff)
        {
            Vector3f? cover = FindMultiHopCover(here, threatPos);
            if (!cover.HasValue) return false;

            _state = TacticalState.RetreatCover;
            _coverGoal = cover.Value;
            _coverReason = reason;
            _coverStartMs = clientTime;
            _peekOriginPos = here;
            _navPath.Clear();
            _navPathIdx = 0;

            if (reason == CoverReason.PeekHide)
            {
                float ratio = 0.78f + _owner.Rng.NextSingle() * 0.50f;
                int hideMs = Math.Clamp((int)(eff.PeekHideDurationSec * ratio * 1000f), 700, 1400);
                _peekHideUntilMs = clientTime + hideMs;
            }
            return true;
        }

        private void ExitRetreatCover(Vector3f here, bool hasTarget, bool hasMemory, bool hasObjective, int clientTime, EffectiveStyle eff)
        {
            var reason = _coverReason;
            _coverGoal = null;

            if (hasTarget || hasMemory)
            {
                _state = TacticalState.Engage;
                _lastPeekBurstNumber = _brain.BurstNumber;
                _boltRetreatedForShot = false;
                if (reason == CoverReason.PeekHide)
                {
                    _enteredEngageFromCoverOrAdvance = true;
                }
                return;
            }

            if (_cameFromHold && _hasGoal && !hasObjective && Dist2D(here, _goal.Position) < 650f)
            {
                EnterHoldOrCamp(clientTime, eff);
                return;
            }

            _cameFromHold = false;
            _state = TacticalState.Advance;
        }

        private void AssignNewGoal(Vector3f here, EffectiveStyle eff, bool isFlankSweep, Vector3f? avoidPos, int coordTimeMs)
        {
            if (_coordinator != null)
            {
                PopulateActiveBlacklist(_activeBlacklistScratch, _owner.Snap.ClientTime);
                _goal = _coordinator.RequestGoal(
                    _owner,
                    eff.SpawnCampPreference,
                    eff.HoldAnglePreference,
                    eff.FlankChance,
                    allowSpawnCamp: !eff.DisableHoldOrCamp,
                    isFlankSweep: isFlankSweep,
                    avoidPos: avoidPos,
                    blacklistedNodes: _activeBlacklistScratch,
                    rng: _owner.Rng,
                    serverTimeMs: coordTimeMs);
                _hasGoal = true;
                _navPath.Clear();
                _navPathIdx = 0;
                _lastPathReachedGoal = true;
                return;
            }

            // 极简兜底（无协调器时）
            var nav = _owner.NavGraph;
            if (nav != null && nav.NodeCount > 0)
            {
                int idx = _owner.Rng.Next(nav.NodeCount);
                if (nav.TryGetNode(idx, out var n))
                {
                    var p = new Vector3f(n.X, n.Y, n.Z);
                    _goal = new TacticalGoal(p, p, idx, TacticalGoalKind.AdvanceLane);
                    _hasGoal = true;
                    return;
                }
            }
            _goal = new TacticalGoal(here, here, -1, TacticalGoalKind.AdvanceLane);
            _hasGoal = true;
        }

        /// <summary>
        /// 1~2 跳掩体邻格搜索（<= 520cm，对威胁点眼高无直视）
        /// </summary>
        private Vector3f? FindMultiHopCover(Vector3f here, Vector3f threat)
        {
            var nav = _owner.NavGraph;
            if (nav == null || nav.NodeCount == 0) return null;

            int startIdx = nav.FindNearestNode(here.X, here.Y, here.Z);
            if (startIdx < 0 || !nav.TryGetNode(startIdx, out var startNode)) return null;

            Vector3f threatEye = new Vector3f(threat.X, threat.Y, threat.Z + 125f);
            Vector3f? bestCover = null;
            float bestScore = float.MaxValue;

            var visited = new HashSet<int> { startIdx };
            var frontier = new List<(int NodeIdx, int Depth)> { (startIdx, 0) };

            for (int q = 0; q < frontier.Count; q++)
            {
                var (curIdx, depth) = frontier[q];
                if (depth >= 2) continue;
                if (!nav.TryGetNode(curIdx, out var curNode)) continue;

                for (int i = 0; i < curNode.Neighbors.Count; i++)
                {
                    int nbIdx = curNode.Neighbors[i];
                    if (!visited.Add(nbIdx) || !nav.TryGetNode(nbIdx, out var nb)) continue;

                    float d = MathF.Sqrt((nb.X - here.X) * (nb.X - here.X) + (nb.Y - here.Y) * (nb.Y - here.Y));
                    if (d > 520f) continue;

                    frontier.Add((nbIdx, depth + 1));

                    Vector3f cand = new Vector3f(nb.X, nb.Y, nb.Z);
                    Vector3f candEye = new Vector3f(nb.X, nb.Y, nb.Z + 125f);
                    if (!_owner.HasDirectSight(threatEye, candEye) &&
                        (depth == 0 || _owner.HasDirectSight(new Vector3f(here.X, here.Y, here.Z + 70f), new Vector3f(nb.X, nb.Y, nb.Z + 70f)) || d <= 520f))
                    {
                        float score = d + depth * 90f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestCover = cand;
                        }
                    }
                }
            }

            return bestCover;
        }

        private float? WalkYaw(Vector3f here, Vector3f goal, int nowMs, float dt, bool needsPath)
        {
            Vector3f offset = goal - here;
            float dist2D = offset.Length2D();
            if (dist2D < 85f && Math.Abs(offset.Z) < 160f)
            {
                return null;
            }

            float directYaw = MathF.Atan2(offset.Y, offset.X) * (180f / MathF.PI);

            // 卡死检测（< 35cm / 750ms -> 计数+避让+重规划；>= 1500ms -> 拉黑换线）
            if (_lastProgressAtMs == 0)
            {
                _lastProgressAtMs = nowMs;
                _lastProgressPos = here;
                _stuckStreakMs = 0;
            }
            else if (nowMs - _lastProgressAtMs >= 750)
            {
                float moved = (here - _lastProgressPos).Length2D();
                int elapsed = nowMs - _lastProgressAtMs;
                _lastProgressAtMs = nowMs;
                _lastProgressPos = here;

                if (moved < 35f)
                {
                    _stuckStreakMs += elapsed;
                    _owner.IncrementRecoveryCount();
                    _navPath.Clear();
                    _navPathIdx = 0;
                    _navRecalcAtMs = 0;
                    _steerYawOffset = _owner.FindClearSteerOffset(directYaw, forceChange: true);
                    _steerUntilMs = nowMs + 650;

                    if (_stuckStreakMs >= 1500 && _state == TacticalState.Advance && _hasGoal)
                    {
                        BlacklistGoalNode(nowMs, 15_000);
                        _stuckStreakMs = 0;
                        _state = TacticalState.FlankSweep;
                        return directYaw + _steerYawOffset;
                    }
                }
                else
                {
                    _stuckStreakMs = 0;
                }
            }

            if (nowMs < _steerUntilMs)
            {
                return directYaw + _steerYawOffset;
            }

            Vector3f target = goal;
            var nav = _owner.NavGraph;
            if (needsPath && nav != null && nav.NodeCount > 0)
            {
                bool direct = dist2D <= 420f && Math.Abs(offset.Z) < 65f &&
                              _owner.HasDirectSight(new Vector3f(here.X, here.Y, here.Z + 70f), new Vector3f(goal.X, goal.Y, goal.Z + 70f));
                if (direct)
                {
                    _navPath.Clear();
                    _navPathIdx = 0;
                    _lastPathReachedGoal = true;
                }
                else
                {
                    if (_navPathIdx >= _navPath.Count || nowMs >= _navRecalcAtMs || (goal - _pathGoal).Length2D() > 260f)
                    {
                        var (path, reached) = nav.FindPathEx(here.X, here.Y, here.Z, goal.X, goal.Y, goal.Z);
                        _navPath.Clear();
                        _navPath.AddRange(path);
                        _navPathIdx = 0;
                        _pathGoal = goal;
                        _lastPathReachedGoal = reached;
                        _navRecalcAtMs = nowMs + 750;
                    }

                    while (_navPathIdx < _navPath.Count &&
                           nav.TryGetNode(_navPath[_navPathIdx], out var wp) &&
                           MathF.Sqrt((wp.X - here.X) * (wp.X - here.X) + (wp.Y - here.Y) * (wp.Y - here.Y)) < 95f &&
                           Math.Abs(wp.Z - here.Z) < 150f)
                    {
                        _navPathIdx++;
                    }

                    if (_navPathIdx < _navPath.Count && nav.TryGetNode(_navPath[_navPathIdx], out var nextWp))
                    {
                        target = new Vector3f(nextWp.X, nextWp.Y, nextWp.Z);
                    }
                }
            }

            Vector3f step = target - here;
            float yaw = MathF.Atan2(step.Y, step.X) * (180f / MathF.PI);
            if (!_owner.IsRayClear2D(here.X, here.Y, here.Z + 70f, yaw, 190f))
            {
                yaw += _owner.FindClearSteerOffset(yaw, forceChange: false);
            }
            return yaw;
        }

        private void BlacklistGoalNode(int nowMs, int ttlMs)
        {
            if (_hasGoal && _goal.NodeIdx >= 0)
            {
                _blacklistedNodes[_goal.NodeIdx] = nowMs + ttlMs;
            }
        }

        private void PruneBlacklist(int nowMs)
        {
            if (_blacklistedNodes.Count == 0) return;
            List<int>? expired = null;
            foreach (var kv in _blacklistedNodes)
            {
                if (nowMs >= kv.Value)
                {
                    expired ??= new List<int>();
                    expired.Add(kv.Key);
                }
            }
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++)
                {
                    _blacklistedNodes.Remove(expired[i]);
                }
            }
        }

        private void PopulateActiveBlacklist(HashSet<int> dest, int nowMs)
        {
            dest.Clear();
            foreach (var kv in _blacklistedNodes)
            {
                if (nowMs < kv.Value) dest.Add(kv.Key);
            }
        }

        private static float Dist2D(Vector3f a, Vector3f b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return MathF.Sqrt(dx * dx + dy * dy);
        }
    }
}

using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// PVE / 遭遇战（Industrial 等 encounterBehavior）专用 Bot 决策大脑（从 BotAgent 零改动拆分）
    /// </summary>
    internal sealed class EncounterBotBrain
    {
        private readonly BotAgent _owner;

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
        private List<int> _navPath = new List<int>();
        private int _navPathIdx;
        private float _navRecalcTimer;

        public EncounterBotBrain(BotAgent owner, float spawnX, float spawnY)
        {
            _owner = owner;
            _lastCheckX = spawnX;
            _lastCheckY = spawnY;
        }

        public void Reset()
        {
            _steerHoldTimer = 0f;
            _navPath.Clear();
            _navPathIdx = 0;
            _navRecalcTimer = 0f;
            _targetLockTime = 0f;
            _visibleTargetId = 0;
            _burstTimer = 0f;
            _burstCooldown = 0f;
        }

        public void ResetStaticLock()
        {
            _visibleTargetId = 0;
            _targetLockTime = 0f;
            _burstTimer = 0f;
            _burstCooldown = 0f;
        }

        public UserCmd Decide(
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
            float muzzleZ = _owner.Snap.PosZ + _owner.Snap.ViewHeight;
            var eyePos = new Vector3f(_owner.Snap.PosX, _owner.Snap.PosY, muzzleZ);

            for (int i = 0; i < allEntities.Count; i++)
            {
                var e = allEntities[i];
                if (e.Id == _owner.Id || e.IsDead) continue;
                if (!_owner.FreeForAll && e.Team == _owner.Team) continue;

                float dx = e.PosX - _owner.Snap.PosX;
                float dy = e.PosY - _owner.Snap.PosY;
                float dz = e.PosZ - _owner.Snap.PosZ;
                float distSq = dx * dx + dy * dy + dz * dz;

                if (distSq < bestAnyDistSq)
                {
                    bestAnyDistSq = distSq;
                    bestAnyTarget = e;
                }

                if (distSq < bestVisibleDistSq && _owner.HasDirectSight(eyePos, new Vector3f(e.PosX, e.PosY, BotAgent.BodyAimZ(e))))
                {
                    bestVisibleDistSq = distSq;
                    bestVisibleTarget = e;
                }
            }

            PlayerBasicInfo? bestTarget = bestVisibleTarget ?? bestAnyTarget;

            if (!wDef.IsMelee && _owner.Snap.CurrentCarryClip <= 0)
            {
                _owner.Snap.CurrentCarryClip = Math.Max(30, _owner.Snap.MaxClip * 4);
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
                float dx = bestTarget.PosX - _owner.Snap.PosX;
                float dy = bestTarget.PosY - _owner.Snap.PosY;
                float targetZ = BotAgent.BodyAimZ(bestTarget);
                float dz = targetZ - muzzleZ;
                float dist2D = (float)Math.Sqrt(dx * dx + dy * dy);

                float desiredYaw = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                float desiredPitch = (float)(Math.Atan2(dz, Math.Max(1f, dist2D)) * 180.0 / Math.PI);

                bool hasLos = _owner.HasDirectSight(eyePos, new Vector3f(bestTarget.PosX, bestTarget.PosY, targetZ));
                if (!hasLos || bestTarget.Id != _visibleTargetId)
                {
                    _visibleTargetId = hasLos ? bestTarget.Id : 0;
                    _targetLockTime = 0f;
                }

                float engagementRange = Math.Min(wDef.ShotDistance,
                    isShotgun ? BotAgent.CloseEngagementDistance : BotAgent.MaxEngagementDistance);
                bool holdSniperPosition = isSniper && hasLos && dist2D < engagementRange && objectivePoint == null;

                _strafeTimer += dt;
                if (_strafeTimer >= _strafeDuration)
                {
                    _strafeTimer = 0f;
                    _strafeDir = -_strafeDir;
                    _strafeDuration = 0.45f + (float)_owner.Rng.NextDouble() * 0.50f;
                }

                if (_steerHoldTimer > 0f) _steerHoldTimer = Math.Max(0f, _steerHoldTimer - dt);

                _stuckTimer += dt;
                if (_stuckTimer >= 0.75f)
                {
                    float moved = Math.Abs(_owner.Snap.PosX - _lastCheckX) + Math.Abs(_owner.Snap.PosY - _lastCheckY);
                    _lastCheckX = _owner.Snap.PosX;
                    _lastCheckY = _owner.Snap.PosY;
                    _stuckTimer = 0f;
                    if (!holdSniperPosition && moved < 55f && dist2D > 160f)
                    {
                        _owner.WallFollowSign = -_owner.WallFollowSign;
                        _steerYawOffset = _owner.FindClearSteerOffset(desiredYaw, forceChange: true);
                        _steerHoldTimer = 2.4f;
                        cmd.Jump = _owner.Rng.NextDouble() < 0.45;
                    }
                }

                float goalX = bestTarget.PosX, goalY = bestTarget.PosY, goalZ = bestTarget.PosZ;
                if (objectivePoint != null && objectivePoint.Length >= 3 && !hasLos && dist2D > 600f)
                {
                    goalX = objectivePoint[0];
                    goalY = objectivePoint[1];
                    goalZ = objectivePoint[2];
                }
                float goalYaw = (float)(Math.Atan2(goalY - _owner.Snap.PosY, goalX - _owner.Snap.PosX) * 180.0 / Math.PI);

                float navYaw = goalYaw;
                bool usedNavNode = false;
                bool steeringAroundObstacle = false;
                if (_steerHoldTimer > 1.2f)
                {
                    navYaw = goalYaw + _steerYawOffset;
                    usedNavNode = true;
                    steeringAroundObstacle = true;
                }
                else if (_owner.NavGraph != null && _owner.NavGraph.NodeCount > 0 && !hasLos)
                {
                    _navRecalcTimer -= dt;
                    if (_navRecalcTimer <= 0f || _navPathIdx >= _navPath.Count)
                    {
                        _navRecalcTimer = 0.85f + (_owner.Id % 5) * 0.12f;
                        _navPath = _owner.NavGraph.FindPath(_owner.Snap.PosX, _owner.Snap.PosY, _owner.Snap.PosZ, goalX, goalY, goalZ);
                        _navPathIdx = 0;
                    }
                    while (_navPathIdx < _navPath.Count && _owner.NavGraph.TryGetNode(_navPath[_navPathIdx], out var wp))
                    {
                        float wdx = wp.X - _owner.Snap.PosX, wdy = wp.Y - _owner.Snap.PosY;
                        if (wdx * wdx + wdy * wdy < 130f * 130f && Math.Abs(wp.Z - _owner.Snap.PosZ) < 160f)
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
                    if (_steerHoldTimer > 0f && !_owner.IsRayClear2D(_owner.Snap.PosX, _owner.Snap.PosY, _owner.Snap.PosZ + 70f, goalYaw, 420f))
                    {
                        float curFollow = goalYaw + _steerYawOffset;
                        if (!_owner.IsRayClear2D(_owner.Snap.PosX, _owner.Snap.PosY, _owner.Snap.PosZ + 70f, curFollow, 140f))
                        {
                            _steerYawOffset = _owner.FindClearSteerOffset(goalYaw, forceChange: false);
                        }
                        navYaw = goalYaw + _steerYawOffset;
                        steeringAroundObstacle = true;
                    }
                    else if (!_owner.IsRayClear2D(_owner.Snap.PosX, _owner.Snap.PosY, _owner.Snap.PosZ + 70f, goalYaw, 200f))
                    {
                        _steerYawOffset = _owner.FindClearSteerOffset(goalYaw, forceChange: false);
                        _steerHoldTimer = 2.2f;
                        navYaw = goalYaw + _steerYawOffset;
                        steeringAroundObstacle = true;
                    }
                }

                float aimTargetYaw = hasLos ? desiredYaw : navYaw;
                float deltaAimYaw = NormalizeAngle(aimTargetYaw - _owner.Snap.ViewYaw);
                float turnSpeed = _owner.Difficulty == "hard" ? 720f : (_owner.Difficulty == "easy" ? 240f : 460f);
                float maxStepYaw = turnSpeed * dt;
                _owner.Snap.ViewYaw = Math.Abs(deltaAimYaw) <= maxStepYaw
                    ? aimTargetYaw
                    : _owner.Snap.ViewYaw + Math.Sign(deltaAimYaw) * maxStepYaw;

                float aimPitch = hasLos ? desiredPitch : 0f;
                float deltaPitch = aimPitch - _owner.Snap.ViewPitch;
                float maxStepPitch = (turnSpeed * 0.7f) * dt;
                _owner.Snap.ViewPitch = Math.Abs(deltaPitch) <= maxStepPitch
                    ? aimPitch
                    : _owner.Snap.ViewPitch + Math.Sign(deltaPitch) * maxStepPitch;
                _owner.Snap.MoveYaw = _owner.Snap.ViewYaw;
                _owner.Snap.MovePitch = _owner.Snap.ViewPitch;

                float losYawDiff = Math.Abs(NormalizeAngle(desiredYaw - _owner.Snap.ViewYaw));

                if (isMelee)
                {
                    if (!_owner.IsPeaceful && !_owner.Weapon.HasPendingMelee && dist2D <= 195f && losYawDiff < 38f && hasLos)
                    {
                        bool heavy = _owner.Rng.NextDouble() < (_owner.Difficulty == "hard" ? 0.50 : 0.35);
                        cmd.Attack = !heavy;
                        cmd.Attack2 = heavy;
                        _owner.Weapon.TryFireEx(
                            _owner.Snap,
                            _owner.Physics,
                            !heavy,
                            heavy,
                            _owner.Tables,
                            _owner.OfficialPhysics,
                            _owner.FreeForAll,
                            allEntities,
                            out botFired,
                            out _,
                            requireDirectSight: !_owner.EncounterBehavior);
                        botHeavyMelee = heavy && botFired;
                        if (botFired)
                        {
                            G_Weapon.ApplyPostFireState(_owner.Snap, _owner.Tables, wDef, wDef.Name, true, botHeavyMelee);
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

                    bool lowAmmo = _owner.Snap.MaxClip > 0 && _owner.Snap.CurrentClip <= Math.Max(3, _owner.Snap.MaxClip / 6) && _owner.Snap.CurrentCarryClip > 0;
                    if (lowAmmo && !hasLos && !_owner.Snap.IsStartReload)
                    {
                        PlayerPredictionEngine.StepReload(_owner.Snap, wDef, reloadPressed: true, attackDown: false, _owner.Tables);
                    }

                    float reqLock = _owner.Difficulty == "hard" ? 0.06f : (_owner.Difficulty == "easy" ? 0.40f : 0.28f);
                    float aimCone = _owner.Difficulty == "hard" ? 12f : (_owner.Difficulty == "easy" ? 28f : 18f);
                    bool inAim = losYawDiff < aimCone;
                    bool canEngage = !_owner.IsPeaceful && !_owner.Weapon.HasPendingMelee && hasLos && inAim && _targetLockTime >= reqLock
                        && dist2D < engagementRange && !_owner.Snap.IsStartReload;

                    if (isSniper)
                    {
                        float speed2D = _owner.OfficialPhysics?.IsReady == true ? _owner.Snap.Velocity2D : _owner.Physics.Velocity.Length2D();
                        bool grounded = _owner.OfficialPhysics?.IsReady == true ? _owner.Snap.OnGround : _owner.Physics.IsOnGround;
                        if (holdSniperPosition && canEngage && grounded && speed2D <= 10f)
                        {
                            if (_owner.Snap.CurrentClip == 0 || _owner.Snap.Fov < 90)
                            {
                                cmd.Attack = true;
                                _owner.Weapon.TryFireEx(
                                    _owner.Snap,
                                    _owner.Physics,
                                    primaryDown: true,
                                    secondaryDown: false,
                                    _owner.Tables,
                                    _owner.OfficialPhysics,
                                    _owner.FreeForAll,
                                    allEntities,
                                    out botFired,
                                    out _,
                                    requireDirectSight: !_owner.EncounterBehavior);
                                if (botFired)
                                {
                                    G_Weapon.ApplyPostFireState(_owner.Snap, _owner.Tables, wDef, wDef.Name, false, false);
                                    if (_owner.Snap.CurrentWeaponName == wDef.Name)
                                    {
                                        PlayerPredictionEngine.StepSniperZoom(_owner.Snap, wDef, secondaryPressed: false, fired: true);
                                    }
                                }
                            }
                            else if (!_owner.Snap.ResumeZoom)
                            {
                                PlayerPredictionEngine.StepSniperZoom(_owner.Snap, wDef, secondaryPressed: true, fired: false);
                            }
                        }
                    }
                    else if (canEngage && _burstCooldown <= 0f && !(wDef.Ballistics?.SingleShot == true && _owner.Snap.ShotsFired > 0))
                    {
                        cmd.Attack = true;
                        _owner.Weapon.TryFireEx(
                            _owner.Snap,
                            _owner.Physics,
                            primaryDown: true,
                            secondaryDown: false,
                            _owner.Tables,
                            _owner.OfficialPhysics,
                            _owner.FreeForAll,
                            allEntities,
                            out botFired,
                            out _,
                            requireDirectSight: !_owner.EncounterBehavior);
                        if (botFired)
                        {
                            G_Weapon.ApplyPostFireState(_owner.Snap, _owner.Tables, wDef, wDef.Name, false, false);
                        }
                        _burstTimer += dt;
                        float maxBurst = _owner.Difficulty == "hard" ? 0.70f : (_owner.Difficulty == "easy" ? 0.35f : 0.50f);
                        if (_burstTimer >= maxBurst)
                        {
                            _burstTimer = 0f;
                            _burstCooldown = _owner.Difficulty == "hard" ? 0.12f : (_owner.Difficulty == "easy" ? 0.40f : 0.35f);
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
                        if (_strafeTimer < 0.05f && _owner.Rng.NextDouble() < 0.35) cmd.Jump = true;
                    }
                    else if (!hasLos || dist2D > BotAgent.CloseEngagementDistance)
                    {
                        cmd.ForwardMove = 1.0f;
                        cmd.RightMove = hasLos ? (_strafeDir * 0.35f) : 0f;
                    }
                    else
                    {
                        cmd.ForwardMove = dist2D > 350f ? 0.25f : -0.15f;
                        cmd.RightMove = _strafeDir * 0.85f;
                        if (hasLos && _strafeTimer < 0.05f && _owner.Rng.NextDouble() < 0.25)
                        {
                            cmd.Jump = true;
                        }
                        else if (hasLos && _strafeDir < 0f && dist2D > 250f && _owner.Difficulty != "easy")
                        {
                            cmd.Duck = _owner.Rng.NextDouble() < 0.35;
                        }
                    }
                }

                if (isBioInfected && dist2D > 160f && dist2D < 500f && _strafeTimer < 0.04f && _owner.Rng.NextDouble() < 0.30)
                {
                    cmd.Jump = true;
                }
                if (steeringAroundObstacle)
                {
                    float relativeYaw = NormalizeAngle(navYaw - _owner.Snap.ViewYaw) * (MathF.PI / 180f);
                    cmd.ForwardMove = MathF.Cos(relativeYaw);
                    cmd.RightMove = -MathF.Sin(relativeYaw);
                }
            }
            else if (objectivePoint != null && objectivePoint.Length >= 2)
            {
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                float dx = objectivePoint[0] - _owner.Snap.PosX;
                float dy = objectivePoint[1] - _owner.Snap.PosY;
                float yaw = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                _owner.Snap.ViewYaw = yaw;
                _owner.Snap.MoveYaw = yaw;
                _owner.Snap.ViewPitch = 0f;
                _owner.Snap.MovePitch = 0f;
                cmd.ForwardMove = 1.0f;
            }
            else
            {
                _visibleTargetId = 0;
                _targetLockTime = 0f;
                float baseYaw = _owner.Snap.ViewYaw;
                if (!_owner.IsRayClear2D(_owner.Snap.PosX, _owner.Snap.PosY, _owner.Snap.PosZ + 70f, baseYaw, 200f))
                {
                    baseYaw += _owner.FindClearSteerOffset(baseYaw, forceChange: false);
                }
                _owner.Snap.ViewYaw = baseYaw;
                _owner.Snap.MoveYaw = baseYaw;
                _owner.Snap.ViewPitch = 0f;
                _owner.Snap.MovePitch = 0f;
                cmd.ForwardMove = 1.0f;
            }

            return cmd;
        }

        private static float NormalizeAngle(float angle)
        {
            while (angle > 180f) angle -= 360f;
            while (angle < -180f) angle += 360f;
            return angle;
        }
    }
}

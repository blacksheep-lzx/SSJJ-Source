using System.Linq;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;
using WeaponDef = SSJJ.Server.Config.WeaponDef;

namespace SSJJ.Server.QuakeServer;

public sealed class G_Missile
{
    // 官方 SceneMoveData.worldGravity = 2032 cm/s²；CS/SSJJ 手雷重力系数约 0.55x (~1120 cm/s²)
    public const float GRAVITY = 1120f;
    public const float BOUNCE_RESTITUTION = 0.45f;
    public const float GROUND_FRICTION = 0.70f;
    public const float SPLASH_RADIUS = 320f;
    public const int MAX_SPLASH_DAMAGE = 105;
    // The smoke_area wrapper points at yanwudan, whose non-looping ParticleSystems run for this duration.
    public const float SmokeDurationSec = 20.046667f;
    private const float SurfaceClearance = 4f;
    private const float RestSpeed = 50f;

    private enum GrenadeEffect { Blast, Flash, Smoke }

    private sealed class Missile(int ownerId, SceneWeaponDrop flight, GrenadeEffect effect, Vector3f position, Vector3f velocity)
    {
        public int OwnerId { get; } = ownerId;
        public SceneWeaponDrop Flight { get; } = flight;
        public GrenadeEffect Effect { get; } = effect;
        public Vector3f Position = position;
        public Vector3f Velocity = velocity;
        public float FuseSec = 2.5f;
        public Vector3f? LastGroundPoint;
    }

    private readonly record struct Impact(Vector3f Position, Vector3f Normal);
    private sealed class SmokeCloud(SceneSmokeData scene)
    {
        public SceneSmokeData Scene { get; } = scene;
        public float RemainingSec = SmokeDurationSec;
    }

    private sealed class ChargeProjectile(
        int ownerId,
        int ownerTeam,
        string weaponName,
        float chargeRatio,
        float damageMultiplier,
        float gravity,
        SceneMoveEntity entity,
        Vector3f position,
        Vector3f velocity)
    {
        public int OwnerId { get; } = ownerId;
        public int OwnerTeam { get; } = ownerTeam;
        public string WeaponName { get; } = weaponName;
        public float ChargeRatio { get; } = chargeRatio;
        public float DamageMultiplier { get; } = damageMultiplier;
        public float Gravity { get; } = gravity;
        public SceneMoveEntity Entity { get; } = entity;
        public Vector3f Position = position;
        public Vector3f Velocity = velocity;
        public float Age;
    }

    private readonly List<Missile> _activeMissiles = new();
    private readonly List<SmokeCloud> _smokeClouds = new();
    private readonly List<ChargeProjectile> _activeProjectiles = new();
    private readonly List<int> _removedMoveEntityIds = new();

    public event Action<GrenadeExplosionEventData>? OnGrenadeExploded;

    public IEnumerable<SceneWeaponDrop> FlyingWeapons => _activeMissiles.Select(missile => missile.Flight);
    public IEnumerable<SceneSmokeData> SmokeClouds => _smokeClouds.Select(cloud => cloud.Scene);
    public IEnumerable<SceneMoveEntity> ActiveMoveEntities => _activeProjectiles.Select(p => p.Entity);

    public List<int> DrainRemovedMoveEntityIds()
    {
        if (_removedMoveEntityIds.Count == 0) return new List<int>(0);
        var ids = new List<int>(_removedMoveEntityIds);
        _removedMoveEntityIds.Clear();
        return ids;
    }

    public void SpawnGrenade(PlayerBasicInfo thrower, float speed = 0f, string weaponName = "grenade", int weaponType = 3, OfficialPhysicsWorld? physicsWorld = null, bool isShortThrow = false)
    {
        if (thrower.IsDead) return;
        float yaw = thrower.ViewYaw * MathF.PI / 180f;
        float pitch = thrower.ViewPitch * MathF.PI / 180f;
        float cosYaw = MathF.Cos(yaw);
        float sinYaw = MathF.Sin(yaw);
        float cosPitch = MathF.Cos(pitch);
        float sinPitch = MathF.Sin(pitch);

        // SSJJ 约定（见 ComputeUserCommandSystem / YawPitchUtility / AngleUtils）：+ViewPitch 为抬头（+Z），-ViewPitch 为低头（-Z）
        var forward = new Vector3f(cosYaw * cosPitch, sinYaw * cosPitch, sinPitch);
        // Z-up 右手系：+X 前、+Y 左、-Y 右、+Z 上（up = right × forward）
        var right = new Vector3f(sinYaw, -cosYaw, 0f);
        var up = new Vector3f(-cosYaw * sinPitch, -sinYaw * sinPitch, cosPitch);

        var eye = new Vector3f(thrower.PosX, thrower.PosY, thrower.PosZ + thrower.ViewHeight);
        var desiredPos = eye + forward * 42f + right * 10f - up * 4f;
        var position = desiredPos;
        if (physicsWorld?.IsReady == true
            && physicsWorld.TraceRayWithNormal(eye.X, eye.Y, eye.Z, desiredPos.X, desiredPos.Y, desiredPos.Z,
                out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
        {
            var nrm = new Vector3f(nx, ny, nz).Normalized();
            position = new Vector3f(hx, hy, hz) + nrm * SurfaceClearance;
        }

        Vector3f velocity;
        if (speed > 0f)
        {
            // 显式指定速度（兼容单测如 speed: 40f）
            float effectiveSpeed = isShortThrow ? speed * 0.55f : speed;
            float loft = isShortThrow ? 160f * 0.65f : 160f;
            velocity = new Vector3f(
                forward.X * effectiveSpeed + thrower.VelX * 0.65f,
                forward.Y * effectiveSpeed + thrower.VelY * 0.65f,
                forward.Z * effectiveSpeed + loft + thrower.VelZ * 0.65f);
        }
        else
        {
            // 对齐 CS/SSJJ 厘米尺度投掷：+pitch 为仰角，平视自带约 +10° 仰角，随视角抬头/低头调节力度并叠加玩家移速
            float throwPitchDeg = Math.Clamp(thrower.ViewPitch + (90f - MathF.Abs(thrower.ViewPitch)) * (10f / 90f), -89f, 89f);
            float throwPitchRad = throwPitchDeg * MathF.PI / 180f;
            float throwSpeed = Math.Clamp((90f + throwPitchDeg) * 14.5f, 850f, 1550f);
            if (isShortThrow) throwSpeed *= 0.55f;
            float cosTP = MathF.Cos(throwPitchRad);
            float sinTP = MathF.Sin(throwPitchRad);
            velocity = new Vector3f(
                cosYaw * cosTP * throwSpeed + thrower.VelX * 0.65f,
                sinYaw * cosTP * throwSpeed + thrower.VelY * 0.65f,
                sinTP * throwSpeed + thrower.VelZ * 0.65f);
        }
        var flight = new SceneWeaponDrop
        {
            Id = SV_Snapshot.AllocTempEntityId(),
            WeaponName = weaponName,
            WeaponSkin = thrower.CurrentWeaponSkinName,
            WeaponType = weaponType
        };
        var effect = weaponName.ToLowerInvariant() switch
        {
            "flashgrenade" or "flashgrenade_ult" => GrenadeEffect.Flash,
            "smoke" or "smoke_ult" or "grenade_smoke" => GrenadeEffect.Smoke,
            _ => GrenadeEffect.Blast
        };
        var missile = new Missile(thrower.Id, flight, effect, position, velocity);
        UpdateFlight(missile);
        _activeMissiles.Add(missile);
    }

    public void SpawnChargeProjectile(PlayerBasicInfo shooter, WeaponDef wDef, float chargeRatio, float damageMultiplier, OfficialPhysicsWorld? physicsWorld = null)
    {
        if (shooter.IsDead) return;
        float clampedCharge = Math.Clamp(chargeRatio, 0f, 1f);
        float yawRad = shooter.ViewYaw * MathF.PI / 180f;
        float pitchRad = shooter.ViewPitch * MathF.PI / 180f;
        float cosPitch = MathF.Cos(pitchRad);
        var forward = new Vector3f(
            MathF.Cos(yawRad) * cosPitch,
            MathF.Sin(yawRad) * cosPitch,
            MathF.Sin(pitchRad)).Normalized();

        var eye = new Vector3f(shooter.PosX, shooter.PosY, shooter.PosZ + shooter.ViewHeight);
        var desiredPos = eye + forward * 28f;
        var position = desiredPos;
        if (physicsWorld?.IsReady == true
            && physicsWorld.TraceRayWithNormal(eye.X, eye.Y, eye.Z, desiredPos.X, desiredPos.Y, desiredPos.Z,
                out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
        {
            var nrm = new Vector3f(nx, ny, nz).Normalized();
            position = new Vector3f(hx, hy, hz) + nrm * SurfaceClearance;
        }

        // 比子弹（瞬时射线）略慢的可视抛射物：随蓄力比例提升初速与弹道平直度
        float speed = 1600f + 1600f * clampedCharge;
        float gravity = 650f * (1f - 0.55f * clampedCharge);
        var velocity = forward * speed;
        var entity = new SceneMoveEntity
        {
            Id = SV_Snapshot.AllocTempEntityId(),
            Name = wDef.Name,
            X = position.X,
            Y = position.Y,
            Z = position.Z,
            Yaw = shooter.ViewYaw,
            Pitch = shooter.ViewPitch,
            Roll = 0f,
            Scale = 1f,
            Team = shooter.Team,
            Cid = shooter.CharacterId,
            ParentId = shooter.Id
        };
        _activeProjectiles.Add(new ChargeProjectile(
            shooter.Id,
            shooter.Team,
            wDef.Name,
            clampedCharge,
            damageMultiplier,
            gravity,
            entity,
            position,
            velocity));
    }

    public void TickProjectiles(float dt, OfficialPhysicsWorld? physicsWorld, bool freeForAll, IReadOnlyList<PlayerBasicInfo> players, GameTables tables)
    {
        if (dt <= 0f || _activeProjectiles.Count == 0) return;

        for (int i = _activeProjectiles.Count - 1; i >= 0; i--)
        {
            var proj = _activeProjectiles[i];
            proj.Age += dt;
            if (proj.Age >= 3.5f)
            {
                _removedMoveEntityIds.Add(proj.Entity.Id);
                _activeProjectiles.RemoveAt(i);
                continue;
            }

            var start = proj.Position;
            proj.Velocity.Z -= proj.Gravity * dt;
            var end = start + proj.Velocity * dt;
            var delta = end - start;
            float segLen = delta.Length();
            var segDir = segLen > 1e-4f ? delta * (1f / segLen) : new Vector3f(1f, 0f, 0f);

            proj.Entity.Yaw = MathF.Atan2(proj.Velocity.Y, proj.Velocity.X) * (180f / MathF.PI);
            proj.Entity.Pitch = MathF.Atan2(proj.Velocity.Z, MathF.Max(1f, proj.Velocity.Length2D())) * (180f / MathF.PI);
            proj.Entity.Roll = 0f;

            float bestWallDist = segLen;
            Vector3f wallPos = end;
            Vector3f wallNormal = new(0f, 0f, 1f);
            bool hitWall = false;

            if (physicsWorld?.IsReady == true)
            {
                if (physicsWorld.Industrial?.TraceGrenade(start, end, out var indWall, out var indNormal) == true)
                {
                    float indDist = (indWall - start).Length();
                    if (indDist <= bestWallDist)
                    {
                        bestWallDist = indDist;
                        wallPos = indWall;
                        wallNormal = indNormal;
                        hitWall = true;
                    }
                }
                if (physicsWorld.TraceRayWithNormal(start.X, start.Y, start.Z, end.X, end.Y, end.Z,
                    out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
                {
                    var bspHit = new Vector3f(hx, hy, hz);
                    float bspDist = (bspHit - start).Length();
                    if (bspDist <= bestWallDist)
                    {
                        bestWallDist = bspDist;
                        wallPos = bspHit;
                        wallNormal = new Vector3f(nx, ny, nz).Normalized();
                        hitWall = true;
                    }
                }
            }
            else if (end.Z <= PlayerPhysicsState.FloorElevation && proj.Velocity.Z < 0f)
            {
                float ratio = Math.Clamp((start.Z - PlayerPhysicsState.FloorElevation) / Math.Max(1e-4f, start.Z - end.Z), 0f, 1f);
                wallPos = start + delta * ratio;
                wallPos.Z = PlayerPhysicsState.FloorElevation;
                wallNormal = new Vector3f(0f, 0f, 1f);
                bestWallDist = ratio * segLen;
                hitWall = true;
            }

            PlayerBasicInfo? bestVictim = null;
            float bestVictimDist = bestWallDist;
            Vector3f victimHitPt = default;
            int bestPart = 2;

            if (segLen > 1e-4f)
            {
                foreach (var target in players)
                {
                    if (target.Id == proj.OwnerId || target.IsDead) continue;
                    if (!freeForAll && target.Team == proj.OwnerTeam) continue;

                    if (PlayerHitboxSystem.RaycastTarget(start, segDir, bestVictimDist, PlayerTargetState.Capture(target),
                        out float pDist, out Vector3f pPt, out _, out int pPart))
                    {
                        bestVictimDist = pDist;
                        bestVictim = target;
                        victimHitPt = pPt;
                        bestPart = pPart;
                    }
                }
            }

            if (bestVictim != null || hitWall)
            {
                var detPos = bestVictim != null ? victimHitPt : wallPos;
                var detNormal = bestVictim != null ? segDir * -1f : wallNormal;
                var owner = players.FirstOrDefault(pl => pl.Id == proj.OwnerId);
                var wDef = tables.GetWeapon(proj.WeaponName);
                float baseDmg = wDef.BaseDamage;
                float chargeScale = 0.50f + 0.50f * proj.ChargeRatio;
                float effMult = Math.Max(0.1f, proj.DamageMultiplier) * chargeScale;

                if (bestVictim != null)
                {
                    int directDmg = Math.Max(1, (int)MathF.Round(baseDmg * effMult));
                    G_Combat.ApplyDamage(bestVictim, owner, directDmg, bestPart, proj.WeaponName,
                        ignoreArmor: false,
                        armorPenetration: wDef.ArmorPenetration,
                        partMultiplierOverride: wDef.GetGunPartMultiplier(bestPart),
                        armorCostRatio: wDef.CombatDefaults.ArmorCostRatio);
                }
                else if (owner is { IsBot: false } && physicsWorld?.Industrial != null)
                {
                    int directDmg = Math.Max(1, (int)MathF.Round(baseDmg * effMult));
                    physicsWorld.Industrial.TryHitWall(owner, start, segDir, bestWallDist + 8f, directDmg, proj.WeaponName);
                    physicsWorld.Industrial.SplashWall(owner, detPos, proj.WeaponName);
                }

                const float projectileSplashRadius = 150f;
                foreach (var target in players)
                {
                    if (target.IsDead || target == bestVictim) continue;
                    if (!freeForAll && target.Id != proj.OwnerId && target.Team == proj.OwnerTeam) continue;

                    float dist = (new Vector3f(target.PosX, target.PosY, target.PosZ + 90f) - detPos).Length();
                    if (dist > projectileSplashRadius) continue;
                    if (physicsWorld?.Industrial?.BlocksRay(detPos, new Vector3f(target.PosX, target.PosY, target.PosZ + 90f)) == true) continue;
                    if (physicsWorld?.IsReady == true
                        && !physicsWorld.TraceRayClear(detPos.X, detPos.Y, detPos.Z + 8f,
                            target.PosX, target.PosY, target.PosZ + 100f, out _))
                        continue;

                    int splashDmg = Math.Max(5, (int)MathF.Round(baseDmg * 0.60f * effMult * (1f - dist / projectileSplashRadius)));
                    if (target.Id == proj.OwnerId)
                        splashDmg = Math.Min(splashDmg, Math.Max(5, (int)MathF.Round(baseDmg * 0.35f)));
                    G_Combat.ApplyDamage(target, owner, splashDmg, 2, proj.WeaponName,
                        ignoreArmor: false,
                        armorPenetration: wDef.ArmorPenetration * 0.6f);
                }

                bool isSnowball = proj.WeaponName.Contains("snowball", StringComparison.OrdinalIgnoreCase);
                OnGrenadeExploded?.Invoke(new GrenadeExplosionEventData
                {
                    ThrowerId = proj.OwnerId,
                    ThrowerTeam = proj.OwnerTeam,
                    EffectId = isSnowball ? 58 : 20,
                    ResTypeId = isSnowball ? 13 : 3,
                    WeaponName = proj.WeaponName,
                    PosX = detPos.X,
                    PosY = detPos.Y,
                    PosZ = detPos.Z,
                    CollisionPoint = detPos,
                    CollisionNormal = detNormal
                });

                _removedMoveEntityIds.Add(proj.Entity.Id);
                _activeProjectiles.RemoveAt(i);
                continue;
            }

            if (physicsWorld?.IsBelowScene(end.Z) == true)
            {
                _removedMoveEntityIds.Add(proj.Entity.Id);
                _activeProjectiles.RemoveAt(i);
                continue;
            }

            proj.Position = end;
            proj.Entity.X = end.X;
            proj.Entity.Y = end.Y;
            proj.Entity.Z = end.Z;
        }
    }

    public void RemovePlayer(int id)
    {
        _activeMissiles.RemoveAll(missile => missile.OwnerId == id);
        for (int i = _activeProjectiles.Count - 1; i >= 0; i--)
        {
            if (_activeProjectiles[i].OwnerId == id)
            {
                _removedMoveEntityIds.Add(_activeProjectiles[i].Entity.Id);
                _activeProjectiles.RemoveAt(i);
            }
        }
    }

    public void Clear()
    {
        _activeMissiles.Clear();
        _smokeClouds.Clear();
        for (int i = 0; i < _activeProjectiles.Count; i++)
        {
            _removedMoveEntityIds.Add(_activeProjectiles[i].Entity.Id);
        }
        _activeProjectiles.Clear();
    }

    public bool IsLineBlockedBySmoke(float x1, float y1, float z1, float x2, float y2, float z2) =>
        IsLineBlockedBySmoke(x1, y1, z1, x2, y2, z2, 190f);

    public bool IsLineBlockedBySmoke(float x1, float y1, float z1, float x2, float y2, float z2, float radius)
    {
        if (_smokeClouds.Count == 0) return false;
        float dx = x2 - x1;
        float dy = y2 - y1;
        float dz = z2 - z1;
        float lenSq = dx * dx + dy * dy + dz * dz;
        float radiusSq = radius * radius;

        for (int i = 0; i < _smokeClouds.Count; i++)
        {
            var center = _smokeClouds[i].Scene.Position;
            float cx = center.X;
            float cy = center.Y;
            float cz = center.Z + 80f;

            float t = lenSq > 1e-4f
                ? Math.Clamp(((cx - x1) * dx + (cy - y1) * dy + (cz - z1) * dz) / lenSq, 0f, 1f)
                : 0f;
            float px = x1 + dx * t - cx;
            float py = y1 + dy * t - cy;
            float pz = z1 + dz * t - cz;
            if (px * px + py * py + pz * pz <= radiusSq) return true;
        }
        return false;
    }

    public void Tick(float dt, IReadOnlyList<PlayerBasicInfo> players, OfficialPhysicsWorld? physicsWorld = null, bool freeForAll = false)
    {
        for (int i = _smokeClouds.Count - 1; i >= 0; i--)
        {
            if ((_smokeClouds[i].RemainingSec -= dt) <= 0f) _smokeClouds.RemoveAt(i);
        }

        for (int i = _activeMissiles.Count - 1; i >= 0; i--)
        {
            var missile = _activeMissiles[i];
            float step = missile.FuseSec > 0f ? MathF.Min(dt, missile.FuseSec) : dt;
            Impact? impact = Move(missile, step, physicsWorld);
            if (impact is { Normal.Z: > 0f })
            {
                missile.LastGroundPoint = impact.Value.Position;
            }
            missile.FuseSec -= dt;
            if (physicsWorld?.IsBelowScene(missile.Position.Z) == true)
            {
                _activeMissiles.RemoveAt(i);
                continue;
            }

            bool readyToDetonate = missile.FuseSec <= 0f
                && (missile.Effect != GrenadeEffect.Smoke
                    || impact is { Normal.Z: > 0f }
                    || missile.Velocity.Length() < 40f
                    || missile.FuseSec <= -1.5f);
            if (readyToDetonate)
            {
                _activeMissiles.RemoveAt(i);
                Detonate(missile, impact, players, physicsWorld, freeForAll);
                continue;
            }

            UpdateFlight(missile);
        }
    }

    private static Impact? Move(Missile missile, float dt, OfficialPhysicsWorld? physicsWorld)
    {
        var start = missile.Position;
        missile.Velocity.Z -= GRAVITY * dt;
        var end = start + missile.Velocity * dt;
        missile.Position = end;

        if (physicsWorld?.IsReady == true)
        {
            if (physicsWorld.Industrial?.TraceGrenade(start, end, out var wall, out var wallNormal) == true)
                end = wall;
            if (physicsWorld.TraceRayWithNormal(start.X, start.Y, start.Z, end.X, end.Y, end.Z,
                out _, out float x, out float y, out float z, out float normalX, out float normalY, out float normalZ))
            {
                return Bounce(missile, new Vector3f(x, y, z), new Vector3f(normalX, normalY, normalZ).Normalized());
            }
            if (physicsWorld.Industrial?.TraceGrenade(start, missile.Position, out wall, out wallNormal) == true)
                return Bounce(missile, wall, wallNormal);
        }
        else if (end.Z <= PlayerPhysicsState.FloorElevation && missile.Velocity.Z < 0f)
        {
            float ratio = Math.Clamp((start.Z - PlayerPhysicsState.FloorElevation) / (start.Z - end.Z), 0f, 1f);
            var contact = start + (end - start) * ratio;
            contact.Z = PlayerPhysicsState.FloorElevation;
            return Bounce(missile, contact, new Vector3f(0, 0, 1));
        }

        return null;
    }

    private static Impact Bounce(Missile missile, Vector3f contact, Vector3f normal)
    {
        float normalSpeed = MathF.Min(Vector3f.Dot(missile.Velocity, normal), 0f);
        var tangent = missile.Velocity - normal * normalSpeed;
        float reboundSpeed = -normalSpeed * BOUNCE_RESTITUTION;
        if (normal.Z > 0f)
        {
            tangent *= GROUND_FRICTION;
            if (reboundSpeed < RestSpeed) reboundSpeed = 0f;
        }
        missile.Position = contact + normal * SurfaceClearance;
        missile.Velocity = tangent + normal * reboundSpeed;
        return new Impact(contact, normal);
    }

    private static void UpdateFlight(Missile missile)
    {
        var flight = missile.Flight;
        flight.X = missile.Position.X;
        flight.Y = missile.Position.Y;
        flight.Z = missile.Position.Z;
        flight.Yaw = MathF.Atan2(missile.Velocity.Y, missile.Velocity.X) * 180f / MathF.PI;
        flight.Pitch = MathF.Atan2(missile.Velocity.Z, missile.Velocity.Length2D()) * 180f / MathF.PI;
    }

    private void Detonate(Missile missile, Impact? impact, IReadOnlyList<PlayerBasicInfo> players, OfficialPhysicsWorld? physicsWorld, bool freeForAll)
    {
        var position = missile.Position;
        var owner = players.FirstOrDefault(player => player.Id == missile.OwnerId);
        int effectId = missile.Effect switch
        {
            GrenadeEffect.Flash => 8,
            GrenadeEffect.Smoke => 1278,
            _ => 4
        };
        OnGrenadeExploded?.Invoke(new GrenadeExplosionEventData
        {
            ThrowerId = missile.OwnerId,
            ThrowerTeam = owner?.Team ?? -1,
            EffectId = effectId,
            WeaponName = missile.Flight.WeaponName,
            PosX = position.X,
            PosY = position.Y,
            PosZ = position.Z,
            CollisionNormal = impact?.Normal,
            CollisionPoint = missile.Effect == GrenadeEffect.Blast ? impact?.Position : null
        });

        if (missile.Effect == GrenadeEffect.Smoke)
        {
            var surface = impact?.Position ?? missile.LastGroundPoint ?? ResolveGroundSurface(position, physicsWorld);
            _smokeClouds.Add(new SmokeCloud(new SceneSmokeData(SV_Snapshot.AllocTempEntityId(), surface)));
        }
        else if (missile.Effect == GrenadeEffect.Flash)
        {
            ApplyFlashBlindness(missile, players, physicsWorld);
        }
        else if (missile.Effect == GrenadeEffect.Blast)
        {
            if (owner is { IsBot: false }) physicsWorld?.Industrial?.SplashWall(owner, position, missile.Flight.WeaponName);
            ApplySplashDamage(missile, owner, players, physicsWorld, freeForAll);
        }
    }

    private static Vector3f ResolveGroundSurface(Vector3f position, OfficialPhysicsWorld? physicsWorld)
    {
        if (physicsWorld?.IsReady == true
            && physicsWorld.TraceRayWithNormal(position.X, position.Y, position.Z + 8f,
                position.X, position.Y, position.Z - 160f,
                out _, out float hx, out float hy, out float hz, out _, out _, out _))
        {
            return new Vector3f(hx, hy, hz);
        }
        return position;
    }

    private static void ApplyFlashBlindness(Missile missile, IReadOnlyList<PlayerBasicInfo> players, OfficialPhysicsWorld? physicsWorld)
    {
        const float maxFlashRadius = 1500f;
        var pos = missile.Position;
        foreach (var player in players)
        {
            if (player.IsDead || !player.IsBot) continue;
            var eye = new Vector3f(player.PosX, player.PosY, player.PosZ + player.ViewHeight - 4f);
            var toFlash = pos - eye;
            float dist = toFlash.Length();
            if (dist > maxFlashRadius || dist < 1e-3f) continue;

            if (physicsWorld?.IsReady == true
                && !physicsWorld.TraceRayClear(pos.X, pos.Y, pos.Z + 8f, eye.X, eye.Y, eye.Z, out _))
            {
                continue;
            }

            float yawRad = player.ViewYaw * MathF.PI / 180f;
            float pitchRad = player.ViewPitch * MathF.PI / 180f;
            var forward = new Vector3f(MathF.Cos(yawRad) * MathF.Cos(pitchRad),
                MathF.Sin(yawRad) * MathF.Cos(pitchRad), MathF.Sin(pitchRad));
            float dot = Vector3f.Dot(forward, toFlash * (1f / dist));
            float atten = Math.Clamp(1f - dist / maxFlashRadius, 0.15f, 1f);
            float blindSec = dot > 0.2f ? Math.Clamp(4.5f * atten, 1.0f, 4.5f) : Math.Clamp(1.2f * atten, 0.3f, 1.2f);
            player.BlindRemainSec = Math.Max(player.BlindRemainSec, blindSec);
        }
    }

    private static void ApplySplashDamage(Missile missile, PlayerBasicInfo? owner, IReadOnlyList<PlayerBasicInfo> players,
        OfficialPhysicsWorld? physicsWorld, bool freeForAll)
    {
        var position = missile.Position;
        foreach (var player in players)
        {
            if (player.IsDead) continue;
            // 非 FFA 过滤队友友伤，保留自身自伤（对齐官方手雷规则）
            if (!freeForAll && owner != null && player.Id != owner.Id && player.Team == owner.Team) continue;

            var delta = new Vector3f(player.PosX, player.PosY, player.PosZ + 90f) - position;
            float distance = delta.Length();
            if (distance > SPLASH_RADIUS) continue;
            if (physicsWorld?.Industrial?.BlocksRay(position, new Vector3f(player.PosX, player.PosY, player.PosZ + 90f)) == true) continue;

            if (physicsWorld != null
                && !physicsWorld.TraceRayClear(position.X, position.Y, position.Z + 8f,
                    player.PosX, player.PosY, player.PosZ + 100f, out _)) continue;

            int damage = Math.Max(5, (int)(MAX_SPLASH_DAMAGE * (1f - distance / SPLASH_RADIUS)));
            G_Combat.ApplyDamage(player, owner, damage, 2, missile.Flight.WeaponName);
        }
    }
}

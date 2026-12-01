using System.Linq;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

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

    private readonly List<Missile> _activeMissiles = new();
    private readonly List<SmokeCloud> _smokeClouds = new();

    public event Action<GrenadeExplosionEventData>? OnGrenadeExploded;

    public IEnumerable<SceneWeaponDrop> FlyingWeapons => _activeMissiles.Select(missile => missile.Flight);
    public IEnumerable<SceneSmokeData> SmokeClouds => _smokeClouds.Select(cloud => cloud.Scene);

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

    public void RemovePlayer(int id) => _activeMissiles.RemoveAll(missile => missile.OwnerId == id);

    public void Clear()
    {
        _activeMissiles.Clear();
        _smokeClouds.Clear();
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

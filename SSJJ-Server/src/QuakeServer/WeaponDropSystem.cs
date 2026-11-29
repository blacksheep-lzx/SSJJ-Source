using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.QuakeServer;

/// <summary>Owns ground weapons and transfers them on the simulation thread.</summary>
public sealed class WeaponDropSystem(GameTables tables)
{
    // 对齐官方 SceneMoveData.worldGravity = 2032 cm/s²
    private const float DropGravity = 2032f;
    private const float BounceRestitution = 0.35f;
    private const float GroundFriction = 0.55f;
    private const float SurfaceClearance = 4f;
    private const float RestVerticalSpeed = 60f;
    private const float RestHorizontalSpeed = 20f;

    private sealed class Drop(SceneWeaponDrop scene, CarriedWeapon weapon, int slot, PlayerBasicInfo owner, Vector3f position, Vector3f velocity, float spinYawSpeed)
    {
        public SceneWeaponDrop Scene { get; } = scene;
        public CarriedWeapon Weapon { get; } = weapon;
        public int Slot { get; } = slot;
        public PlayerBasicInfo? BlockedOwner { get; set; } = owner;
        public Vector3f Position = position;
        public Vector3f Velocity = velocity;
        public float SpinYawSpeed = spinYawSpeed;
        public bool IsResting;
    }

    private readonly List<Drop> _drops = new();

    public IEnumerable<SceneWeaponDrop> SceneDrops => _drops.Select(drop => drop.Scene);

    public List<int> Clear()
    {
        var ids = new List<int>(_drops.Count);
        for (int i = 0; i < _drops.Count; i++) ids.Add(_drops[i].Scene.Id);
        _drops.Clear();
        return ids;
    }

    public void ReleaseOwner(PlayerBasicInfo player)
    {
        foreach (var drop in _drops)
            if (drop.BlockedOwner == player) drop.BlockedOwner = null;
    }

    public bool DropEquipped(PlayerBasicInfo player, OfficialPhysicsWorld? physicsWorld = null)
    {
        if (player.IsDead || player.Loadout is not { } loadout || player.CurrentWeapon is not (1 or 2)) return false;

        int bag = player.CurrentBagId;
        int slot = player.CurrentWeapon;
        for (int next = 1; next <= 3; next++)
        {
            if (next == slot || loadout.Get(bag, next) == null) continue;
            if (!DropFromSlot(player, loadout, slot, isThrow: true, physicsWorld)) return false;
            loadout.Switch(player, bag, next, tables);
            return true;
        }
        return false;
    }

    public void DropOnDeath(PlayerBasicInfo player, OfficialPhysicsWorld? physicsWorld = null)
    {
        if (player.Loadout is not { } loadout || !DropFromSlot(player, loadout, 1, isThrow: false, physicsWorld) || player.CurrentWeapon != 1)
            return;

        // PlayerBagInitSystem removes a dropped weapon entity, even while a dead player
        // still owns the camera. Keep the current slot pointed at a carried weapon.
        int bag = player.CurrentBagId;
        for (int slot = 2; slot <= 3; slot++)
        {
            if (loadout.Get(bag, slot) == null) continue;
            loadout.Switch(player, bag, slot, tables, playRaise: false);
            break;
        }
    }

    private bool DropFromSlot(PlayerBasicInfo player, PlayerLoadout loadout, int slot, bool isThrow, OfficialPhysicsWorld? physicsWorld)
    {
        if (loadout.Remove(player, slot) is not { } weapon) return false;

        float yawRad = player.ViewYaw * MathF.PI / 180f;
        float pitchRad = player.ViewPitch * MathF.PI / 180f;
        float cosYaw = MathF.Cos(yawRad);
        float sinYaw = MathF.Sin(yawRad);
        float cosPitch = MathF.Cos(pitchRad);
        float sinPitch = MathF.Sin(pitchRad);
        var forward = new Vector3f(cosYaw * cosPitch, sinYaw * cosPitch, -sinPitch);

        Vector3f startPos;
        Vector3f velocity;
        float spinYaw;
        if (isThrow)
        {
            // 按 G 丢枪：从玩家胸前沿视角方向前移 34cm 出手（带墙体防穿模），叠加俯仰抛投初速与玩家移速
            float releaseHeight = Math.Clamp(player.ViewHeight - 55f, 20f, 100f);
            var origin = new Vector3f(player.PosX, player.PosY, player.PosZ + releaseHeight);
            var desired = origin + forward * 34f;
            startPos = desired;
            if (physicsWorld?.IsReady == true
                && physicsWorld.TraceRayWithNormal(origin.X, origin.Y, origin.Z, desired.X, desired.Y, desired.Z,
                    out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
            {
                var nrm = new Vector3f(nx, ny, nz).Normalized();
                startPos = new Vector3f(hx, hy, hz) + nrm * SurfaceClearance;
            }
            float throwPitchDeg = player.ViewPitch - (90f - MathF.Abs(player.ViewPitch)) * (8f / 90f);
            float throwPitchRad = throwPitchDeg * MathF.PI / 180f;
            float throwSpeed = Math.Clamp((90f - throwPitchDeg) * 7.2f, 420f, 760f);
            velocity = new Vector3f(
                cosYaw * MathF.Cos(throwPitchRad) * throwSpeed + player.VelX * 0.5f,
                sinYaw * MathF.Cos(throwPitchRad) * throwSpeed + player.VelY * 0.5f,
                -MathF.Sin(throwPitchRad) * throwSpeed + 120f + player.VelZ * 0.5f);
            spinYaw = 180f;
        }
        else
        {
            // 阵亡掉枪：从胸口位置带轻微惯性自然落地
            startPos = new Vector3f(player.PosX, player.PosY, player.PosZ + 70f);
            velocity = new Vector3f(
                player.VelX * 0.35f + cosYaw * 120f,
                player.VelY * 0.35f + sinYaw * 120f,
                Math.Max(0f, player.VelZ * 0.35f) + 180f);
            spinYaw = 120f;
        }

        var scene = new SceneWeaponDrop
        {
            Id = SV_Snapshot.AllocTempEntityId(),
            WeaponName = weapon.Name,
            WeaponSkin = weapon.Skin,
            WeaponType = tables.GetWeapon(weapon.Name).WeaponType,
            X = startPos.X,
            Y = startPos.Y,
            Z = startPos.Z,
            Yaw = player.ViewYaw,
            Pitch = 0f
        };
        _drops.Add(new Drop(scene, weapon, slot, player, startPos, velocity, spinYaw));
        return true;
    }

    public void Tick(float dt, OfficialPhysicsWorld? physicsWorld)
    {
        if (dt <= 0f || _drops.Count == 0) return;

        for (int i = _drops.Count - 1; i >= 0; i--)
        {
            var drop = _drops[i];
            if (drop.IsResting) continue;

            var start = drop.Position;
            drop.Velocity.Z -= DropGravity * dt;
            var end = start + drop.Velocity * dt;
            drop.Position = end;

            bool hitSurface = false;
            Vector3f contact = default;
            Vector3f normal = default;
            if (physicsWorld?.IsReady == true)
            {
                if (physicsWorld.TraceRayWithNormal(start.X, start.Y, start.Z, end.X, end.Y, end.Z,
                    out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
                {
                    hitSurface = true;
                    contact = new Vector3f(hx, hy, hz);
                    normal = new Vector3f(nx, ny, nz).Normalized();
                }
            }
            else if (end.Z <= PlayerPhysicsState.FloorElevation && drop.Velocity.Z < 0f)
            {
                float ratio = Math.Clamp((start.Z - PlayerPhysicsState.FloorElevation) / Math.Max(1e-4f, start.Z - end.Z), 0f, 1f);
                hitSurface = true;
                contact = start + (end - start) * ratio;
                contact.Z = PlayerPhysicsState.FloorElevation;
                normal = new Vector3f(0f, 0f, 1f);
            }

            if (hitSurface)
            {
                float normalSpeed = MathF.Min(Vector3f.Dot(drop.Velocity, normal), 0f);
                var tangent = drop.Velocity - normal * normalSpeed;
                float reboundSpeed = -normalSpeed * BounceRestitution;
                if (normal.Z > 0.5f)
                {
                    tangent *= GroundFriction;
                    if (reboundSpeed < RestVerticalSpeed) reboundSpeed = 0f;
                    if (reboundSpeed == 0f && tangent.Length2D() < RestHorizontalSpeed)
                    {
                        drop.Position = contact + normal * SurfaceClearance;
                        drop.Velocity = new Vector3f(0f, 0f, 0f);
                        drop.IsResting = true;
                        drop.Scene.Pitch = 0f;
                    }
                    else
                    {
                        drop.Position = contact + normal * SurfaceClearance;
                        drop.Velocity = tangent + normal * reboundSpeed;
                    }
                }
                else
                {
                    drop.Position = contact + normal * SurfaceClearance;
                    drop.Velocity = tangent + normal * reboundSpeed;
                }
            }

            if (physicsWorld?.IsBelowScene(drop.Position.Z) == true)
            {
                _drops.RemoveAt(i);
                continue;
            }

            drop.Scene.X = drop.Position.X;
            drop.Scene.Y = drop.Position.Y;
            drop.Scene.Z = drop.Position.Z;
            if (!drop.IsResting)
            {
                drop.Scene.Yaw = (drop.Scene.Yaw + drop.SpinYawSpeed * dt) % 360f;
                drop.Scene.Pitch = Math.Clamp(-MathF.Atan2(drop.Velocity.Z, Math.Max(1f, drop.Velocity.Length2D())) * 180f / MathF.PI, -45f, 45f);
            }
        }
    }

    public void PickUp(IReadOnlyList<PlayerBasicInfo> players, OfficialPhysicsWorld physics)
    {
        for (int i = _drops.Count - 1; i >= 0; i--)
        {
            var drop = _drops[i];
            if (drop.BlockedOwner is { } owner && (owner.IsDead || !IsInReach(owner, drop.Scene, out _)))
                drop.BlockedOwner = null;

            PlayerBasicInfo? winner = null;
            float bestDistance = float.PositiveInfinity;
            foreach (var player in players)
            {
                if (player.IsDead || player == drop.BlockedOwner || player.Loadout is not { } loadout
                    || loadout.Get(player.CurrentBagId, drop.Slot) != null
                    || !IsInReach(player, drop.Scene, out float distance)
                    || distance > bestDistance || (distance == bestDistance && winner != null && player.Id > winner.Id))
                    continue;

                float reachZ = player.ViewHeight * 0.5f;
                if (!physics.TraceRayClear(player.PosX, player.PosY, player.PosZ + reachZ,
                    drop.Scene.X, drop.Scene.Y, drop.Scene.Z + reachZ, out _))
                    continue;

                bestDistance = distance;
                winner = player;
            }
            if (winner != null && winner.Loadout!.TryAdd(winner.CurrentBagId, drop.Slot, drop.Weapon with { EntityId = drop.Scene.Id }))
                _drops.RemoveAt(i);
        }
    }

    private static bool IsInReach(PlayerBasicInfo player, SceneWeaponDrop drop, out float distanceSquared)
    {
        float dx = player.PosX - drop.X;
        float dy = player.PosY - drop.Y;
        distanceSquared = dx * dx + dy * dy;
        return distanceSquared <= SceneWeaponDrop.PickupRadius * SceneWeaponDrop.PickupRadius
            && Math.Abs(player.PosZ - drop.Z) <= SceneWeaponDrop.PickupHeight;
    }
}

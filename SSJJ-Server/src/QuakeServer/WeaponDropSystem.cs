using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.QuakeServer;

/// <summary>Owns ground weapons and transfers them on the simulation thread.</summary>
public sealed class WeaponDropSystem(GameTables tables, float defaultLifetimeSeconds = 15f)
{
    // 对齐官方 SceneMoveData.worldGravity = 2032 cm/s²
    private const float DropGravity = 2032f;
    private const float BounceRestitution = 0.35f;
    private const float GroundFriction = 0.55f;
    private const float SurfaceClearance = 4f;
    private const float RestVerticalSpeed = 60f;
    private const float RestHorizontalSpeed = 20f;
    private const int MaxGroundDrops = 24;

    private sealed class Drop(SceneWeaponDrop scene, CarriedWeapon weapon, int slot, PlayerBasicInfo owner, Vector3f position, Vector3f velocity, float spinYawSpeed, float remainingLifetime)
    {
        public SceneWeaponDrop Scene { get; } = scene;
        public CarriedWeapon Weapon { get; } = weapon;
        public int Slot { get; } = slot;
        public PlayerBasicInfo? BlockedOwner { get; set; } = owner;
        public Vector3f Position = position;
        public Vector3f Velocity = velocity;
        public float SpinYawSpeed = spinYawSpeed;
        public float RemainingLifetime = remainingLifetime;
        public bool IsResting;
    }

    private readonly List<Drop> _drops = new();
    private readonly List<int> _removedIds = new();

    public IEnumerable<SceneWeaponDrop> SceneDrops => _drops.Select(drop => drop.Scene);

    public List<int> DrainRemovedIds()
    {
        if (_removedIds.Count == 0) return new List<int>(0);
        var ids = new List<int>(_removedIds);
        _removedIds.Clear();
        return ids;
    }

    public List<int> Clear()
    {
        var ids = new List<int>(_drops.Count + _removedIds.Count);
        for (int i = 0; i < _drops.Count; i++) ids.Add(_drops[i].Scene.Id);
        if (_removedIds.Count > 0) ids.AddRange(_removedIds);
        _drops.Clear();
        _removedIds.Clear();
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
        if (player.Loadout is not { } loadout) return;
        // 仅在地面生成主武器实体供其他玩家拾取，不从阵亡者背包移除也不切走 CurrentWeapon，
        // 保持死亡界面 B 键背包主武器显示及客户端 lastWeapon/W1 状态完整。
        DropFromSlot(player, loadout, 1, isThrow: false, physicsWorld, removeFromLoadout: false);
    }

    private bool DropFromSlot(PlayerBasicInfo player, PlayerLoadout loadout, int slot, bool isThrow, OfficialPhysicsWorld? physicsWorld, bool removeFromLoadout = true)
    {
        CarriedWeapon? weapon;
        if (removeFromLoadout)
        {
            weapon = loadout.Remove(player, slot);
        }
        else
        {
            if (player.CurrentWeapon == slot) loadout.SaveEquipped(player);
            weapon = loadout.Get(player.CurrentBagId, slot);
        }
        if (weapon == null) return false;

        float yawRad = player.ViewYaw * MathF.PI / 180f;
        float pitchRad = player.ViewPitch * MathF.PI / 180f;
        float cosYaw = MathF.Cos(yawRad);
        float sinYaw = MathF.Sin(yawRad);
        float cosPitch = MathF.Cos(pitchRad);
        float sinPitch = MathF.Sin(pitchRad);
        // SSJJ 约定：+ViewPitch 为抬头（+Z），-ViewPitch 为低头（-Z）
        var forward = new Vector3f(cosYaw * cosPitch, sinYaw * cosPitch, sinPitch);
        var up = new Vector3f(-cosYaw * sinPitch, -sinYaw * sinPitch, cosPitch);

        Vector3f startPos;
        Vector3f velocity;
        float spinYaw;
        if (isThrow)
        {
            // 按 G 丢枪：从第一人称视口内手上高度（眼高沿视线前移 48cm、略偏下 14cm）出手（带墙体防穿模）
            var eye = new Vector3f(player.PosX, player.PosY, player.PosZ + player.ViewHeight);
            var desired = eye + forward * 48f - up * 14f;
            startPos = desired;
            if (physicsWorld?.IsReady == true
                && physicsWorld.TraceRayWithNormal(eye.X, eye.Y, eye.Z, desired.X, desired.Y, desired.Z,
                    out _, out float hx, out float hy, out float hz, out float nx, out float ny, out float nz))
            {
                var nrm = new Vector3f(nx, ny, nz).Normalized();
                startPos = new Vector3f(hx, hy, hz) + nrm * SurfaceClearance;
            }
            float throwPitchDeg = Math.Clamp(player.ViewPitch + (90f - MathF.Abs(player.ViewPitch)) * (8f / 90f), -85f, 85f);
            float throwPitchRad = throwPitchDeg * MathF.PI / 180f;
            float throwSpeed = Math.Clamp((90f + throwPitchDeg) * 6.0f, 380f, 760f);
            velocity = new Vector3f(
                cosYaw * MathF.Cos(throwPitchRad) * throwSpeed + player.VelX * 0.5f,
                sinYaw * MathF.Cos(throwPitchRad) * throwSpeed + player.VelY * 0.5f,
                MathF.Sin(throwPitchRad) * throwSpeed + 90f + player.VelZ * 0.5f);
            // 客户端 SceneWeaponPlaybackSystem 会将 Yaw/Pitch/Roll 除以 Deg2Rad（×57.2958），故丢枪旋转角必须使用弧度制
            spinYaw = 2.4f;
        }
        else
        {
            // 阵亡掉枪：从胸口位置带轻微惯性自然落地
            startPos = new Vector3f(player.PosX, player.PosY, player.PosZ + Math.Clamp(player.ViewHeight - 40f, 50f, 110f));
            velocity = new Vector3f(
                player.VelX * 0.35f + cosYaw * 120f,
                player.VelY * 0.35f + sinYaw * 120f,
                Math.Max(0f, player.VelZ * 0.35f) + 180f);
            spinYaw = 1.5f;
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
            Yaw = yawRad,
            Pitch = 0f
        };
        while (_drops.Count >= MaxGroundDrops)
        {
            _removedIds.Add(_drops[0].Scene.Id);
            _drops.RemoveAt(0);
        }
        var droppedWeapon = removeFromLoadout ? weapon : weapon with { EntityId = scene.Id };
        _drops.Add(new Drop(scene, droppedWeapon, slot, player, startPos, velocity, spinYaw, defaultLifetimeSeconds));
        return true;
    }

    public void Tick(float dt, OfficialPhysicsWorld? physicsWorld)
    {
        if (dt <= 0f || _drops.Count == 0) return;

        for (int i = _drops.Count - 1; i >= 0; i--)
        {
            var drop = _drops[i];
            if (defaultLifetimeSeconds > 0f)
            {
                drop.RemainingLifetime -= dt;
                if (drop.RemainingLifetime <= 0f)
                {
                    _removedIds.Add(drop.Scene.Id);
                    _drops.RemoveAt(i);
                    continue;
                }
            }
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
                _removedIds.Add(drop.Scene.Id);
                _drops.RemoveAt(i);
                continue;
            }

            drop.Scene.X = drop.Position.X;
            drop.Scene.Y = drop.Position.Y;
            drop.Scene.Z = drop.Position.Z;
            if (!drop.IsResting)
            {
                // 弧度制连续递增且不跨 2π 回绕，避免客户端 SceneWeaponPlaybackSystem 的 LerpAngle(360°环绕) / Deg2Rad 鬼畜闪烁
                drop.Scene.Yaw += drop.SpinYawSpeed * dt;
                drop.Scene.Pitch = 0f;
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

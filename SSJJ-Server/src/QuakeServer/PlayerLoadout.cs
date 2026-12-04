using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Snapshot;
using WeaponDef = SSJJ.Server.Config.WeaponDef;

namespace SSJJ.Server.QuakeServer;

public sealed record CarriedWeapon(string Name, string Skin, int Clip, int Reserve, int StorageId = 0)
{
    public int EntityId { get; init; }
    public bool RecoilDirection { get; init; }
    public bool SpecialMode { get; init; }

    public static CarriedWeapon FromConfig(string name, string skin, WeaponDef definition, int storageId = 0) =>
        new(name, skin, definition.MaxClip, definition.MaxCarryClip, storageId);
}

public sealed class PlayerLoadout
{
    private static readonly int[] BagStorageSlots = { 1, 2, 3, 4, 6, 7 };
    private readonly Dictionary<(int Bag, int StorageSlot), CarriedWeapon> _weapons = new();

    public PlayerLoadout(ServerConfig config, GameTables tables) : this(config.Bags, tables, config.PlayerTeam)
    {
    }

    public PlayerLoadout(IReadOnlyList<BagSlotConfig> bags, GameTables tables, int team = 1)
    {
        for (int bagIdx = 0; bagIdx < bags.Count; bagIdx++)
        {
            var bag = bags[bagIdx];
            foreach (int storageSlot in BagStorageSlots)
            {
                string name = tables.ResolveWeaponName(bag.GetSlotWeapon(storageSlot), team);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _weapons.Add((bagIdx + 1, storageSlot),
                        CarriedWeapon.FromConfig(name, bag.GetSlotSkin(storageSlot), tables.GetWeapon(name), bag.GetSlotId(storageSlot)));
                }
            }
            if (!_weapons.ContainsKey((bagIdx + 1, 3)))
            {
                string fallbackMelee = tables.ResolveWeaponName("dagger", team);
                if (!string.IsNullOrWhiteSpace(fallbackMelee))
                {
                    _weapons.Add((bagIdx + 1, 3),
                        CarriedWeapon.FromConfig(fallbackMelee, "", tables.GetWeapon(fallbackMelee), 10000009));
                }
            }
        }
    }

    public CarriedWeapon? Get(int bag, int storageSlot) => _weapons.GetValueOrDefault((bag, storageSlot));

    public bool TryAdd(int bag, int storageSlot, CarriedWeapon weapon) => _weapons.TryAdd((bag, storageSlot), weapon);

    public CarriedWeapon? Remove(PlayerBasicInfo player, int storageSlot)
    {
        SaveEquipped(player);
        return _weapons.Remove((player.CurrentBagId, storageSlot), out var weapon) ? weapon : null;
    }

    public void SaveEquipped(PlayerBasicInfo player)
    {
        int storageSlot = GetStorageSlot(player.CurrentWeapon, player.CurrentWeaponIndex);
        if (storageSlot <= 0) return;
        var key = (player.CurrentBagId, storageSlot);
        if (_weapons.TryGetValue(key, out var equipped))
        {
            _weapons[key] = equipped with
            {
                Clip = player.CurrentClip,
                Reserve = player.CurrentCarryClip,
                RecoilDirection = player.RecoilDirection,
                SpecialMode = player.SpecialMode
            };
        }
    }

    public bool Switch(PlayerBasicInfo player, int bag, int storageSlot, int protocolSlot, int weaponIndex, GameTables tables, bool playRaise = true, bool savePrevious = true)
    {
        if (Get(bag, storageSlot) is not { } weapon) return false;
        if (savePrevious) SaveEquipped(player);
        Equip(player, bag, protocolSlot, weaponIndex, weapon, tables.GetWeapon(weapon.Name), tables, playRaise);
        return true;
    }

    public bool Switch(PlayerBasicInfo player, int bag, int slot, GameTables tables, bool playRaise = true)
    {
        int weaponIndex = slot == 4 ? 0 : slot;
        return Switch(player, bag, slot, slot, weaponIndex, tables, playRaise);
    }

    public static void Equip(PlayerBasicInfo player, int bag, int slot,
        CarriedWeapon weapon, WeaponDef definition, bool playRaise = true)
    {
        int weaponIndex = slot == 4 ? 0 : slot;
        Equip(player, bag, slot, weaponIndex, weapon, definition, tables: null, playRaise);
    }

    internal static void Equip(PlayerBasicInfo player, int bag, int protocolSlot, int weaponIndex,
        CarriedWeapon weapon, WeaponDef definition, GameTables? tables, bool playRaise = true)
    {
        player.CurrentBagId = bag;
        player.CurrentWeapon = protocolSlot;
        player.CurrentWeaponIndex = weaponIndex;
        player.CurrentWeaponName = weapon.Name;
        player.CurrentWeaponSkinName = weapon.Skin;
        player.MaxClip = definition.MaxClip;
        player.CurrentClip = weapon.Clip;
        player.CurrentCarryClip = weapon.Reserve;
        player.WeaponAccuracy = definition.DefaultAccuracy;
        player.ShotsFired = 0;
        player.DecreaseShotsFired = 0;
        player.DelayFire = false;
        player.RecoilDirection = weapon.RecoilDirection;
        player.SpecialMode = weapon.SpecialMode;
        player.BurstShotsRemaining = 0;
        player.BurstNextShotTime = 0;
        player.PendingPostThrowSwitchTime = 0;
        player.GrenadePullState = 0;
        player.GrenadeThrowPending = false;
        player.IsBowCharging = false;
        player.ChargeFocusStartTime = 0;
        player.RecoilRunUpMax = false;
        player.PunchYaw = 0f;
        player.PunchPitch = 0f;
        player.DecayTime = 0;
        if (playRaise)
        {
            if (tables != null)
            {
                CombatAnimation.Equip(player, tables, definition);
            }
            else
            {
                int raiseAnim = definition.IsSpecialRaise && player.SpecialMode
                    ? share.constant.AnimationConstant.TORSO_SPECIAL_RAISE
                    : 16;
                int raiseMs = Math.Max(350, PlayerPredictionEngine.GetDefaultViewAnimDurationMs(definition, raiseAnim));
                if (raiseMs <= 350 && raiseAnim != 16)
                {
                    raiseAnim = 16;
                    raiseMs = Math.Max(350, PlayerPredictionEngine.GetDefaultViewAnimDurationMs(definition, 16));
                }
                player.IsStartReload = false;
                player.ReloadEndTime = 0;
                player.ViewAnim = raiseAnim;
                player.LeftViewAnim = player.SpecialMode ? share.constant.AnimationConstant.TORSO_SPECIAL_STAND : 16;
                player.ViewAnimRemainMs = raiseMs;
                player.ViewAnimSpeed = 1f;
                player.LeftViewAnimSpeed = 1f;
                player.NextAttackTimer = player.NextSecondaryAttackTimer = player.ClientTime + raiseMs;
            }
        }
        else
        {
            player.IsStartReload = false;
            player.ReloadEndTime = 0;
            bool hasSpecialStand = player.SpecialMode && tables != null
                && tables.GetViewAnimationDuration(weapon.Name, nameof(share.constant.AnimationConstant.TORSO_SPECIAL_STAND)) > 0;
            player.ViewAnim = hasSpecialStand ? share.constant.AnimationConstant.TORSO_SPECIAL_STAND : 13;
            player.LeftViewAnim = player.ViewAnim;
            player.ViewAnimRemainMs = 0;
            player.ViewAnimSpeed = 1f;
            player.LeftViewAnimSpeed = 1f;
            if (!player.IsDead)
            {
                player.TorsoAnim = 13;
                player.TorsoAnimRemainMs = 0;
            }
        }
    }

    public static int GetStorageSlot(int protocolSlot, int weaponIndex) => protocolSlot switch
    {
        4 => weaponIndex switch { 1 => 6, 2 => 7, _ => 4 },
        >= 1 and <= 3 => protocolSlot,
        _ => 0
    };
}

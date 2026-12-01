using SSJJ.Server.Config;
using SSJJ.Server.Snapshot;
using WeaponDef = SSJJ.Server.Config.WeaponDef;
using static share.constant.AnimationConstant;

namespace SSJJ.Server.QuakeServer;

internal static class CombatAnimation
{
    private static bool HasSpecialStandAnim(PlayerBasicInfo player, GameTables? tables) =>
        player.SpecialMode && tables != null
        && tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_SPECIAL_STAND)) > 0;

    internal static void Advance(PlayerBasicInfo player, int frameMs, GameTables? tables = null)
    {
        int scaledStep = (int)(frameMs * player.ViewAnimSpeed);
        int remainingStep = Math.Max(0, scaledStep);
        while (player.ViewAnimRemainMs > 0 && remainingStep > 0)
        {
            if (remainingStep < player.ViewAnimRemainMs)
            {
                player.ViewAnimRemainMs -= remainingStep;
                remainingStep = 0;
                break;
            }

            remainingStep -= player.ViewAnimRemainMs;
            player.ViewAnimRemainMs = 0;

            int nextState = ResolveNextViewAnimState(player, tables, out int nextDuration);
            player.ViewAnim = nextState;
            player.ViewAnimSpeed = 1f;
            if (nextState is TORSO_GRENADE_READLY or TORSO_GRENADE_SECONDARY_READLY or TORSO_GRENADE_SPECIAL_READLY)
            {
                player.TorsoAnim = nextState;
                player.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
                player.TorsoAnimRemainMs = 500;
            }
            if (!HasSpecialStandAnim(player, tables))
            {
                player.LeftViewAnim = TORSO_STAND;
                player.LeftViewAnimSpeed = 1f;
            }
            if (nextDuration <= 0 || nextState == TORSO_STAND || nextState == TORSO_SPECIAL_STAND)
            {
                player.ViewAnimRemainMs = 0;
                remainingStep = 0;
                break;
            }
            player.ViewAnimRemainMs = nextDuration;
        }

        if (player.ViewAnimRemainMs == 0 && player.ViewAnim is TORSO_WALK or TORSO_SPECIAL_WALK)
        {
            player.ViewAnim = HasSpecialStandAnim(player, tables) ? TORSO_SPECIAL_STAND : TORSO_STAND;
        }

        // PlayerTorsePredictionSystem only counts RemainTime down and leaves TorsoAnimInfo unchanged on Self;
        // SV_Snapshot maps expired non-dead TorsoAnim back to TORSO_STAND for remote observers.
        player.TorsoAnimRemainMs = Math.Max(0, player.TorsoAnimRemainMs - frameMs);

        if (player.ReloadEndTime > 0 && player.ClientTime > player.ReloadEndTime
            && !(tables?.GetWeapon(player.CurrentWeaponName)?.IsShellByShellReload ?? false))
        {
            int rounds = Math.Min(player.MaxClip - player.CurrentClip, player.CurrentCarryClip);
            player.CurrentClip += rounds;
            player.CurrentCarryClip -= rounds;
            player.ReloadEndTime = 0;
            player.IsStartReload = false;
        }
    }

    private static int ResolveNextViewAnimState(PlayerBasicInfo player, GameTables? tables, out int nextDuration)
    {
        int idleState = HasSpecialStandAnim(player, tables) ? TORSO_SPECIAL_STAND : TORSO_STAND;
        nextDuration = 0;
        switch (player.ViewAnim)
        {
            case TORSO_ATTACK:
            case TORSO_ATTACK2:
            case TORSO_RELOAD:
                if (tables != null && !tables.GetWeapon(player.CurrentWeaponName).IsMelee)
                {
                    int pullDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_PULL_CHARGER));
                    if (pullDuration > 0)
                    {
                        nextDuration = pullDuration;
                        return TORSO_PULL_CHARGER;
                    }
                }
                return idleState;

            case TORSO_KNIFE_ATTACK:
                if (tables != null)
                {
                    int raiseDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_ATTACK_RAISE));
                    if (raiseDuration > 0)
                    {
                        nextDuration = raiseDuration;
                        return TORSO_ATTACK_RAISE;
                    }
                }
                return idleState;

            case TORSO_KNIFE_ATTACK1:
                if (tables != null)
                {
                    int raiseDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_ATTACK_RAISE1));
                    if (raiseDuration > 0)
                    {
                        nextDuration = raiseDuration;
                        return TORSO_ATTACK_RAISE1;
                    }
                }
                return idleState;

            case TORSO_KNIFE_ATTACK2:
                if (tables != null)
                {
                    int raiseDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_ATTACK_RAISE2));
                    if (raiseDuration > 0)
                    {
                        nextDuration = raiseDuration;
                        return TORSO_ATTACK_RAISE2;
                    }
                }
                return idleState;

            case TORSO_START_RELOAD:
                if (tables != null)
                {
                    int loopDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_RELOADING));
                    if (loopDuration > 0)
                    {
                        nextDuration = loopDuration;
                        return TORSO_RELOADING;
                    }
                }
                return idleState;

            case TORSO_RELOADING:
                if (player.IsStartReload && tables != null)
                {
                    int loopDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_RELOADING));
                    if (loopDuration > 0)
                    {
                        nextDuration = loopDuration;
                        return TORSO_RELOADING;
                    }
                }
                return idleState;

            case TORSO_END_RELOAD:
                return idleState;

            case TORSO_START_READY:
                return TORSO_READY;

            case TORSO_GRENADE_START:
                return TORSO_GRENADE_READLY;

            case TORSO_GRENADE_SECONDARY_START:
                return TORSO_GRENADE_SECONDARY_READLY;

            case TORSO_GRENADE_SPECIAL_START:
                return TORSO_GRENADE_SPECIAL_READLY;

            case TORSO_GRENADE_ATTACK:
            case TORSO_GRENADE_SECONDARY_ATTACK:
                if (player.CurrentClip > 0 && tables != null)
                {
                    int raiseDuration = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_RAISE));
                    if (raiseDuration > 0)
                    {
                        nextDuration = raiseDuration;
                        return TORSO_RAISE;
                    }
                }
                return idleState;

            default:
                return idleState;
        }
    }

    internal static bool CanTriggerMeleeCombo(PlayerBasicInfo player, GameTables? tables)
    {
        if (tables == null) return false;
        if (player.ViewAnim == TORSO_ATTACK_RAISE)
        {
            int raiseDur = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_ATTACK_RAISE));
            return raiseDur > 0 && (raiseDur - player.ViewAnimRemainMs) <= 50;
        }
        if (player.ViewAnim == TORSO_ATTACK_RAISE1
            && tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_KNIFE_ATTACK2)) > 0)
        {
            int raiseDur = tables.GetViewAnimationDuration(player.CurrentWeaponName, nameof(TORSO_ATTACK_RAISE1));
            return raiseDur > 0 && (raiseDur - player.ViewAnimRemainMs) <= 50;
        }
        return false;
    }

    internal static int GetMeleeAttackCooldownMs(GameTables? tables, WeaponDef? weapon, int viewAnimState, bool secondary)
    {
        if (tables != null && weapon != null)
        {
            int dur = viewAnimState switch
            {
                TORSO_KNIFE_ATTACK => SumDurations(tables, weapon.Name, nameof(TORSO_KNIFE_ATTACK), nameof(TORSO_ATTACK_RAISE)),
                TORSO_KNIFE_ATTACK1 => SumDurations(tables, weapon.Name, nameof(TORSO_KNIFE_ATTACK1), nameof(TORSO_ATTACK_RAISE1)),
                TORSO_KNIFE_ATTACK2 => SumDurations(tables, weapon.Name, nameof(TORSO_KNIFE_ATTACK2), nameof(TORSO_ATTACK_RAISE2)),
                TORSO_ATTACK => tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_ATTACK)),
                TORSO_ATTACK2 => tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_ATTACK2)),
                TORSO_SECONDARY_ATTACK => tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_SECONDARY_ATTACK)),
                _ => 0
            };
            if (dur > 0) return dur;
        }
        return secondary ? weapon?.StabStabMs ?? 850 : weapon?.SlashSlashMs ?? 400;
    }

    private static int SumDurations(GameTables tables, string weaponName, string firstAction, string secondAction)
    {
        int d1 = tables.GetViewAnimationDuration(weaponName, firstAction);
        if (d1 <= 0) return 0;
        int d2 = tables.GetViewAnimationDuration(weaponName, secondAction);
        return d1 + Math.Max(0, d2);
    }

    internal static bool StepThrowable(
        PlayerBasicInfo player,
        GameTables tables,
        WeaponDef weapon,
        int frameMs,
        bool isAttack,
        bool isAttack2,
        Action<bool> spawnGrenade)
    {
        if (player.GrenadePullState == 0)
        {
            bool primaryPull = isAttack;
            bool secondaryPull = !isAttack && isAttack2;
            if ((!primaryPull && !secondaryPull) || player.CurrentClip <= 0 || player.ClientTime < player.NextAttackTimer)
            {
                return false;
            }

            bool hasSecondaryAnims =
                tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_GRENADE_SECONDARY_START)) > 0
                && tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_GRENADE_SECONDARY_ATTACK)) > 0;
            bool useSecondaryAnim = secondaryPull && hasSecondaryAnims;
            int startAnim = useSecondaryAnim ? TORSO_GRENADE_SECONDARY_START : TORSO_GRENADE_START;
            string startAction = useSecondaryAnim ? nameof(TORSO_GRENADE_SECONDARY_START) : nameof(TORSO_GRENADE_START);
            int startDur = tables.GetViewAnimationDuration(weapon.Name, startAction);
            if (startDur <= 0) startDur = 500;
            int torsoStartDur = tables.GetTorsoAnimationDuration(player.Career, weapon, startAction);
            if (torsoStartDur <= 0) torsoStartDur = startDur;

            // Unconditionally track RMB pull so RMB can be held and always triggers short-throw even on standard grenades lacking 135/136/137 anims.
            player.GrenadePullState = secondaryPull ? 2 : 1;
            player.GrenadeThrowPending = false;
            player.ViewAnim = startAnim;
            player.LeftViewAnim = HasSpecialStandAnim(player, tables) ? startAnim : TORSO_STAND;
            player.ViewAnimSpeed = 1f;
            player.LeftViewAnimSpeed = 1f;
            player.ViewAnimRemainMs = startDur;
            player.TorsoAnim = startAnim;
            player.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
            player.TorsoAnimRemainMs = torsoStartDur;
            return false;
        }

        bool isSecondary = player.GrenadePullState == 2;
        if (!(isSecondary ? isAttack2 : isAttack))
        {
            player.GrenadeThrowPending = true;
        }

        int stepMs = Math.Max(0, (int)(frameMs * player.ViewAnimSpeed));
        bool inReady = player.ViewAnim is TORSO_GRENADE_READLY or TORSO_GRENADE_SECONDARY_READLY or TORSO_GRENADE_SPECIAL_READLY;
        bool finishingStart = player.ViewAnim is TORSO_GRENADE_START or TORSO_GRENADE_SECONDARY_START or TORSO_GRENADE_SPECIAL_START
            && player.ViewAnimRemainMs <= stepMs;
        if (!player.GrenadeThrowPending || (!inReady && !finishingStart))
        {
            return false;
        }

        player.GrenadePullState = 0;
        player.GrenadeThrowPending = false;
        if (player.CurrentClip <= 0)
        {
            return false;
        }

        player.CurrentClip = Math.Max(0, player.CurrentClip - Math.Max(1, weapon.ClipPerShot));
        player.ShotsFired++;
        player.CanChangeBag = false;

        bool hasSecondaryAttackAnim = isSecondary
            && tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_GRENADE_SECONDARY_ATTACK)) > 0;
        int throwAnim = hasSecondaryAttackAnim ? TORSO_GRENADE_SECONDARY_ATTACK : TORSO_GRENADE_ATTACK;
        string throwAction = hasSecondaryAttackAnim ? nameof(TORSO_GRENADE_SECONDARY_ATTACK) : nameof(TORSO_GRENADE_ATTACK);
        int throwDur = tables.GetViewAnimationDuration(weapon.Name, throwAction);
        if (throwDur <= 0) throwDur = 550;
        int torsoThrowDur = tables.GetTorsoAnimationDuration(player.Career, weapon, throwAction);
        if (torsoThrowDur <= 0) torsoThrowDur = tables.GetTorsoAnimationDuration(player.Career, weapon, "TORSO_THROW");
        if (torsoThrowDur <= 0) torsoThrowDur = throwDur;
        int raiseDur = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_RAISE));

        player.NextAttackTimer = player.ClientTime + throwDur + Math.Max(0, raiseDur);
        player.Loadout?.SaveEquipped(player);
        if (player.CurrentClip <= 0)
        {
            player.PendingPostThrowSwitchTime = player.ClientTime + throwDur;
        }

        spawnGrenade(isSecondary);

        player.ViewAnim = throwAnim;
        player.LeftViewAnim = HasSpecialStandAnim(player, tables) ? throwAnim : TORSO_STAND;
        player.ViewAnimSpeed = 1f;
        player.LeftViewAnimSpeed = 1f;
        player.ViewAnimRemainMs = throwDur;
        player.TorsoAnim = throwAnim;
        player.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
        player.TorsoAnimRemainMs = torsoThrowDur;
        return true;
    }

    internal static void StartAttack(PlayerBasicInfo player, GameTables tables, WeaponDef weapon, bool secondary, bool isMeleeCombo = false)
    {
        int state;
        string action;
        if (secondary)
        {
            if (weapon.AttackType == "Type97")
            {
                state = TORSO_KNIFE_ATTACK;
                action = nameof(TORSO_KNIFE_ATTACK);
            }
            else
            {
                state = TORSO_SECONDARY_ATTACK;
                action = nameof(TORSO_SECONDARY_ATTACK);
            }
        }
        else if (weapon.IsMelee)
        {
            if (tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_KNIFE_ATTACK)) <= 0
                && tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_ATTACK)) > 0)
            {
                state = TORSO_ATTACK;
                action = nameof(TORSO_ATTACK);
            }
            else if (isMeleeCombo)
            {
                if (player.ViewAnim == TORSO_ATTACK_RAISE1 && tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_KNIFE_ATTACK2)) > 0)
                {
                    state = TORSO_KNIFE_ATTACK2;
                    action = nameof(TORSO_KNIFE_ATTACK2);
                }
                else if (tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_KNIFE_ATTACK1)) > 0)
                {
                    state = TORSO_KNIFE_ATTACK1;
                    action = nameof(TORSO_KNIFE_ATTACK1);
                }
                else if (tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_ATTACK2)) > 0)
                {
                    state = TORSO_ATTACK2;
                    action = nameof(TORSO_ATTACK2);
                }
                else
                {
                    state = TORSO_KNIFE_ATTACK;
                    action = nameof(TORSO_KNIFE_ATTACK);
                }
            }
            else
            {
                state = TORSO_KNIFE_ATTACK;
                action = nameof(TORSO_KNIFE_ATTACK);
            }
        }
        else if (weapon.HasDoubleAttack && player.ShotsFired > 3)
        {
            state = TORSO_DOUBLE_ATTACK;
            action = nameof(TORSO_DOUBLE_ATTACK);
        }
        else if (weapon.IsCz75 && player.SpecialMode)
        {
            state = TORSO_SPECIAL_ATTACK;
            action = nameof(TORSO_SPECIAL_ATTACK);
        }
        else
        {
            state = TORSO_ATTACK;
            action = nameof(TORSO_ATTACK);
        }

        SetAction(player, tables, weapon, state, action, secondary ? TORSO_SECONDARY_ATTACK : TORSO_ATTACK,
            secondary ? nameof(TORSO_SECONDARY_ATTACK) : nameof(TORSO_ATTACK));
    }

    internal static void StartM4a1LegendBayonetStage(PlayerBasicInfo player, GameTables tables, WeaponDef weapon, int viewState, string viewAction)
    {
        SetAction(player, tables, weapon, viewState, viewAction, TORSO_ATTACK, nameof(TORSO_ATTACK));
    }

    internal static int StartChargeReady(PlayerBasicInfo player, GameTables tables, WeaponDef weapon)
    {
        int dur = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_START_READY));
        if (dur <= 0) dur = 333;
        player.ViewAnim = TORSO_START_READY;
        player.ViewAnimSpeed = 1f;
        player.ViewAnimRemainMs = dur;
        return dur;
    }

    internal static void StartChangeArrow(PlayerBasicInfo player, GameTables tables, WeaponDef weapon)
    {
        int dur = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_CHANGE_ARROW));
        if (dur <= 0) dur = 1166;
        player.ViewAnim = TORSO_CHANGE_ARROW;
        player.ViewAnimSpeed = 1f;
        player.ViewAnimRemainMs = dur;
    }

    internal static void TryStartReload(PlayerBasicInfo player, GameTables tables, WeaponDef weapon, bool requested, bool attackDown = false)
    {
        if (weapon.IsShellByShellReload)
        {
            PlayerPredictionEngine.StepReload(player, weapon, requested || player.CurrentClip <= 0, attackDown, tables);
            return;
        }

        if (weapon.IsBowReload)
        {
            if (player.MaxClip > 0 && player.CurrentClip <= 0 && player.CurrentCarryClip > 0)
            {
                int refill = Math.Min(player.MaxClip - player.CurrentClip, player.CurrentCarryClip);
                player.CurrentClip += refill;
                player.CurrentCarryClip -= refill;
            }
            return;
        }

        bool blockedViewAnim = player.ViewAnim is TORSO_SECONDARY_ATTACK or TORSO_KNIFE_ATTACK or TORSO_ATTACK_RAISE
            or TORSO_KNIFE_ATTACK1 or TORSO_ATTACK_RAISE1 or TORSO_NORMAL_TO_SPECIAL or TORSO_GRENADE_ATTACK;
        bool manualBlocked = requested && weapon.IsCz75 && attackDown;
        bool wantAutoReload = player.CurrentClip <= 0;
        if ((!wantAutoReload && (!requested || manualBlocked))
            || weapon.IsMelee || weapon.IsThrowable
            || player.BurstShotsRemaining > 0
            || player.CurrentCarryClip <= 0 || player.CurrentClip >= player.MaxClip || player.IsStartReload || player.ReloadEndTime > 0
            || blockedViewAnim) return;

        if (weapon.IsCz75)
        {
            int czAnim;
            string czAction;
            if (!player.SpecialMode)
            {
                czAnim = TORSO_NORMAL_TO_SPECIAL;
                czAction = nameof(TORSO_NORMAL_TO_SPECIAL);
                player.SpecialMode = true;
            }
            else
            {
                czAnim = TORSO_SPECIAL_RELOAD;
                czAction = nameof(TORSO_SPECIAL_RELOAD);
            }
            int czDuration = tables.GetViewAnimationDuration(weapon.Name, czAction);
            if (czDuration <= 0) return;
            int czPull = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_PULL_CHARGER));
            int czTotal = czDuration + Math.Max(0, czPull);
            player.Fov = 90;
            player.LastFov = 90;
            player.ResumeZoom = false;
            player.CanChangeBag = false;
            player.ShotsFired = 0;
            player.WeaponAccuracy = weapon.DefaultAccuracy;
            player.IsStartReload = true;
            player.ReloadEndTime = player.ClientTime + czTotal;
            player.NextAttackTimer = player.NextSecondaryAttackTimer = player.ReloadEndTime;
            SetAction(player, tables, weapon, czAnim, czAction, TORSO_RELOAD, nameof(TORSO_RELOAD));
            return;
        }

        int duration = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_RELOAD));
        if (duration <= 0) return;
        int pullDuration = tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_PULL_CHARGER));
        int totalDuration = duration + Math.Max(0, pullDuration);
        player.Fov = 90;
        player.LastFov = 90;
        player.ResumeZoom = false;
        player.CanChangeBag = false;
        player.ShotsFired = 0;
        player.WeaponAccuracy = weapon.DefaultAccuracy;
        player.IsStartReload = true;
        player.ReloadEndTime = player.ClientTime + totalDuration;
        player.NextAttackTimer = player.ReloadEndTime;
        SetAction(player, tables, weapon, TORSO_RELOAD, nameof(TORSO_RELOAD), TORSO_RELOAD, nameof(TORSO_RELOAD));
    }

    internal static void Equip(PlayerBasicInfo player, GameTables tables, WeaponDef weapon)
    {
        player.IsStartReload = false;
        player.ReloadEndTime = 0;
        player.GrenadePullState = 0;
        player.GrenadeThrowPending = false;
        player.IsBowCharging = false;
        player.ChargeFocusStartTime = 0;
        player.ShotsFired = 0;
        int raiseAnim = TORSO_RAISE;
        string raiseAction = nameof(TORSO_RAISE);
        if (weapon.IsSpecialRaise && player.SpecialMode
            && tables.GetViewAnimationDuration(weapon.Name, nameof(TORSO_SPECIAL_RAISE)) > 0)
        {
            raiseAnim = TORSO_SPECIAL_RAISE;
            raiseAction = nameof(TORSO_SPECIAL_RAISE);
        }
        player.TorsoAnim = TORSO_RAISE;
        player.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
        player.TorsoAnimRemainMs = tables.GetTorsoAnimationDuration(player.Career, weapon, nameof(TORSO_RAISE));
        player.ViewAnim = raiseAnim;
        player.ViewAnimSpeed = 1f;
        player.ViewAnimRemainMs = tables.GetViewAnimationDuration(weapon.Name, raiseAction);
        if (!HasSpecialStandAnim(player, tables))
        {
            player.LeftViewAnim = TORSO_STAND;
            player.LeftViewAnimSpeed = 1f;
        }
        player.NextAttackTimer = player.NextSecondaryAttackTimer = player.ClientTime + player.ViewAnimRemainMs;
    }

    internal static void ReleaseTrigger(PlayerBasicInfo player, WeaponDef weapon)
    {
        if (weapon.AttackType == "Pistol" || weapon.IsColt1873 || (weapon.AttackType == "BurstPistol" && !player.SpecialMode))
        {
            player.ShotsFired = 0;
        }
        else if (player.DelayFire)
        {
            player.DelayFire = false;
            player.ShotsFired = Math.Min(8, player.ShotsFired);
            player.DecreaseShotsFired = player.ClientTime + 150;
        }
        else if (player.ShotsFired > 0 && player.DecreaseShotsFired < player.ClientTime)
        {
            player.DecreaseShotsFired = player.ClientTime + 16;
            player.ShotsFired--;
        }
        else if (player.ShotsFired == 0)
        {
            player.WeaponAccuracy = weapon.DefaultAccuracy;
        }
    }

    private static void SetAction(PlayerBasicInfo player, GameTables tables, WeaponDef weapon,
        int viewState, string viewAction, int torsoState, string torsoAction)
    {
        player.ViewAnim = viewState;
        player.ViewAnimSpeed = 1f;
        player.ViewAnimRemainMs = tables.GetViewAnimationDuration(weapon.Name, viewAction);
        player.TorsoAnim = torsoState;
        player.TorsoAnimStartTime = G_Combat.CurrentServerTimeMs;
        player.TorsoAnimRemainMs = tables.GetTorsoAnimationDuration(player.Career, weapon, torsoAction);
    }
}

using System;

namespace SSJJ.Server.Bots
{
    public enum WeaponArchetype
    {
        Rifle,
        Mg,
        Sniper,
        Shotgun,
        Smg,
        Pistol,
        Melee
    }

    internal readonly struct ModulatedBotProfile
    {
        public readonly WeaponArchetype Archetype;
        public readonly WeaponArchetypeBaseline Baseline;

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
        public readonly float PauseScale;
        public readonly float FlankChance;
        public readonly float SecondarySwitchRange;

        public readonly float DesiredEngageMin;
        public readonly float DesiredEngageMax;
        public readonly float MaxEngagementRange;

        public bool IsSniper => Archetype == WeaponArchetype.Sniper;
        public bool IsShotgun => Archetype == WeaponArchetype.Shotgun;
        public bool IsMg => Archetype == WeaponArchetype.Mg;
        public bool IsSmg => Archetype == WeaponArchetype.Smg;
        public bool IsPistol => Archetype == WeaponArchetype.Pistol;
        public bool IsMelee => Archetype == WeaponArchetype.Melee;
        public bool AllowMemoryChase => Baseline.AllowMemoryChase;
        public bool DisableLongRangeSteady => Baseline.DisableLongRangeSteady;
        public bool DisableHoldOrCamp => Baseline.DisableHoldOrCamp;

        public ModulatedBotProfile(
            WeaponArchetype archetype,
            WeaponArchetypeBaseline baseline,
            float aggression,
            float spawnCampPreference,
            float holdAnglePreference,
            float holdTimeoutSec,
            float retreatHpRatio,
            float peekHideChance,
            float peekHideDurationSec,
            float crouchStopChance,
            float jumpPeekChance,
            float strafeIntensity,
            float burstScale,
            float pauseScale,
            float flankChance,
            float secondarySwitchRange,
            float desiredEngageMin,
            float desiredEngageMax,
            float maxEngagementRange)
        {
            Archetype = archetype;
            Baseline = baseline;
            Aggression = aggression;
            SpawnCampPreference = spawnCampPreference;
            HoldAnglePreference = holdAnglePreference;
            HoldTimeoutSec = holdTimeoutSec;
            RetreatHpRatio = retreatHpRatio;
            PeekHideChance = peekHideChance;
            PeekHideDurationSec = peekHideDurationSec;
            CrouchStopChance = crouchStopChance;
            JumpPeekChance = jumpPeekChance;
            StrafeIntensity = strafeIntensity;
            BurstScale = burstScale;
            PauseScale = pauseScale;
            FlankChance = flankChance;
            SecondarySwitchRange = secondarySwitchRange;
            DesiredEngageMin = desiredEngageMin;
            DesiredEngageMax = desiredEngageMax;
            MaxEngagementRange = maxEngagementRange;
        }
    }

    /// <summary>
    /// 武器类别基础策略基线与风格边界调制器：
    /// 同时作用于 BotTacticalCoordinator 选点权重与 BotTacticalBrain / PlayerBotBrain 微操节奏。
    /// 只依赖 WeaponDef 与 BotStyleProfile，完全兼容 Step B 模板系统。
    /// </summary>
    public sealed class WeaponArchetypeBaseline
    {
        public WeaponArchetype Archetype { get; init; }

        // Coordinator 选点乘数
        public float HighGroundWeight { get; init; } = 1.0f;
        public float DefensiveHoldWeight { get; init; } = 1.0f;
        public float HotspotWeight { get; init; } = 1.0f;
        public float SpawnCampWeight { get; init; } = 1.0f;
        public float FlankWeight { get; init; } = 1.0f;

        // 交战距离策略 (cm)
        public float EngageMin { get; init; } = 0f;
        public float EngageMaxBase { get; init; } = 2200f;
        public float EngageMaxAggressionSlope { get; init; } = 1000f;
        public float MaxRangeCap { get; init; } = BotAgent.MaxEngagementDistance;

        // 风格安全边界与偏置：Final = Clamp(StyleParam * Bias, Min, Max)
        public float AggressionBias { get; init; } = 1.0f;
        public float AggressionMin { get; init; } = 0.0f;
        public float AggressionMax { get; init; } = 1.0f;

        public float BurstScaleBias { get; init; } = 1.0f;
        public float BurstScaleMin { get; init; } = 0.6f;
        public float BurstScaleMax { get; init; } = 1.8f;

        public float PauseScaleBase { get; init; } = 1.0f;
        public float PauseScaleMin { get; init; } = 0.7f;
        public float PauseScaleMax { get; init; } = 1.3f;

        public float PeekHideMin { get; init; } = 0.0f;
        public float PeekHideMax { get; init; } = 1.0f;

        public float CrouchStopBias { get; init; } = 1.0f;
        public float CrouchStopMax { get; init; } = 1.0f;

        public float JumpPeekMax { get; init; } = 1.0f;

        public float StrafeBias { get; init; } = 1.0f;
        public float StrafeMin { get; init; } = 0.0f;
        public float StrafeMax { get; init; } = 1.0f;

        public float HoldTimeoutMult { get; init; } = 1.0f;

        // 兜底规则开关
        public bool AllowMemoryChase { get; init; } = true;
        public bool DisableLongRangeSteady { get; init; } = false;
        public bool DisableHoldOrCamp { get; init; } = false;
        public bool IgnoreCloseHotspots { get; init; } = false;

        public static WeaponArchetype Classify(Config.WeaponDef weapon, bool meleeOnly, int currentSlot)
        {
            if (meleeOnly || weapon.IsMelee || currentSlot == 3) return WeaponArchetype.Melee;
            if (weapon.WeaponType == 5) return WeaponArchetype.Sniper;
            if (weapon.WeaponType == 6) return WeaponArchetype.Shotgun;
            if (weapon.WeaponType == 10) return WeaponArchetype.Mg;
            if (weapon.WeaponType == 12 ||
                (weapon.WeaponType == 1 && (weapon.AttackType?.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ?? false)))
            {
                return WeaponArchetype.Smg;
            }
            if (weapon.WeaponType == 0) return WeaponArchetype.Pistol;
            return WeaponArchetype.Rifle;
        }

        public static WeaponArchetypeBaseline For(WeaponArchetype archetype) => archetype switch
        {
            WeaponArchetype.Mg => MgBaseline,
            WeaponArchetype.Sniper => SniperBaseline,
            WeaponArchetype.Shotgun => ShotgunBaseline,
            WeaponArchetype.Smg => SmgBaseline,
            WeaponArchetype.Pistol => PistolBaseline,
            WeaponArchetype.Melee => MeleeBaseline,
            _ => RifleBaseline
        };

        internal static ModulatedBotProfile ApplyModulation(
            BotStyleProfile style,
            Config.WeaponDef weapon,
            bool meleeOnly,
            int currentSlot)
        {
            var archetype = Classify(weapon, meleeOnly, currentSlot);
            var b = For(archetype);

            float agg = Math.Clamp(style.Aggression * b.AggressionBias, b.AggressionMin, b.AggressionMax);
            float holdPref = b.DisableHoldOrCamp ? 0f : style.HoldAnglePreference;
            // 霰弹老六优先选近距拐角而非空旷长架点，仍保留较短耐心
            float holdTimeout = archetype == WeaponArchetype.Shotgun
                ? Math.Min(style.HoldTimeoutSec, 8.0f)
                : Math.Clamp(style.HoldTimeoutSec * b.HoldTimeoutMult, 2f, 45f);
            float peekHide = Math.Clamp(style.PeekHideChance, b.PeekHideMin, b.PeekHideMax);
            float crouchStop = Math.Clamp(style.CrouchStopChance * b.CrouchStopBias, 0f, b.CrouchStopMax);
            float jumpPeek = Math.Clamp(style.JumpPeekChance, 0f, b.JumpPeekMax);
            float strafe = Math.Clamp(style.StrafeIntensity * b.StrafeBias, b.StrafeMin, b.StrafeMax);
            float burstScale = Math.Clamp(style.BurstScale * b.BurstScaleBias, b.BurstScaleMin, b.BurstScaleMax);

            // 风格连射高则停顿略短、点射低则停顿略长，再锁进武器停顿安全区间
            float stylePauseFactor = 1.0f / Math.Clamp(style.BurstScale, 0.55f, 1.85f);
            float pauseScale = Math.Clamp(b.PauseScaleBase * stylePauseFactor, b.PauseScaleMin, b.PauseScaleMax);

            float engageMax = b.EngageMaxBase - agg * b.EngageMaxAggressionSlope;
            if (archetype == WeaponArchetype.Sniper)
            {
                engageMax = Math.Min(weapon.ShotDistance, 4500f);
            }
            float maxEngagementRange = Math.Min(weapon.ShotDistance, b.MaxRangeCap);
            engageMax = Math.Min(engageMax, maxEngagementRange);

            return new ModulatedBotProfile(
                archetype: archetype,
                baseline: b,
                aggression: agg,
                spawnCampPreference: style.SpawnCampPreference,
                holdAnglePreference: holdPref,
                holdTimeoutSec: holdTimeout,
                retreatHpRatio: style.RetreatHpRatio,
                peekHideChance: peekHide,
                peekHideDurationSec: style.PeekHideDurationSec,
                crouchStopChance: crouchStop,
                jumpPeekChance: jumpPeek,
                strafeIntensity: strafe,
                burstScale: burstScale,
                pauseScale: pauseScale,
                flankChance: style.FlankChance,
                secondarySwitchRange: style.SecondarySwitchRange,
                desiredEngageMin: b.EngageMin,
                desiredEngageMax: engageMax,
                maxEngagementRange: maxEngagementRange);
        }

        private static readonly WeaponArchetypeBaseline RifleBaseline = new()
        {
            Archetype = WeaponArchetype.Rifle,
            HighGroundWeight = 1.0f,
            DefensiveHoldWeight = 1.0f,
            HotspotWeight = 1.0f,
            SpawnCampWeight = 1.0f,
            FlankWeight = 1.0f,
            EngageMin = 0f,
            EngageMaxBase = 2200f,
            EngageMaxAggressionSlope = 1000f,
            BurstScaleMin = 0.6f,
            BurstScaleMax = 1.8f,
            PauseScaleBase = 1.0f,
            PauseScaleMin = 0.7f,
            PauseScaleMax = 1.3f
        };

        private static readonly WeaponArchetypeBaseline MgBaseline = new()
        {
            Archetype = WeaponArchetype.Mg,
            HighGroundWeight = 0.9f,
            DefensiveHoldWeight = 0.9f,
            HotspotWeight = 1.25f,
            SpawnCampWeight = 1.15f,
            FlankWeight = 0.9f,
            EngageMin = 0f,
            EngageMaxBase = 2000f,
            EngageMaxAggressionSlope = 700f,
            AggressionBias = 1.1f,
            BurstScaleBias = 3.0f,
            BurstScaleMin = 2.2f,
            BurstScaleMax = 3.8f,
            PauseScaleBase = 0.45f,
            PauseScaleMin = 0.35f,
            PauseScaleMax = 0.55f,
            CrouchStopBias = 1.25f,
            CrouchStopMax = 0.75f
        };

        private static readonly WeaponArchetypeBaseline SniperBaseline = new()
        {
            Archetype = WeaponArchetype.Sniper,
            HighGroundWeight = 1.85f,
            DefensiveHoldWeight = 1.60f,
            HotspotWeight = 0.25f,
            SpawnCampWeight = 0.45f,
            FlankWeight = 0.60f,
            EngageMin = 1400f,
            EngageMaxBase = 4500f,
            EngageMaxAggressionSlope = 0f,
            AggressionBias = 0.75f,
            AggressionMin = 0.15f,
            AggressionMax = 0.70f,
            BurstScaleMin = 1.0f,
            BurstScaleMax = 1.0f,
            PauseScaleBase = 1.0f,
            PauseScaleMin = 1.0f,
            PauseScaleMax = 1.0f,
            PeekHideMin = 0.65f,
            PeekHideMax = 1.0f,
            JumpPeekMax = 0f,
            HoldTimeoutMult = 1.4f,
            AllowMemoryChase = false,
            IgnoreCloseHotspots = true
        };

        private static readonly WeaponArchetypeBaseline ShotgunBaseline = new()
        {
            Archetype = WeaponArchetype.Shotgun,
            HighGroundWeight = 0.5f,
            DefensiveHoldWeight = 0.6f,
            HotspotWeight = 1.30f,
            SpawnCampWeight = 1.05f,
            FlankWeight = 1.35f,
            EngageMin = 0f,
            EngageMaxBase = 550f,
            EngageMaxAggressionSlope = 0f,
            MaxRangeCap = BotAgent.CloseEngagementDistance,
            AggressionBias = 1.15f,
            AggressionMin = 0.70f,
            AggressionMax = 1.0f,
            BurstScaleMin = 1.0f,
            BurstScaleMax = 1.0f,
            PauseScaleBase = 0.85f,
            PauseScaleMin = 0.85f,
            PauseScaleMax = 0.85f,
            DisableLongRangeSteady = true
        };

        private static readonly WeaponArchetypeBaseline SmgBaseline = new()
        {
            Archetype = WeaponArchetype.Smg,
            HighGroundWeight = 0.8f,
            DefensiveHoldWeight = 0.7f,
            HotspotWeight = 1.20f,
            SpawnCampWeight = 1.10f,
            FlankWeight = 1.30f,
            EngageMin = 0f,
            EngageMaxBase = 1050f,
            EngageMaxAggressionSlope = 0f,
            AggressionBias = 1.15f,
            AggressionMin = 0.45f,
            AggressionMax = 1.0f,
            BurstScaleBias = 1.45f,
            BurstScaleMin = 1.2f,
            BurstScaleMax = 2.2f,
            PauseScaleBase = 0.75f,
            PauseScaleMin = 0.6f,
            PauseScaleMax = 0.9f,
            CrouchStopBias = 0.45f,
            StrafeBias = 1.25f,
            DisableLongRangeSteady = true
        };

        private static readonly WeaponArchetypeBaseline PistolBaseline = new()
        {
            Archetype = WeaponArchetype.Pistol,
            HighGroundWeight = 0.8f,
            DefensiveHoldWeight = 0.9f,
            HotspotWeight = 1.0f,
            SpawnCampWeight = 0.8f,
            FlankWeight = 1.1f,
            EngageMin = 0f,
            EngageMaxBase = 1150f,
            EngageMaxAggressionSlope = 0f,
            BurstScaleMin = 1.0f,
            BurstScaleMax = 1.0f,
            PauseScaleBase = 0.85f,
            PauseScaleMin = 0.85f,
            PauseScaleMax = 0.85f,
            StrafeMin = 0.45f
        };

        private static readonly WeaponArchetypeBaseline MeleeBaseline = new()
        {
            Archetype = WeaponArchetype.Melee,
            HighGroundWeight = 0.3f,
            DefensiveHoldWeight = 0.0f,
            HotspotWeight = 1.4f,
            SpawnCampWeight = 0.0f,
            FlankWeight = 1.2f,
            EngageMin = 0f,
            EngageMaxBase = 195f,
            EngageMaxAggressionSlope = 0f,
            MaxRangeCap = 195f,
            AggressionMin = 1.0f,
            AggressionMax = 1.0f,
            BurstScaleMin = 1.0f,
            BurstScaleMax = 1.0f,
            PauseScaleBase = 1.0f,
            PauseScaleMin = 1.0f,
            PauseScaleMax = 1.0f,
            PeekHideMax = 0f,
            CrouchStopMax = 0f,
            DisableHoldOrCamp = true
        };
    }
}

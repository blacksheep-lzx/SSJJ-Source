using System;
using System.Text.Json.Serialization;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// 14 个高杠杆风格参数（与 Step B 自定义模板 JSON Schema 兼容）
    /// </summary>
    public sealed class BotStyleProfile
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "balanced";

        [JsonPropertyName("name")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("aggression")]
        public float Aggression { get; set; } = 0.55f;

        [JsonPropertyName("spawnCampPreference")]
        public float SpawnCampPreference { get; set; } = 0.45f;

        [JsonPropertyName("holdAnglePreference")]
        public float HoldAnglePreference { get; set; } = 0.40f;

        [JsonPropertyName("holdTimeoutSec")]
        public float HoldTimeoutSec { get; set; } = 9.0f;

        [JsonPropertyName("retreatHpRatio")]
        public float RetreatHpRatio { get; set; } = 0.30f;

        [JsonPropertyName("peekHideChance")]
        public float PeekHideChance { get; set; } = 0.25f;

        [JsonPropertyName("peekHideDurationSec")]
        public float PeekHideDurationSec { get; set; } = 0.9f;

        [JsonPropertyName("crouchStopChance")]
        public float CrouchStopChance { get; set; } = 0.25f;

        [JsonPropertyName("jumpPeekChance")]
        public float JumpPeekChance { get; set; } = 0.15f;

        [JsonPropertyName("strafeIntensity")]
        public float StrafeIntensity { get; set; } = 0.55f;

        [JsonPropertyName("burstScale")]
        public float BurstScale { get; set; } = 1.0f;

        [JsonPropertyName("flankChance")]
        public float FlankChance { get; set; } = 0.35f;

        [JsonPropertyName("secondarySwitchRange")]
        public float SecondarySwitchRange { get; set; } = 700f;

        public BotStyleProfile Clone() => new BotStyleProfile
        {
            Id = Id,
            DisplayName = DisplayName,
            Description = Description,
            Aggression = Aggression,
            SpawnCampPreference = SpawnCampPreference,
            HoldAnglePreference = HoldAnglePreference,
            HoldTimeoutSec = HoldTimeoutSec,
            RetreatHpRatio = RetreatHpRatio,
            PeekHideChance = PeekHideChance,
            PeekHideDurationSec = PeekHideDurationSec,
            CrouchStopChance = CrouchStopChance,
            JumpPeekChance = JumpPeekChance,
            StrafeIntensity = StrafeIntensity,
            BurstScale = BurstScale,
            FlankChance = FlankChance,
            SecondarySwitchRange = SecondarySwitchRange
        };

        public BotStyleProfile Clamped()
        {
            var copy = Clone();
            copy.Id = string.IsNullOrWhiteSpace(copy.Id) ? "custom" : copy.Id.Trim();
            copy.Aggression = Math.Clamp(copy.Aggression, 0f, 1f);
            copy.SpawnCampPreference = Math.Clamp(copy.SpawnCampPreference, 0f, 1f);
            copy.HoldAnglePreference = Math.Clamp(copy.HoldAnglePreference, 0f, 1f);
            copy.HoldTimeoutSec = Math.Clamp(copy.HoldTimeoutSec, 2f, 30f);
            copy.RetreatHpRatio = Math.Clamp(copy.RetreatHpRatio, 0f, 0.7f);
            copy.PeekHideChance = Math.Clamp(copy.PeekHideChance, 0f, 1f);
            copy.PeekHideDurationSec = Math.Clamp(copy.PeekHideDurationSec, 0.4f, 2.5f);
            copy.CrouchStopChance = Math.Clamp(copy.CrouchStopChance, 0f, 1f);
            copy.JumpPeekChance = Math.Clamp(copy.JumpPeekChance, 0f, 1f);
            copy.StrafeIntensity = Math.Clamp(copy.StrafeIntensity, 0f, 1f);
            copy.BurstScale = Math.Clamp(copy.BurstScale, 0.5f, 2.0f);
            copy.FlankChance = Math.Clamp(copy.FlankChance, 0f, 1f);
            copy.SecondarySwitchRange = Math.Clamp(copy.SecondarySwitchRange, 0f, 1500f);
            return copy;
        }

        public static BotStyleProfile Balanced => new BotStyleProfile
        {
            Id = "balanced",
            Aggression = 0.55f,
            SpawnCampPreference = 0.45f,
            HoldAnglePreference = 0.40f,
            HoldTimeoutSec = 9.0f,
            RetreatHpRatio = 0.30f,
            PeekHideChance = 0.25f,
            PeekHideDurationSec = 0.9f,
            CrouchStopChance = 0.25f,
            JumpPeekChance = 0.15f,
            StrafeIntensity = 0.55f,
            BurstScale = 1.0f,
            FlankChance = 0.35f,
            SecondarySwitchRange = 700f
        };

        public static BotStyleProfile Rusher => new BotStyleProfile
        {
            Id = "rusher",
            Aggression = 0.90f,
            SpawnCampPreference = 0.35f,
            HoldAnglePreference = 0.15f,
            HoldTimeoutSec = 3.5f,
            RetreatHpRatio = 0.15f,
            PeekHideChance = 0.00f,
            PeekHideDurationSec = 0.6f,
            CrouchStopChance = 0.10f,
            JumpPeekChance = 0.45f,
            StrafeIntensity = 0.80f,
            BurstScale = 1.35f,
            FlankChance = 0.45f,
            SecondarySwitchRange = 700f
        };

        public static BotStyleProfile Camper => new BotStyleProfile
        {
            Id = "camper",
            Aggression = 0.25f,
            SpawnCampPreference = 0.30f,
            HoldAnglePreference = 0.85f,
            HoldTimeoutSec = 20.0f,
            RetreatHpRatio = 0.48f,
            PeekHideChance = 0.75f,
            PeekHideDurationSec = 1.2f,
            CrouchStopChance = 0.55f,
            JumpPeekChance = 0.00f,
            StrafeIntensity = 0.35f,
            BurstScale = 0.75f,
            FlankChance = 0.25f,
            SecondarySwitchRange = 700f
        };

        public static BotStyleProfile SpawnCamper => new BotStyleProfile
        {
            Id = "spawn_camper",
            Aggression = 0.75f,
            SpawnCampPreference = 0.90f,
            HoldAnglePreference = 0.70f,
            HoldTimeoutSec = 11.0f,
            RetreatHpRatio = 0.30f,
            PeekHideChance = 0.40f,
            PeekHideDurationSec = 0.9f,
            CrouchStopChance = 0.30f,
            JumpPeekChance = 0.25f,
            StrafeIntensity = 0.65f,
            BurstScale = 1.10f,
            FlankChance = 0.40f,
            SecondarySwitchRange = 700f
        };

        public static BotStyleProfile[] BuiltInRotation => new[]
        {
            Balanced,
            Rusher,
            Camper,
            SpawnCamper
        };

        public static BotStyleProfile FromId(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return Balanced;
            return id.Trim().ToLowerInvariant() switch
            {
                "rusher" => Rusher,
                "camper" => Camper,
                "spawn_camper" => SpawnCamper,
                _ => Balanced
            };
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SSJJ.Server.Config
{
    public sealed class PartMultiplierConfig
    {
        [JsonPropertyName("head")] public float? Head { get; set; }
        [JsonPropertyName("chest")] public float? Chest { get; set; }
        [JsonPropertyName("stomach")] public float? Stomach { get; set; }
        [JsonPropertyName("arm")] public float? Arm { get; set; }
        [JsonPropertyName("leg")] public float? Leg { get; set; }
        [JsonPropertyName("backstab")] public float? Backstab { get; set; }
    }

    public sealed class CombatDefaultsPatch
    {
        [JsonPropertyName("armor_cost_ratio")] public float? ArmorCostRatio { get; set; }
        [JsonPropertyName("range_falloff_start_m")] public float? RangeFalloffStartM { get; set; }
        [JsonPropertyName("range_falloff_min_scale")] public float? RangeFalloffMinScale { get; set; }
        [JsonPropertyName("gun_part_multipliers")] public PartMultiplierConfig? GunPartMultipliers { get; set; }
        [JsonPropertyName("melee_part_multipliers")] public PartMultiplierConfig? MeleePartMultipliers { get; set; }
    }

    public sealed class ResolvedCombatDefaults
    {
        public float ArmorCostRatio { get; set; } = 0.5f;
        public float RangeFalloffStartM { get; set; } = 5.0f;
        public float RangeFalloffMinScale { get; set; } = 0.35f;

        public float GunHeadMultiplier { get; set; } = 4.0f;
        public float GunChestMultiplier { get; set; } = 1.0f;
        public float GunStomachMultiplier { get; set; } = 1.25f;
        public float GunArmMultiplier { get; set; } = 1.0f;
        public float GunLegMultiplier { get; set; } = 0.75f;

        public float MeleeHeadMultiplier { get; set; } = 4.0f;
        public float MeleeChestMultiplier { get; set; } = 1.0f;
        public float MeleeStomachMultiplier { get; set; } = 1.25f;
        public float MeleeArmMultiplier { get; set; } = 1.0f;
        public float MeleeLegMultiplier { get; set; } = 0.75f;
        public float MeleeBackstabMultiplier { get; set; } = 1.25f;

        public void ApplyPatch(CombatDefaultsPatch? patch)
        {
            if (patch == null) return;
            if (patch.ArmorCostRatio is float acr) ArmorCostRatio = Math.Clamp(acr, 0f, 2f);
            if (patch.RangeFalloffStartM is float rfs) RangeFalloffStartM = Math.Max(0f, rfs);
            if (patch.RangeFalloffMinScale is float rfm) RangeFalloffMinScale = Math.Clamp(rfm, 0.05f, 1.0f);

            if (patch.GunPartMultipliers is { } gun)
            {
                if (gun.Head is float v) GunHeadMultiplier = Math.Max(0.1f, v);
                if (gun.Chest is float v2) GunChestMultiplier = Math.Max(0.1f, v2);
                if (gun.Stomach is float v3) GunStomachMultiplier = Math.Max(0.1f, v3);
                if (gun.Arm is float v4) GunArmMultiplier = Math.Max(0.1f, v4);
                if (gun.Leg is float v5) GunLegMultiplier = Math.Max(0.1f, v5);
            }

            if (patch.MeleePartMultipliers is { } melee)
            {
                if (melee.Head is float v) MeleeHeadMultiplier = Math.Max(0.1f, v);
                if (melee.Chest is float v2) MeleeChestMultiplier = Math.Max(0.1f, v2);
                if (melee.Stomach is float v3) MeleeStomachMultiplier = Math.Max(0.1f, v3);
                if (melee.Arm is float v4) MeleeArmMultiplier = Math.Max(0.1f, v4);
                if (melee.Leg is float v5) MeleeLegMultiplier = Math.Max(0.1f, v5);
                if (melee.Backstab is float v6) MeleeBackstabMultiplier = Math.Max(1.0f, v6);
            }
        }
    }

    public class WeaponBalancePatch
    {
        [JsonPropertyName("base_damage")] public float? BaseDamage { get; set; }
        [JsonPropertyName("melee_heavy_damage")] public float? MeleeHeavyDamage { get; set; }
        [JsonPropertyName("armor_penetration")] public float? ArmorPenetration { get; set; }
        [JsonPropertyName("wall_penetration")] public float? WallPenetration { get; set; }
        [JsonPropertyName("max_wall_thickness_cm")] public float? MaxWallThicknessCm { get; set; }
        [JsonPropertyName("range_falloff_per_meter")] public float? RangeFalloffPerMeter { get; set; }
        [JsonPropertyName("range_falloff_start_m")] public float? RangeFalloffStartM { get; set; }
        [JsonPropertyName("range_falloff_min_scale")] public float? RangeFalloffMinScale { get; set; }
        [JsonPropertyName("headshot_multiplier")] public float? HeadshotMultiplier { get; set; }
        [JsonPropertyName("chest_multiplier")] public float? ChestMultiplier { get; set; }
        [JsonPropertyName("stomach_multiplier")] public float? StomachMultiplier { get; set; }
        [JsonPropertyName("arm_multiplier")] public float? ArmMultiplier { get; set; }
        [JsonPropertyName("leg_multiplier")] public float? LegMultiplier { get; set; }
        [JsonPropertyName("backstab_multiplier")] public float? BackstabMultiplier { get; set; }
        [JsonPropertyName("note")] public string? Note { get; set; }

        public bool HasAnyValue =>
            BaseDamage.HasValue
            || MeleeHeavyDamage.HasValue
            || ArmorPenetration.HasValue
            || WallPenetration.HasValue
            || MaxWallThicknessCm.HasValue
            || RangeFalloffPerMeter.HasValue
            || RangeFalloffStartM.HasValue
            || RangeFalloffMinScale.HasValue
            || HeadshotMultiplier.HasValue
            || ChestMultiplier.HasValue
            || StomachMultiplier.HasValue
            || ArmMultiplier.HasValue
            || LegMultiplier.HasValue
            || BackstabMultiplier.HasValue;

        public void MergeFrom(WeaponBalancePatch? other)
        {
            if (other == null) return;
            if (other.BaseDamage.HasValue) BaseDamage = Math.Max(0.1f, other.BaseDamage.Value);
            if (other.MeleeHeavyDamage.HasValue) MeleeHeavyDamage = Math.Max(0.1f, other.MeleeHeavyDamage.Value);
            if (other.ArmorPenetration.HasValue) ArmorPenetration = Math.Clamp(other.ArmorPenetration.Value, 0.05f, 1.0f);
            if (other.WallPenetration.HasValue) WallPenetration = Math.Clamp(other.WallPenetration.Value, 0f, 1.0f);
            if (other.MaxWallThicknessCm.HasValue) MaxWallThicknessCm = Math.Max(0f, other.MaxWallThicknessCm.Value);
            if (other.RangeFalloffPerMeter.HasValue) RangeFalloffPerMeter = Math.Clamp(other.RangeFalloffPerMeter.Value, 0.5f, 1.0f);
            if (other.RangeFalloffStartM.HasValue) RangeFalloffStartM = Math.Max(0f, other.RangeFalloffStartM.Value);
            if (other.RangeFalloffMinScale.HasValue) RangeFalloffMinScale = Math.Clamp(other.RangeFalloffMinScale.Value, 0.05f, 1.0f);
            if (other.HeadshotMultiplier.HasValue) HeadshotMultiplier = Math.Max(0.1f, other.HeadshotMultiplier.Value);
            if (other.ChestMultiplier.HasValue) ChestMultiplier = Math.Max(0.1f, other.ChestMultiplier.Value);
            if (other.StomachMultiplier.HasValue) StomachMultiplier = Math.Max(0.1f, other.StomachMultiplier.Value);
            if (other.ArmMultiplier.HasValue) ArmMultiplier = Math.Max(0.1f, other.ArmMultiplier.Value);
            if (other.LegMultiplier.HasValue) LegMultiplier = Math.Max(0.1f, other.LegMultiplier.Value);
            if (other.BackstabMultiplier.HasValue) BackstabMultiplier = Math.Max(1.0f, other.BackstabMultiplier.Value);
        }
    }

    public sealed class WeaponBalancePatternRule : WeaponBalancePatch
    {
        [JsonPropertyName("pattern")] public string Pattern { get; set; } = "";
        [JsonPropertyName("match")] public string Match { get; set; } = "contains"; // prefix | contains | regex
        [JsonPropertyName("weapon_types")] public List<int>? WeaponTypes { get; set; }
        [JsonPropertyName("attack_type_contains")] public string? AttackTypeContains { get; set; }

        private Regex? _compiledRegex;
        private bool _regexCompiled;

        public bool Matches(WeaponDef weapon)
        {
            if (WeaponTypes is { Count: > 0 } && !WeaponTypes.Contains(weapon.WeaponType))
                return false;

            if (!string.IsNullOrWhiteSpace(AttackTypeContains)
                && !weapon.AttackType.Contains(AttackTypeContains, StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.IsNullOrWhiteSpace(Pattern))
                return !string.IsNullOrWhiteSpace(AttackTypeContains) || WeaponTypes is { Count: > 0 };

            string mode = string.IsNullOrWhiteSpace(Match) ? "contains" : Match.Trim().ToLowerInvariant();
            return mode switch
            {
                "prefix" => weapon.Name.StartsWith(Pattern, StringComparison.OrdinalIgnoreCase),
                "exact" => weapon.Name.Equals(Pattern, StringComparison.OrdinalIgnoreCase),
                "regex" => MatchRegex(weapon.Name),
                _ => weapon.Name.Contains(Pattern, StringComparison.OrdinalIgnoreCase)
            };
        }

        private bool MatchRegex(string weaponName)
        {
            if (!_regexCompiled)
            {
                _regexCompiled = true;
                try
                {
                    _compiledRegex = new Regex(Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
                }
                catch
                {
                    _compiledRegex = null;
                }
            }
            return _compiledRegex?.IsMatch(weaponName) == true;
        }
    }

    public sealed class WeaponBalanceDocument
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
        [JsonPropertyName("combat_defaults")] public CombatDefaultsPatch? CombatDefaults { get; set; }
        [JsonPropertyName("by_weapon_type")] public Dictionary<string, WeaponBalancePatch>? ByWeaponType { get; set; }
        [JsonPropertyName("by_pattern")] public List<WeaponBalancePatternRule>? ByPattern { get; set; }
        [JsonPropertyName("by_weapon")] public Dictionary<string, WeaponBalancePatch>? ByWeapon { get; set; }
    }

    public sealed class WeaponBalanceTable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public ResolvedCombatDefaults CombatDefaults { get; } = new();
        public List<string> LoadedFiles { get; } = new();
        public int WeaponTypeRuleCount => _byWeaponType.Count;
        public int PatternRuleCount => _patterns.Count;
        public int ExactWeaponRuleCount => _byWeapon.Count;

        private readonly Dictionary<int, WeaponBalancePatch> _byWeaponType = new();
        private readonly List<WeaponBalancePatternRule> _patterns = new();
        private readonly Dictionary<string, WeaponBalancePatch> _byWeapon = new(StringComparer.OrdinalIgnoreCase);

        public static WeaponBalanceTable Load(string dataDir, string? extraOverridePath = null)
        {
            var table = new WeaponBalanceTable();

            string primaryPath = ResolveDataFile(dataDir, "weapon_balance.json");
            if (!string.IsNullOrEmpty(primaryPath))
                table.LoadOverlayFile(primaryPath);

            // Local experimentation overlay (gitignored via *.local.json)
            string localPath = ResolveDataFile(dataDir, "weapon_balance.local.json");
            if (!string.IsNullOrEmpty(localPath))
                table.LoadOverlayFile(localPath);

            string? envPath = !string.IsNullOrWhiteSpace(extraOverridePath)
                ? extraOverridePath
                : Environment.GetEnvironmentVariable("SSJJ_WEAPON_BALANCE");
            if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath))
                table.LoadOverlayFile(envPath);

            return table;
        }

        private static string ResolveDataFile(string dataDir, string fileName)
        {
            string p1 = Path.Combine(dataDir, fileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(AppContext.BaseDirectory, "Data", fileName);
            if (File.Exists(p2)) return p2;
            return "";
        }

        public void LoadOverlayFile(string path)
        {
            try
            {
                string text = File.ReadAllText(path);
                var doc = JsonSerializer.Deserialize<WeaponBalanceDocument>(text, JsonOptions);
                if (doc == null) return;

                CombatDefaults.ApplyPatch(doc.CombatDefaults);

                if (doc.ByWeaponType != null)
                {
                    foreach (var kv in doc.ByWeaponType)
                    {
                        if (!int.TryParse(kv.Key.Trim(), out int wt)) continue;
                        if (!_byWeaponType.TryGetValue(wt, out var existing))
                        {
                            existing = new WeaponBalancePatch();
                            _byWeaponType[wt] = existing;
                        }
                        existing.MergeFrom(kv.Value);
                    }
                }

                if (doc.ByPattern != null)
                {
                    foreach (var rule in doc.ByPattern)
                    {
                        if (rule != null && rule.HasAnyValue)
                            _patterns.Add(rule);
                    }
                }

                if (doc.ByWeapon != null)
                {
                    foreach (var kv in doc.ByWeapon)
                    {
                        string key = kv.Key.Trim();
                        if (string.IsNullOrEmpty(key) || kv.Value == null) continue;
                        if (!_byWeapon.TryGetValue(key, out var existing))
                        {
                            existing = new WeaponBalancePatch();
                            _byWeapon[key] = existing;
                        }
                        existing.MergeFrom(kv.Value);
                    }
                }

                LoadedFiles.Add(path);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SSJJ-Server][BALANCE] Failed to load {path}: {ex.Message}");
            }
        }

        public WeaponBalancePatch? ResolveFor(WeaponDef weapon)
        {
            var merged = new WeaponBalancePatch();
            bool matched = false;

            if (_byWeaponType.TryGetValue(weapon.WeaponType, out var typePatch))
            {
                merged.MergeFrom(typePatch);
                matched = true;
            }

            foreach (var rule in _patterns)
            {
                if (rule.Matches(weapon))
                {
                    merged.MergeFrom(rule);
                    matched = true;
                }
            }

            if (_byWeapon.TryGetValue(weapon.Name, out var exactPatch))
            {
                merged.MergeFrom(exactPatch);
                matched = true;
            }

            return matched && merged.HasAnyValue ? merged : null;
        }
    }
}

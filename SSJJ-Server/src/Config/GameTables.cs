using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;
using SSJJ.Server.QuakeServer;

namespace SSJJ.Server.Config
{
    public sealed class WeaponDef
    {
        public string Name { get; init; } = "";
        public int WeaponType { get; init; } // 0=pistol, 1=rifle, 2=melee, 3=throwable, 5=sniper, 6=shotgun, 10=mg
        public bool IsMelee { get; init; }
        public string InfoType { get; init; } = "";
        public bool IsThrowable => WeaponType == 3 || Name.Contains("grenade", StringComparison.OrdinalIgnoreCase) || Name.Contains("bomb", StringComparison.OrdinalIgnoreCase) || Name.Equals("c4", StringComparison.OrdinalIgnoreCase);
        public string AttackType { get; init; } = "Default";
        public string ReloadType { get; init; } = "";
        public string RaiseType { get; init; } = "Default";
        public bool IsCz75 => ReloadType.Equals("Cz75", StringComparison.OrdinalIgnoreCase);
        public bool IsSpecialRaise => RaiseType.Equals("Special", StringComparison.OrdinalIgnoreCase);
        public bool IsBowReload => ReloadType.Equals("Bow", StringComparison.OrdinalIgnoreCase);
        public bool IsSlingShot => AttackType.Equals("SlingShot", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("RiderSlingShot", StringComparison.OrdinalIgnoreCase);
        public bool IsChargeBow => AttackType.Equals("Bow", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("BowGod", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("BlockShortBow", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("FeatherBow", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("BowBurn", StringComparison.OrdinalIgnoreCase);
        public bool IsChargeWeapon => IsSlingShot || IsChargeBow;
        public bool HasShellByShellAnims { get; init; }
        public bool IsShellByShellReload =>
            ReloadType.Equals("ShotGun", StringComparison.OrdinalIgnoreCase)
            || ReloadType.Equals("Spas12", StringComparison.OrdinalIgnoreCase)
            || ReloadType.Equals("OneByOne", StringComparison.OrdinalIgnoreCase)
            || HasShellByShellAnims
            || (string.IsNullOrEmpty(ReloadType) && WeaponType == 6);
        public string SpecialAttackType { get; init; } = "";
        public bool HasDoubleAttack { get; init; }
        public bool HasMeleeSecondary => IsMelee
            || AttackType.StartsWith("RifleMelee", StringComparison.Ordinal)
            || AttackType.StartsWith("PistolMelee", StringComparison.Ordinal)
            || AttackType is "M4a1LegendBase" or "M4a1LegendBase2" or "ShotGunMelee" or "FakeDoubleMelee"
            || InfoType.Contains("Melee", StringComparison.OrdinalIgnoreCase);
        public int ScopeAttackIntervalMs { get; init; }
        public int ScopeCooldownMs { get; init; }
        public bool IsSingleScope => WeaponType != 5 && (InfoType.Equals("RifleScope", StringComparison.OrdinalIgnoreCase)
            || AttackType.StartsWith("RifleScope", StringComparison.OrdinalIgnoreCase)
            || AttackType.StartsWith("PistolScope", StringComparison.OrdinalIgnoreCase)
            || ScopeCooldownMs > 0);
        public bool IsDualScope => WeaponType == 5 && !AttackType.Contains("Bow", StringComparison.OrdinalIgnoreCase);
        public bool IsBurstFire => AttackType.Equals("BurstPistol", StringComparison.OrdinalIgnoreCase)
            || AttackType.Equals("BurstRifle", StringComparison.OrdinalIgnoreCase);
        public bool IsColt1873 => AttackType.Equals("PistolColt1873", StringComparison.OrdinalIgnoreCase);
        internal bool UsesPistolTrigger => AttackType is "Pistol" or "PistolMelee" or "PistolMelee2" or "DoublePistol" or "BurstPistol";
        public string AnimationWeaponName { get; init; } = "";
        public int AttackIntervalMs { get; init; } = 120;
        public int MaxClip { get; init; } = 30;
        public int MaxCarryClip { get; init; } = 120;
        public string MaxSpeedType { get; init; } = "Default";
        public int MaxSpeed { get; set; } = 609;
        public int MaxSpeedZoom { get; set; } = 0;
        public int? ScopedMaxSpeed => MaxSpeedZoom > 0 ? MaxSpeedZoom : null;
        public int GetMoveSpeed(int fov) => fov != 90 && MaxSpeedZoom > 0 ? MaxSpeedZoom : MaxSpeed;
        public int FireBullets { get; init; } = 1;
        public int ClipPerShot { get; init; } = 1;
        public float ShotDistance { get; init; } = 20000f;
        public float MeleeShotDistance { get; init; } = 140f;
        public float DefaultAccuracy { get; init; } = 0.2f;
        internal WeaponBallistics? Ballistics { get; set; }
        public int SlashSlashMs { get; init; } = 400;
        public int SlashStabMs { get; init; } = 500;
        public int StabStabMs { get; init; } = 850;
        public int StabSlashMs { get; init; } = 850;
        public int DelaySlashMs { get; init; } = 180;
        public int DelaySlash2Ms { get; init; } = 0;
        public int DelayStabMs { get; init; } = 250;
        public string ThirdAnimationType { get; init; } = "";
        public bool IsGold { get; init; }

        public bool IsHeavyPistol => WeaponType == 0 && (
            Name.Contains("deagle", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("colt1873", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("anaconda", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("python", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("revolver", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("raging", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("magnum", StringComparison.OrdinalIgnoreCase));

        public bool IsHeavyMelee => IsMelee && (
            Name.Contains("axe", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("katana", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("sword", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("hammer", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("scythe", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("shovel", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("nbr_knife", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("kukri", StringComparison.OrdinalIgnoreCase)
            || Name.Contains("jms", StringComparison.OrdinalIgnoreCase));

        private static readonly ResolvedCombatDefaults DefaultCombatDefaults = new();
        internal WeaponBalancePatch? BalanceOverride { get; set; }
        internal ResolvedCombatDefaults CombatDefaults { get; set; } = DefaultCombatDefaults;

        public float BaseDamage => BalanceOverride?.BaseDamage ?? DefaultBaseDamage;
        public float MeleeHeavyDamage => BalanceOverride?.MeleeHeavyDamage ?? DefaultMeleeHeavyDamage;
        public float ArmorPenetration => BalanceOverride?.ArmorPenetration ?? DefaultArmorPenetration;
        public float WallPenetrationPower => BalanceOverride?.WallPenetration ?? DefaultWallPenetrationPower;
        public float MaxWallThicknessCm => BalanceOverride?.MaxWallThicknessCm ?? DefaultMaxWallThicknessCm;
        public float RangeFalloffPerMeter => BalanceOverride?.RangeFalloffPerMeter ?? DefaultRangeFalloffPerMeter;
        public float RangeFalloffStartM => BalanceOverride?.RangeFalloffStartM ?? CombatDefaults.RangeFalloffStartM;
        public float RangeFalloffMinScale => BalanceOverride?.RangeFalloffMinScale ?? CombatDefaults.RangeFalloffMinScale;
        public float MeleeBackstabMultiplier => BalanceOverride?.BackstabMultiplier ?? CombatDefaults.MeleeBackstabMultiplier;

        public float GetGunPartMultiplier(int hitPart) => hitPart switch
        {
            1 => BalanceOverride?.HeadshotMultiplier ?? CombatDefaults.GunHeadMultiplier,
            2 => BalanceOverride?.ChestMultiplier ?? CombatDefaults.GunChestMultiplier,
            3 => BalanceOverride?.StomachMultiplier ?? CombatDefaults.GunStomachMultiplier,
            4 or 5 => BalanceOverride?.ArmMultiplier ?? CombatDefaults.GunArmMultiplier,
            6 or 7 => BalanceOverride?.LegMultiplier ?? CombatDefaults.GunLegMultiplier,
            _ => 1.0f
        };

        public float GetMeleePartMultiplier(int hitPart) => hitPart switch
        {
            1 => BalanceOverride?.HeadshotMultiplier ?? CombatDefaults.MeleeHeadMultiplier,
            2 => BalanceOverride?.ChestMultiplier ?? CombatDefaults.MeleeChestMultiplier,
            3 => BalanceOverride?.StomachMultiplier ?? CombatDefaults.MeleeStomachMultiplier,
            4 or 5 => BalanceOverride?.ArmMultiplier ?? CombatDefaults.MeleeArmMultiplier,
            6 or 7 => BalanceOverride?.LegMultiplier ?? CombatDefaults.MeleeLegMultiplier,
            _ => 1.0f
        };

        public float DefaultBaseDamage => WeaponType switch
        {
            0 => IsHeavyPistol ? 51.5f
               : (IsBurstFire || Name.Contains("glock", StringComparison.OrdinalIgnoreCase) || Name.Contains("93r", StringComparison.OrdinalIgnoreCase) ? 25f : 29.5f),
            2 => IsHeavyMelee ? 72f : 48f,
            5 => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 180f : 114.25f,
            6 => 25f, // per pellet (multiplied by FireBullets, e.g. 6 for m3/m1887/jackhammer)
            10 => 31.5f,
            12 => 22.5f, // submachine guns (WT=12)
            _ => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 180f
               : Name.Contains("awm", StringComparison.OrdinalIgnoreCase) || Name.Contains("awp", StringComparison.OrdinalIgnoreCase) ? 114.25f
               : Name.Contains("ak", StringComparison.OrdinalIgnoreCase) || Name.Contains("an94", StringComparison.OrdinalIgnoreCase) ? 35f
               : 32.5f
        };

        public float DefaultMeleeHeavyDamage => IsMelee
            ? (IsHeavyMelee ? 135f : 85f)
            : 68f; // 步枪刺刀右键默认（荣耀系由 weapon_balance.json 覆盖为 134）

        public float DefaultArmorPenetration => WeaponType switch
        {
            2 => 1.00f, // 实测近战与刺刀无视护甲（护甲修正 0%）
            5 => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 1.00f : 0.95f,
            10 => 0.70f,
            12 => 0.62f,
            1 => AttackType.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ? 0.62f
               : (Name.Contains("ar15", StringComparison.OrdinalIgnoreCase) ? 0.75f : 0.80f),
            0 => IsHeavyPistol ? 0.725f : 0.75f,
            6 => 0.80f,
            _ => 0.75f
        };

        public float DefaultWallPenetrationPower => WeaponType switch
        {
            5 => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 0.88f : 0.71f,
            10 => 0.60f,
            12 => 0.70f,
            1 => AttackType.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ? 0.70f
               : (Name.Contains("m4", StringComparison.OrdinalIgnoreCase) ? 0.76f : 0.62f),
            0 => IsHeavyPistol ? 0.65f : 0.54f,
            6 => 0.42f,
            _ => 0.60f
        };

        public float DefaultMaxWallThicknessCm => WeaponType switch
        {
            5 => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 300f : 220f,
            10 => 200f,
            12 => 175f,
            1 => AttackType.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ? 175f
               : (Name.Contains("m4", StringComparison.OrdinalIgnoreCase) ? 220f : 200f),
            0 => IsHeavyPistol ? 180f : 150f,
            6 => 125f,
            _ => 0f
        };

        public float DefaultRangeFalloffPerMeter => WeaponType switch
        {
            5 => Name.Contains("barrett", StringComparison.OrdinalIgnoreCase) || Name.Contains("m107", StringComparison.OrdinalIgnoreCase) ? 0.9995f : 0.9988f,
            10 => 0.992f,
            12 => 0.987f,
            1 => AttackType.Contains("Submachine", StringComparison.OrdinalIgnoreCase) ? 0.987f
               : (Name.Contains("ar15", StringComparison.OrdinalIgnoreCase) ? 0.992f : 0.9965f),
            0 => IsHeavyPistol ? 0.988f : 0.990f,
            6 => 0.968f,
            _ => 0.995f
        };
    }

    public sealed class WeaponSkillDef
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string SpecialType { get; init; } = "";
        public string Mode { get; init; } = "";
        public string SkillType { get; init; } = "";
        public float Total { get; init; } = 1f;
        public int MaxLevel { get; init; } = 1;
        public int SpecialTimeMs { get; init; } = 6000;
        public string CanUse { get; init; } = "";
        public float CanUseValue { get; init; } = 1f;
        public string CdType { get; init; } = "Normal";
        public string ProgressType { get; init; } = "";
        public string EffectType { get; init; } = "";
    }

    public sealed class WeaponSkinDef
    {
        public string Name { get; init; } = "";
        public string WeaponsRaw { get; init; } = "";
        public bool HasEffect { get; init; }
        public bool HasKnifeEffect { get; init; }
    }

    public sealed class GameTables
    {
        private readonly Dictionary<string, WeaponDef> _weapons = new Dictionary<string, WeaponDef>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<WeaponSkillDef>> _skills = new Dictionary<string, List<WeaponSkillDef>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, WeaponSkinDef> _skins = new Dictionary<string, WeaponSkinDef>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, Dictionary<string, int>> _viewAnimations = new();
        private Dictionary<string, Dictionary<string, Dictionary<string, int>>> _torsoAnimations = new();
        private Dictionary<string, string> _careerAnimationModels = new();
        private Dictionary<string, List<string>> _botTeamCareers = new();

        public int WeaponCount => _weapons.Count;
        public int SkillCount => _skills.Values.Sum(rows => rows.Count);
        public int SkinCount => _skins.Count;
        internal static BattleModeCapability? FindMode(int raceType, int subRaceType = 0) =>
            BattleCapabilities.Current.FindMode(raceType, subRaceType);
        public WeaponBalanceTable BalanceTable { get; private set; } = new();

        public void Load(string projectRoot)
        {
            string dataDir = Path.Combine(projectRoot, "SSJJ-Server", "Data");
            _viewAnimations = LoadAnimationDurations<Dictionary<string, Dictionary<string, int>>>(dataDir, "weapon_anim_durations.json");
            _torsoAnimations = LoadAnimationDurations<Dictionary<string, Dictionary<string, Dictionary<string, int>>>>(dataDir, "torso_anim_durations.json");
            _careerAnimationModels = LoadAnimationDurations<Dictionary<string, string>>(dataDir, "career_anim_models.json");
            _botTeamCareers = LoadAnimationDurations<Dictionary<string, List<string>>>(dataDir, "bot_team_careers.json");
            string tablesDir = Path.Combine(projectRoot, "Game source", "06_singleplayer", "tables_json");
            if (!Directory.Exists(tablesDir))
            {
                Console.WriteLine($"[SSJJ-Server][TABLES] tables_json dir missing: {tablesDir}");
                return;
            }
            LoadWeapons(Path.Combine(tablesDir, "Weapon.json"));
            LoadPredicableConfig(Path.Combine(tablesDir, "predicableConfig.xml"));
            LoadSkills(Path.Combine(tablesDir, "WeaponSkill.json"));
            LoadSkins(Path.Combine(tablesDir, "WeaponSkinInfo.json"));
            ApplyWeaponBalanceOverrides(dataDir);
            Console.WriteLine($"[SSJJ-Server][TABLES] Loaded {_weapons.Count} weapons, {_skills.Count} skills, {_skins.Count} skins from {tablesDir}");
        }

        public void ApplyWeaponBalanceOverrides(string dataDir, string? extraOverridePath = null)
        {
            BalanceTable = WeaponBalanceTable.Load(dataDir, extraOverridePath);
            int appliedCount = 0;
            foreach (var weapon in _weapons.Values)
            {
                weapon.CombatDefaults = BalanceTable.CombatDefaults;
                weapon.BalanceOverride = BalanceTable.ResolveFor(weapon);
                if (weapon.BalanceOverride != null) appliedCount++;
            }

            if (BalanceTable.LoadedFiles.Count > 0)
            {
                string sources = string.Join(" + ", BalanceTable.LoadedFiles.ConvertAll(Path.GetFileName));
                Console.WriteLine(
                    $"[SSJJ-Server][BALANCE] Loaded {sources} (types={BalanceTable.WeaponTypeRuleCount}, patterns={BalanceTable.PatternRuleCount}, weapons={BalanceTable.ExactWeaponRuleCount}; applied={appliedCount}/{_weapons.Count})");
            }
        }

        private static T LoadAnimationDurations<T>(string dataDir, string filename) where T : class, new()
        {
            string path = Path.Combine(dataDir, filename);
            if (!File.Exists(path)) path = Path.Combine(AppContext.BaseDirectory, "Data", filename);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }

        public int GetViewAnimationDuration(string weapon, string action) =>
            _viewAnimations.TryGetValue(weapon, out var actions) ? actions.GetValueOrDefault(action) : 0;

        public int GetTorsoAnimationDuration(string career, WeaponDef weapon, string action)
        {
            if (!_careerAnimationModels.TryGetValue(career, out string? model) || !_torsoAnimations.TryGetValue(model, out var weapons)) return 0;
            if (weapons.TryGetValue("", out var common) && common.TryGetValue(action, out int duration)) return duration;
            string name = string.IsNullOrEmpty(weapon.AnimationWeaponName) ? weapon.Name : weapon.AnimationWeaponName;
            if (name == "pvegatling") name = "botweapon";
            return weapons.TryGetValue(name, out var actions) ? actions.GetValueOrDefault(action) : 0;
        }

        private void LoadWeapons(string path)
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
            foreach (var row in rows.EnumerateArray())
            {
                string name = Str(row, "Name");
                if (string.IsNullOrEmpty(name)) continue;
                int wt = Int(row, "WeaponType", 1);
                string attackType = Str(row, "AttackType", "Default");
                bool isMelee = (wt == 2 || Bool(row, "IsMelee"))
                    && !attackType.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
                    && !attackType.Contains("Rpg", StringComparison.OrdinalIgnoreCase);
                string reloadType = Str(row, "ReloadType", "Default");
                bool hasShellByShellAnims = wt == 6
                    && GetViewAnimationDuration(name, "TORSO_RELOAD") <= 0
                    && GetViewAnimationDuration(name, "TORSO_START_RELOAD") > 0;
                string maxSpeedType = Str(row, "MaxSpeedType", "Default");
                string maxSpeedParam = Str(row, "MaxSpeedParam", "");
                (int maxSpeed, int maxSpeedZoom) = ParseWeaponMaxSpeed(wt, maxSpeedType, maxSpeedParam);
                (float shotDist, float meleeShotDist) = ParseShotDistances(Str(row, "ShotDistParam", ""), isMelee);
                var scopeParams = ParseIntList(Str(row, "RifleScopeParams"));
                int maxClip = Math.Max(0, Int(row, "MaxClip", isMelee ? 0 : 30));
                int maxCarryClip = Math.Max(0, Int(row, "MaxCarryClip", isMelee ? 0 : 120));
                if (!isMelee && wt != 3 && wt != 4 && maxClip == 0)
                {
                    maxClip = (attackType.Contains("Rpg", StringComparison.OrdinalIgnoreCase)
                        || attackType.Contains("Grenade", StringComparison.OrdinalIgnoreCase)
                        || attackType.Contains("Cannon", StringComparison.OrdinalIgnoreCase))
                        ? 1
                        : (wt == 0 ? 12 : 30);
                    if (maxCarryClip == 0)
                    {
                        maxCarryClip = maxClip * 4;
                    }
                }
                _weapons[name] = new WeaponDef
                {
                    Name = name,
                    WeaponType = wt,
                    IsMelee = isMelee,
                    InfoType = Str(row, "InfoType", ""),
                    AttackType = attackType,
                    ReloadType = reloadType,
                    RaiseType = Str(row, "RaiseType", "Default"),
                    HasShellByShellAnims = hasShellByShellAnims,
                    SpecialAttackType = Str(row, "SpecialAttackType", ""),
                    HasDoubleAttack = Bool(row, "HasDoubleAttack"),
                    ScopeAttackIntervalMs = scopeParams.Count >= 1 ? scopeParams[0] : 0,
                    ScopeCooldownMs = scopeParams.Count >= 2 ? scopeParams[1] : 0,
                    AnimationWeaponName = Str(row, "AnimationWeaponName", ""),
                    AttackIntervalMs = Math.Max(40, Int(row, "AttackInterval", 120)),
                    MaxClip = maxClip,
                    MaxCarryClip = maxCarryClip,
                    MaxSpeedType = maxSpeedType,
                    MaxSpeed = maxSpeed,
                    MaxSpeedZoom = maxSpeedZoom,
                    FireBullets = Math.Max(1, Int(row, "FireBullets", 1)),
                    ClipPerShot = Math.Max(0, Int(row, "ClipPerShot", isMelee ? 0 : 1)),
                    ShotDistance = shotDist,
                    MeleeShotDistance = meleeShotDist,
                    DefaultAccuracy = Float(row, "DefaultAccuracy", 0.2f),
                    Ballistics = isMelee ? null : WeaponBallistics.FromTable(
                        attackType, Str(row, "AccuracyType"), Str(row, "AccuracyParam"),
                        Float(row, "AccuracyDivisor", -1f), Float(row, "AccuracyOffset", 0f), Float(row, "MaxInaccuracy", 0f),
                        Str(row, "SpreadType"), Str(row, "SpreadParam"), Float(row, "SpreadScaleY", 1f),
                        Str(row, "KickbackType"), Str(row, "KickbackParam")),
                    SlashSlashMs = Math.Max(150, Int(row, "SlashSlashTime", 400)),
                    SlashStabMs = Int(row, "SlashStabTime", 500),
                    StabStabMs = Math.Max(300, Int(row, "StabStabTime", 850)),
                    StabSlashMs = Int(row, "StabSlashTime", 850),
                    DelaySlashMs = Math.Max(0, Int(row, "DelayAttackSlashTime", 180)),
                    DelaySlash2Ms = Math.Max(0, Int(row, "DelayAttackSlashTime2", 0)),
                    DelayStabMs = Math.Max(0, Int(row, "DelayAttackStabTime", 250)),
                    ThirdAnimationType = Str(row, "ThirdAnimationType", ""),
                    IsGold = Bool(row, "IsGold")
                };
            }
        }

        private void LoadPredicableConfig(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                var doc = XDocument.Load(path);
                if (doc.Root == null) return;
                foreach (var el in doc.Root.Elements("weapon"))
                {
                    string key = el.Element("weaponKey")?.Value?.Trim() ?? "";
                    if (string.IsNullOrEmpty(key) || !_weapons.TryGetValue(key, out var def)) continue;
                    string msType = el.Element("maxSpeedType")?.Value?.Trim() ?? "";
                    string msArgs = el.Element("maxSpeedArgs")?.Value?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(msArgs))
                    {
                        var parts = ParseIntList(msArgs);
                        if (msType.Equals("Fixed", StringComparison.OrdinalIgnoreCase) && parts.Count >= 1)
                        {
                            def.MaxSpeed = parts[0];
                        }
                        else if (parts.Count >= 2)
                        {
                            def.MaxSpeedZoom = parts[0];
                            def.MaxSpeed = parts[1];
                        }
                        else if (parts.Count == 1)
                        {
                            def.MaxSpeed = parts[0];
                        }
                    }

                    string kbType = el.Element("kickBackType")?.Value?.Trim() ?? "";
                    string kbArgs = el.Element("kickBackArgs")?.Value?.Trim() ?? "";
                    if (!def.IsMelee && !string.IsNullOrEmpty(kbArgs))
                    {
                        string spType = el.Element("spreadType")?.Value?.Trim() ?? "";
                        string spArgs = el.Element("spreadArgs")?.Value?.Trim() ?? "";
                        string accType = el.Element("accuracyType")?.Value?.Trim() ?? "None";
                        string accArgs = el.Element("accuracyArgs")?.Value?.Trim() ?? "";
                        float divisor = float.TryParse(el.Element("accuracyDivisor")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float dv) ? dv : -1f;
                        float offset = float.TryParse(el.Element("accuracyOffset")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ov) ? ov : 0f;
                        float maxInacc = float.TryParse(el.Element("maxInaccuracy")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float mv) ? mv : 0f;
                        float scaleY = float.TryParse(el.Element("spreadScaleY")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float sy) ? sy : 1f;
                        var xmlBallistics = WeaponBallistics.FromTable(def.AttackType, accType, accArgs, divisor, offset, maxInacc, spType, spArgs, scaleY, kbType, kbArgs);
                        if (xmlBallistics != null) def.Ballistics = xmlBallistics;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[SSJJ-Server][TABLES] predicableConfig.xml warn: {ex.Message}");
            }
        }

        /// <summary>
        /// 1:1 对齐客户端 WeaponInfoCache + Assets.Sources.Info.Weapon.Logic.MaxSpeedLogic.* 的移速解析
        /// </summary>
        private static (int normalSpeed, int zoomSpeed) ParseWeaponMaxSpeed(int weaponType, string maxSpeedType, string maxSpeedParam)
        {
            // DefaultMaxSpeedLogic: 0=pistol(635), 2/3=melee/throwable(615), others(609)
            int defaultSpeed = weaponType == 0 ? 635 : (weaponType == 2 || weaponType == 3 ? 615 : 609);
            if (string.IsNullOrWhiteSpace(maxSpeedType) || maxSpeedType.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                return (defaultSpeed, 0);
            }

            var parts = ParseIntList(maxSpeedParam);
            if (parts.Count == 0)
            {
                return (defaultSpeed, 0);
            }

            return maxSpeedType switch
            {
                // 单参数: Speed = parts[0]
                "Rifle" or "DaggerBulletBurster" or "PhaseWalker" => (parts[0], 0),
                // 双参数: parts[0] = FovSpeed/SpecialSpeed, parts[1] = normal Speed
                "Sniper" or "Ready" or "Special" or "Qbz951st" when parts.Count >= 2 => (parts[1], parts[0]),
                // 三/四参数: GhostTwins(fov,normal,special), G36cTactic(fov,normal,specFov,specNormal)
                "GhostTwins" or "G36cTactic" when parts.Count >= 2 => (parts[1], parts[0]),
                // TwinsInfinite(special, specialTwo, normal)
                "TwinsInfinite" when parts.Count >= 3 => (parts[2], parts[0]),
                _ => parts.Count >= 2 ? (parts[1], parts[0]) : (parts[0], 0)
            };
        }

        private static List<int> ParseIntList(string raw)
        {
            var list = new List<int>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var tok in raw.Split(','))
            {
                if (int.TryParse(tok.Trim(), out int v) && v > 0)
                {
                    list.Add(v);
                }
            }
            return list;
        }

        private void LoadSkills(string path)
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
            _skills.Clear();
            foreach (var row in rows.EnumerateArray())
            {
                string name = Str(row, "Name");
                if (string.IsNullOrEmpty(name) || string.Equals(name, "string", StringComparison.OrdinalIgnoreCase)) continue;
                if (!_skills.TryGetValue(name, out var variants))
                    _skills.Add(name, variants = new List<WeaponSkillDef>());
                variants.Add(new WeaponSkillDef
                {
                    Id = Int(row, "Id", 0),
                    Name = name,
                    SpecialType = Str(row, "SpecialType", ""),
                    Mode = Str(row, "Mode", ""),
                    SkillType = Str(row, "Type", ""),
                    Total = Float(row, "Total", 1f),
                    MaxLevel = Math.Max(1, Int(row, "MaxLevel", 1)),
                    SpecialTimeMs = Math.Max(500, Int(row, "SpecialTime", 6000)),
                    CanUse = Str(row, "CanUse", ""),
                    CanUseValue = Float(row, "CanUseValue", 1f),
                    CdType = Str(row, "Cd", "Normal"),
                    ProgressType = Str(row, "Progress", ""),
                    EffectType = Str(row, "Effect", "")
                });
            }
        }

        private void LoadSkins(string path)
        {
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) return;
            foreach (var row in rows.EnumerateArray())
            {
                string name = Str(row, "Name");
                if (string.IsNullOrEmpty(name) || name == "string" || _skins.ContainsKey(name)) continue;
                _skins[name] = new WeaponSkinDef
                {
                    Name = name,
                    WeaponsRaw = Str(row, "Weapon", ""),
                    HasEffect = Bool(row, "HasEffect"),
                    HasKnifeEffect = Bool(row, "HasKnifeEffect")
                };
            }
        }

        public WeaponSkinDef? GetSkin(string? name) =>
            !string.IsNullOrEmpty(name) && _skins.TryGetValue(name, out var s) ? s : null;

        internal bool HasWeaponDefinition(string? name) =>
            !string.IsNullOrEmpty(name) && _weapons.ContainsKey(name);

        public IReadOnlyList<string> GetBotTeamCareerRoster(int team)
        {
            string key = team == 2 ? "2" : "1";
            if (_botTeamCareers.TryGetValue(key, out var list) && list != null)
            {
                return list;
            }
            return Array.Empty<string>();
        }

        public bool IsFemaleCareer(string? career)
        {
            if (string.IsNullOrWhiteSpace(career)) return false;
            return _careerAnimationModels.TryGetValue(career.Trim(), out string? model)
                && string.Equals(model, "woman", StringComparison.OrdinalIgnoreCase);
        }

        public WeaponDef GetWeapon(string? name)
        {
            if (!string.IsNullOrEmpty(name) && _weapons.TryGetValue(name, out var def)) return def;
            return new WeaponDef { Name = name ?? "m4a1" };
        }

        public string ResolveWeaponName(string? name, int team = 1)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string trimmed = name.Trim();
            if (_weapons.ContainsKey(trimmed)) return trimmed;
            string primary = team == 2 ? "_ct" : "_t";
            string fallback = team == 2 ? "_t" : "_ct";
            if (_weapons.TryGetValue(trimmed + primary, out var def1)) return def1.Name;
            if (_weapons.TryGetValue(trimmed + fallback, out var def2)) return def2.Name;
            return trimmed;
        }

        public IEnumerable<string> ResolvePreloadWeaponNames(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) yield break;
            string trimmed = name.Trim();
            if (_weapons.ContainsKey(trimmed))
            {
                yield return trimmed;
                yield break;
            }
            bool matched = false;
            if (_weapons.TryGetValue(trimmed + "_t", out var defT)) { matched = true; yield return defT.Name; }
            if (_weapons.TryGetValue(trimmed + "_ct", out var defCt)) { matched = true; yield return defCt.Name; }
            if (!matched) yield return trimmed;
        }

        public bool TryGetSkill(string? name, out WeaponSkillDef? skill)
        {
            skill = !string.IsNullOrEmpty(name) && _skills.TryGetValue(name, out var rows) ? rows[0] : null;
            return skill != null;
        }

        public bool TryGetSkill(string? name, int raceType, out WeaponSkillDef? skill)
        {
            skill = null;
            if (string.IsNullOrEmpty(name) || !_skills.TryGetValue(name, out var rows)) return false;
            skill = rows.Find(row => SkillModeMatches(row.Mode, raceType));
            return skill != null;
        }

        // Visibility predicates for the modes selectable in this server. Preserve table order
        // because multiple rows can match the same room (e.g. IsGeneralPve and IsPveMode).
        private static bool SkillModeMatches(string mode, int raceType)
        {
            bool adventure = raceType is >= 10001 and <= 10003;
            bool challenge = raceType == 1001;
            bool pve = adventure || challenge;
            bool bio = ServerConfig.IsBiohazard(raceType);
            bool bighead = raceType == 2019;
            bool mech = raceType == 29;
            return mode switch
            {
                "IsGeneralPve" or "IsRpgPve" => adventure,
                "IsOldPve" or "IsTd" => challenge,
                "IsPveMode" => pve,
                "IsPvpMode" => !pve,
                "IsGroup" => raceType is 3 or 12 or 2003,
                "IsBighead" => bighead,
                "IsBioMode" => bio,
                "IsMechMode" => mech,
                "EndlessMachinegun" or "VoidLink" or "SniperGuard" => pve || bio || bighead,
                "M4A1Hero" or "Qbz95Hero" or "Rage" => pve || bio || mech,
                "Mp5Wr" => pve || bio || mech || raceType == 34,
                "SanDanHero" => pve || bio,
                "Kriss" => !adventure && raceType is not (25 or 62),
                "Kriss1" => raceType is not (25 or 62),
                "" or "None" or "AllMode" or "Deformation" or "SpecialMode"
                    or "ArcElectricShotgun" or "AwmStrike" or "BreakShotgunPistol" or "DataCube"
                    or "LightEdgeGrenade" or "MirageDouBladeHero" or "MirageDouBlade" or "Pickaxe"
                    or "SwordHeavenJudge" or "ThunderScepter" => true,
                _ => false
            };
        }

        private static string Str(JsonElement row, string key, string fb = "") =>
            row.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? fb) : fb;

        private static int Int(JsonElement row, string key, int fb)
        {
            string s = Str(row, key);
            return int.TryParse(s, out int v) ? v : fb;
        }

        private static float Float(JsonElement row, string key, float fb)
        {
            string s = Str(row, key);
            return float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : fb;
        }

        private static bool Bool(JsonElement row, string key) =>
            Str(row, key).Equals("true", StringComparison.OrdinalIgnoreCase);

        private static (float ShotDist, float MeleeDist) ParseShotDistances(string raw, bool isMelee)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return isMelee ? (140f, 140f) : (20000f, 140f);

            var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length >= 2
                && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d0)
                && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float d1))
            {
                // RifleMelee 双值格式如 "122,20000"：第一段为近战/刺刀距离，第二段为枪械射程
                return (Math.Max(120f, d1), Math.Clamp(d0, 80f, 260f));
            }
            if (parts.Length >= 1
                && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float single))
            {
                if (isMelee)
                {
                    float melee = Math.Clamp(single, 80f, 260f);
                    return (melee, melee);
                }
                return (Math.Max(120f, single), 140f);
            }
            return isMelee ? (140f, 140f) : (20000f, 140f);
        }
    }
}

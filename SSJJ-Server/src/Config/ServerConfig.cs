using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NetData;
using SSJJ.Data;

namespace SSJJ.Server.Config
{
    public sealed class ExplodeMatchConfig
    {
        [JsonPropertyName("round_ms")] public int RoundMs { get; set; } = 120_000;
        [JsonPropertyName("fuse_ms")] public int FuseMs { get; set; } = 44_000;
        [JsonPropertyName("plant_ms")] public int PlantMs { get; set; } = 5000;
        [JsonPropertyName("defuse_ms")] public int DefuseMs { get; set; } = 5000;
        [JsonPropertyName("round_reset_ms")] public int RoundResetMs { get; set; } = 3000;
        [JsonPropertyName("win_score")] public int WinScore { get; set; } = 13;
    }

    public sealed class BagSlotConfig
    {
        [JsonPropertyName("primary")] public string Primary { get; set; } = "m4a1";
        [JsonPropertyName("secondary")] public string Secondary { get; set; } = "deagle";
        [JsonPropertyName("melee")] public string Melee { get; set; } = "dagger";
        [JsonPropertyName("throwable")] public string Throwable { get; set; } = "grenade";
        [JsonPropertyName("throwable2")] public string Throwable2 { get; set; } = "";
        [JsonPropertyName("throwable3")] public string Throwable3 { get; set; } = "";
        [JsonPropertyName("primary_id")] public int PrimaryId { get; set; }
        [JsonPropertyName("secondary_id")] public int SecondaryId { get; set; }
        [JsonPropertyName("melee_id")] public int MeleeId { get; set; }
        [JsonPropertyName("throwable_id")] public int ThrowableId { get; set; }
        [JsonPropertyName("throwable2_id")] public int Throwable2Id { get; set; }
        [JsonPropertyName("throwable3_id")] public int Throwable3Id { get; set; }
        [JsonPropertyName("primary_skin")] public string PrimarySkin { get; set; } = "";
        [JsonPropertyName("secondary_skin")] public string SecondarySkin { get; set; } = "";
        [JsonPropertyName("melee_skin")] public string MeleeSkin { get; set; } = "";
        [JsonPropertyName("throwable_skin")] public string ThrowableSkin { get; set; } = "";
        [JsonPropertyName("throwable2_skin")] public string Throwable2Skin { get; set; } = "";
        [JsonPropertyName("throwable3_skin")] public string Throwable3Skin { get; set; } = "";

        public string GetSlotWeapon(int slot) => slot switch
        {
            1 => Primary ?? "",
            2 => Secondary ?? "",
            3 => Melee ?? "",
            4 => Throwable ?? "",
            6 => Throwable2 ?? "",
            7 => Throwable3 ?? "",
            _ => Primary ?? ""
        };

        public string GetSlotSkin(int slot) => slot switch
        {
            1 => PrimarySkin ?? "",
            2 => SecondarySkin ?? "",
            3 => MeleeSkin ?? "",
            4 => ThrowableSkin ?? "",
            6 => Throwable2Skin ?? "",
            7 => Throwable3Skin ?? "",
            _ => ""
        };

        public int GetSlotId(int slot) => slot switch
        {
            1 => PrimaryId,
            2 => SecondaryId,
            3 => MeleeId,
            4 => ThrowableId,
            6 => Throwable2Id,
            7 => Throwable3Id,
            _ => 0
        };
    }

    public sealed class BiohazardSettings
    {
        [JsonPropertyName("round_ms")] public int RoundMs { get; set; }
        [JsonPropertyName("respawn_ms")] public int RespawnMs { get; set; }
        [JsonPropertyName("intermission_ms")] public int IntermissionMs { get; set; }
        [JsonPropertyName("mother_hp")] public int MotherHp { get; set; }
        [JsonPropertyName("infected_hp")] public int InfectedHp { get; set; }
        [JsonPropertyName("damage_per_point")] public int DamagePerPoint { get; set; }

        public bool IsValid => RoundMs > GameModes.BiohazardRound.IncubationMs
            && RespawnMs > 0 && IntermissionMs > 0 && MotherHp >= InfectedHp && InfectedHp > 100 && DamagePerPoint >= 0;
    }

    public sealed class LobbyPlayerConfig
    {
        [JsonPropertyName("is_observer")] public bool IsObserver { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("team")] public int Team { get; set; }
        [JsonPropertyName("active_bag")] public int ActiveBag { get; set; }
        [JsonPropertyName("adventure_active_bag")] public int AdventureActiveBag { get; set; }
        [JsonPropertyName("career")] public string Career { get; set; } = "";
        [JsonPropertyName("career_skin")] public string CareerSkin { get; set; } = "";
        [JsonPropertyName("hand")] public string Hand { get; set; } = "";
        [JsonPropertyName("bags")] public List<BagSlotConfig>? Bags { get; set; }
        [JsonPropertyName("adventure_bags")] public List<BagSlotConfig>? AdventureBags { get; set; }
        [JsonPropertyName("effect_is_open")] public bool? EffectIsOpen { get; set; }
        [JsonPropertyName("pvp_effect_type")] public int? PvpEffectType { get; set; }
        [JsonPropertyName("pvp_effect_color")] public int? PvpEffectColor { get; set; }
        [JsonPropertyName("pve_effect_type")] public int? PveEffectType { get; set; }
        [JsonPropertyName("pve_effect_color")] public int? PveEffectColor { get; set; }
    }

    public sealed class ServerConfig
    {
        [JsonPropertyName("map")] public string Map { get; set; } = "map12";
        [JsonPropertyName("mode")] public string Mode { get; set; } = "team_ai";
        [JsonPropertyName("race_type")] public int RaceType { get; set; } = 0;
        [JsonPropertyName("sub_race_type")] public int SubRaceType { get; set; }
        internal BattleModeCapability? ModeRules => SubRaceType > 0 || RaceType > 0
            ? GameTables.FindMode(EffectiveRaceType, SubRaceType)
            : BattleCapabilities.Current.FindMode(Mode);
        // The revive channel is 5000 ms in both directions. RoomData.ReLiveTime is a separate 3000 ms value.
        [JsonPropertyName("blade_revive_ms")] public int BladeReviveMs { get; set; } = 5000;
        [JsonPropertyName("blade_observer")] public bool BladeObserver { get; set; }
        internal bool IsKnifeSubMode => ModeRules is { MeleeWeapons.Length: > 0 };
        [JsonPropertyName("explode")] public ExplodeMatchConfig? Explode { get; set; }
        // map1 uses the 11-29 round protocol. Other scenes retain the existing preset.
        internal bool CapturedExplode => IsExplode(EffectiveRaceType) && MapId == 1;
        internal bool MeleeOnly => IsMeleeOnly(EffectiveRaceType) || IsKnifeSubMode;
        [JsonPropertyName("jump_practice")] public bool JumpPractice { get; set; }
        [JsonPropertyName("king_of_gun_kills_per_stage")] public int KingOfGunKillsPerStage { get; set; } = 5;
        [JsonPropertyName("challenge_damage_display_scale")] public float ChallengeDamageDisplayScale { get; set; } = 1f;
        [JsonPropertyName("difficulty_scale")] public float DifficultyScale { get; set; } = 1f;
        [JsonPropertyName("pve_damage_display_scale")] public float PveDamageDisplayScale { get; set; } = 250f;
        private int? _pveScavengerProgress;
        [JsonPropertyName("pve_scavenger_progress")] public int PveScavengerProgress
        {
            get => _pveScavengerProgress ?? (EffectiveRaceType == 10001 ? 209 : 0);
            set => _pveScavengerProgress = value;
        }
        [JsonPropertyName("pve_fast_test")] public bool PveFastTest { get; set; }
        [JsonPropertyName("career")] public string Career { get; set; } = "police";
        [JsonPropertyName("career_skin")] public string CareerSkin { get; set; } = "";
        [JsonPropertyName("hand")] public string Hand { get; set; } = "man";
        [JsonPropertyName("player_name")] public string PlayerName { get; set; } = "石井执行官";
        [JsonPropertyName("player_team")] public int PlayerTeam { get; set; } = 1;
        [JsonPropertyName("max_human_players")] public int MaxHumanPlayers { get; set; } = 1;
        [JsonPropertyName("lobby_players")] public Dictionary<long, LobbyPlayerConfig> LobbyPlayers { get; set; } = new();
        [JsonPropertyName("char_id")] public long CharId { get; set; } = 1000200072528;
        [JsonPropertyName("room_id")] public long RoomId { get; set; } = 1001;
        [JsonPropertyName("active_bag")] public int ActiveBag { get; set; } = 1; // 1-based (1..5)
        [JsonPropertyName("ally_bot_count")] public int AllyBots { get; set; } = 3;
        [JsonPropertyName("enemy_bot_count")] public int EnemyBots { get; set; } = 4;
        [JsonPropertyName("bot_count")] public int BotCount { get; set; } = -1;
        [JsonPropertyName("bot_mode")] public string BotMode { get; set; } = "combat";
        [JsonPropertyName("bot_difficulty")] public string BotDifficulty { get; set; } = "normal";
        [JsonIgnore] public string BotConfigSource { get; set; } = "default";
        [JsonIgnore] public string BotCountConfigSource { get; set; } = "default";
        [JsonIgnore] public StudioRosterConfig StudioRoster { get; set; } = new();
        [JsonIgnore] public StudioDebugConfig StudioDebug { get; set; } = new();
        [JsonIgnore] public StudioLearningConfig StudioLearning { get; set; } = new();
        [JsonIgnore] public bool UnlimitedBag { get => StudioDebug.UnlimitedBag; set => StudioDebug.UnlimitedBag = value; }
        [JsonIgnore] public float MatchOverCelebrationSec { get => StudioDebug.MatchOverCelebrationSec; set => StudioDebug.MatchOverCelebrationSec = value; }
        [JsonIgnore] public string? BotTelemetryPath { get; set; }
        // 命中特效配置（对应客户端 BootConfigData.EffectIsOpen / PvpEffectType / PvpEffectColor / PveEffectType / PveEffectColor）
        // 默认开启（现代 21_64 客户端已移除旧版 event_95/96 血雾，依赖 139..146 命中特效）
        [JsonPropertyName("effect_is_open")] public bool EffectIsOpen { get; set; } = true;
        [JsonPropertyName("pvp_effect_type")] public int PvpEffectType { get; set; } = 0;
        [JsonPropertyName("pvp_effect_color")] public int PvpEffectColor { get; set; } = 0;
        [JsonPropertyName("pve_effect_type")] public int PveEffectType { get; set; } = 0;
        [JsonPropertyName("pve_effect_color")] public int PveEffectColor { get; set; } = 0;
        [JsonPropertyName("bot_career")] public string BotCareer { get; set; } = "pandora_t";
        [JsonPropertyName("god_mode")] public bool GodMode { get; set; } = false;
        [JsonPropertyName("win_score")] public int WinScoreOverride { get; set; } = 0;
        [JsonPropertyName("biohazard")] public BiohazardSettings? Biohazard { get; set; }
        [JsonPropertyName("bags")] public List<BagSlotConfig> Bags { get; set; } = new List<BagSlotConfig>();
        [JsonPropertyName("adventure_bags")] public List<BagSlotConfig>? AdventureBags { get; set; }
        [JsonPropertyName("adventure_active_bag")] public int AdventureActiveBag { get; set; }

        // Runtime / CLI options
        [JsonIgnore] public int TcpPort { get; set; } = 27100;
        [JsonIgnore] public int UdpPort { get; set; } = 27101;
        [JsonIgnore] public int Seed { get; set; } = 12345;
        [JsonIgnore] public bool Headless { get; set; }
        [JsonIgnore] public double DurationSeconds { get; set; }
        [JsonIgnore] public bool PrintLa { get; set; }
        [JsonIgnore] public string BattleServerIp { get; private set; } = IPAddress.Loopback.ToString();
        [JsonIgnore] public bool TraceProbe { get; set; }
        [JsonIgnore] public string ResourceBase { get; set; } = Environment.GetEnvironmentVariable("SSJJ_RESOURCE_BASE") ?? "http://127.0.0.1:8080/s3/";
        [JsonIgnore] public string ProjectRoot { get; set; } = ResolveDefaultProjectRoot();
        [JsonIgnore] public string BattleClientDir { get; set; } = ResolveDefaultBattleClientDir();

        public static string ResolveDefaultProjectRoot()
        {
            string? envRoot = Environment.GetEnvironmentVariable("SSJJ_PROJECT_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot) && Directory.Exists(envRoot)) return envRoot;
            foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir != null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "SSJJ-Server", "SSJJ-Server.csproj")))
                    {
                        return dir.FullName;
                    }
                    dir = dir.Parent;
                }
            }
            if (Directory.Exists(@"D:\逆向\SSJJ双塔惊魂")) return @"D:\逆向\SSJJ双塔惊魂";
            return Directory.GetCurrentDirectory();
        }

        public static string ResolveDefaultBattleClientDir()
        {
            string? envDir = Environment.GetEnvironmentVariable("SSJJ_BATTLE_DIR");
            if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir)) return envDir;
            foreach (string cand in new[]
            {
                @"D:\Game\SSJJ-4399\battle\21_64",
                @"D:\SSJJ-4399\battle\3_64",
            })
            {
                if (File.Exists(Path.Combine(cand, "SSJJ_BattleClient_Unity.exe"))) return cand;
            }
            return @"D:\SSJJ-4399\battle\3_64";
        }

        public List<BagSlotConfig> GetHumanBags(long characterId)
        {
            LobbyPlayerConfig? lp = characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var playerConfig)
                ? playerConfig : null;
            bool adventureMode = EffectiveRaceType is >= 10001 and <= 10003;
            var bags = adventureMode && lp?.AdventureBags is { Count: > 0 } playerAdventureBags
                ? playerAdventureBags
                : adventureMode && AdventureBags is { Count: > 0 } roomAdventureBags
                    ? roomAdventureBags
                    : lp?.Bags is { Count: > 0 } playerBags ? playerBags : Bags;
            if (ModeRules is not { MeleeWeapons.Length: > 0 } mode) return bags;
            return bags.Select(bag =>
            {
                bool allowed = mode.MeleeWeapons.Contains(bag.Melee, StringComparer.OrdinalIgnoreCase);
                return new BagSlotConfig
                {
                    Primary = "", Secondary = "", Throwable = "", Throwable2 = "", Throwable3 = "",
                    Melee = allowed ? bag.Melee : mode.MeleeWeapons[0],
                    MeleeId = allowed ? bag.MeleeId : 0,
                    MeleeSkin = allowed ? bag.MeleeSkin : ""
                };
            }).ToList();
        }

        public int GetHumanActiveBag(long characterId)
        {
            var bags = GetHumanBags(characterId);
            LobbyPlayerConfig? lp = characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var playerConfig)
                ? playerConfig : null;
            bool adventureMode = EffectiveRaceType is >= 10001 and <= 10003;
            int raw = adventureMode && lp?.AdventureActiveBag > 0 ? lp.AdventureActiveBag
                : adventureMode && lp?.ActiveBag > 0 ? lp.ActiveBag
                : adventureMode && AdventureActiveBag > 0 ? AdventureActiveBag
                : lp?.ActiveBag > 0 ? lp.ActiveBag : ActiveBag;
            return Math.Clamp(raw, 1, Math.Max(1, bags.Count));
        }

        public void SetHumanActiveBag(long characterId, int bagId)
        {
            var bags = GetHumanBags(characterId);
            int clamped = Math.Clamp(bagId, 1, Math.Max(1, bags.Count));
            if (characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var lp))
            {
                lp.ActiveBag = clamped;
            }
            if (LobbyPlayers.Count <= 1)
            {
                ActiveBag = clamped;
            }
        }

        public string GetHumanCareer(long characterId)
        {
            string? c = characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var lp) && !string.IsNullOrWhiteSpace(lp.Career)
                ? lp.Career
                : Career;
            return string.IsNullOrWhiteSpace(c) ? "police" : c;
        }

        public string GetHumanCareerSkin(long characterId)
        {
            if (characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var lp) && !string.IsNullOrWhiteSpace(lp.CareerSkin))
            {
                return lp.CareerSkin;
            }
            return CareerSkin ?? "";
        }

        public string GetHumanHand(long characterId)
        {
            string? h = characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var lp) && !string.IsNullOrWhiteSpace(lp.Hand)
                ? lp.Hand
                : Hand;
            return string.IsNullOrWhiteSpace(h) ? "man" : h;
        }

        public string GetHumanName(long characterId, int playerId)
        {
            if (characterId > 0 && LobbyPlayers.TryGetValue(characterId, out var lp) && !string.IsNullOrWhiteSpace(lp.Name))
            {
                return lp.Name;
            }
            string fallback = string.IsNullOrWhiteSpace(PlayerName) ? "石井执行官" : PlayerName;
            return playerId <= 1 ? fallback : $"{fallback} #{playerId}";
        }

        public int MapId => ParseMapId(Map);

        public int EffectiveRaceType
        {
            get
            {
                if (RaceType > 0) return RaceType;
                return ModeToRaceType(Mode);
            }
        }

        public static int ParseMapId(string? map)
        {
            if (string.IsNullOrWhiteSpace(map)) return 12;
            var digits = new StringBuilder();
            foreach (char c in map)
            {
                if (char.IsDigit(c)) digits.Append(c);
            }
            return int.TryParse(digits.ToString(), out int id) && id > 0 ? id : 12;
        }

        public static int ModeToRaceType(string? mode) =>
            BattleCapabilities.Current.FindMode(string.IsNullOrWhiteSpace(mode) ? "team_ai" : mode)?.Id ?? 2003;

        public static bool IsFreeForAll(int raceType) =>
            raceType is 5 or 9 or 12 or 30 or 64 or 74;

        public static bool IsMeleeOnly(int raceType) =>
            raceType == 15 || raceType == 2041;

        public static bool IsBiohazard(int raceType) =>
            raceType == 6;

        public static bool IsExplode(int raceType) =>
            raceType == 2;

        public static bool IsPve(int raceType) =>
            raceType is 1001 or 10001 or 10002 or 10003;

        public static int PveReliveMs(int raceType) => raceType == 1001 ? 5000 : 1000;

        public static string? NormalizeBotMode(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim().ToLowerInvariant() switch
            {
                "combat" or "normal" or "default" or "ai" or "full" => "combat",
                "static" or "dummy" or "idle" or "stand" or "still" or "no_ai" or "none_ai" or "target" => "static",
                "peaceful" or "nofire" or "no_fire" or "pacifist" => "peaceful",
                "off" or "none" or "zero" or "disabled" => "off",
                _ => null
            };
        }

        public static string? NormalizeBotDifficulty(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return raw.Trim().ToLowerInvariant() switch
            {
                "easy" => "easy",
                "normal" => "normal",
                "hard" => "hard",
                _ => null
            };
        }

        private sealed class LocalBotModeOverride
        {
            [JsonPropertyName("bot_mode")] public string? BotMode { get; set; }
            [JsonPropertyName("bot_difficulty")] public string? BotDifficulty { get; set; }
        }

        private static readonly JsonSerializerOptions StudioJsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public sealed class StudioOverridesConfig
        {
            [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; set; } = 1;
            [JsonPropertyName("bot_mode")] public string? BotMode { get; set; }
            [JsonPropertyName("bot_difficulty")] public string? BotDifficulty { get; set; }
            [JsonPropertyName("mode_bot_counts")] public ModeBotCountsConfig? ModeBotCounts { get; set; }
            [JsonPropertyName("roster")] public StudioRosterConfig? Roster { get; set; }
            [JsonPropertyName("debug")] public StudioDebugConfig? Debug { get; set; }
            [JsonPropertyName("learning")] public StudioLearningConfig? Learning { get; set; }
        }

        public sealed class ModeBotCountsConfig
        {
            [JsonPropertyName("default")] public ModeBotCountRule? Default { get; set; }
            [JsonPropertyName("tdm")] public ModeBotCountRule? Tdm { get; set; }
            [JsonPropertyName("gun_king")] public ModeBotCountRule? GunKing { get; set; }
            [JsonPropertyName("bighead")] public ModeBotCountRule? Bighead { get; set; }
            [JsonPropertyName("blade")] public ModeBotCountRule? Blade { get; set; }
            [JsonPropertyName("ffa")] public ModeBotCountRule? Ffa { get; set; }
            [JsonPropertyName("explode")] public ModeBotCountRule? Explode { get; set; }
            [JsonPropertyName("biohazard")] public ModeBotCountRule? Biohazard { get; set; }
            [JsonPropertyName("by_race_type")] public Dictionary<string, ModeBotCountRule>? ByRaceType { get; set; }
        }

        public sealed class ModeBotCountRule
        {
            [JsonPropertyName("enabled")] public bool Enabled { get; set; }
            [JsonPropertyName("ally_bot_count")] public int? AllyBotCount { get; set; }
            [JsonPropertyName("enemy_bot_count")] public int? EnemyBotCount { get; set; }
            [JsonPropertyName("total_bot_count")] public int? TotalBotCount { get; set; }
        }

        public sealed class StudioRosterConfig
        {
            [JsonPropertyName("selection_mode")] public string SelectionMode { get; set; } = "weighted_random";
            [JsonPropertyName("active_roster_id")] public string ActiveRosterId { get; set; } = "";
            [JsonPropertyName("global_reroll_on_respawn")] public bool? GlobalRerollOnRespawn { get; set; }
            [JsonPropertyName("global_reroll_chance")] public float? GlobalRerollChance { get; set; }
        }

        public sealed class StudioDebugConfig
        {
            [JsonPropertyName("unlimited_bag")] public bool UnlimitedBag { get; set; }
            [JsonPropertyName("match_over_celebration_sec")] public float MatchOverCelebrationSec { get; set; } = 12.0f;
        }

        public sealed class StudioLearningConfig
        {
            [JsonPropertyName("enabled")] public bool Enabled { get; set; }
            [JsonPropertyName("persist_across_matches")] public bool PersistAcrossMatches { get; set; }
        }

        private bool TryApplyModeBotCounts(ModeBotCountsConfig counts)
        {
            int raceType = EffectiveRaceType;
            if (IsPve(raceType) || raceType == 30 || JumpPractice) return false;

            ModeBotCountRule? matched = null;
            string matchedKey = "";

            if (counts.ByRaceType != null &&
                counts.ByRaceType.TryGetValue(raceType.ToString(), out var byId) &&
                byId is { Enabled: true })
            {
                matched = byId;
                matchedKey = $"race_type:{raceType}";
            }

            if (matched == null)
            {
                if (IsExplode(raceType) && counts.Explode is { Enabled: true })
                {
                    matched = counts.Explode;
                    matchedKey = "explode";
                }
                else if (IsBiohazard(raceType) && counts.Biohazard is { Enabled: true })
                {
                    matched = counts.Biohazard;
                    matchedKey = "biohazard";
                }
                else if ((IsMeleeOnly(raceType) || (raceType == 4 && SubRaceType == 41) || (raceType == 5 && SubRaceType == 52)) &&
                         counts.Blade is { Enabled: true })
                {
                    matched = counts.Blade;
                    matchedKey = "blade";
                }
                else if (raceType == 9 && counts.GunKing is { Enabled: true })
                {
                    matched = counts.GunKing;
                    matchedKey = "gun_king";
                }
                else if (raceType == 2019 && counts.Bighead is { Enabled: true })
                {
                    matched = counts.Bighead;
                    matchedKey = "bighead";
                }
                else if (IsFreeForAll(raceType) && counts.Ffa is { Enabled: true })
                {
                    matched = counts.Ffa;
                    matchedKey = "ffa";
                }
                else if (raceType is 3 or 2003 && counts.Tdm is { Enabled: true })
                {
                    matched = counts.Tdm;
                    matchedKey = "tdm";
                }
                else if (counts.Default is { Enabled: true })
                {
                    matched = counts.Default;
                    matchedKey = "default";
                }
            }

            if (matched == null) return false;

            bool isFfa = IsFreeForAll(raceType);
            if (isFfa)
            {
                if (matched.TotalBotCount.HasValue)
                {
                    AllyBots = 0;
                    EnemyBots = Math.Clamp(matched.TotalBotCount.Value, 0, 31);
                }
                else
                {
                    int ally = matched.AllyBotCount ?? AllyBots;
                    int enemy = matched.EnemyBotCount ?? EnemyBots;
                    AllyBots = 0;
                    EnemyBots = Math.Clamp(ally + enemy, 0, 31);
                }
            }
            else
            {
                if (matched.AllyBotCount.HasValue) AllyBots = Math.Clamp(matched.AllyBotCount.Value, 0, 31);
                if (matched.EnemyBotCount.HasValue) EnemyBots = Math.Clamp(matched.EnemyBotCount.Value, 0, 31);
            }

            BotCount = -1;
            BotCountConfigSource = $"tools/studio_overrides.local.json ({matchedKey})";
            return true;
        }

        public void EnsureDefaults()
        {
            if (IsExplode(EffectiveRaceType) && Explode == null)
            {
                Explode = CapturedExplode
                    ? new ExplodeMatchConfig()
                    : new ExplodeMatchConfig { RoundMs = 150_000, FuseMs = 40_000, WinScore = 5, RoundResetMs = 4000 };
            }
            if (Bags == null) Bags = new List<BagSlotConfig>();
            while (Bags.Count < 5)
            {
                Bags.Add(new BagSlotConfig());
            }
            if (LobbyPlayers == null) LobbyPlayers = new Dictionary<long, LobbyPlayerConfig>();
            foreach (var lp in LobbyPlayers.Values)
            {
                if (lp.Bags is { Count: > 0 })
                {
                    while (lp.Bags.Count < 5) lp.Bags.Add(new BagSlotConfig());
                }
            }
            if (ActiveBag < 1 || ActiveBag > Bags.Count) ActiveBag = 1;
            if (PlayerTeam != 1 && PlayerTeam != 2) PlayerTeam = 1;
            BotMode = NormalizeBotMode(BotMode) ?? "combat";
            BotDifficulty = NormalizeBotDifficulty(BotDifficulty) ?? "normal";
            if (IsBiohazard(EffectiveRaceType) && Biohazard == null)
            {
                Biohazard = new BiohazardSettings
                {
                    RoundMs = 180_000,
                    RespawnMs = 5_000,
                    IntermissionMs = 4_000,
                    MotherHp = MapId == 129 ? 185_000 : 4000,
                    InfectedHp = MapId == 129 ? 80_000 : 1500,
                    DamagePerPoint = 200
                };
            }
            if (BotMode == "off")
            {
                AllyBots = 0;
                EnemyBots = 0;
                BotCount = 0;
            }
            if (IsPve(EffectiveRaceType))
            {
                if (string.IsNullOrWhiteSpace(Map) || string.Equals(Map, "map12", StringComparison.OrdinalIgnoreCase))
                {
                    Map = EffectiveRaceType switch
                    {
                        1001 => "map47",
                        10002 => "map100002",
                        10003 => "map100003",
                        _ => "map100001"
                    };
                }
                PlayerTeam = 1;
                AllyBots = 0;
                EnemyBots = 0;
                return;
            }
            if (EffectiveRaceType == 30 || JumpPractice)
            {
                PlayerTeam = 1;
                AllyBots = 0;
                EnemyBots = 0;
                return;
            }
            if (BotMode == "off") return;
            if (BotCount >= 0 && AllyBots == 0 && EnemyBots == 0)
            {
                if (IsFreeForAll(EffectiveRaceType))
                {
                    AllyBots = 0;
                    EnemyBots = BotCount;
                }
                else
                {
                    AllyBots = BotCount / 2;
                    EnemyBots = BotCount - AllyBots;
                }
            }
        }

        public static ServerConfig Load(string[] args, out string? error)
        {
            error = null;
            var cfg = new ServerConfig();
            string? configJsonPath = null;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--config-json") configJsonPath = args[i + 1];
            }
            bool loadedFromConfigJson = false;
            bool mapSpecified = false;
            bool modeSpecified = false;
            bool cliModeSpecified = false;
            if (!string.IsNullOrEmpty(configJsonPath) && File.Exists(configJsonPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(configJsonPath, Encoding.UTF8));
                    var json = doc.RootElement;
                    var loaded = json.Deserialize<ServerConfig>();
                    if (loaded != null)
                    {
                        cfg = loaded;
                        loadedFromConfigJson = true;
                        cfg.BotConfigSource = "config-json";
                        mapSpecified = json.TryGetProperty("map", out _);
                        modeSpecified = json.TryGetProperty("mode", out _);
                    }
                }
                catch (Exception ex)
                {
                    error = $"Failed to parse --config-json: {ex.Message}";
                    return cfg;
                }
            }

            string? battleHost = null;
            string? cliBotMode = null;
            string? cliBotDifficulty = null;
            int? cliBots = null;
            int? cliAllyBots = null;
            int? cliEnemyBots = null;
            bool? cliUnlimitedBag = null;
            float? cliCelebrationSec = null;
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--config-json":
                        i++;
                        break;
                    case "--max-human-players":
                        if (++i >= args.Length || !int.TryParse(args[i], out int humans) || humans is < 1 or > 16)
                        {
                            error = "--max-human-players requires 1..16";
                            return cfg;
                        }
                        cfg.MaxHumanPlayers = humans;
                        break;
                    case "--battle-host":
                        if (++i >= args.Length || Uri.CheckHostName(args[i]) is not (UriHostNameType.IPv4 or UriHostNameType.Dns))
                        {
                            error = "--battle-host requires an IPv4 address or DNS name";
                            return cfg;
                        }
                        battleHost = args[i];
                        break;
                    case "--char-id":
                        if (++i >= args.Length || !long.TryParse(args[i], out long charIdVal) || charIdVal <= 0)
                        {
                            error = "--char-id requires > 0";
                            return cfg;
                        }
                        cfg.CharId = charIdVal;
                        break;
                    case "--room-id":
                        if (++i >= args.Length || !long.TryParse(args[i], out long roomIdVal) || roomIdVal <= 0)
                        {
                            error = "--room-id requires > 0";
                            return cfg;
                        }
                        cfg.RoomId = roomIdVal;
                        break;
                    case "--map":
                        if (++i >= args.Length) { error = "--map requires value"; return cfg; }
                        cfg.Map = args[i];
                        mapSpecified = true;
                        break;
                    case "--mode":
                        if (++i >= args.Length) { error = "--mode requires value"; return cfg; }
                        cfg.Mode = args[i];
                        modeSpecified = true;
                        cliModeSpecified = true;
                        break;
                    case "--sub-race-type":
                        if (++i >= args.Length || !int.TryParse(args[i], out int sub) || sub < 0) { error = "--sub-race-type requires a nonnegative ID"; return cfg; }
                        cfg.SubRaceType = sub;
                        break;
                    case "--blade-observer":
                        cfg.BladeObserver = true;
                        break;
                    case "--race-type":
                        if (++i >= args.Length || !int.TryParse(args[i], out int rt) || rt <= 0) { error = "--race-type requires a positive ID"; return cfg; }
                        cfg.RaceType = rt;
                        break;
                    case "--bots":
                        if (++i >= args.Length || !int.TryParse(args[i], out int bots) || bots < 0) { error = "--bots requires >= 0"; return cfg; }
                        cliBots = bots;
                        break;
                    case "--ally-bots":
                        if (++i >= args.Length || !int.TryParse(args[i], out int ab) || ab < 0) { error = "--ally-bots requires >= 0"; return cfg; }
                        cliAllyBots = ab;
                        break;
                    case "--enemy-bots":
                        if (++i >= args.Length || !int.TryParse(args[i], out int eb) || eb < 0) { error = "--enemy-bots requires >= 0"; return cfg; }
                        cliEnemyBots = eb;
                        break;
                    case "--bot-mode":
                        if (++i >= args.Length) { error = "--bot-mode requires value (combat|static|peaceful|off)"; return cfg; }
                        cliBotMode = NormalizeBotMode(args[i]);
                        if (cliBotMode == null) { error = $"Invalid --bot-mode '{args[i]}' (expected: combat|static|peaceful|off)"; return cfg; }
                        break;
                    case "--bot-difficulty":
                        if (++i >= args.Length) { error = "--bot-difficulty requires value (easy|normal|hard)"; return cfg; }
                        cliBotDifficulty = NormalizeBotDifficulty(args[i]);
                        if (cliBotDifficulty == null) { error = $"Invalid --bot-difficulty '{args[i]}' (expected: easy|normal|hard)"; return cfg; }
                        break;
                    case "--bot-telemetry":
                        if (++i >= args.Length) { error = "--bot-telemetry requires path"; return cfg; }
                        cfg.BotTelemetryPath = args[i];
                        break;
                    case "--team":
                        if (++i >= args.Length || !int.TryParse(args[i], out int tm)) { error = "--team requires 1 or 2"; return cfg; }
                        cfg.PlayerTeam = tm == 2 ? 2 : 1;
                        break;
                    case "--tcp-port":
                        if (++i >= args.Length || !int.TryParse(args[i], out int tp)) { error = "--tcp-port requires int"; return cfg; }
                        cfg.TcpPort = tp;
                        break;
                    case "--udp-port":
                        if (++i >= args.Length || !int.TryParse(args[i], out int up)) { error = "--udp-port requires int"; return cfg; }
                        cfg.UdpPort = up;
                        break;
                    case "--seed":
                        if (++i >= args.Length || !int.TryParse(args[i], out int seed)) { error = "--seed requires int"; return cfg; }
                        cfg.Seed = seed;
                        break;
                    case "--godmode":
                        cfg.GodMode = true;
                        break;
                    case "--unlimited-bag":
                        cliUnlimitedBag = true;
                        break;
                    case "--celebration-sec":
                        if (++i >= args.Length || !float.TryParse(args[i], out float celSec) || !float.IsFinite(celSec))
                        {
                            error = "--celebration-sec requires a finite number";
                            return cfg;
                        }
                        cliCelebrationSec = Math.Clamp(celSec, 3.0f, 60.0f);
                        break;
                    case "--headless":
                        cfg.Headless = true;
                        break;
                    case "--duration":
                        if (++i >= args.Length || !double.TryParse(args[i], out double dur)) { error = "--duration requires number"; return cfg; }
                        cfg.DurationSeconds = dur;
                        break;
                    case "--trace-probe":
                        cfg.TraceProbe = true;
                        break;
                    case "--print-la":
                        cfg.PrintLa = true;
                        break;
                }
            }

            if (cfg.PrintLa && (cfg.TcpPort is < 1 or > 65535 || cfg.UdpPort is < 1 or > 65535))
            {
                error = "--print-la requires TCP and UDP ports in 1..65535";
                return cfg;
            }

            if (cfg.PrintLa && battleHost != null)
            {
                try
                {
                    IPAddress[] candidates = IPAddress.TryParse(battleHost, out var literal)
                        ? new[] { literal }
                        : Dns.GetHostAddresses(battleHost, AddressFamily.InterNetwork);
                    var address = candidates.FirstOrDefault(ip => !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.Broadcast));
                    if (address == null)
                    {
                        error = $"--battle-host has no usable IPv4 address: {battleHost}";
                        return cfg;
                    }
                    cfg.BattleServerIp = address.ToString();
                }
                catch (SocketException ex)
                {
                    error = $"Could not resolve --battle-host {battleHost}: {ex.Message}";
                    return cfg;
                }
            }

            if (!Directory.Exists(cfg.ProjectRoot) && Directory.Exists(Directory.GetCurrentDirectory()))
            {
                cfg.ProjectRoot = Directory.GetCurrentDirectory();
            }

            if (loadedFromConfigJson)
            {
                cfg.BotCountConfigSource = "config-json";
            }

            // Priority (low -> high): defaults/config-json -> tools/bot_mode.local.json -> tools/studio_overrides.local.json -> env -> CLI
            string? entryName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
            bool skipLocalBotFile = string.Equals(entryName, "SSJJ-Server.Tests", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Environment.GetEnvironmentVariable("SSJJ_IGNORE_LOCAL_BOT_MODE"), "1", StringComparison.OrdinalIgnoreCase);

            StudioOverridesConfig? studioOverrides = null;
            if (!skipLocalBotFile)
            {
                string localBotFile = Path.Combine(cfg.ProjectRoot, "tools", "bot_mode.local.json");
                if (File.Exists(localBotFile))
                {
                    try
                    {
                        var ov = JsonSerializer.Deserialize<LocalBotModeOverride>(File.ReadAllText(localBotFile, Encoding.UTF8), StudioJsonOpts);
                        if (ov != null)
                        {
                            bool applied = false;
                            if (!string.IsNullOrWhiteSpace(ov.BotMode) && !string.Equals(ov.BotMode.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                            {
                                string? normMode = NormalizeBotMode(ov.BotMode);
                                if (normMode != null)
                                {
                                    cfg.BotMode = normMode;
                                    applied = true;
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(ov.BotDifficulty) && !string.Equals(ov.BotDifficulty.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                            {
                                string? normDiff = NormalizeBotDifficulty(ov.BotDifficulty);
                                if (normDiff != null)
                                {
                                    cfg.BotDifficulty = normDiff;
                                    applied = true;
                                }
                            }
                            if (applied) cfg.BotConfigSource = "tools/bot_mode.local.json";
                        }
                    }
                    catch
                    {
                        // Ignore malformed local override file and fall back cleanly.
                    }
                }

                string studioFile = Path.Combine(cfg.ProjectRoot, "tools", "studio_overrides.local.json");
                if (File.Exists(studioFile))
                {
                    try
                    {
                        studioOverrides = JsonSerializer.Deserialize<StudioOverridesConfig>(File.ReadAllText(studioFile, Encoding.UTF8), StudioJsonOpts);
                        if (studioOverrides != null)
                        {
                            bool appliedBot = false;
                            if (!string.IsNullOrWhiteSpace(studioOverrides.BotMode) && !string.Equals(studioOverrides.BotMode.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                            {
                                string? normMode = NormalizeBotMode(studioOverrides.BotMode);
                                if (normMode != null)
                                {
                                    cfg.BotMode = normMode;
                                    appliedBot = true;
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(studioOverrides.BotDifficulty) && !string.Equals(studioOverrides.BotDifficulty.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                            {
                                string? normDiff = NormalizeBotDifficulty(studioOverrides.BotDifficulty);
                                if (normDiff != null)
                                {
                                    cfg.BotDifficulty = normDiff;
                                    appliedBot = true;
                                }
                            }
                            if (appliedBot) cfg.BotConfigSource = "tools/studio_overrides.local.json";

                            if (studioOverrides.Roster != null)
                            {
                                cfg.StudioRoster = new StudioRosterConfig
                                {
                                    SelectionMode = string.Equals(studioOverrides.Roster.SelectionMode?.Trim(), "roster_preset", StringComparison.OrdinalIgnoreCase)
                                        ? "roster_preset"
                                        : "weighted_random",
                                    ActiveRosterId = studioOverrides.Roster.ActiveRosterId?.Trim() ?? "",
                                    GlobalRerollOnRespawn = studioOverrides.Roster.GlobalRerollOnRespawn,
                                    GlobalRerollChance = studioOverrides.Roster.GlobalRerollChance.HasValue && float.IsFinite(studioOverrides.Roster.GlobalRerollChance.Value)
                                        ? Math.Clamp(studioOverrides.Roster.GlobalRerollChance.Value, 0f, 1f)
                                        : null
                                };
                            }
                            if (studioOverrides.Debug != null)
                            {
                                float sec = studioOverrides.Debug.MatchOverCelebrationSec;
                                cfg.StudioDebug = new StudioDebugConfig
                                {
                                    UnlimitedBag = studioOverrides.Debug.UnlimitedBag,
                                    MatchOverCelebrationSec = float.IsFinite(sec) && sec > 0f
                                        ? Math.Clamp(sec, 3.0f, 60.0f)
                                        : 12.0f
                                };
                            }
                            if (studioOverrides.Learning != null)
                            {
                                cfg.StudioLearning = new StudioLearningConfig
                                {
                                    Enabled = studioOverrides.Learning.Enabled,
                                    PersistAcrossMatches = studioOverrides.Learning.PersistAcrossMatches
                                };
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[Config] WARNING: failed to parse tools/studio_overrides.local.json: {ex.Message} (falling back cleanly)");
                        studioOverrides = null;
                    }
                }
            }

            string? envBotMode = NormalizeBotMode(Environment.GetEnvironmentVariable("SSJJ_BOT_MODE"));
            if (envBotMode != null)
            {
                cfg.BotMode = envBotMode;
                cfg.BotConfigSource = "env";
            }
            string? envBotDiff = NormalizeBotDifficulty(Environment.GetEnvironmentVariable("SSJJ_BOT_DIFFICULTY"));
            if (envBotDiff != null)
            {
                cfg.BotDifficulty = envBotDiff;
                cfg.BotConfigSource = "env";
            }

            if (cliBotMode != null)
            {
                cfg.BotMode = cliBotMode;
                cfg.BotConfigSource = "cli";
            }
            if (cliBotDifficulty != null)
            {
                cfg.BotDifficulty = cliBotDifficulty;
                cfg.BotConfigSource = "cli";
            }
            if (!loadedFromConfigJson && cfg.BotConfigSource == "config-json")
            {
                cfg.BotConfigSource = "default";
            }

            try
            {
                var catalog = BattleCapabilities.Current;
                var named = catalog.FindMode(cfg.Mode);
                int id = cfg.RaceType > 0 ? cfg.RaceType : named?.Id ?? 0;
                int subType = cfg.SubRaceType;
                if (subType == 0 && (modeSpecified || cfg.RaceType == 0) && named?.Id == id)
                    subType = named.SubRaceType;
                var mode = catalog.FindMode(id, subType);
                if (mode == null)
                {
                    error = cfg.RaceType == 0 ? $"Unsupported battle mode '{cfg.Mode}'." : $"Unsupported battle race_type={cfg.RaceType}.";
                    return cfg;
                }
                if (cliModeSpecified && (named?.Id != mode.Id || (named != catalog.FindMode(mode.Id) && named?.SubRaceType != mode.SubRaceType)))
                {
                    error = $"Mode '{cfg.Mode}' conflicts with race_type={mode.Id}.";
                    return cfg;
                }
                if (!mapSpecified && (mode.OnlyScene ?? mode.DefaultScene) is int defaultScene)
                    cfg.Map = $"map{defaultScene}";
                int scene = ParseMapId(cfg.Map);
                error = catalog.CheckPair(cfg.JumpPractice ? "jump_practice" : "direct", mode, scene);
                if (error != null) return cfg;
                cfg.Map = $"map{scene}";
                cfg.Mode = mode.Key;
                cfg.RaceType = mode.Id;
                cfg.SubRaceType = mode.SubRaceType;
                if ((mode.Id == 15 && cfg.BladeReviveMs < 1) || (cfg.BladeObserver && (mode.Id != 15 || cfg.MaxHumanPlayers != 1)))
                {
                    error = "blade_revive_ms must be positive; blade_observer requires a single-seat Blade room.";
                    return cfg;
                }
                if (cfg.Explode is { } explode && (explode.RoundMs < 1000 || explode.FuseMs < 1000
                    || explode.PlantMs < 1 || explode.DefuseMs < 1 || explode.RoundResetMs < 1 || explode.WinScore < 1))
                {
                    error = "explode requires positive timing and score settings.";
                    return cfg;
                }
                if (mode.Id == 9 && cfg.KingOfGunKillsPerStage <= 0)
                {
                    error = "king_of_gun_kills_per_stage must be positive.";
                    return cfg;
                }
                if (IsPve(mode.Id) && (!float.IsFinite(cfg.PveDamageDisplayScale) || cfg.PveDamageDisplayScale <= 0
                    || cfg.PveDamageDisplayScale > 10_000 || !float.IsFinite(cfg.ChallengeDamageDisplayScale)
                    || cfg.ChallengeDamageDisplayScale is <= 0 or > 10_000 || !float.IsFinite(cfg.DifficultyScale)
                    || cfg.DifficultyScale is <= 0 or > 100 || cfg.PveScavengerProgress is < 0 or > 1000))
                {
                    error = "Invalid PvE display scale or scavenger progress.";
                    return cfg;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                error = $"Could not load battle capabilities: {ex.Message}";
                return cfg;
            }

            if (studioOverrides?.ModeBotCounts != null)
            {
                cfg.TryApplyModeBotCounts(studioOverrides.ModeBotCounts);
            }

            if (cliBots.HasValue)
            {
                cfg.BotCount = cliBots.Value;
                cfg.AllyBots = 0;
                cfg.EnemyBots = 0;
                cfg.BotCountConfigSource = "cli";
            }
            if (cliAllyBots.HasValue)
            {
                cfg.AllyBots = cliAllyBots.Value;
                cfg.BotCount = -1;
                cfg.BotCountConfigSource = "cli";
            }
            if (cliEnemyBots.HasValue)
            {
                cfg.EnemyBots = cliEnemyBots.Value;
                cfg.BotCount = -1;
                cfg.BotCountConfigSource = "cli";
            }
            if (cliUnlimitedBag.HasValue)
            {
                cfg.UnlimitedBag = cliUnlimitedBag.Value;
            }
            if (cliCelebrationSec.HasValue)
            {
                cfg.MatchOverCelebrationSec = cliCelebrationSec.Value;
            }

            cfg.EnsureDefaults();
            return cfg;
        }

        public string BuildBootConfigBase62()
        {
            int resourcePort = 8080;
            if (int.TryParse(Environment.GetEnvironmentVariable("SSJJ_RESOURCE_PORT"), out int configuredPort) &&
                configuredPort is > 0 and <= 65535)
                resourcePort = configuredPort;
            string resourceOrigin = $"http://127.0.0.1:{resourcePort}";
            LobbyPlayers.TryGetValue(CharId, out var seatEffect);
            var data = new BootConfigData
            {
                ResourceBase = resourcePort == 8080 ? ResourceBase : resourceOrigin + "/s3/",
                BattleServerIp = BattleServerIp,
                BattleServerTcpPort = TcpPort,
                BattleServerUdpPort = UdpPort,
                RoomId = RoomId > 0 ? RoomId : 1001,
                UserId = CharId,
                CharId = CharId,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
                Sign = "offline_local_sign",
                ServerId = 1,
                ExternalUrl = resourceOrigin + "/",
                Platform = "4399",
                GameStartCount = 1,
                IsDirectProxy = false,
                ClientDebug = true,
                StatUrl = resourceOrigin + "/stat",
                LoginId = 1,
                GenerateId = 1,
                IsGlobalServer = false,
                SceneTcpProxy = "",
                IsPluginReportEnable = false,
                SignFileName = "",
                WindowMode = "window",
                GameEngine = "unity",
                IsNewPlayer = "false",
                SpeechControlClose = true,
                HallModeRuleId = 1,
                EffectIsOpen = seatEffect?.EffectIsOpen ?? EffectIsOpen,
                PvpEffectType = Math.Clamp(seatEffect?.PvpEffectType ?? PvpEffectType, 0, 1),
                PvpEffectColor = Math.Clamp(seatEffect?.PvpEffectColor ?? PvpEffectColor, 0, 3),
                PveEffectType = Math.Clamp(seatEffect?.PveEffectType ?? PveEffectType, 0, 1),
                PveEffectColor = Math.Clamp(seatEffect?.PveEffectColor ?? PveEffectColor, 0, 3),
                SelfKillNormal = "defaultkill",
                SelfKillHeadshot = "headshot",
                SelfKillKnife = "defaultkill",
                SelfKillSpecial = "defaultkill",
                GameStartJsonAttribute = "{}"
            };
            var ser = new ProtobufSerializer();
            using var ms = new MemoryStream();
            ser.Serialize(ms, data);
            return Base62Encode(ms.ToArray());
        }

        private static string Base62Encode(byte[] inBytes)
        {
            const string Codes = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
            var sb = new StringBuilder(inBytes.Length * 2);
            void AppendBits(int val)
            {
                if (val < 61) sb.Append(Codes[val]);
                else { sb.Append('9'); sb.Append(Codes[val - 61]); }
            }
            for (int i = 0; i < inBytes.Length; i += 3)
            {
                AppendBits((inBytes[i] & 0xFC) >> 2);
                int b = (inBytes[i] & 3) << 4;
                if (i + 1 < inBytes.Length)
                {
                    b |= (inBytes[i + 1] & 0xF0) >> 4;
                    AppendBits(b);
                    b = (inBytes[i + 1] & 0xF) << 2;
                    if (i + 2 < inBytes.Length)
                    {
                        b |= (inBytes[i + 2] & 0xC0) >> 6;
                        AppendBits(b);
                        AppendBits(inBytes[i + 2] & 0x3F);
                    }
                    else AppendBits(b);
                }
                else AppendBits(b);
            }
            return sb.ToString();
        }
    }
}

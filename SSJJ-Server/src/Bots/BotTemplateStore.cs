using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SSJJ.Server.Bots
{
    public sealed class BotStylesDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonPropertyName("styles")]
        public List<BotStyleProfile> Styles { get; set; } = new();
    }

    public sealed class BotTemplatesDocument
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonPropertyName("templates")]
        public List<BotTemplate> Templates { get; set; } = new();

        [JsonPropertyName("rosters")]
        public List<BotRosterPreset> Rosters { get; set; } = new();
    }

    public sealed class BotTemplate
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonPropertyName("teamAffinity")]
        public string TeamAffinity { get; set; } = "any";

        [JsonPropertyName("weight")]
        public float Weight { get; set; } = 1.0f;

        [JsonPropertyName("tags")]
        public List<string> Tags { get; set; } = new();

        [JsonPropertyName("careers")]
        public List<string> Careers { get; set; } = new();

        [JsonPropertyName("careersTeam1")]
        public List<string> CareersTeam1 { get; set; } = new();

        [JsonPropertyName("careersTeam2")]
        public List<string> CareersTeam2 { get; set; } = new();

        [JsonPropertyName("styleId")]
        public string StyleId { get; set; } = "balanced";

        [JsonPropertyName("armor")]
        public int Armor { get; set; } = 100;

        [JsonPropertyName("hasDefuser")]
        public bool HasDefuser { get; set; } = false;

        [JsonPropertyName("difficultyOverride")]
        public DifficultyOverride? DifficultyOverride { get; set; }

        [JsonPropertyName("rerollOnRespawn")]
        public bool RerollOnRespawn { get; set; } = false;

        [JsonPropertyName("rerollChance")]
        public float RerollChance { get; set; } = 0.0f;

        [JsonPropertyName("loadouts")]
        public List<BotLoadout> Loadouts { get; set; } = new();

        [JsonPropertyName("chat")]
        public BotChatConfig? Chat { get; set; }

        public bool MatchesTeam(int team, bool isFreeForAll)
        {
            if (isFreeForAll) return true;
            string aff = string.IsNullOrWhiteSpace(TeamAffinity) ? "any" : TeamAffinity.Trim().ToLowerInvariant();
            return aff switch
            {
                "team1" or "1" or "t" => team == 1,
                "team2" or "2" or "ct" => team == 2,
                _ => true
            };
        }

        public bool HasRerollVariance()
        {
            if (Loadouts == null || Loadouts.Count == 0) return false;
            if (Loadouts.Count > 1) return true;
            var lo = Loadouts[0];
            return HasSlotVariance(lo.Primary) || HasSlotVariance(lo.Secondary) || HasSlotVariance(lo.Melee);
        }

        private static bool HasSlotVariance(List<WeaponChoice>? list)
        {
            if (list == null || list.Count == 0) return false;
            if (list.Count > 1) return true;
            return string.Equals(list[0].Weapon?.Trim(), "*", StringComparison.Ordinal);
        }
    }

    public sealed class DifficultyOverride
    {
        [JsonPropertyName("mode")]
        public string Mode { get; set; } = "inherit";

        [JsonPropertyName("reactionMin")]
        public int? ReactionMin { get; set; }

        [JsonPropertyName("reactionMax")]
        public int? ReactionMax { get; set; }

        [JsonPropertyName("turnRate")]
        public float? TurnRate { get; set; }

        [JsonPropertyName("aimError")]
        public float? AimError { get; set; }
    }

    public sealed class BotLoadout
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "默认套装";

        [JsonPropertyName("weight")]
        public float Weight { get; set; } = 1.0f;

        [JsonPropertyName("primary")]
        public List<WeaponChoice> Primary { get; set; } = new();

        [JsonPropertyName("secondary")]
        public List<WeaponChoice> Secondary { get; set; } = new();

        [JsonPropertyName("melee")]
        public List<WeaponChoice> Melee { get; set; } = new();

        [JsonPropertyName("throwables")]
        public List<string> Throwables { get; set; } = new();
    }

    public sealed class WeaponChoice
    {
        [JsonPropertyName("weapon")]
        public string Weapon { get; set; } = "";

        [JsonPropertyName("skin")]
        public string Skin { get; set; } = "";
    }

    public sealed class BotChatConfig
    {
        [JsonPropertyName("enabled")]
        public bool Enabled { get; set; } = false;

        [JsonPropertyName("cooldownSec")]
        public float CooldownSec { get; set; } = 20f;

        [JsonPropertyName("triggerChance")]
        public float TriggerChance { get; set; } = 0.25f;

        [JsonPropertyName("lines")]
        public BotChatLines Lines { get; set; } = new();
    }

    public sealed class BotChatLines
    {
        [JsonPropertyName("matchStart")]
        public List<string> MatchStart { get; set; } = new();

        [JsonPropertyName("firstKill")]
        public List<string> FirstKill { get; set; } = new();

        [JsonPropertyName("multiKill")]
        public List<string> MultiKill { get; set; } = new();

        [JsonPropertyName("killedByMelee")]
        public List<string> KilledByMelee { get; set; } = new();

        [JsonPropertyName("victory")]
        public List<string> Victory { get; set; } = new();
    }

    public sealed class BotRosterPreset
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("description")]
        public string Description { get; set; } = "";

        [JsonPropertyName("team1TemplateIds")]
        public List<string> Team1TemplateIds { get; set; } = new();

        [JsonPropertyName("team2TemplateIds")]
        public List<string> Team2TemplateIds { get; set; } = new();

        [JsonPropertyName("ffaTemplateIds")]
        public List<string> FfaTemplateIds { get; set; } = new();
    }

    /// <summary>
    /// 加载并索引 bot_styles.json 与 bot_templates.json，文件缺失或损坏时优雅降级回退到内置默认行为。
    /// </summary>
    public sealed class BotTemplateStore
    {
        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private readonly Dictionary<string, BotStyleProfile> _styles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BotTemplate> _templatesById = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BotRosterPreset> _rostersById = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<BotTemplate> Templates { get; private set; } = Array.Empty<BotTemplate>();
        public IReadOnlyList<BotRosterPreset> Rosters { get; private set; } = Array.Empty<BotRosterPreset>();
        public int CustomStyleCount { get; private set; }
        public int EnabledTemplateCount { get; private set; }
        public bool HasTemplates => EnabledTemplateCount > 0;

        public static BotTemplateStore Load(string projectRoot)
        {
            var store = new BotTemplateStore();
            foreach (var builtIn in BotStyleProfile.BuiltInRotation)
            {
                var copy = builtIn.Clamped();
                store._styles[copy.Id] = copy;
            }

            string? stylesPath = ResolveDataFile(projectRoot, "bot_styles.json");
            if (stylesPath != null)
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<BotStylesDocument>(File.ReadAllText(stylesPath, Encoding.UTF8), JsonOpts);
                    if (doc?.Styles != null)
                    {
                        foreach (var raw in doc.Styles)
                        {
                            if (raw == null || string.IsNullOrWhiteSpace(raw.Id)) continue;
                            var clamped = raw.Clamped();
                            bool isNew = !store._styles.ContainsKey(clamped.Id);
                            store._styles[clamped.Id] = clamped;
                            if (isNew) store.CustomStyleCount++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BotTemplates] WARNING: failed to load {stylesPath}: {ex.Message} (using builtin styles only)");
                }
            }

            string? templatesPath = ResolveDataFile(projectRoot, "bot_templates.json");
            if (templatesPath != null)
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<BotTemplatesDocument>(File.ReadAllText(templatesPath, Encoding.UTF8), JsonOpts);
                    if (doc != null)
                    {
                        var validTemplates = new List<BotTemplate>();
                        if (doc.Templates != null)
                        {
                            foreach (var tpl in doc.Templates)
                            {
                                if (tpl == null || string.IsNullOrWhiteSpace(tpl.Id)) continue;
                                tpl.Id = tpl.Id.Trim();
                                tpl.Name = string.IsNullOrWhiteSpace(tpl.Name) ? tpl.Id : tpl.Name.Trim();
                                tpl.TeamAffinity = NormalizeAffinity(tpl.TeamAffinity);
                                tpl.Weight = tpl.Weight > 0f && float.IsFinite(tpl.Weight) ? tpl.Weight : 1.0f;
                                tpl.StyleId = string.IsNullOrWhiteSpace(tpl.StyleId) ? "balanced" : tpl.StyleId.Trim();
                                tpl.Armor = Math.Clamp(tpl.Armor, 0, 100);
                                tpl.RerollChance = float.IsFinite(tpl.RerollChance) ? Math.Clamp(tpl.RerollChance, 0f, 1f) : 0f;
                                tpl.Careers ??= new List<string>();
                                tpl.CareersTeam1 ??= new List<string>();
                                tpl.CareersTeam2 ??= new List<string>();
                                tpl.Tags ??= new List<string>();
                                tpl.Loadouts ??= new List<BotLoadout>();
                                foreach (var lo in tpl.Loadouts)
                                {
                                    lo.Weight = lo.Weight > 0f && float.IsFinite(lo.Weight) ? lo.Weight : 1.0f;
                                    lo.Primary ??= new List<WeaponChoice>();
                                    lo.Secondary ??= new List<WeaponChoice>();
                                    lo.Melee ??= new List<WeaponChoice>();
                                    lo.Throwables ??= new List<string>();
                                }
                                store._templatesById[tpl.Id] = tpl;
                                validTemplates.Add(tpl);
                                if (tpl.Enabled) store.EnabledTemplateCount++;
                            }
                        }
                        store.Templates = validTemplates;

                        var validRosters = new List<BotRosterPreset>();
                        if (doc.Rosters != null)
                        {
                            foreach (var r in doc.Rosters)
                            {
                                if (r == null || string.IsNullOrWhiteSpace(r.Id)) continue;
                                r.Id = r.Id.Trim();
                                r.Name = string.IsNullOrWhiteSpace(r.Name) ? r.Id : r.Name.Trim();
                                r.Team1TemplateIds ??= new List<string>();
                                r.Team2TemplateIds ??= new List<string>();
                                r.FfaTemplateIds ??= new List<string>();
                                store._rostersById[r.Id] = r;
                                validRosters.Add(r);
                            }
                        }
                        store.Rosters = validRosters;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[BotTemplates] WARNING: failed to load {templatesPath}: {ex.Message} (falling back to default generator)");
                    store.Templates = Array.Empty<BotTemplate>();
                    store.Rosters = Array.Empty<BotRosterPreset>();
                    store._templatesById.Clear();
                    store._rostersById.Clear();
                    store.EnabledTemplateCount = 0;
                }
            }

            Console.WriteLine(
                $"[BotTemplates] Loaded {store._styles.Count} styles (4 builtin + {store.CustomStyleCount} custom), " +
                $"{store.Templates.Count} templates ({store.EnabledTemplateCount} enabled), {store.Rosters.Count} rosters");
            return store;
        }

        public BotStyleProfile GetStyle(string? styleId, BotStyleProfile? fallback = null)
        {
            if (!string.IsNullOrWhiteSpace(styleId) && _styles.TryGetValue(styleId.Trim(), out var style))
            {
                return style.Clone();
            }
            return (fallback ?? BotStyleProfile.FromId(styleId)).Clone();
        }

        public BotTemplate? GetTemplate(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return _templatesById.TryGetValue(id.Trim(), out var tpl) ? tpl : null;
        }

        public BotRosterPreset? GetRoster(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            return _rostersById.TryGetValue(id.Trim(), out var roster) ? roster : null;
        }

        public List<BotTemplate> GetEnabledTemplatesForTeam(int team, bool isFreeForAll)
        {
            return Templates.Where(t => t.Enabled && t.MatchesTeam(team, isFreeForAll)).ToList();
        }

        private static string NormalizeAffinity(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "any";
            return raw.Trim().ToLowerInvariant() switch
            {
                "team1" or "1" or "t" => "team1",
                "team2" or "2" or "ct" => "team2",
                _ => "any"
            };
        }

        private static string? ResolveDataFile(string projectRoot, string filename)
        {
            if (!string.IsNullOrWhiteSpace(projectRoot))
            {
                string repoPath = Path.Combine(projectRoot, "SSJJ-Server", "Data", filename);
                if (File.Exists(repoPath)) return repoPath;
            }
            string binPath = Path.Combine(AppContext.BaseDirectory, "Data", filename);
            return File.Exists(binPath) ? binPath : null;
        }
    }
}

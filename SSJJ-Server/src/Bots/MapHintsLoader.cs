using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SSJJ.Server.Bots
{
    public sealed class OffMeshLinkHint
    {
        public float[] From { get; set; } = Array.Empty<float>();
        public float[] To { get; set; } = Array.Empty<float>();
        public bool Bidirectional { get; set; } = true;
        public float Cost { get; set; } = 0f;
        public string Kind { get; set; } = string.Empty;

        public bool IsValid => From != null && From.Length >= 3 && To != null && To.Length >= 3;
    }

    public sealed class HotspotHint
    {
        public float[] Pos { get; set; } = Array.Empty<float>();
        public float Weight { get; set; } = 1.0f;
        public string Tag { get; set; } = string.Empty;

        public bool IsValid => Pos != null && Pos.Length >= 3;
    }

    public sealed class AvoidZoneHint
    {
        public float[] Pos { get; set; } = Array.Empty<float>();
        public float Radius { get; set; } = 0f;

        public bool IsValid => Pos != null && Pos.Length >= 3 && Radius > 0f;
    }

    public sealed class MapHints
    {
        public static readonly MapHints Empty = new MapHints();

        public int MapId { get; set; }
        public float? CellSizeOverride { get; set; }
        public List<OffMeshLinkHint> OffMeshLinks { get; set; } = new List<OffMeshLinkHint>();
        public List<HotspotHint> Hotspots { get; set; } = new List<HotspotHint>();
        public List<AvoidZoneHint> AvoidZones { get; set; } = new List<AvoidZoneHint>();
    }

    /// <summary>
    /// 按地图可选加载 Data/map_hints/map{mapId}.json；缺失或解析失败时静默返回 Empty，不阻断启动。
    /// </summary>
    public static class MapHintsLoader
    {
        private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static MapHints Load(int mapId, string? dataRoot = null)
        {
            string fileName = $"map{mapId}.json";
            var candidates = new List<string>(4);
            if (!string.IsNullOrWhiteSpace(dataRoot))
            {
                candidates.Add(Path.Combine(dataRoot, "map_hints", fileName));
                candidates.Add(Path.Combine(dataRoot, "Data", "map_hints", fileName));
            }
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "Data", "map_hints", fileName));
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Data", "map_hints", fileName));

            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    string json = File.ReadAllText(path);
                    var hints = JsonSerializer.Deserialize<MapHints>(json, JsonOpts);
                    if (hints != null)
                    {
                        hints.OffMeshLinks ??= new List<OffMeshLinkHint>();
                        hints.Hotspots ??= new List<HotspotHint>();
                        hints.AvoidZones ??= new List<AvoidZoneHint>();
                        return hints;
                    }
                }
                catch
                {
                    // 静默降级：配置损坏不阻断建图与开局
                }
            }

            return MapHints.Empty;
        }
    }
}

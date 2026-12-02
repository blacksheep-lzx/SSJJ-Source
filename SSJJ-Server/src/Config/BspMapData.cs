using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;

namespace SSJJ.Server.Config
{
    public sealed class BspSpawnPoint
    {
        public float X { get; init; } // SSJJ raw X (cm)
        public float Y { get; init; } // SSJJ raw Y (cm)
        public float Z { get; init; } // SSJJ raw Z height (cm)
        public float Yaw { get; init; }
        public int TeamFlag { get; init; } // 1 = CT, 0 = T, 2 = I (free)
    }

    public sealed class BspBombSite
    {
        public float X { get; init; } // SSJJ raw X (cm)
        public float Y { get; init; } // SSJJ raw Y (cm)
        public float Z { get; init; } // SSJJ raw Z height (cm)
        public float Radius { get; init; } = 180f;
    }

    public readonly record struct SpawnBounds(Vector3f Min, Vector3f Max)
    {
        public bool Contains(float x, float y, float z) =>
            x >= Min.X && x <= Max.X && y >= Min.Y && y <= Max.Y && z >= Min.Z && z <= Max.Z;
    }

    public sealed class BspMapData
    {
        public int MapId { get; init; }
        public string? BspPath { get; init; }
        public byte[]? RawBspBytes { get; init; }
        public List<BspSpawnPoint> Spawns { get; } = new List<BspSpawnPoint>();
        public List<BspBombSite> BombSites { get; } = new List<BspBombSite>();
        internal List<(Vector3f Position, int Team)> WeaponRechargePoints { get; } = new();

        public static BspMapData Load(int sceneId, string battleClientDir, string? projectRootOverride = null)
        {
            var data = new BspMapData { MapId = sceneId };
            var searchRoots = new List<string>();
            string? envBspDir = Environment.GetEnvironmentVariable("SSJJ_BSP_DIR");
            if (!string.IsNullOrWhiteSpace(envBspDir)) searchRoots.Add(envBspDir);
            string projectRoot = !string.IsNullOrWhiteSpace(projectRootOverride)
                ? projectRootOverride
                : ServerConfig.ResolveDefaultProjectRoot();
            searchRoots.Add(Path.Combine(projectRoot, "extracted", "bsp"));
            if (!string.IsNullOrWhiteSpace(battleClientDir))
            {
                searchRoots.Add(Path.Combine(battleClientDir, "SSJJ_BattleClient_Unity_Data", "StreamingAssets"));
            }

            var candidates = new List<string>();
            foreach (string root in searchRoots)
            {
                candidates.Add(Path.Combine(root, $"map{sceneId}", "model.bsp.raw"));
                candidates.Add(Path.Combine(root, $"map{sceneId}", "data", "model.bsp.raw.bytes"));
            }

            string? path = null;
            foreach (var c in candidates)
            {
                if (File.Exists(c)) { path = c; break; }
            }
            if (path == null)
            {
                Console.WriteLine($"[SSJJ-Server][BSP] Warning: model.bsp.raw missing for map{sceneId}");
                if (sceneId == 100001) PopulateIndustrial01Spawns(data);
                return data;
            }

            byte[] bytes = File.ReadAllBytes(path);
            var loaded = new BspMapData { MapId = sceneId, BspPath = path, RawBspBytes = bytes };
            if (sceneId == 100001)
            {
                PopulateIndustrial01Spawns(loaded);
                Console.WriteLine($"[SSJJ-Server][BSP] map{sceneId}: loaded {bytes.Length / 1024}KB WeSce mesh from {path} | spawns={loaded.Spawns.Count}");
                return loaded;
            }
            int pveRace = sceneId switch { 47 => 1001, 100002 => 10002, 100003 => 10003, _ => 0 };
            if (pveRace != 0 && GameModes.Industrial01.GetLayout(pveRace).Player is { } player)
            {
                loaded.Spawns.Add(new BspSpawnPoint { X = player.X, Y = player.Y, Z = player.Z, Yaw = player.Yaw, TeamFlag = 2 });
                Console.WriteLine($"[SSJJ-Server][BSP] map{sceneId}: loaded {bytes.Length / 1024}KB with captured PvE spawn.");
                return loaded;
            }
            if ((sceneId == 101 || sceneId == 129) && bytes.AsSpan().StartsWith("SCE"u8))
            {
                if (sceneId == 101)
                {
                    loaded.Spawns.Add(new BspSpawnPoint
                    {
                        X = 4302.48f,
                        Y = 417.97f,
                        Z = 258.58f,
                        Yaw = 0f,
                        TeamFlag = 2
                    });
                }
                else
                {
                    (float X, float Y, float Z)[] spawns129 =
                    {
                        (4681.97f, 1796.45f, 268.41f),
                        (665.54f, 2209.2f, 268.41f),
                        (3823.62f, 5104.34f, 279.05f),
                        (4847.16f, 6882.52f, 268.41f),
                        (6043.98f, 6229.81f, 268.41f),
                        (6542.11f, 2969.2f, 307.38f),
                        (2703.69f, 2209.2f, 268.41f),
                        (9618.13f, 5106.34f, 268.41f)
                    };
                    for (int i = 0; i < spawns129.Length; i++)
                    {
                        var pt = spawns129[i];
                        loaded.Spawns.Add(new BspSpawnPoint
                        {
                            X = pt.X,
                            Y = pt.Y,
                            Z = pt.Z + 32f,
                            Yaw = 180f,
                            TeamFlag = i % 2
                        });
                    }
                }
                Console.WriteLine($"[SSJJ-Server][BSP] map{sceneId}: loaded {bytes.Length / 1024}KB SCE geometry from {path} | spawns={loaded.Spawns.Count}");
                return loaded;
            }
            if (bytes.Length < 16) return loaded;

            int entOff = BitConverter.ToInt32(bytes, 8);
            int entLen = BitConverter.ToInt32(bytes, 12);
            if (entOff < 16 || entLen <= 0 || entOff > bytes.Length || entLen > bytes.Length - entOff) return loaded;

            string text = Encoding.Latin1.GetString(bytes, entOff, entLen);
            foreach (string block in text.Split('}'))
            {
                string? cls = Extract(block, "classname");
                string? origin = Extract(block, "origin");
                if (string.IsNullOrEmpty(cls) || string.IsNullOrEmpty(origin)) continue;

                string[] xyz = origin.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (xyz.Length < 3) continue;
                if (!float.TryParse(xyz[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) || !float.IsFinite(x)) continue;
                if (!float.TryParse(xyz[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) || !float.IsFinite(y)) continue;
                if (!float.TryParse(xyz[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z) || !float.IsFinite(z)) continue;

                if (cls.Contains("info_player_start", StringComparison.OrdinalIgnoreCase))
                {
                    float yaw = 90f;
                    string? ys = Extract(block, "yaw");
                    if (!string.IsNullOrEmpty(ys) && float.TryParse(ys, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedYaw) && float.IsFinite(parsedYaw))
                    {
                        yaw = parsedYaw;
                    }
                    int teamFlag = cls.Contains("CT", StringComparison.OrdinalIgnoreCase) ? 1
                                 : (cls.Contains("_I", StringComparison.OrdinalIgnoreCase) ? 2 : 0);
                    loaded.Spawns.Add(new BspSpawnPoint { X = x, Y = y, Z = z, Yaw = yaw, TeamFlag = teamFlag });
                }
                else if (cls.StartsWith("recharge_weapon_buf", StringComparison.OrdinalIgnoreCase))
                {
                    int team = cls.EndsWith("_T", StringComparison.OrdinalIgnoreCase) ? 1
                        : cls.EndsWith("_CT", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
                    loaded.WeaponRechargePoints.Add((new Vector3f(x, y, z), team));
                }
                else if (cls.Equals("Info_Point_Break", StringComparison.OrdinalIgnoreCase))
                {
                    float radius = 180f;
                    string? rs = Extract(block, "radius");
                    if (!string.IsNullOrEmpty(rs) && float.TryParse(rs, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedR) && float.IsFinite(parsedR) && parsedR > 30f)
                    {
                        radius = parsedR;
                    }
                    loaded.BombSites.Add(new BspBombSite { X = x, Y = y, Z = z, Radius = radius });
                    Console.WriteLine($"[SSJJ-Server][BSP] map{sceneId} BombSite[{loaded.BombSites.Count - 1}] = ({x:F0},{y:F0},{z:F0}) r={radius:F0}");
                }
            }

            Console.WriteLine($"[SSJJ-Server][BSP] map{sceneId}: loaded {bytes.Length / 1024}KB from {path} | spawns={loaded.Spawns.Count} bombSites={loaded.BombSites.Count}");
            return loaded;
        }

        internal static float[]? GetObfuscatorSeed(int sceneId) => sceneId switch
        {
            47 => new float[] { -3964f, -3831f, -5521f },
            101 => new float[] { -2067f, -3646f, -4716f },
            129 => new float[] { -5338f, -3101f, -5077f },
            100001 => new float[] { -4392f, -4944f, -3319f },
            100002 => new float[] { -5596f, -2712f, -5784f },
            _ => null
        };

        internal string? GetLaunchError(int raceType)
        {
            if (RawBspBytes is not { Length: >= 16 })
                return $"map{MapId} has no readable BSP for its exact scene ID.";
            if (Spawns.Count == 0)
                return $"map{MapId} contains no valid player spawn points.";
            if (!ServerConfig.IsFreeForAll(raceType) && !ServerConfig.IsPve(raceType)
                && (!Spawns.Any(spawn => spawn.TeamFlag == 0) || !Spawns.Any(spawn => spawn.TeamFlag == 1)))
                return $"map{MapId} must contain both team spawn pools for race_type={raceType}.";
            if (BattleCapabilities.Current.FindMode(raceType)?.RequiresBombsites == true && BombSites.Count == 0)
                return $"map{MapId} has no valid C4 bombsites for race_type={raceType}.";
            return null;
        }

        public BspSpawnPoint PickSpawn(int team, int index, bool freeForAll)
        {
            List<BspSpawnPoint> pool;
            if (freeForAll)
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 2);
                if (pool.Count == 0) pool = Spawns;
            }
            else if (team == 2)
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 1);
                if (pool.Count == 0) pool = Spawns;
            }
            else
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 0);
                if (pool.Count == 0) pool = Spawns;
            }

            if (pool.Count > 0)
            {
                return pool[Math.Abs(index) % pool.Count];
            }

            return team == 2
                ? new BspSpawnPoint { X = 3683.00f, Y = 5491.48f, Z = 119.38f, Yaw = -90f, TeamFlag = 1 }
                : new BspSpawnPoint { X = 3896.36f, Y = 1254.76f, Z = 119.38f, Yaw = 90f, TeamFlag = 0 };
        }

        /// <summary>
        /// 从本阵营/FFA 出生点池中随机挑选一个远离当前已占用实体的安全出生点（先保随机性与安全间距，避免同点扎堆和贴脸出生）
        /// </summary>
        public BspSpawnPoint PickDispersedSpawn(
            int team,
            bool freeForAll,
            IReadOnlyList<(float X, float Y, float Z, int Team)>? occupied,
            Random? rng = null,
            float minSafeDist = 160f,
            float enemyDangerDist = 450f)
        {
            List<BspSpawnPoint> pool;
            if (freeForAll)
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 2);
                if (pool.Count == 0) pool = Spawns;
            }
            else if (team == 2)
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 1);
                if (pool.Count == 0) pool = Spawns;
            }
            else
            {
                pool = Spawns.FindAll(s => s.TeamFlag == 0);
                if (pool.Count == 0) pool = Spawns;
            }

            if (pool.Count == 0)
            {
                return team == 2
                    ? new BspSpawnPoint { X = 3683.00f, Y = 5491.48f, Z = 119.38f, Yaw = -90f, TeamFlag = 1 }
                    : new BspSpawnPoint { X = 3896.36f, Y = 1254.76f, Z = 119.38f, Yaw = 90f, TeamFlag = 0 };
            }

            rng ??= Random.Shared;
            if (pool.Count == 1 || occupied == null || occupied.Count == 0)
            {
                return pool[rng.Next(pool.Count)];
            }

            var tierWideSafe = new List<BspSpawnPoint>();
            var tierSafe = new List<BspSpawnPoint>();
            var tierNoOverlap = new List<(BspSpawnPoint Sp, float MinEnemyDist, float MinAllDist)>();
            BspSpawnPoint bestFallback = pool[0];
            float bestFallbackScore = float.NegativeInfinity;

            for (int i = 0; i < pool.Count; i++)
            {
                var sp = pool[i];
                float minAllDist = float.MaxValue;
                float minEnemyDist = float.MaxValue;

                for (int j = 0; j < occupied.Count; j++)
                {
                    var occ = occupied[j];
                    if (Math.Abs(occ.Z - sp.Z) > 220f) continue;
                    float dx = occ.X - sp.X;
                    float dy = occ.Y - sp.Y;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d < minAllDist) minAllDist = d;
                    if ((freeForAll || occ.Team != team) && d < minEnemyDist) minEnemyDist = d;
                }

                if (minAllDist >= 260f && minEnemyDist >= enemyDangerDist)
                {
                    tierWideSafe.Add(sp);
                }
                else if (minAllDist >= minSafeDist && minEnemyDist >= enemyDangerDist)
                {
                    tierSafe.Add(sp);
                }
                else if (minAllDist >= minSafeDist)
                {
                    tierNoOverlap.Add((sp, minEnemyDist, minAllDist));
                }

                float fallbackScore = minAllDist + (float)rng.NextDouble() * 20f;
                if (fallbackScore > bestFallbackScore)
                {
                    bestFallbackScore = fallbackScore;
                    bestFallback = sp;
                }
            }

            if (tierWideSafe.Count > 0) return tierWideSafe[rng.Next(tierWideSafe.Count)];
            if (tierSafe.Count > 0) return tierSafe[rng.Next(tierSafe.Count)];
            if (tierNoOverlap.Count > 0)
            {
                tierNoOverlap.Sort((a, b) => b.MinEnemyDist.CompareTo(a.MinEnemyDist));
                int pickRange = Math.Min(3, tierNoOverlap.Count);
                return tierNoOverlap[rng.Next(pickRange)].Sp;
            }
            return bestFallback;
        }

        public SpawnBounds GetLoadoutBounds(BspSpawnPoint spawn, float groundZ, bool freeForAll)
        {
            var min = new Vector3f(spawn.X, spawn.Y, Math.Min(spawn.Z, groundZ));
            var max = new Vector3f(spawn.X, spawn.Y, Math.Max(spawn.Z, groundZ));
            if (!freeForAll)
            {
                foreach (var point in Spawns)
                {
                    if (point.TeamFlag != spawn.TeamFlag) continue;
                    var origin = new Vector3f(point.X, point.Y, point.Z);
                    min = Vector3f.Min(min, origin);
                    max = Vector3f.Max(max, origin);
                }
            }
            var padding = new Vector3f(Quake3Pmove.PlayerRadius, Quake3Pmove.PlayerRadius, G_Active.STAND_VIEW_HEIGHT);
            return new SpawnBounds(min - padding, max + padding);
        }

        private static void PopulateIndustrial01Spawns(BspMapData target)
        {
            // Authentic player spawn from industrial_01.pcapng (Seq 1, Id=1, floor Z=519.8)
            target.Spawns.Add(new BspSpawnPoint { X = 7509.20f, Y = 1409.09f, Z = 522.0f, Yaw = 180.0f, TeamFlag = 0 });
        }

        private static string? Extract(string block, string key)
        {
            var m = Regex.Match(block, "\"" + Regex.Escape(key) + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }
    }
}

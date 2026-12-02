using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots
{
    internal enum TacticalGoalKind
    {
        AdvanceLane,
        SpawnCamp,
        HoldMid,
        DefensiveHold,
        HighGround,
        Hotspot,
        Flank
    }

    internal readonly struct TacticalGoal
    {
        public Vector3f Position { get; }
        public Vector3f WatchPos { get; }
        public int NodeIdx { get; }
        public TacticalGoalKind Kind { get; }
        public bool IsHoldable =>
            Kind == TacticalGoalKind.SpawnCamp ||
            Kind == TacticalGoalKind.HoldMid ||
            Kind == TacticalGoalKind.DefensiveHold ||
            Kind == TacticalGoalKind.HighGround;

        public TacticalGoal(Vector3f position, Vector3f watchPos, int nodeIdx, TacticalGoalKind kind)
        {
            Position = position;
            WatchPos = watchPos;
            NodeIdx = nodeIdx;
            Kind = kind;
        }
    }

    /// <summary>
    /// 团队/个人战术协调器（Step A.2）：
    /// 1) 零配置生成 SpawnCamp / DefensiveHold（中后场掩体架点）/ HighGround（高台视野点）/ Lane & Flank 候选池
    /// 2) 接入 WeaponArchetypeBaseline 选点权重
    /// 3) 热区封顶 1.5 + 写入即缓存 NodeIdx + 人数自适应响应硬上限
    /// 4) 零配置三扇区超额分流与两档队友间距扣分（支持 4v4 / 6v6 / 8v8 / 1v15 FFA）
    /// </summary>
    public sealed class BotTacticalCoordinator
    {
        private const int HotspotTtlMs = 12_000;
        private const int MaxHotspots = 24;

        private readonly struct CandidateSpot
        {
            public readonly int NodeIdx;
            public readonly Vector3f Position;
            public readonly Vector3f WatchPos;
            public readonly TacticalGoalKind Kind;
            public readonly float BasePreference;

            public CandidateSpot(int nodeIdx, Vector3f position, Vector3f watchPos, TacticalGoalKind kind, float basePreference)
            {
                NodeIdx = nodeIdx;
                Position = position;
                WatchPos = watchPos;
                Kind = kind;
                BasePreference = basePreference;
            }
        }

        private readonly struct TeamAxis
        {
            public readonly Vector3f Origin;
            public readonly float PerpX;
            public readonly float PerpY;
            public readonly float SectorThreshold;

            public TeamAxis(Vector3f origin, float perpX, float perpY, float sectorThreshold)
            {
                Origin = origin;
                PerpX = perpX;
                PerpY = perpY;
                SectorThreshold = sectorThreshold;
            }
        }

        private sealed class CombatHotspot
        {
            public Vector3f Position;
            public int NodeIdx;
            public int LastSeenMs;
            public float Weight;
        }

        private sealed class BotAssignment
        {
            public int BotId;
            public int Team;
            public int NodeIdx;
            public int Sector;
            public Vector3f Position;
            public bool IsSpawnCamp;
            public float CampPreference;
            public bool InCombat;
            public bool SlotReleased;
        }

        private BspMapData? _bsp;
        private BspNavGraph? _nav;
        private bool _isFreeForAll;

        private readonly Dictionary<int, List<CandidateSpot>> _spawnCampCandidates = new()
        {
            [1] = new List<CandidateSpot>(),
            [2] = new List<CandidateSpot>()
        };
        private readonly Dictionary<int, List<CandidateSpot>> _defensiveHoldCandidates = new()
        {
            [1] = new List<CandidateSpot>(),
            [2] = new List<CandidateSpot>()
        };
        private readonly Dictionary<int, List<CandidateSpot>> _highGroundCandidates = new()
        {
            [1] = new List<CandidateSpot>(),
            [2] = new List<CandidateSpot>()
        };
        private readonly Dictionary<int, List<CandidateSpot>> _laneAndFlankCandidates = new()
        {
            [1] = new List<CandidateSpot>(),
            [2] = new List<CandidateSpot>()
        };
        private readonly List<CandidateSpot> _ffaBaseCandidates = new List<CandidateSpot>();
        private readonly List<CandidateSpot> _ffaDefensiveCandidates = new List<CandidateSpot>();
        private readonly List<CandidateSpot> _ffaHighGroundCandidates = new List<CandidateSpot>();

        private readonly Dictionary<int, Vector3f> _teamCentroid = new Dictionary<int, Vector3f>();
        private readonly Dictionary<int, TeamAxis> _teamAxes = new Dictionary<int, TeamAxis>();
        private readonly List<CombatHotspot> _hotspots = new List<CombatHotspot>();
        private readonly Dictionary<int, BotAssignment> _assignments = new Dictionary<int, BotAssignment>();
        private readonly Dictionary<int, List<(int BotId, Vector3f Pos)>> _liveTeamPositions = new Dictionary<int, List<(int, Vector3f)>>();
        private readonly Dictionary<int, int> _teamBotCounts = new Dictionary<int, int>();
        private int _totalLiveBots;

        public int HighGroundSpotCount { get; private set; }
        public int DefensiveSpotCount { get; private set; }

        public void Initialize(BspMapData bsp, OfficialPhysicsWorld physics, BspNavGraph nav, MapHints? hints, bool isFreeForAll)
        {
            _bsp = bsp;
            _nav = nav;
            _isFreeForAll = isFreeForAll;
            _spawnCampCandidates[1].Clear();
            _spawnCampCandidates[2].Clear();
            _defensiveHoldCandidates[1].Clear();
            _defensiveHoldCandidates[2].Clear();
            _highGroundCandidates[1].Clear();
            _highGroundCandidates[2].Clear();
            _laneAndFlankCandidates[1].Clear();
            _laneAndFlankCandidates[2].Clear();
            _ffaBaseCandidates.Clear();
            _ffaDefensiveCandidates.Clear();
            _ffaHighGroundCandidates.Clear();
            _teamCentroid.Clear();
            _teamAxes.Clear();
            _hotspots.Clear();
            _assignments.Clear();
            HighGroundSpotCount = 0;
            DefensiveSpotCount = 0;

            var team1Spawns = new List<Vector3f>();
            var team2Spawns = new List<Vector3f>();
            var allSpawns = new List<Vector3f>();

            foreach (var sp in bsp.Spawns)
            {
                var pt = new Vector3f(sp.X, sp.Y, sp.Z);
                allSpawns.Add(pt);
                if (sp.TeamFlag == 0) team1Spawns.Add(pt);
                else if (sp.TeamFlag == 1) team2Spawns.Add(pt);
            }

            if (team1Spawns.Count > 0) _teamCentroid[1] = ComputeCentroid(team1Spawns);
            if (team2Spawns.Count > 0) _teamCentroid[2] = ComputeCentroid(team2Spawns);

            if (nav.NodeCount == 0) return;

            float avgSpawnZ = nav.AvgSpawnZ;

            if (isFreeForAll)
            {
                BuildFfaCandidates(allSpawns, hints, physics, nav, avgSpawnZ);
                HighGroundSpotCount = _ffaHighGroundCandidates.Count;
                DefensiveSpotCount = _ffaDefensiveCandidates.Count;
                Console.WriteLine($"[SSJJ-Server][TACTICAL] map{bsp.MapId} FFA tactical pools: base={_ffaBaseCandidates.Count} highGround={HighGroundSpotCount} defensive={DefensiveSpotCount}");
                return;
            }

            BuildTeamSpawnCampCandidates(1, team2Spawns, physics, nav);
            BuildTeamSpawnCampCandidates(2, team1Spawns, physics, nav);
            BuildTeamLaneAndFlankCandidates(1, team1Spawns, team2Spawns, hints, nav);
            BuildTeamLaneAndFlankCandidates(2, team2Spawns, team1Spawns, hints, nav);
            BuildTeamDefensiveHoldCandidates(1, team1Spawns, team2Spawns, physics, nav);
            BuildTeamDefensiveHoldCandidates(2, team2Spawns, team1Spawns, physics, nav);
            BuildTeamHighGroundCandidates(1, team1Spawns, team2Spawns, physics, nav, avgSpawnZ);
            BuildTeamHighGroundCandidates(2, team2Spawns, team1Spawns, physics, nav, avgSpawnZ);

            HighGroundSpotCount = _highGroundCandidates[1].Count + _highGroundCandidates[2].Count;
            DefensiveSpotCount = _defensiveHoldCandidates[1].Count + _defensiveHoldCandidates[2].Count;
            Console.WriteLine(
                $"[SSJJ-Server][TACTICAL] map{bsp.MapId} tactical pools: highGround={HighGroundSpotCount} defensive={DefensiveSpotCount} spawnCamp={_spawnCampCandidates[1].Count + _spawnCampCandidates[2].Count}");
        }

        private static bool HasEyeLos(OfficialPhysicsWorld physics, float x1, float y1, float z1, float x2, float y2, float z2)
        {
            return !physics.IsReady || physics.TraceRayClear(x1, y1, z1 + 145f, x2, y2, z2 + 145f, out _);
        }

        private void BuildFfaCandidates(List<Vector3f> allSpawns, MapHints? hints, OfficialPhysicsWorld physics, BspNavGraph nav, float avgSpawnZ)
        {
            foreach (var sp in allSpawns)
            {
                int idx = nav.FindNearestNode(sp.X, sp.Y, sp.Z);
                if (idx >= 0 && nav.TryGetNode(idx, out var node))
                {
                    AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(idx, new Vector3f(node.X, node.Y, node.Z), sp, TacticalGoalKind.AdvanceLane, 0.72f), 240f);
                }
            }
            if (hints != null)
            {
                foreach (var hs in hints.Hotspots)
                {
                    if (!hs.IsValid) continue;
                    int idx = nav.FindNearestNode(hs.Pos[0], hs.Pos[1], hs.Pos[2]);
                    if (idx >= 0 && nav.TryGetNode(idx, out var node))
                    {
                        var pos = new Vector3f(node.X, node.Y, node.Z);
                        AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(idx, pos, pos, TacticalGoalKind.HoldMid, 0.78f + Math.Clamp(hs.Weight, 0f, 1.5f) * 0.2f), 240f);
                    }
                }
            }
            int step = Math.Max(1, nav.Nodes.Count / 18);
            for (int i = 0; i < nav.Nodes.Count; i += step)
            {
                var n = nav.Nodes[i];
                var pos = new Vector3f(n.X, n.Y, n.Z);
                AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(n.Index, pos, pos, TacticalGoalKind.Flank, 0.64f), 380f);
            }

            var watchSamples = SamplePoints(allSpawns, 8);
            if (watchSamples.Count == 0) return;

            var scoredHigh = new List<(CandidateSpot Spot, float Score)>();
            var scoredDef = new List<(CandidateSpot Spot, float Score)>();
            var nodes = nav.Nodes;

            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.Z >= avgSpawnZ + 120f)
                {
                    int losCount = 0;
                    Vector3f firstWatch = watchSamples[0];
                    for (int w = 0; w < watchSamples.Count; w++)
                    {
                        var wp = watchSamples[w];
                        if (HasEyeLos(physics, n.X, n.Y, n.Z, wp.X, wp.Y, wp.Z))
                        {
                            if (losCount == 0) firstWatch = wp;
                            losCount++;
                        }
                    }
                    if (losCount >= 1)
                    {
                        float pref = 0.88f + Math.Min(0.24f, losCount * 0.06f);
                        float rank = losCount * 0.25f + (n.Z - avgSpawnZ) / 600f;
                        scoredHigh.Add((new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), firstWatch, TacticalGoalKind.HighGround, pref), rank));
                    }
                }
                else if (n.Neighbors.Count > 0)
                {
                    var watch = watchSamples[i % watchSamples.Count];
                    float d2 = Dist2D(new Vector3f(n.X, n.Y, n.Z), watch);
                    if (d2 >= 700f && d2 <= 2200f && HasEyeLos(physics, n.X, n.Y, n.Z, watch.X, watch.Y, watch.Z))
                    {
                        bool hasCoverNb = false;
                        for (int k = 0; k < n.Neighbors.Count; k++)
                        {
                            var nb = nodes[n.Neighbors[k]];
                            if (!HasEyeLos(physics, nb.X, nb.Y, nb.Z, watch.X, watch.Y, watch.Z))
                            {
                                hasCoverNb = true;
                                break;
                            }
                        }
                        if (hasCoverNb)
                        {
                            scoredDef.Add((new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), watch, TacticalGoalKind.DefensiveHold, 0.84f), 1.0f));
                        }
                    }
                }
            }

            scoredHigh.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (int i = 0; i < scoredHigh.Count && _ffaHighGroundCandidates.Count < 12; i++)
            {
                AddDedupCandidate(_ffaHighGroundCandidates, scoredHigh[i].Spot, 240f);
            }
            for (int i = 0; i < scoredDef.Count && _ffaDefensiveCandidates.Count < 12; i++)
            {
                AddDedupCandidate(_ffaDefensiveCandidates, scoredDef[i].Spot, 240f);
            }
        }

        private void BuildTeamSpawnCampCandidates(int team, List<Vector3f> enemySpawns, OfficialPhysicsWorld physics, BspNavGraph nav)
        {
            if (enemySpawns.Count == 0 || nav.Nodes.Count == 0) return;

            var list = _spawnCampCandidates[team];
            var nodes = nav.Nodes;

            foreach (var sp in enemySpawns)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    var n = nodes[i];
                    if (Math.Abs(n.Z - sp.Z) > 400f) continue;
                    float dx = n.X - sp.X;
                    float dy = n.Y - sp.Y;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < 600f * 600f || distSq > 1200f * 1200f) continue;

                    bool hasLos = HasEyeLos(physics, n.X, n.Y, n.Z, sp.X, sp.Y, sp.Z);
                    if (!hasLos)
                    {
                        for (int k = 0; k < n.Neighbors.Count; k++)
                        {
                            var nb = nodes[n.Neighbors[k]];
                            if (HasEyeLos(physics, nb.X, nb.Y, nb.Z, sp.X, sp.Y, sp.Z))
                            {
                                hasLos = true;
                                break;
                            }
                        }
                    }

                    if (!hasLos) continue;
                    var spotPos = new Vector3f(n.X, n.Y, n.Z);
                    float dist = MathF.Sqrt(distSq);
                    float pref = 0.96f + (1f - Math.Abs(dist - 880f) / 400f) * 0.22f;
                    AddDedupCandidate(list, new CandidateSpot(n.Index, spotPos, sp, TacticalGoalKind.SpawnCamp, pref), 240f);
                }
            }

            if (list.Count == 0)
            {
                foreach (var sp in enemySpawns)
                {
                    int bestIdx = -1;
                    float bestScore = float.MaxValue;
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        var n = nodes[i];
                        float dx = n.X - sp.X;
                        float dy = n.Y - sp.Y;
                        float d = MathF.Sqrt(dx * dx + dy * dy);
                        if (d > 1400f) continue;
                        float score = d < 400f ? (400f - d) * 3f : Math.Abs(d - 850f);
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestIdx = n.Index;
                        }
                    }
                    if (bestIdx >= 0)
                    {
                        var n = nodes[bestIdx];
                        AddDedupCandidate(list, new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), sp, TacticalGoalKind.SpawnCamp, 0.85f), 240f);
                    }
                }
            }
        }

        private void BuildTeamLaneAndFlankCandidates(
            int team,
            List<Vector3f> ownSpawns,
            List<Vector3f> enemySpawns,
            MapHints? hints,
            BspNavGraph nav)
        {
            var list = _laneAndFlankCandidates[team];
            if (enemySpawns.Count == 0 || nav.Nodes.Count == 0) return;

            Vector3f ownCenter = ownSpawns.Count > 0 ? ComputeCentroid(ownSpawns) : ComputeCentroid(enemySpawns);
            Vector3f enemyCenter = ComputeCentroid(enemySpawns);
            Vector3f mid = new Vector3f((ownCenter.X + enemyCenter.X) * 0.5f, (ownCenter.Y + enemyCenter.Y) * 0.5f, (ownCenter.Z + enemyCenter.Z) * 0.5f);

            float axisX = enemyCenter.X - ownCenter.X;
            float axisY = enemyCenter.Y - ownCenter.Y;
            float axisLen = MathF.Max(1f, MathF.Sqrt(axisX * axisX + axisY * axisY));
            float perpX = -axisY / axisLen;
            float perpY = axisX / axisLen;

            float minLat = 0f, maxLat = 0f;
            for (int i = 0; i < nav.Nodes.Count; i++)
            {
                var n = nav.Nodes[i];
                float lat = (n.X - ownCenter.X) * perpX + (n.Y - ownCenter.Y) * perpY;
                if (lat < minLat) minLat = lat;
                if (lat > maxLat) maxLat = lat;
            }
            float lateralSpan = maxLat - minLat;
            float threshold = Math.Clamp(lateralSpan * 0.16f, 260f, 850f);
            _teamAxes[team] = new TeamAxis(ownCenter, perpX, perpY, threshold);

            void AddProjected(Vector3f pt, Vector3f watch, TacticalGoalKind kind, float pref, float dedupRadius = 240f)
            {
                int idx = nav.FindNearestNode(pt.X, pt.Y, pt.Z);
                if (idx < 0 || !nav.TryGetNode(idx, out var n)) return;
                AddDedupCandidate(list, new CandidateSpot(idx, new Vector3f(n.X, n.Y, n.Z), watch, kind, pref), dedupRadius);
            }

            AddProjected(mid, enemyCenter, TacticalGoalKind.HoldMid, 0.80f);
            float flankOffset = Math.Clamp(axisLen * 0.35f, 450f, 1600f);
            AddProjected(new Vector3f(mid.X + perpX * flankOffset, mid.Y + perpY * flankOffset, mid.Z), enemyCenter, TacticalGoalKind.Flank, 0.82f);
            AddProjected(new Vector3f(mid.X - perpX * flankOffset, mid.Y - perpY * flankOffset, mid.Z), enemyCenter, TacticalGoalKind.Flank, 0.82f);

            // 左右翼靠近敌侧各增补一处侧切推进锚点，强化三路分流
            Vector3f fwdMid = new Vector3f(ownCenter.X + axisX * 0.68f, ownCenter.Y + axisY * 0.68f, mid.Z);
            AddProjected(new Vector3f(fwdMid.X + perpX * flankOffset * 0.75f, fwdMid.Y + perpY * flankOffset * 0.75f, fwdMid.Z), enemyCenter, TacticalGoalKind.Flank, 0.80f);
            AddProjected(new Vector3f(fwdMid.X - perpX * flankOffset * 0.75f, fwdMid.Y - perpY * flankOffset * 0.75f, fwdMid.Z), enemyCenter, TacticalGoalKind.Flank, 0.80f);

            foreach (var sp in enemySpawns)
            {
                AddProjected(sp, sp, TacticalGoalKind.AdvanceLane, 0.80f);
                float dx = ownCenter.X - sp.X;
                float dy = ownCenter.Y - sp.Y;
                float d = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
                if (d > 1400f)
                {
                    float pull = Math.Min(1350f, d * 0.38f);
                    AddProjected(new Vector3f(sp.X + dx / d * pull, sp.Y + dy / d * pull, sp.Z), sp, TacticalGoalKind.HoldMid, 0.76f);
                }
            }

            if (_bsp != null)
            {
                foreach (var bs in _bsp.BombSites)
                {
                    AddProjected(new Vector3f(bs.X, bs.Y, bs.Z), enemyCenter, TacticalGoalKind.HoldMid, 0.80f);
                }
            }

            if (hints != null)
            {
                foreach (var hs in hints.Hotspots)
                {
                    if (!hs.IsValid) continue;
                    var kind = hs.Tag.Contains("flank", StringComparison.OrdinalIgnoreCase) ? TacticalGoalKind.Flank : TacticalGoalKind.HoldMid;
                    AddProjected(new Vector3f(hs.Pos[0], hs.Pos[1], hs.Pos[2]), enemyCenter, kind, 0.78f + Math.Clamp(hs.Weight, 0f, 1.5f) * 0.2f);
                }
            }
        }

        private void BuildTeamDefensiveHoldCandidates(
            int team,
            List<Vector3f> ownSpawns,
            List<Vector3f> enemySpawns,
            OfficialPhysicsWorld physics,
            BspNavGraph nav)
        {
            if (enemySpawns.Count == 0 || nav.Nodes.Count == 0) return;

            var list = _defensiveHoldCandidates[team];
            Vector3f ownCenter = ownSpawns.Count > 0 ? ComputeCentroid(ownSpawns) : ComputeCentroid(enemySpawns);
            Vector3f enemyCenter = ComputeCentroid(enemySpawns);
            Vector3f mid = new Vector3f((ownCenter.X + enemyCenter.X) * 0.5f, (ownCenter.Y + enemyCenter.Y) * 0.5f, (ownCenter.Z + enemyCenter.Z) * 0.5f);

            float axisX = enemyCenter.X - ownCenter.X;
            float axisY = enemyCenter.Y - ownCenter.Y;
            float axisLenSq = MathF.Max(1f, axisX * axisX + axisY * axisY);

            var watchTargets = new List<Vector3f> { mid, enemyCenter };
            var sampledEnemy = SamplePoints(enemySpawns, 3);
            for (int i = 0; i < sampledEnemy.Count; i++) watchTargets.Add(sampledEnemy[i]);

            var nodes = nav.Nodes;
            var scored = new List<(CandidateSpot Spot, float Score)>();

            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.Neighbors.Count == 0) continue;
                float t = ((n.X - ownCenter.X) * axisX + (n.Y - ownCenter.Y) * axisY) / axisLenSq;
                if (t < 0.22f || t > 0.58f) continue;

                // 检查是否具备“自身对敌向通视 + 至少1个1跳邻格无直视（天然掩体）”
                Vector3f? observedTarget = null;
                for (int w = 0; w < watchTargets.Count; w++)
                {
                    var wt = watchTargets[w];
                    if (HasEyeLos(physics, n.X, n.Y, n.Z, wt.X, wt.Y, wt.Z))
                    {
                        observedTarget = wt;
                        break;
                    }
                }
                if (!observedTarget.HasValue) continue;

                var watch = observedTarget.Value;
                bool hasCoverNeighbor = false;
                for (int k = 0; k < n.Neighbors.Count; k++)
                {
                    var nb = nodes[n.Neighbors[k]];
                    if (!HasEyeLos(physics, nb.X, nb.Y, nb.Z, watch.X, watch.Y, watch.Z))
                    {
                        hasCoverNeighbor = true;
                        break;
                    }
                }
                if (!hasCoverNeighbor) continue;

                float idealPenalty = Math.Abs(t - 0.42f);
                float rank = 1.0f - idealPenalty + (n.Z >= nav.AvgSpawnZ + 80f ? 0.20f : 0f);
                scored.Add((new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), watch, TacticalGoalKind.DefensiveHold, 0.86f), rank));
            }

            scored.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (int i = 0; i < scored.Count && list.Count < 12; i++)
            {
                AddDedupCandidate(list, scored[i].Spot, 240f);
            }
        }

        private void BuildTeamHighGroundCandidates(
            int team,
            List<Vector3f> ownSpawns,
            List<Vector3f> enemySpawns,
            OfficialPhysicsWorld physics,
            BspNavGraph nav,
            float avgSpawnZ)
        {
            if (enemySpawns.Count == 0 || nav.Nodes.Count == 0) return;

            var list = _highGroundCandidates[team];
            Vector3f ownCenter = ownSpawns.Count > 0 ? ComputeCentroid(ownSpawns) : ComputeCentroid(enemySpawns);
            Vector3f enemyCenter = ComputeCentroid(enemySpawns);
            Vector3f mid = new Vector3f((ownCenter.X + enemyCenter.X) * 0.5f, (ownCenter.Y + enemyCenter.Y) * 0.5f, (ownCenter.Z + enemyCenter.Z) * 0.5f);

            var watchSamples = SamplePoints(enemySpawns, 7);
            watchSamples.Add(mid);

            var nodes = nav.Nodes;
            var scored = new List<(CandidateSpot Spot, float Score)>();

            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                if (n.Z < avgSpawnZ + 120f) continue;

                int losCount = 0;
                Vector3f firstWatch = enemyCenter;
                for (int w = 0; w < watchSamples.Count; w++)
                {
                    var wt = watchSamples[w];
                    if (HasEyeLos(physics, n.X, n.Y, n.Z, wt.X, wt.Y, wt.Z))
                    {
                        if (losCount == 0) firstWatch = wt;
                        losCount++;
                    }
                }
                if (losCount < 1) continue;

                float pref = 0.88f + Math.Min(0.24f, losCount * 0.06f);
                float rank = losCount * 0.25f + (n.Z - avgSpawnZ) / 600f;
                scored.Add((new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), firstWatch, TacticalGoalKind.HighGround, pref), rank));
            }

            scored.Sort((a, b) => b.Score.CompareTo(a.Score));
            for (int i = 0; i < scored.Count && list.Count < 12; i++)
            {
                AddDedupCandidate(list, scored[i].Spot, 240f);
            }
        }

        public void BeginTick(List<PlayerBasicInfo> allEntities, int serverTimeMs)
        {
            for (int i = _hotspots.Count - 1; i >= 0; i--)
            {
                if (serverTimeMs - _hotspots[i].LastSeenMs > HotspotTtlMs)
                {
                    _hotspots.RemoveAt(i);
                }
            }

            _liveTeamPositions.Clear();
            _teamBotCounts.Clear();
            _totalLiveBots = 0;
            var liveBotIds = new HashSet<int>();

            for (int i = 0; i < allEntities.Count; i++)
            {
                var p = allEntities[i];
                if (p.IsDead) continue;

                if (!_liveTeamPositions.TryGetValue(p.Team, out var teamList))
                {
                    teamList = new List<(int, Vector3f)>();
                    _liveTeamPositions[p.Team] = teamList;
                }
                teamList.Add((p.Id, new Vector3f(p.PosX, p.PosY, p.PosZ)));

                if (p.IsBot)
                {
                    liveBotIds.Add(p.Id);
                    _totalLiveBots++;
                    _teamBotCounts[p.Team] = _teamBotCounts.GetValueOrDefault(p.Team) + 1;
                }
            }

            if (_assignments.Count > 0)
            {
                var toRemove = new List<int>();
                foreach (var kv in _assignments)
                {
                    if (!liveBotIds.Contains(kv.Key)) toRemove.Add(kv.Key);
                }
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _assignments.Remove(toRemove[i]);
                }
            }
        }

        public void RecordCombatEvent(int serverTimeMs, float x, float y, float z, float weight = 1.0f)
        {
            for (int i = 0; i < _hotspots.Count; i++)
            {
                var h = _hotspots[i];
                float dx = h.Position.X - x;
                float dy = h.Position.Y - y;
                if (dx * dx + dy * dy <= 350f * 350f)
                {
                    h.Position = new Vector3f((h.Position.X + x) * 0.5f, (h.Position.Y + y) * 0.5f, (h.Position.Z + z) * 0.5f);
                    h.NodeIdx = _nav != null && _nav.NodeCount > 0 ? _nav.FindNearestNode(h.Position.X, h.Position.Y, h.Position.Z) : -1;
                    h.LastSeenMs = serverTimeMs;
                    h.Weight = MathF.Min(1.5f, h.Weight + weight * 0.35f);
                    return;
                }
            }

            if (_hotspots.Count >= MaxHotspots)
            {
                int oldestIdx = 0;
                for (int i = 1; i < _hotspots.Count; i++)
                {
                    if (_hotspots[i].LastSeenMs < _hotspots[oldestIdx].LastSeenMs) oldestIdx = i;
                }
                _hotspots.RemoveAt(oldestIdx);
            }

            int cachedNode = _nav != null && _nav.NodeCount > 0 ? _nav.FindNearestNode(x, y, z) : -1;
            _hotspots.Add(new CombatHotspot
            {
                Position = new Vector3f(x, y, z),
                NodeIdx = cachedNode,
                LastSeenMs = serverTimeMs,
                Weight = Math.Clamp(weight, 0.3f, 1.5f)
            });
        }

        public int MaxSpawnCampers(int team)
        {
            int count = _teamBotCounts.GetValueOrDefault(team, 1);
            return Math.Clamp((int)MathF.Ceiling(count * 0.35f), 1, 3);
        }

        public int MaxHotspotResponders(int team)
        {
            if (_isFreeForAll) return Math.Clamp(_totalLiveBots / 4, 2, 4);
            int count = _teamBotCounts.GetValueOrDefault(team, 1);
            return Math.Clamp((int)MathF.Ceiling(count * 0.30f), 1, 3);
        }

        public void SetBotCombatState(int botId, bool inCombat)
        {
            if (_assignments.TryGetValue(botId, out var a))
            {
                a.InCombat = inCombat;
            }
        }

        public void ReleaseAssignment(int botId)
        {
            _assignments.Remove(botId);
        }

        public bool IsSlotReleased(int botId)
        {
            return _assignments.TryGetValue(botId, out var a) && a.SlotReleased;
        }

        internal TacticalGoal RequestGoal(
            BotAgent bot,
            WeaponArchetypeBaseline baseline,
            float campPreference,
            float holdPreference,
            float flankChance,
            bool allowSpawnCamp,
            bool isFlankSweep,
            int respawnCount,
            Vector3f? avoidPos,
            HashSet<int> blacklistedNodes,
            Random rng,
            int serverTimeMs)
        {
            if (_nav == null || _nav.NodeCount == 0)
            {
                return new TacticalGoal(new Vector3f(bot.Snap.PosX, bot.Snap.PosY, bot.Snap.PosZ),
                    new Vector3f(bot.Snap.PosX, bot.Snap.PosY, bot.Snap.PosZ), -1, TacticalGoalKind.AdvanceLane);
            }

            var selfPos = new Vector3f(bot.Snap.PosX, bot.Snap.PosY, bot.Snap.PosZ);

            if (_isFreeForAll)
            {
                return SelectFfaGoal(bot, selfPos, baseline, holdPreference, flankChance, isFlankSweep, avoidPos, blacklistedNodes, rng, serverTimeMs);
            }

            int team = bot.Team;
            int enemyTeam = team == 1 ? 2 : 1;
            Vector3f enemyCenter = _teamCentroid.TryGetValue(enemyTeam, out var ec) ? ec : selfPos;

            var campPool = _spawnCampCandidates.GetValueOrDefault(team);
            bool canCamp = allowSpawnCamp && campPreference >= 0.5f && baseline.SpawnCampWeight > 0.05f &&
                           campPool != null && campPool.Count > 0;
            int preemptTargetBotId = -1;

            if (canCamp)
            {
                int currentCampers = 0;
                float lowestCampPref = float.MaxValue;
                foreach (var kv in _assignments)
                {
                    var a = kv.Value;
                    if (a.Team == team && a.BotId != bot.Id && a.IsSpawnCamp && !a.SlotReleased)
                    {
                        currentCampers++;
                        if (!a.InCombat && a.CampPreference < lowestCampPref)
                        {
                            lowestCampPref = a.CampPreference;
                            preemptTargetBotId = a.BotId;
                        }
                    }
                }
                int cap = MaxSpawnCampers(team);
                if (currentCampers >= cap)
                {
                    if (preemptTargetBotId >= 0 && campPreference > lowestCampPref + 0.05f)
                    {
                        // Preempt lower-preference teammate upon selection below
                    }
                    else
                    {
                        canCamp = false;
                        preemptTargetBotId = -1;
                    }
                }
                else
                {
                    preemptTargetBotId = -1;
                }
            }

            var candidates = new List<CandidateSpot>();
            if (canCamp && campPool != null)
            {
                candidates.AddRange(campPool);
            }
            if (!baseline.DisableHoldOrCamp && _highGroundCandidates.TryGetValue(team, out var hgPool))
            {
                candidates.AddRange(hgPool);
            }
            if (!baseline.DisableHoldOrCamp && _defensiveHoldCandidates.TryGetValue(team, out var defPool))
            {
                candidates.AddRange(defPool);
            }
            if (_laneAndFlankCandidates.TryGetValue(team, out var lanePool))
            {
                candidates.AddRange(lanePool);
            }

            // 热区：Sniper 与高守点倾向的老六不主动去抢近点热区
            bool acceptHotspotRush = !baseline.IgnoreCloseHotspots && holdPreference < 0.65f;
            if (acceptHotspotRush)
            {
                int responderCap = MaxHotspotResponders(team);
                for (int i = 0; i < _hotspots.Count; i++)
                {
                    var h = _hotspots[i];
                    if (serverTimeMs - h.LastSeenMs > HotspotTtlMs || h.NodeIdx < 0) continue;
                    if (CountHotspotResponders(team, bot.Id, h.Position, teamScoped: true) >= responderCap) continue;
                    if (_nav.TryGetNode(h.NodeIdx, out var n))
                    {
                        candidates.Add(new CandidateSpot(
                            h.NodeIdx,
                            new Vector3f(n.X, n.Y, n.Z),
                            h.Position,
                            TacticalGoalKind.Hotspot,
                            0.70f + h.Weight * 0.16f));
                    }
                }
            }

            int preferredSector = (respawnCount == 0 && !isFlankSweep && _teamAxes.ContainsKey(team))
                ? ClassifySector(team, selfPos)
                : (((Math.Abs(bot.Id) + Math.Max(0, respawnCount)) % 3) - 1);
            int teamBotCount = Math.Max(1, _teamBotCounts.GetValueOrDefault(team, 1));

            CandidateSpot? best = PickBestCandidate(
                bot.Id, team, teamBotCount, preferredSector, baseline, candidates,
                campPreference, holdPreference, flankChance,
                isFlankSweep, avoidPos, blacklistedNodes, rng, requireFarOnSweep: true);

            if (!best.HasValue && isFlankSweep)
            {
                best = PickBestCandidate(
                    bot.Id, team, teamBotCount, preferredSector, baseline, candidates,
                    campPreference, holdPreference, flankChance,
                    isFlankSweep, avoidPos, blacklistedNodes, rng, requireFarOnSweep: false);
            }

            if (!best.HasValue)
            {
                best = PickBestCandidate(
                    bot.Id, team, teamBotCount, preferredSector, baseline, candidates,
                    campPreference, holdPreference, flankChance,
                    isFlankSweep: false, avoidPos: null, emptySet, rng, requireFarOnSweep: false);
            }

            if (!best.HasValue)
            {
                int idx = _nav.FindNearestNode(enemyCenter.X, enemyCenter.Y, enemyCenter.Z);
                var pos = idx >= 0 && _nav.TryGetNode(idx, out var n) ? new Vector3f(n.X, n.Y, n.Z) : enemyCenter;
                return new TacticalGoal(pos, enemyCenter, idx, TacticalGoalKind.AdvanceLane);
            }

            var chosen = best.Value;
            if (chosen.Kind == TacticalGoalKind.SpawnCamp && preemptTargetBotId >= 0 &&
                _assignments.TryGetValue(preemptTargetBotId, out var preempted))
            {
                preempted.SlotReleased = true;
            }

            _assignments[bot.Id] = new BotAssignment
            {
                BotId = bot.Id,
                Team = team,
                NodeIdx = chosen.NodeIdx,
                Sector = ClassifySector(team, chosen.Position),
                Position = chosen.Position,
                IsSpawnCamp = chosen.Kind == TacticalGoalKind.SpawnCamp,
                CampPreference = campPreference,
                InCombat = false,
                SlotReleased = false
            };

            return new TacticalGoal(chosen.Position, chosen.WatchPos, chosen.NodeIdx, chosen.Kind);
        }

        private TacticalGoal SelectFfaGoal(
            BotAgent bot,
            Vector3f selfPos,
            WeaponArchetypeBaseline baseline,
            float holdPreference,
            float flankChance,
            bool isFlankSweep,
            Vector3f? avoidPos,
            HashSet<int> blacklistedNodes,
            Random rng,
            int serverTimeMs)
        {
            var candidates = new List<CandidateSpot>();
            if (!baseline.DisableHoldOrCamp)
            {
                candidates.AddRange(_ffaHighGroundCandidates);
                candidates.AddRange(_ffaDefensiveCandidates);
            }
            for (int i = 0; i < _ffaBaseCandidates.Count; i++)
            {
                var c = _ffaBaseCandidates[i];
                if (Dist2D(c.Position, selfPos) > 900f || _ffaBaseCandidates.Count <= 4)
                {
                    candidates.Add(c);
                }
            }

            if (!baseline.IgnoreCloseHotspots && holdPreference < 0.65f && _nav != null)
            {
                int ffaCap = MaxHotspotResponders(bot.Team);
                for (int i = 0; i < _hotspots.Count; i++)
                {
                    var h = _hotspots[i];
                    if (serverTimeMs - h.LastSeenMs > HotspotTtlMs || h.NodeIdx < 0) continue;
                    if (CountHotspotResponders(bot.Team, bot.Id, h.Position, teamScoped: false) >= ffaCap) continue;
                    if (_nav.TryGetNode(h.NodeIdx, out var n))
                    {
                        candidates.Add(new CandidateSpot(
                            h.NodeIdx,
                            new Vector3f(n.X, n.Y, n.Z),
                            h.Position,
                            TacticalGoalKind.Hotspot,
                            0.70f + h.Weight * 0.16f));
                    }
                }
            }

            var chosen = PickBestCandidate(
                bot.Id, bot.Team, teamBotCount: 1, preferredSector: 0, baseline: baseline, candidates: candidates,
                campPref: 0f, holdPref: holdPreference, flankChance: flankChance,
                isFlankSweep: isFlankSweep, avoidPos: avoidPos, blacklistedNodes: blacklistedNodes, rng: rng, requireFarOnSweep: true);

            if (!chosen.HasValue)
            {
                chosen = PickBestCandidate(
                    bot.Id, bot.Team, teamBotCount: 1, preferredSector: 0, baseline: baseline, candidates: _ffaBaseCandidates,
                    campPref: 0f, holdPref: holdPreference, flankChance: flankChance,
                    isFlankSweep: false, avoidPos: null, blacklistedNodes: emptySet, rng: rng, requireFarOnSweep: false);
            }

            if (chosen.HasValue)
            {
                var c = chosen.Value;
                _assignments[bot.Id] = new BotAssignment
                {
                    BotId = bot.Id,
                    Team = bot.Team,
                    NodeIdx = c.NodeIdx,
                    Sector = 0,
                    Position = c.Position,
                    IsSpawnCamp = false,
                    CampPreference = 0f,
                    InCombat = false,
                    SlotReleased = false
                };
                return new TacticalGoal(c.Position, c.WatchPos, c.NodeIdx, c.Kind);
            }

            return new TacticalGoal(selfPos, selfPos, -1, TacticalGoalKind.AdvanceLane);
        }

        private CandidateSpot? PickBestCandidate(
            int botId,
            int team,
            int teamBotCount,
            int preferredSector,
            WeaponArchetypeBaseline baseline,
            List<CandidateSpot> candidates,
            float campPref,
            float holdPref,
            float flankChance,
            bool isFlankSweep,
            Vector3f? avoidPos,
            HashSet<int> blacklistedNodes,
            Random rng,
            bool requireFarOnSweep)
        {
            CandidateSpot? best = null;
            float bestScore = float.NegativeInfinity;
            int fairSectorShare = Math.Max(1, (int)MathF.Ceiling(teamBotCount / 3f));

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.NodeIdx >= 0 && blacklistedNodes.Contains(c.NodeIdx)) continue;
                if (requireFarOnSweep && isFlankSweep && avoidPos.HasValue && Dist2D(c.Position, avoidPos.Value) <= 800f)
                {
                    continue;
                }

                float basePref = c.BasePreference;
                float weaponMult = 1.0f;
                switch (c.Kind)
                {
                    case TacticalGoalKind.HighGround:
                        weaponMult = baseline.HighGroundWeight;
                        basePref += holdPref * 0.45f;
                        break;
                    case TacticalGoalKind.DefensiveHold:
                        weaponMult = baseline.DefensiveHoldWeight;
                        basePref += holdPref * 0.55f;
                        break;
                    case TacticalGoalKind.SpawnCamp:
                        weaponMult = baseline.SpawnCampWeight;
                        basePref += campPref * 0.45f + holdPref * 0.15f;
                        break;
                    case TacticalGoalKind.Flank:
                        weaponMult = baseline.FlankWeight;
                        basePref += flankChance * 0.45f + (isFlankSweep ? 0.25f : 0f);
                        break;
                    case TacticalGoalKind.HoldMid:
                        weaponMult = (baseline.DefensiveHoldWeight + 1.0f) * 0.5f;
                        basePref += holdPref * 0.30f;
                        break;
                    case TacticalGoalKind.Hotspot:
                        weaponMult = baseline.HotspotWeight;
                        break;
                }

                float score = basePref * weaponMult;

                // 三扇区分流与超额惩罚（仅团队模式）
                if (!_isFreeForAll && _teamAxes.ContainsKey(team))
                {
                    int sector = ClassifySector(team, c.Position);
                    if (sector == preferredSector) score += 0.30f;

                    int sectorCount = CountSectorTeammates(team, botId, sector);
                    int excess = Math.Max(0, sectorCount - fairSectorShare);
                    if (excess > 0) score -= 0.60f * excess;
                }

                int occupying = CountOccupyingTeammates(team, botId, c.NodeIdx, c.Position);
                float minTeammateDist = MinLiveTeammateDist(team, botId, c.Position);
                float spacingPenalty = minTeammateDist < 160f ? 2.5f : (minTeammateDist < 280f ? 0.6f : 0f);

                score -= 2.0f * occupying;
                score -= spacingPenalty;
                score += (float)rng.NextDouble() * 0.35f;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return best;
        }

        private int ClassifySector(int team, Vector3f pos)
        {
            if (!_teamAxes.TryGetValue(team, out var axis)) return 0;
            float lat = (pos.X - axis.Origin.X) * axis.PerpX + (pos.Y - axis.Origin.Y) * axis.PerpY;
            if (lat < -axis.SectorThreshold) return -1;
            if (lat > axis.SectorThreshold) return 1;
            return 0;
        }

        private int CountSectorTeammates(int team, int selfBotId, int sector)
        {
            int count = 0;
            foreach (var kv in _assignments)
            {
                var a = kv.Value;
                if (a.Team == team && a.BotId != selfBotId && a.Sector == sector) count++;
            }
            return count;
        }

        private int CountHotspotResponders(int team, int selfBotId, Vector3f hotspotPos, bool teamScoped)
        {
            int count = 0;
            float maxDistSq = 500f * 500f;
            foreach (var kv in _assignments)
            {
                var a = kv.Value;
                if (a.BotId == selfBotId) continue;
                if (teamScoped && a.Team != team) continue;
                float dx = a.Position.X - hotspotPos.X;
                float dy = a.Position.Y - hotspotPos.Y;
                if (dx * dx + dy * dy <= maxDistSq) count++;
            }
            return count;
        }

        private int CountOccupyingTeammates(int team, int selfBotId, int nodeIdx, Vector3f pos)
        {
            int count = 0;
            foreach (var kv in _assignments)
            {
                var a = kv.Value;
                if (a.BotId == selfBotId) continue;
                if (!_isFreeForAll && a.Team != team) continue;
                if ((nodeIdx >= 0 && a.NodeIdx == nodeIdx) || Dist2D(a.Position, pos) < 240f)
                {
                    count++;
                }
            }
            return count;
        }

        private float MinLiveTeammateDist(int team, int selfBotId, Vector3f pos)
        {
            if (_isFreeForAll || !_liveTeamPositions.TryGetValue(team, out var peers)) return float.MaxValue;
            float min = float.MaxValue;
            for (int i = 0; i < peers.Count; i++)
            {
                if (peers[i].BotId == selfBotId) continue;
                float d = Dist2D(peers[i].Pos, pos);
                if (d < min) min = d;
            }
            return min;
        }

        private static List<Vector3f> SamplePoints(List<Vector3f> src, int maxCount)
        {
            var res = new List<Vector3f>(Math.Min(src.Count, maxCount));
            if (src.Count == 0 || maxCount <= 0) return res;
            if (src.Count <= maxCount)
            {
                res.AddRange(src);
                return res;
            }
            float step = (float)src.Count / maxCount;
            for (int i = 0; i < maxCount; i++)
            {
                res.Add(src[Math.Min(src.Count - 1, (int)(i * step))]);
            }
            return res;
        }

        private static readonly HashSet<int> emptySet = new HashSet<int>();

        private static void AddDedupCandidate(List<CandidateSpot> list, CandidateSpot spot, float minSpacing)
        {
            float minSq = minSpacing * minSpacing;
            for (int i = 0; i < list.Count; i++)
            {
                float dx = list[i].Position.X - spot.Position.X;
                float dy = list[i].Position.Y - spot.Position.Y;
                float dz = list[i].Position.Z - spot.Position.Z;
                if (dx * dx + dy * dy <= minSq && Math.Abs(dz) < 160f)
                {
                    return;
                }
            }
            list.Add(spot);
        }

        private static Vector3f ComputeCentroid(List<Vector3f> pts)
        {
            if (pts.Count == 0) return default;
            float x = 0f, y = 0f, z = 0f;
            for (int i = 0; i < pts.Count; i++)
            {
                x += pts[i].X;
                y += pts[i].Y;
                z += pts[i].Z;
            }
            float inv = 1f / pts.Count;
            return new Vector3f(x * inv, y * inv, z * inv);
        }

        private static float Dist2D(Vector3f a, Vector3f b)
        {
            float dx = a.X - b.X;
            float dy = a.Y - b.Y;
            return MathF.Sqrt(dx * dx + dy * dy);
        }
    }
}

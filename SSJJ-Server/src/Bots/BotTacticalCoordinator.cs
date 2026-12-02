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
        Hotspot,
        Flank
    }

    internal readonly struct TacticalGoal
    {
        public Vector3f Position { get; }
        public Vector3f WatchPos { get; }
        public int NodeIdx { get; }
        public TacticalGoalKind Kind { get; }
        public bool IsHoldable => Kind == TacticalGoalKind.SpawnCamp || Kind == TacticalGoalKind.HoldMid;

        public TacticalGoal(Vector3f position, Vector3f watchPos, int nodeIdx, TacticalGoalKind kind)
        {
            Position = position;
            WatchPos = watchPos;
            NodeIdx = nodeIdx;
            Kind = kind;
        }
    }

    /// <summary>
    /// 团队级战术协调器：
    /// 1) 零配置生成敌方出生点外围压家架点与中场/侧翼推进候选点
    /// 2) 维护目标点占用权重，防止同队扎堆卡死
    /// 3) 执行压家名额软上限 MaxSpawnCampers = clamp(teamBotCount / 2, 1, 3)
    /// 4) 维护 12 秒交火热区记忆与 FFA 通用散点池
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

        private sealed class CombatHotspot
        {
            public Vector3f Position;
            public int LastSeenMs;
            public float Weight;
        }

        private sealed class BotAssignment
        {
            public int BotId;
            public int Team;
            public int NodeIdx;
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
        private readonly Dictionary<int, List<CandidateSpot>> _laneAndFlankCandidates = new()
        {
            [1] = new List<CandidateSpot>(),
            [2] = new List<CandidateSpot>()
        };
        private readonly List<CandidateSpot> _ffaBaseCandidates = new List<CandidateSpot>();
        private readonly Dictionary<int, Vector3f> _teamCentroid = new Dictionary<int, Vector3f>();
        private readonly List<CombatHotspot> _hotspots = new List<CombatHotspot>();
        private readonly Dictionary<int, BotAssignment> _assignments = new Dictionary<int, BotAssignment>();
        private readonly Dictionary<int, List<(int BotId, Vector3f Pos)>> _liveTeamPositions = new Dictionary<int, List<(int, Vector3f)>>();
        private readonly Dictionary<int, int> _teamBotCounts = new Dictionary<int, int>();

        public void Initialize(BspMapData bsp, OfficialPhysicsWorld physics, BspNavGraph nav, MapHints? hints, bool isFreeForAll)
        {
            _bsp = bsp;
            _nav = nav;
            _isFreeForAll = isFreeForAll;
            _spawnCampCandidates[1].Clear();
            _spawnCampCandidates[2].Clear();
            _laneAndFlankCandidates[1].Clear();
            _laneAndFlankCandidates[2].Clear();
            _ffaBaseCandidates.Clear();
            _teamCentroid.Clear();
            _hotspots.Clear();
            _assignments.Clear();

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

            if (isFreeForAll)
            {
                BuildFfaCandidates(allSpawns, hints, nav);
                return;
            }

            BuildTeamSpawnCampCandidates(1, team2Spawns, physics, nav);
            BuildTeamSpawnCampCandidates(2, team1Spawns, physics, nav);
            BuildTeamLaneAndFlankCandidates(1, team1Spawns, team2Spawns, hints, nav);
            BuildTeamLaneAndFlankCandidates(2, team2Spawns, team1Spawns, hints, nav);
        }

        private void BuildFfaCandidates(List<Vector3f> allSpawns, MapHints? hints, BspNavGraph nav)
        {
            foreach (var sp in allSpawns)
            {
                int idx = nav.FindNearestNode(sp.X, sp.Y, sp.Z);
                if (idx >= 0 && nav.TryGetNode(idx, out var node))
                {
                    AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(idx, new Vector3f(node.X, node.Y, node.Z), sp, TacticalGoalKind.AdvanceLane, 0.7f), 260f);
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
                        AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(idx, pos, pos, TacticalGoalKind.Hotspot, 0.8f + Math.Clamp(hs.Weight, 0f, 1.5f) * 0.25f), 260f);
                    }
                }
            }
            // Also sample spread-out graph nodes if spawn count is small
            int step = Math.Max(1, nav.Nodes.Count / 16);
            for (int i = 0; i < nav.Nodes.Count; i += step)
            {
                var n = nav.Nodes[i];
                var pos = new Vector3f(n.X, n.Y, n.Z);
                AddDedupCandidate(_ffaBaseCandidates, new CandidateSpot(n.Index, pos, pos, TacticalGoalKind.HoldMid, 0.55f), 420f);
            }
        }

        private void BuildTeamSpawnCampCandidates(int team, List<Vector3f> enemySpawns, OfficialPhysicsWorld physics, BspNavGraph nav)
        {
            if (enemySpawns.Count == 0 || nav.Nodes.Count == 0) return;

            var list = _spawnCampCandidates[team];
            var nodes = nav.Nodes;

            bool HasEyeLos(float nx, float ny, float nz, Vector3f target)
            {
                return !physics.IsReady ||
                       physics.TraceRayClear(nx, ny, nz + 145f, target.X, target.Y, target.Z + 145f, out _);
            }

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

                    bool hasLos = HasEyeLos(n.X, n.Y, n.Z, sp);
                    if (!hasLos)
                    {
                        for (int k = 0; k < n.Neighbors.Count; k++)
                        {
                            var nb = nodes[n.Neighbors[k]];
                            if (HasEyeLos(nb.X, nb.Y, nb.Z, sp))
                            {
                                hasLos = true;
                                break;
                            }
                        }
                    }

                    if (!hasLos) continue;
                    var spotPos = new Vector3f(n.X, n.Y, n.Z);
                    float dist = MathF.Sqrt(distSq);
                    float pref = 1.0f + (1f - Math.Abs(dist - 880f) / 400f) * 0.25f;
                    AddDedupCandidate(list, new CandidateSpot(n.Index, spotPos, sp, TacticalGoalKind.SpawnCamp, pref), 260f);
                }
            }

            // Fallback: nearest reachable nav nodes within 1400cm of enemy spawns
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
                        AddDedupCandidate(list, new CandidateSpot(n.Index, new Vector3f(n.X, n.Y, n.Z), sp, TacticalGoalKind.SpawnCamp, 0.85f), 260f);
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

            void AddProjected(Vector3f pt, Vector3f watch, TacticalGoalKind kind, float pref, float dedupRadius = 260f)
            {
                int idx = nav.FindNearestNode(pt.X, pt.Y, pt.Z);
                if (idx < 0 || !nav.TryGetNode(idx, out var n)) return;
                AddDedupCandidate(list, new CandidateSpot(idx, new Vector3f(n.X, n.Y, n.Z), watch, kind, pref), dedupRadius);
            }

            // Mid hold + lateral flank anchors
            AddProjected(mid, enemyCenter, TacticalGoalKind.HoldMid, 0.78f);
            float flankOffset = Math.Clamp(axisLen * 0.35f, 450f, 1600f);
            AddProjected(new Vector3f(mid.X + perpX * flankOffset, mid.Y + perpY * flankOffset, mid.Z), enemyCenter, TacticalGoalKind.Flank, 0.76f);
            AddProjected(new Vector3f(mid.X - perpX * flankOffset, mid.Y - perpY * flankOffset, mid.Z), enemyCenter, TacticalGoalKind.Flank, 0.76f);

            // Forward advance points toward each enemy spawn (outside inner camp zone)
            foreach (var sp in enemySpawns)
            {
                AddProjected(sp, sp, TacticalGoalKind.AdvanceLane, 0.80f);
                float dx = ownCenter.X - sp.X;
                float dy = ownCenter.Y - sp.Y;
                float d = MathF.Max(1f, MathF.Sqrt(dx * dx + dy * dy));
                if (d > 1400f)
                {
                    float pull = Math.Min(1350f, d * 0.38f);
                    AddProjected(new Vector3f(sp.X + dx / d * pull, sp.Y + dy / d * pull, sp.Z), sp, TacticalGoalKind.HoldMid, 0.74f);
                }
            }

            // Bomb sites if present (keeps Explode lane awareness crisp even outside C4 override)
            if (_bsp != null)
            {
                foreach (var bs in _bsp.BombSites)
                {
                    AddProjected(new Vector3f(bs.X, bs.Y, bs.Z), enemyCenter, TacticalGoalKind.HoldMid, 0.78f);
                }
            }

            // Designer map hints
            if (hints != null)
            {
                foreach (var hs in hints.Hotspots)
                {
                    if (!hs.IsValid) continue;
                    var kind = hs.Tag.Contains("flank", StringComparison.OrdinalIgnoreCase) ? TacticalGoalKind.Flank : TacticalGoalKind.HoldMid;
                    AddProjected(new Vector3f(hs.Pos[0], hs.Pos[1], hs.Pos[2]), enemyCenter, kind, 0.75f + Math.Clamp(hs.Weight, 0f, 1.5f) * 0.25f);
                }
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
                    _teamBotCounts[p.Team] = _teamBotCounts.GetValueOrDefault(p.Team) + 1;
                }
            }

            // Release assignments for dead or removed bots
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
                    h.LastSeenMs = serverTimeMs;
                    h.Weight = MathF.Min(3.0f, h.Weight + weight * 0.5f);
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

            _hotspots.Add(new CombatHotspot
            {
                Position = new Vector3f(x, y, z),
                LastSeenMs = serverTimeMs,
                Weight = Math.Clamp(weight, 0.3f, 3.0f)
            });
        }

        public int MaxSpawnCampers(int team)
        {
            int count = _teamBotCounts.GetValueOrDefault(team, 1);
            return Math.Clamp(count / 2, 1, 3);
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
            float campPreference,
            float holdPreference,
            float flankChance,
            bool allowSpawnCamp,
            bool isFlankSweep,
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
                return SelectFfaGoal(bot, selfPos, isFlankSweep, avoidPos, blacklistedNodes, rng, serverTimeMs);
            }

            int team = bot.Team;
            int enemyTeam = team == 1 ? 2 : 1;
            Vector3f enemyCenter = _teamCentroid.TryGetValue(enemyTeam, out var ec) ? ec : selfPos;

            // Evaluate spawn-camp eligibility & quota
            var campPool = _spawnCampCandidates.GetValueOrDefault(team);
            bool canCamp = allowSpawnCamp && campPreference >= 0.5f && campPool != null && campPool.Count > 0;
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

            if (_laneAndFlankCandidates.TryGetValue(team, out var lanePool))
            {
                candidates.AddRange(lanePool);
            }

            // Project live 12s hotspots onto nav graph
            for (int i = 0; i < _hotspots.Count; i++)
            {
                var h = _hotspots[i];
                if (serverTimeMs - h.LastSeenMs > HotspotTtlMs) continue;
                int hIdx = _nav.FindNearestNode(h.Position.X, h.Position.Y, h.Position.Z);
                if (hIdx >= 0 && _nav.TryGetNode(hIdx, out var n))
                {
                    var pos = new Vector3f(n.X, n.Y, n.Z);
                    candidates.Add(new CandidateSpot(hIdx, pos, h.Position, TacticalGoalKind.Hotspot, 0.85f + h.Weight * 0.2f));
                }
            }

            CandidateSpot? best = PickBestCandidate(
                bot.Id, team, candidates, campPreference, holdPreference, flankChance,
                isFlankSweep, avoidPos, blacklistedNodes, rng, requireFarOnSweep: true);

            if (!best.HasValue && isFlankSweep)
            {
                // Fallback on tiny arenas (e.g. map43) if everything >800cm was exhausted/blacklisted
                best = PickBestCandidate(
                    bot.Id, team, candidates, campPreference, holdPreference, flankChance,
                    isFlankSweep, avoidPos, blacklistedNodes, rng, requireFarOnSweep: false);
            }

            if (!best.HasValue)
            {
                // Absolute fallback ignoring blacklist so bot always moves
                best = PickBestCandidate(
                    bot.Id, team, candidates, campPreference, holdPreference, flankChance,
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
            bool isFlankSweep,
            Vector3f? avoidPos,
            HashSet<int> blacklistedNodes,
            Random rng,
            int serverTimeMs)
        {
            var candidates = new List<CandidateSpot>();
            for (int i = 0; i < _ffaBaseCandidates.Count; i++)
            {
                var c = _ffaBaseCandidates[i];
                if (Dist2D(c.Position, selfPos) > 900f || _ffaBaseCandidates.Count <= 4)
                {
                    candidates.Add(c);
                }
            }
            for (int i = 0; i < _hotspots.Count; i++)
            {
                var h = _hotspots[i];
                if (serverTimeMs - h.LastSeenMs > HotspotTtlMs || _nav == null) continue;
                int hIdx = _nav.FindNearestNode(h.Position.X, h.Position.Y, h.Position.Z);
                if (hIdx >= 0 && _nav.TryGetNode(hIdx, out var n))
                {
                    candidates.Add(new CandidateSpot(hIdx, new Vector3f(n.X, n.Y, n.Z), h.Position, TacticalGoalKind.Hotspot, 1.0f + h.Weight * 0.25f));
                }
            }

            var chosen = PickBestCandidate(
                bot.Id, bot.Team, candidates, campPref: 0f, holdPref: 0.2f, flankChance: 0.4f,
                isFlankSweep: isFlankSweep, avoidPos: avoidPos, blacklistedNodes: blacklistedNodes, rng: rng, requireFarOnSweep: true);

            if (!chosen.HasValue)
            {
                chosen = PickBestCandidate(
                    bot.Id, bot.Team, _ffaBaseCandidates, campPref: 0f, holdPref: 0.2f, flankChance: 0.4f,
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

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.NodeIdx >= 0 && blacklistedNodes.Contains(c.NodeIdx)) continue;
                if (requireFarOnSweep && isFlankSweep && avoidPos.HasValue && Dist2D(c.Position, avoidPos.Value) <= 800f)
                {
                    continue;
                }

                float basePref = c.BasePreference;
                switch (c.Kind)
                {
                    case TacticalGoalKind.SpawnCamp:
                        basePref += campPref * 0.55f + holdPref * 0.2f;
                        break;
                    case TacticalGoalKind.Flank:
                        basePref += flankChance * 0.55f + (isFlankSweep ? 0.3f : 0f);
                        break;
                    case TacticalGoalKind.HoldMid:
                        basePref += holdPref * 0.35f;
                        break;
                    case TacticalGoalKind.Hotspot:
                        basePref += 0.25f;
                        break;
                }

                int occupying = CountOccupyingTeammates(team, botId, c.NodeIdx, c.Position);
                float minTeammateDist = MinLiveTeammateDist(team, botId, c.Position);
                float score = basePref
                              - 2.0f * occupying
                              - (minTeammateDist < 300f ? 3.0f : 0f)
                              + (float)rng.NextDouble() * 0.35f;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }

            return best;
        }

        private int CountOccupyingTeammates(int team, int selfBotId, int nodeIdx, Vector3f pos)
        {
            if (_isFreeForAll) return 0;
            int count = 0;
            foreach (var kv in _assignments)
            {
                var a = kv.Value;
                if (a.Team != team || a.BotId == selfBotId) continue;
                if ((nodeIdx >= 0 && a.NodeIdx == nodeIdx) || Dist2D(a.Position, pos) < 260f)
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

using System;
using System.Collections.Generic;
using SSJJ.Server.Config;
using SSJJ.Server.Physics;

namespace SSJJ.Server.Bots
{
    /// <summary>
    /// 基于 OfficialPhysicsWorld BSP 射线探针与地图出生点/包点种子泛洪构建的可达导航图 + A* 寻路器
    /// （无需外部 .nav 文件，自动支持多层高度、斜坡、通道与 1:1 BSP 障碍绕行）
    /// </summary>
    public sealed class BspNavGraph
    {
        public sealed class NavNode
        {
            public int Index;
            public float X;
            public float Y;
            public float Z;
            public List<int> Neighbors = new List<int>(8);
        }

        public const float DefaultCellSize = 260f;
        private const float ZBand = 150f;
        private const int MaxNodes = 4000;

        private readonly List<NavNode> _nodes = new List<NavNode>();
        private readonly Dictionary<(int gx, int gy, int gz), int> _gridToNode = new Dictionary<(int, int, int), int>();
        private readonly Dictionary<(int from, int to), float> _edgeCostOverrides = new Dictionary<(int, int), float>();
        private float[] _nodeAvoidPenalty = Array.Empty<float>();
        private static readonly (int dx, int dy)[] Dirs =
        {
            (1, 0), (-1, 0), (0, 1), (0, -1),
            (1, 1), (1, -1), (-1, 1), (-1, -1)
        };

        public float ActiveCellSize { get; private set; } = DefaultCellSize;
        public int NodeCount => _nodes.Count;
        public IReadOnlyList<NavNode> Nodes => _nodes;

        public void Build(BspMapData bsp, OfficialPhysicsWorld physics, IEnumerable<Vector3f>? extraSeeds = null, MapHints? hints = null)
        {
            _nodes.Clear();
            _gridToNode.Clear();
            _edgeCostOverrides.Clear();
            _nodeAvoidPenalty = Array.Empty<float>();
            ActiveCellSize = ComputeCellSize(bsp, extraSeeds, hints);
            if (!physics.IsReady) return;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var queue = new Queue<int>();

            void TrySeed(float x, float y, float z)
            {
                if (physics.SampleGround(x, y, z - 20f, out float gz))
                {
                    AddOrGetNode(x, y, gz + 2f, queue);
                }
            }

            foreach (var sp in bsp.Spawns) TrySeed(sp.X, sp.Y, sp.Z);
            if (extraSeeds != null)
            {
                foreach (var seed in extraSeeds) TrySeed(seed.X, seed.Y, seed.Z);
            }
            foreach (var bs in bsp.BombSites) TrySeed(bs.X, bs.Y, bs.Z);
            if (hints != null)
            {
                foreach (var hs in hints.Hotspots)
                {
                    if (hs.IsValid) TrySeed(hs.Pos[0], hs.Pos[1], hs.Pos[2]);
                }
                foreach (var link in hints.OffMeshLinks)
                {
                    if (!link.IsValid) continue;
                    TrySeed(link.From[0], link.From[1], link.From[2]);
                    TrySeed(link.To[0], link.To[1], link.To[2]);
                }
            }

            while (queue.Count > 0 && _nodes.Count < MaxNodes)
            {
                int curIdx = queue.Dequeue();
                var cur = _nodes[curIdx];

                for (int d = 0; d < Dirs.Length; d++)
                {
                    float nx = cur.X + Dirs[d].dx * ActiveCellSize;
                    float ny = cur.Y + Dirs[d].dy * ActiveCellSize;

                    if (!physics.SampleGround(nx, ny, cur.Z - 20f, out float ngz)) continue;
                    float dz = ngz - cur.Z;
                    if (dz > 130f || dz < -260f) continue;

                    // 检查腰部与头部（含左右胶囊体肩宽 ±26cm）是否可无障碍通过
                    float segLen = (float)Math.Sqrt((nx - cur.X) * (nx - cur.X) + (ny - cur.Y) * (ny - cur.Y));
                    float px = segLen > 1f ? -(ny - cur.Y) / segLen * 26f : 0f;
                    float py = segLen > 1f ? (nx - cur.X) / segLen * 26f : 0f;
                    if (!physics.TraceRayClear(cur.X + px, cur.Y + py, cur.Z + 76f, nx + px, ny + py, ngz + 76f, out _)) continue;
                    if (!physics.TraceRayClear(cur.X - px, cur.Y - py, cur.Z + 76f, nx - px, ny - py, ngz + 76f, out _)) continue;
                    if (!physics.TraceRayClear(cur.X, cur.Y, cur.Z + 132f, nx, ny, ngz + 132f, out _)) continue;

                    int nextIdx = AddOrGetNode(nx, ny, ngz + 2f, queue);
                    if (nextIdx >= 0 && nextIdx != curIdx)
                    {
                        if (!cur.Neighbors.Contains(nextIdx)) cur.Neighbors.Add(nextIdx);
                        if (Math.Abs(dz) <= 130f && !_nodes[nextIdx].Neighbors.Contains(curIdx))
                        {
                            _nodes[nextIdx].Neighbors.Add(curIdx);
                        }
                    }
                }
            }

            ApplyMapHints(hints);

            Console.WriteLine($"[SSJJ-Server][NAV] Built BSP nav graph for map{bsp.MapId}: {_nodes.Count} nodes (cell={ActiveCellSize:0}) in {sw.ElapsedMilliseconds}ms");
        }

        private static float ComputeCellSize(BspMapData bsp, IEnumerable<Vector3f>? extraSeeds, MapHints? hints)
        {
            if (hints?.CellSizeOverride is float overrideCell && overrideCell >= 120f && overrideCell <= 600f)
            {
                return overrideCell;
            }

            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            int pts = 0;

            void Expand(float x, float y)
            {
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                pts++;
            }

            foreach (var sp in bsp.Spawns) Expand(sp.X, sp.Y);
            foreach (var bs in bsp.BombSites) Expand(bs.X, bs.Y);
            if (extraSeeds != null)
            {
                foreach (var s in extraSeeds) Expand(s.X, s.Y);
            }

            if (pts < 2) return DefaultCellSize;
            float spanX = Math.Max(1000f, maxX - minX + 1600f);
            float spanY = Math.Max(1000f, maxY - minY + 1600f);
            float area = spanX * spanY;
            if (area / (DefaultCellSize * DefaultCellSize) > 3000f || Math.Max(spanX, spanY) > 12000f)
            {
                float dynamicCell = MathF.Sqrt(area / 2800f);
                return MathF.Round(Math.Clamp(dynamicCell, 320f, 380f) / 10f) * 10f;
            }
            return DefaultCellSize;
        }

        private void ApplyMapHints(MapHints? hints)
        {
            _nodeAvoidPenalty = new float[_nodes.Count];
            if (hints == null || _nodes.Count == 0) return;

            float maxSnapDistSq = (ActiveCellSize * 2.2f) * (ActiveCellSize * 2.2f);
            foreach (var link in hints.OffMeshLinks)
            {
                if (!link.IsValid) continue;
                int a = FindNearestNode(link.From[0], link.From[1], link.From[2]);
                int b = FindNearestNode(link.To[0], link.To[1], link.To[2]);
                if (a < 0 || b < 0 || a == b) continue;

                float daSq = (_nodes[a].X - link.From[0]) * (_nodes[a].X - link.From[0]) + (_nodes[a].Y - link.From[1]) * (_nodes[a].Y - link.From[1]);
                float dbSq = (_nodes[b].X - link.To[0]) * (_nodes[b].X - link.To[0]) + (_nodes[b].Y - link.To[1]) * (_nodes[b].Y - link.To[1]);
                if (daSq > maxSnapDistSq || dbSq > maxSnapDistSq) continue;

                float cost = link.Cost > 0f ? link.Cost : Dist(_nodes[a], _nodes[b]);
                if (!_nodes[a].Neighbors.Contains(b)) _nodes[a].Neighbors.Add(b);
                _edgeCostOverrides[(a, b)] = cost;
                if (link.Bidirectional)
                {
                    if (!_nodes[b].Neighbors.Contains(a)) _nodes[b].Neighbors.Add(a);
                    _edgeCostOverrides[(b, a)] = cost;
                }
            }

            foreach (var az in hints.AvoidZones)
            {
                if (!az.IsValid) continue;
                float rSq = az.Radius * az.Radius;
                for (int i = 0; i < _nodes.Count; i++)
                {
                    float dx = _nodes[i].X - az.Pos[0];
                    float dy = _nodes[i].Y - az.Pos[1];
                    if (dx * dx + dy * dy <= rSq)
                    {
                        _nodeAvoidPenalty[i] += 1500f;
                    }
                }
            }
        }

        private int AddOrGetNode(float x, float y, float z, Queue<int> queue)
        {
            var key = ((int)Math.Round(x / ActiveCellSize), (int)Math.Round(y / ActiveCellSize), (int)Math.Round(z / ZBand));
            if (_gridToNode.TryGetValue(key, out int existing)) return existing;
            if (_nodes.Count >= MaxNodes) return -1;

            int idx = _nodes.Count;
            _nodes.Add(new NavNode
            {
                Index = idx,
                X = x,
                Y = y,
                Z = z
            });
            _gridToNode[key] = idx;
            queue.Enqueue(idx);
            return idx;
        }

        public int FindNearestNode(float x, float y, float z)
        {
            int bestIdx = -1;
            float bestScore = float.MaxValue;
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                float dx = n.X - x;
                float dy = n.Y - y;
                float dz = Math.Abs(n.Z - z);
                float score = dx * dx + dy * dy + dz * dz * 4f;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        public List<int> FindPath(float fromX, float fromY, float fromZ, float toX, float toY, float toZ)
            => FindPathEx(fromX, fromY, fromZ, toX, toY, toZ).Path;

        public (List<int> Path, bool ReachedGoal) FindPathEx(float fromX, float fromY, float fromZ, float toX, float toY, float toZ)
        {
            var path = new List<int>();
            if (_nodes.Count == 0) return (path, false);

            int start = FindNearestNode(fromX, fromY, fromZ);
            int goal = FindNearestNode(toX, toY, toZ);
            if (start < 0 || goal < 0) return (path, false);
            if (start == goal) return (path, true);

            var gScore = new Dictionary<int, float> { [start] = 0f };
            var cameFrom = new Dictionary<int, int>();
            var pq = new PriorityQueue<int, float>();
            pq.Enqueue(start, Dist(_nodes[start], _nodes[goal]));
            var closed = new HashSet<int>();
            int bestReached = start;
            float bestGoalDist = Dist(_nodes[start], _nodes[goal]);
            bool reachedGoal = false;

            int expansions = 0;
            while (pq.Count > 0 && expansions++ < 1800)
            {
                int cur = pq.Dequeue();
                if (!closed.Add(cur)) continue;

                float gd = Dist(_nodes[cur], _nodes[goal]);
                if (gd < bestGoalDist)
                {
                    bestGoalDist = gd;
                    bestReached = cur;
                }
                if (cur == goal)
                {
                    reachedGoal = true;
                    break;
                }

                var cn = _nodes[cur];
                float cg = gScore[cur];
                for (int i = 0; i < cn.Neighbors.Count; i++)
                {
                    int nb = cn.Neighbors[i];
                    if (closed.Contains(nb)) continue;
                    var nn = _nodes[nb];
                    float edgeCost = _edgeCostOverrides.TryGetValue((cur, nb), out float customCost)
                        ? customCost
                        : Dist(cn, nn);
                    float penalty = nb < _nodeAvoidPenalty.Length ? _nodeAvoidPenalty[nb] : 0f;
                    float tentative = cg + edgeCost + penalty;
                    if (!gScore.TryGetValue(nb, out float prevG) || tentative < prevG)
                    {
                        gScore[nb] = tentative;
                        cameFrom[nb] = cur;
                        pq.Enqueue(nb, tentative + Dist(nn, _nodes[goal]));
                    }
                }
            }

            int trace = reachedGoal ? goal : bestReached;
            while (cameFrom.TryGetValue(trace, out int prev))
            {
                path.Add(trace);
                trace = prev;
            }
            path.Reverse();
            return (path, reachedGoal);
        }

        public bool TryGetNode(int index, out NavNode node)
        {
            if (index >= 0 && index < _nodes.Count)
            {
                node = _nodes[index];
                return true;
            }
            node = null!;
            return false;
        }

        private static float Dist(NavNode a, NavNode b)
        {
            float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}

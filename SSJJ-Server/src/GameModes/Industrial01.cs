using NetData;
using SSJJ.Server.Bots;
using SSJJ.Server.Config;
using SSJJ.Server.Network;
using SSJJ.Server.Physics;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;
using System.Text.Json;

namespace SSJJ.Server.GameModes;

internal sealed class Industrial01
{
    internal sealed record Spawn(int SourceId, int AtMs, string Career, string Name, int Hp, float X, float Y, float Z, float Yaw, int ExtraLife);
    internal sealed record Wall(int Id, int ItemId, string File, int X, int Y, int Z, int[] Min, int[] Max)
    {
        internal Vector3f Lower => new(X + Min[0], Y + Min[1], Z + Min[2]);
        internal Vector3f Upper => new(X + Max[0], Y + Max[1], Z + Max[2]);
    }
    internal sealed record TimedEvent(int Stage, int AtMs, string Type, int Level);
    internal sealed record PlayerSpawn(float X, float Y, float Z, float Yaw);
    internal sealed record Layout(string Source, int PreparationMs, int MaxAlive, Wall[] Walls, Spawn[][][] Stages)
    {
        public PeekabooItemTmpData[] SceneItems { get; init; } = [];
        public TimedEvent[] Events { get; init; } = [];
        public PlayerSpawn? Player { get; init; }
        public string[] PlayerList { get; init; } = [];
        public string[] WeaponList { get; init; } = [];
        public int ReadyDelayMs { get; init; }
        public int NextWaveDelayMs { get; init; }
        public int WaveSpawnIntervalMs { get; init; } = 180;
    }
    private static Layout Load(string key) => JsonSerializer.Deserialize<Layout>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", $"pve_{key}.json")),
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException($"PvE layout {key}");

    internal static readonly Layout Data = Load("industrial_01");
    private static readonly Lazy<Layout> Challenge = new(() => Load("1001"));
    private static readonly Lazy<Layout> Industrial02 = new(() => Load("10002"));
    private static readonly Lazy<Layout> Industrial03 = new(() => Load("10003"));
    internal static Layout GetLayout(int raceType) => raceType switch
    {
        1001 => Challenge.Value,
        10002 => Industrial02.Value,
        10003 => Industrial03.Value,
        10001 => Data,
        _ => throw new ArgumentOutOfRangeException(nameof(raceType))
    };

    private readonly Layout _layout;
    private readonly bool _fast;
    private readonly int _raceType;
    private bool IsChallenge => _raceType == 1001;
    private int _eventIndex;
    private int? _waveClearedAt;
    private bool _readySent;
    private readonly OfficialPhysicsWorld _physics;
    private readonly Spawn[][] _stages;
    private readonly List<PveTowerEntityData> _towers = [];
    private readonly HashSet<int> _retire = [];
    private readonly Dictionary<int, int> _nextDoorNotice = [];
    private readonly Queue<int> _deleted = new();
    private readonly Dictionary<int, Vector3f> _ground = [];
    private BotDirector? _bots;
    private TcpBattleGateway? _tcp;
    private int? _stageSince;
    private int _nextSpawn;
    private int _nextSpawnAt;
    private int _alive;
    private bool _bossDead;
    internal event Action<HitEventData>? WallHit;
    internal int Stage { get; private set; } = 1;
    internal int Alive => _alive;
    internal int Task { get; private set; }
    internal int Kills { get; private set; }
    internal int GroundFallbacks { get; private set; }
    internal bool Finished { get; private set; }
    internal IReadOnlyList<PveTowerEntityData> Towers => _towers;

    internal Industrial01(ServerConfig cfg, OfficialPhysicsWorld physics)
    {
        _fast = cfg.PveFastTest;
        _raceType = cfg.EffectiveRaceType;
        _layout = GetLayout(_raceType);
        Task = cfg.PveScavengerProgress;
        _physics = physics;
        _stages = _layout.Stages.Select(stage => (_fast ? stage[0].Take(1) : stage.SelectMany(w => w))
            .OrderBy(s => s.AtMs)
            .Select(s => IsChallenge ? s with { Hp = Math.Max(1, (int)Math.Round(s.Hp * cfg.DifficultyScale)) } : s)
            .ToArray()).ToArray();
        foreach (var wall in _layout.Walls)
            _towers.Add(new PveTowerEntityData { Id = wall.Id, EType = 9, FileName = wall.File,
                X = wall.X, Y = wall.Y, Z = wall.Z, Hp = 1, MaxHp = 1 });
    }

    internal void Initialize(BotDirector bots) => _bots = bots;
    internal void DrainDeleted(List<int> result)
    {
        while (_deleted.TryDequeue(out int id)) result.Add(id);
    }

    internal void Tick(int now, List<PlayerBasicInfo> players, TcpBattleGateway tcp, Action<PlayerBasicInfo, bool>? roster = null)
    {
        _tcp = tcp;
        var bots = _bots ?? throw new InvalidOperationException("Industrial bot director not initialized");
        foreach (int id in _retire)
        {
            if (bots.FindBot(id) is not { } bot) continue;
            players.Remove(bot.Snap);
            bots.RetireIndustrial(bot);
            roster?.Invoke(bot.Snap, false);
        }
        _retire.Clear();
        if (Finished) return;
        _stageSince ??= now;
        if (IsChallenge)
        {
            if (_waveClearedAt is int cleared)
            {
                int readyAfter = _fast ? 100 : _layout.ReadyDelayMs;
                if (!_readySent && now >= cleared + readyAfter)
                {
                    tcp.BroadcastPveMessage((int)TowerDefenseMessageType.READY);
                    _readySent = true;
                }
                if (now < cleared + readyAfter + (_fast ? 100 : _layout.NextWaveDelayMs)) return;
                tcp.BroadcastPveMessage((int)TowerDefenseMessageType.ENEMYWAVE, wave: Stage + 1);
                Advance(now);
            }
            SendWaveEvents(now - _stageSince.Value);
        }
        var stage = _stages[Stage - 1];
        if (_nextSpawn >= stage.Length || _alive >= _layout.MaxAlive || now < _nextSpawnAt) return;
        var spawn = stage[_nextSpawn];
        if (now - _stageSince.Value < (_fast ? 200 : Math.Max(Stage == 1 ? _layout.PreparationMs : 0, spawn.AtMs))) return;
        if (!_ground.TryGetValue(spawn.SourceId, out var ground))
        {
            ground = Ground(spawn);
            _ground.Add(spawn.SourceId, ground);
        }
        if (players.Any(p => !p.IsDead && Math.Abs(p.PosZ - ground.Z) < 130 &&
            (new Vector3f(p.PosX, p.PosY, 0) - new Vector3f(ground.X, ground.Y, 0)).Length() < 90)) return;

        var agent = bots.SpawnIndustrial(spawn, ground);
        _nextSpawn++;
        _alive++;
        _nextSpawnAt = now + (_fast ? 65 : _layout.WaveSpawnIntervalMs);
        players.Add(agent.Snap);
        roster?.Invoke(agent.Snap, true);
        tcp.BroadcastPveResources(spawn.Career, agent.Snap.CurrentWeaponName);
        tcp.BroadcastPlayerLogin(agent.Id, spawn.Name, 2, 100000L + agent.Id, isBot: true);
        tcp.BroadcastPlayerInfo(100000L + agent.Id);
        Score();
    }

    private Vector3f Ground(Spawn spawn)
    {
        var original = new Vector3f(spawn.X, spawn.Y, spawn.Z);
        if (!_physics.IsReady) return original; // Protocol-only fixtures.
        foreach (var offset in new[] { (0, 0), (45, 0), (-45, 0), (0, 45), (0, -45), (90, 0), (0, 90) })
        {
            float x = spawn.X + offset.Item1, y = spawn.Y + offset.Item2;
            if (_physics.SampleGround(x, y, spawn.Z, out float z) &&
                _physics.TraceRayClear(x, y, z + 16, x, y, z + 150, out _)) return new(x, y, z + 2);
        }
        Console.WriteLine($"[INDUSTRIAL01] Spawn {spawn.SourceId}: nearby ground trace failed, using captured drop point.");
        GroundFallbacks++;
        return original;
    }

    internal void RecordKill(PlayerBasicInfo? victim, TcpBattleGateway tcp)
    {
        if (Finished || victim is not { IsBot: true, Team: 2 } || _bots?.FindBot(victim.Id) == null || !_retire.Add(victim.Id)) return;
        _tcp = tcp;
        _alive--;
        Kills++;
        if (!IsChallenge)
        {
            Task = Math.Min(1000, Task + 1);
            int lesson = _raceType - 10000;
            tcp.BroadcastRpgCounterUpdate(Task, id: 20320000 + lesson, name: $"清道夫训练{lesson}");
            tcp.BroadcastPveExp(5 + Kills * 2);
        }
        RetireOnWire(victim);
        if (!IsChallenge && Stage == _stages.Length && victim.Career.StartsWith("boss", StringComparison.Ordinal))
        {
            _bossDead = true;
            if (_nextSpawn == _stages[^1].Length)
            {
                foreach (var bot in _bots.Agents)
                    if (_retire.Add(bot.Id)) RetireOnWire(bot.Snap);
                _alive = 0;
            }
        }
        Score();
        if (_alive != 0 || _nextSpawn != _stages[Stage - 1].Length) return;
        if (IsChallenge)
        {
            SendWaveEvents(int.MaxValue);
            if (Stage == _stages.Length)
            {
                tcp.BroadcastPveMessage((int)TowerDefenseMessageType.KILLBOSS);
                Finished = true;
                return;
            }
            tcp.BroadcastPveMessage((int)TowerDefenseMessageType.ENEMYELIMINATED);
            _waveClearedAt = G_Combat.CurrentServerTimeMs;
            return;
        }
        if (Stage == _stages.Length)
        {
            Finished = _bossDead;
            return;
        }
        if (_raceType == 10001 && Stage == 2)
        {
            Advance(G_Combat.CurrentServerTimeMs);
            return;
        }
        int doorIndex = _raceType == 10001 && Stage == 3 ? 1 : Stage - 1;
        var tower = _towers.Single(t => t.Id == _layout.Walls[doorIndex].Id);
        tower.Hp = tower.MaxHp = 200;
        tcp.BroadcastPveMessage((int)TowerDefenseMessageType.DOORACTIVE);
    }

    private void RetireOnWire(PlayerBasicInfo player)
    {
        _tcp!.BroadcastPlayerLogout(player.Id, player.PlayerName);
        _deleted.Enqueue(player.Id);
    }

    private void Advance(int now)
    {
        Stage++;
        _stageSince = now;
        _nextSpawn = 0;
        _nextSpawnAt = now;
        _readySent = false;
        _waveClearedAt = null;
        if (!IsChallenge && Stage == _stages.Length) _tcp!.BroadcastPveMessage((int)TowerDefenseMessageType.SHOWBOSSWARNING);
        Score();
    }

    private void SendWaveEvents(int elapsed)
    {
        while (_eventIndex < _layout.Events.Length)
        {
            var next = _layout.Events[_eventIndex];
            if (next.Stage != Stage || elapsed < (_fast ? 1 : next.AtMs)) return;
            _tcp!.BroadcastPveMessage((int)Enum.Parse<TowerDefenseMessageType>(next.Type), level: next.Level);
            _eventIndex++;
        }
    }

    private void Score() => _tcp!.BroadcastPveScore(Alive, _stages.Length, Stage);

    internal bool TryHitWall(PlayerBasicInfo shooter, Vector3f source, Vector3f direction, float distance, int damage, string weapon)
    {
        var endpoint = source + direction * distance;
        var nearest = FindWall(source, endpoint, movement: false, out float fraction);
        if (nearest == null) return false;
        var point = source + direction * (fraction * distance);
        if (!_physics.TraceRayClear(source.X, source.Y, source.Z, point.X, point.Y, point.Z, out _)) return false;
        DamageWall(nearest, shooter.Id, point, damage, weapon);
        return true;
    }

    internal void SplashWall(PlayerBasicInfo owner, Vector3f origin, string weapon)
    {
        foreach (var tower in _towers.ToArray())
        {
            var wall = _layout.Walls.Single(w => w.Id == tower.Id);
            var lo = wall.Lower;
            var hi = wall.Upper;
            var closest = new Vector3f(Math.Clamp(origin.X, lo.X, hi.X), Math.Clamp(origin.Y, lo.Y, hi.Y), Math.Clamp(origin.Z, lo.Z, hi.Z));
            float distance = (closest - origin).Length();
            if (distance < G_Missile.SPLASH_RADIUS && _physics.TraceRayClear(origin.X, origin.Y, origin.Z, closest.X, closest.Y, closest.Z, out _))
                DamageWall(tower, owner.Id, closest, Math.Max(5, (int)(G_Missile.MAX_SPLASH_DAMAGE * (1 - distance / G_Missile.SPLASH_RADIUS))), weapon);
        }
    }

    private void DamageWall(PveTowerEntityData tower, int shooter, Vector3f point, int damage, string weapon)
    {
        if (_tcp == null) return;
        int now = G_Combat.CurrentServerTimeMs;
        if (tower.MaxHp == 1)
        {
            if (now >= _nextDoorNotice.GetValueOrDefault(shooter))
            {
                _nextDoorNotice[shooter] = now + 300;
                _tcp.SendPveMessageToPlayer(shooter, TowerDefenseMessageType.DOORINACTIVE);
            }
            return;
        }
        int dealt = Math.Min(damage, (int)tower.Hp);
        tower.Hp -= dealt;
        WallHit?.Invoke(new HitEventData { AttackerId = shooter, VictimId = tower.Id, Damage = dealt, HealthDamage = dealt,
            HitPart = 2, WeaponName = weapon, VictimDamagePosition = point });
        if (tower.Hp > 0) return;
        _towers.Remove(tower);
        _deleted.Enqueue(tower.Id);
        _tcp.BroadcastPveMessage((int)TowerDefenseMessageType.DOORBREAK);
        Advance(now);
    }

    internal bool BlocksMovement(Vector3f from, Vector3f to) => FindWall(from, to, movement: true, out _) != null;
    internal bool BlocksRay(Vector3f from, Vector3f to) => FindWall(from, to, movement: false, out _) != null;

    internal bool TraceGrenade(Vector3f from, Vector3f to, out Vector3f point, out Vector3f normal)
    {
        point = normal = default;
        if (FindWall(from, to, movement: false, out float fraction) is not { } tower) return false;
        point = from + (to - from) * fraction;
        var wall = _layout.Walls.Single(w => w.Id == tower.Id);
        var a = wall.Lower;
        var b = wall.Upper;
        var faces = new (float Distance, Vector3f Normal)[]
        {
            (Math.Abs(point.X - a.X), new(-1, 0, 0)), (Math.Abs(point.X - b.X), new(1, 0, 0)),
            (Math.Abs(point.Y - a.Y), new(0, -1, 0)), (Math.Abs(point.Y - b.Y), new(0, 1, 0)),
            (Math.Abs(point.Z - a.Z), new(0, 0, -1)), (Math.Abs(point.Z - b.Z), new(0, 0, 1))
        };
        normal = faces.MinBy(face => face.Distance).Normal;
        return true;
    }

    private PveTowerEntityData? FindWall(Vector3f from, Vector3f to, bool movement, out float fraction)
    {
        fraction = 1;
        PveTowerEntityData? hit = null;
        foreach (var tower in _towers)
        {
            var wall = _layout.Walls.Single(w => w.Id == tower.Id);
            var lo = wall.Lower - (movement ? new Vector3f(45, 45, 180) : default);
            var hi = wall.Upper + (movement ? new Vector3f(45, 45, 0) : default);
            if (movement && Contains(from, lo, hi) && !Contains(to, lo, hi)) continue;
            float enter = 0, exit = fraction;
            if (!Clip(from.X, to.X, lo.X, hi.X, ref enter, ref exit)
                || !Clip(from.Y, to.Y, lo.Y, hi.Y, ref enter, ref exit)
                || !Clip(from.Z, to.Z, lo.Z, hi.Z, ref enter, ref exit)) continue;
            fraction = enter;
            hit = tower;
        }
        return hit;
    }

    private static bool Contains(Vector3f p, Vector3f lo, Vector3f hi) =>
        p.X > lo.X && p.X < hi.X && p.Y > lo.Y && p.Y < hi.Y && p.Z > lo.Z && p.Z < hi.Z;

    private static bool Clip(float from, float to, float lo, float hi, ref float enter, ref float exit)
    {
        var d = to - from;
        if (Math.Abs(d) < 0.0001f) return from >= lo && from <= hi;
        float a = (lo - from) / d, b = (hi - from) / d;
        enter = Math.Max(enter, Math.Min(a, b));
        exit = Math.Min(exit, Math.Max(a, b));
        return enter <= exit;
    }
}

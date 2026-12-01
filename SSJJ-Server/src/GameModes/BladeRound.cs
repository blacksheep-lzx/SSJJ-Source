using NetData;
using SSJJ.Server.Config;
using SSJJ.Server.Network;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.GameModes;

internal sealed class BladeRound(BspMapData map, int reviveMs)
{
    internal const int RoundMs = 150_000;
    private const int IntermissionMs = 3000;
    private const float SupplyRadius = 50f;
    // Capture establishes the channel time and team pairing. The local interaction radius
    // is a fallback until a positional capture of both players at channel start is available.
    private const float ReviveRadius = 150f;
    private readonly Dictionary<int, (PlayerBasicInfo Actor, PlayerBasicInfo Target, int Started)> _revives = new();
    private readonly List<int> _removed = new();
    private int _elapsedMs;
    private int _intermissionRemaining;
    internal bool InIntermission => _intermissionRemaining > 0;
    internal int RemainingMs => Math.Max(0, RoundMs - _elapsedMs);

    internal IReadOnlyList<SceneBufEntityData> SupplyPoints { get; } = map.WeaponRechargePoints.Select((point, i) => new SceneBufEntityData
    {
        Id = 3_600_000 + i, EType = 9, BufName = "weapon", Radius = SupplyRadius,
        X = point.Position.X, Y = point.Position.Y, Z = point.Position.Z, Team = 0, Show = true
    }).ToArray();

    internal bool IsAtSupplyPoint(PlayerBasicInfo player) => map.WeaponRechargePoints.Any(point =>
        (point.Team == 0 || point.Team == player.Team) && Near(player, point.Position.X, point.Position.Y, point.Position.Z, SupplyRadius));

    internal void HandleRevive(PlayerBasicInfo player, bool held, int now, IReadOnlyList<PlayerBasicInfo> players,
        TcpBattleGateway tcp, Action<PlayerBasicInfo, PlayerBasicInfo> revive)
    {
        _revives.TryGetValue(player.Id, out var attempt);
        PlayerBasicInfo? target = attempt.Target;
        if (target != null && (!held || InIntermission || player.IsDead || !CanRevive(player, target)))
        {
            Cancel(player.Id, tcp);
            return;
        }
        if (!held || InIntermission || player.IsDead) return;
        if (target == null)
        {
            target = players.FirstOrDefault(p => CanRevive(player, p) && _revives.Values.All(r => r.Target != p));
            if (target == null) return;
            _revives[player.Id] = (player, target, now);
            tcp.SendBladeReviveProgress(player, target, reviveMs);
            return;
        }
        if (now - attempt.Started < reviveMs) return;
        Cancel(player.Id, tcp);
        revive(player, target);
        tcp.BroadcastBladeRevive(player, target);
    }

    internal void Remove(PlayerBasicInfo player, TcpBattleGateway tcp)
    {
        _removed.Clear();
        foreach (var (id, attempt) in _revives)
            if (id == player.Id || attempt.Target == player) _removed.Add(id);
        foreach (int id in _removed) Cancel(id, tcp);
    }

    internal int Tick(int elapsedMs, IReadOnlyList<PlayerBasicInfo> players, TcpBattleGateway tcp, Action reset)
    {
        if (InIntermission)
        {
            _intermissionRemaining = Math.Max(0, _intermissionRemaining - elapsedMs);
            if (!InIntermission)
            {
                _elapsedMs = 0;
                reset();
            }
            return 0;
        }
        _elapsedMs = Math.Min(RoundMs, _elapsedMs + elapsedMs);
        int alive1 = 0, alive2 = 0;
        bool team1 = false, team2 = false;
        foreach (var player in players)
        {
            if (player.Team == 1) { team1 = true; if (!player.IsDead) alive1++; }
            if (player.Team == 2) { team2 = true; if (!player.IsDead) alive2++; }
        }
        if (!team1 || !team2 || RemainingMs > 0 && alive1 > 0 && alive2 > 0) return 0;
        _intermissionRemaining = IntermissionMs;
        foreach (int id in _revives.Keys.ToArray()) Cancel(id, tcp);
        return alive1 > alive2 ? 1 : alive2 > alive1 ? 2 : -1;
    }

    private void Cancel(int actorId, TcpBattleGateway tcp)
    {
        if (_revives.Remove(actorId, out var attempt))
            tcp.SendBladeReviveProgress(attempt.Actor, attempt.Target, 0);
    }

    private static bool CanRevive(PlayerBasicInfo player, PlayerBasicInfo target) => target.IsDead && target != player
        && player.Team == target.Team && Near(player, target.PosX, target.PosY, target.PosZ, ReviveRadius);

    private static bool Near(PlayerBasicInfo player, float x, float y, float z, float radius)
    {
        var delta = new Vector3f(player.PosX - x, player.PosY - y, player.PosZ - z);
        return delta.X * delta.X + delta.Y * delta.Y + delta.Z * delta.Z <= radius * radius;
    }
}

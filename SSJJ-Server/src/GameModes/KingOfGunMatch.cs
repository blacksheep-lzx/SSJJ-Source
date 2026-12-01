using NetData;
using SSJJ.Server.Config;
using SSJJ.Server.Network;
using SSJJ.Server.QuakeServer;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.GameModes;

internal sealed class KingOfGunMatch(GameTables tables, int killsPerStage)
{
    private static readonly string[] RifleChoices = ["yinyang_rifle", "ak47_legend_t", "ak47_glory"];
    // Method 47 contains the opening rifle choices. Later stage weapons are observed in
    // the leading player's Method 6 kill notices while Method 45 identifies the stage.
    private static readonly string[] StageWeapons =
    [
        RifleChoices[0], "break_star_machinegun_legend2", "awm_legend_ct", "thunder_submachinegun_legend2",
        "ray_shotgun", "dusk_pistol2", "light_edge_grenade", "mikaduki_sword_dkl"
    ];

    private const string MeleeWeapon = "mikaduki_sword_dkl";
    private readonly Dictionary<int, (int Level, int Kills)> _progress = new();
    private readonly Dictionary<int, int> _rifles = new();
    private readonly Dictionary<int, int> _rifleChoiceDeadline = new();
    private int _leaderId;

    internal static IEnumerable<string> Weapons => StageWeapons.Concat(RifleChoices).Distinct();
    internal string? WinnerName { get; private set; }

    internal void Reset(IReadOnlyList<PlayerBasicInfo> players)
    {
        _progress.Clear();
        _rifles.Clear();
        _rifleChoiceDeadline.Clear();
        WinnerName = null;
        _leaderId = 0;
        foreach (var player in players) Equip(player, playRaise: false);
    }

    internal void Equip(PlayerBasicInfo player, bool playRaise)
    {
        int level = _progress.GetValueOrDefault(player.Id).Level;
        string name = level == 0 ? RifleChoices[_rifles.GetValueOrDefault(player.Id)] : StageWeapons[level];
        var def = tables.GetWeapon(name);
        int slot = def.IsMelee || (player.IsBot && def.IsThrowable) ? 3
            : def.IsThrowable ? 4 : def.WeaponType == 0 ? 2 : 1;
        var bag = new BagSlotConfig
        {
            Primary = slot == 1 ? name : "",
            Secondary = slot == 2 ? name : "",
            Melee = MeleeWeapon,
            Throwable = slot == 4 ? name : ""
        };
        player.Loadout = new PlayerLoadout(new[] { bag }, tables);
        // Start from an empty slot so Switch doesn't save the previous stage's ammo into the new bag.
        player.CurrentWeapon = 0;
        player.Loadout.Switch(player, 1, slot, tables, playRaise);
    }

    internal void SendInitial(TcpBattleGateway tcp, ClientSession session, PlayerBasicInfo player, IReadOnlyList<PlayerBasicInfo> players)
    {
        if (FindLeader(players) is { } leader) tcp.SendTo(session, 45, Score(leader));
        tcp.SendTo(session, 46, Score(player));
        SendRifleChoices(tcp, session);
        tcp.SendTo(session, 48, new IntData { Data = _progress.GetValueOrDefault(player.Id).Level });
    }

    internal void SendRifleChoices(TcpBattleGateway tcp, ClientSession session)
    {
        if (_progress.GetValueOrDefault(session.PlayerId).Level != 0) return;
        var list = new KingOfGunShowWeaponListData();
        list.WeaponNames.AddRange(RifleChoices);
        tcp.SendTo(session, 47, list);
        _rifleChoiceDeadline[session.PlayerId] = G_Combat.CurrentServerTimeMs + 5000;
    }

    internal bool TryChooseRifle(PlayerBasicInfo player, int selection, int now)
    {
        if (selection < 1 || selection > RifleChoices.Length || _progress.GetValueOrDefault(player.Id).Level != 0
            || _rifleChoiceDeadline.GetValueOrDefault(player.Id) <= now) return false;
        _rifleChoiceDeadline.Remove(player.Id);
        _rifles[player.Id] = selection - 1;
        Equip(player, playRaise: true);
        return true;
    }

    internal void Remove(int playerId)
    {
        _progress.Remove(playerId);
        _rifles.Remove(playerId);
        _rifleChoiceDeadline.Remove(playerId);
    }

    internal void RecordKill(PlayerBasicInfo? killer, PlayerBasicInfo? victim, IReadOnlyList<PlayerBasicInfo> players, TcpBattleGateway tcp)
    {
        if (killer == null || victim == null || killer.Id == victim.Id || WinnerName != null) return;
        // The recorded knife kills increased personal progress. The client handlers don't
        // expose a demotion rule, and the capture doesn't establish a victim demotion branch.
        var (level, kills) = _progress.GetValueOrDefault(killer.Id);
        _progress[killer.Id] = (level, kills + 1);
        var session = tcp.Sessions.Snapshot().FirstOrDefault(s => s.IsSpawned && s.PlayerId == killer.Id);
        if (session != null) tcp.SendTo(session, 46, Score(killer));
        if (kills + 1 == killsPerStage)
        {
            if (level == StageWeapons.Length - 1) WinnerName = killer.PlayerName;
            else
            {
                _progress[killer.Id] = (++level, 0);
                Equip(killer, playRaise: true);
                if (session != null)
                {
                    tcp.SendTo(session, 48, new IntData { Data = level });
                    tcp.SendTo(session, 46, Score(killer));
                }
            }
        }
        PublishLeader(tcp, players);
    }

    internal void PublishLeader(TcpBattleGateway tcp, IReadOnlyList<PlayerBasicInfo> players)
    {
        if (FindLeader(players) is { } leader) tcp.BroadcastKingOfGunLeader(Score(leader));
    }

    private PlayerBasicInfo? FindLeader(IReadOnlyList<PlayerBasicInfo> players)
    {
        var leader = players.OrderByDescending(p => _progress.GetValueOrDefault(p.Id))
            .ThenByDescending(p => p.Id == _leaderId).ThenBy(p => p.Id).FirstOrDefault();
        _leaderId = leader?.Id ?? 0;
        return leader;
    }

    private KingOfGunScoreData Score(PlayerBasicInfo player)
    {
        var (level, kills) = _progress.GetValueOrDefault(player.Id);
        return new KingOfGunScoreData
        {
            PlayerId = player.Id, PlayerName = player.PlayerName,
            Lv = level, CurKillNum = kills, MaxKillNum = killsPerStage
        };
    }
}

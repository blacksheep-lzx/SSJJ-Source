using NetData;
using SSJJ.Server.Network;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;
using SSJJUserCmd;

namespace SSJJ.Server.GameModes;

internal sealed class ParkourRun
{
    internal readonly record struct Pose(Vector3f Position, float Yaw);
    private readonly record struct Marker(int Id, Pose Pose);
    private sealed class Run
    {
        internal int? Started;
        internal int? Saving;
        internal int LastExp;
        internal int NextMarker;
        internal int Saves;
        internal int Reads;
        internal int Penalties;
        internal Pose? ManualSave;
        internal bool Finished;
        internal bool AnnouncedFinish;
    }

    internal static readonly Pose Spawn = new(new Vector3f(4302.48f, 417.97f, 258.58f), 0);

    // Marker IDs/positions are the four Key=102 state=0 rows from map101. The
    // interaction footprints and finish point use nearby player snapshots until
    // the official server-side trigger volumes are available.
    private static readonly Marker[] Markers =
    [
        new(2133259, new Pose(new Vector3f(7088.75f, 4102.42f, 2120.90f), -102)),
        new(2133261, new Pose(new Vector3f(11981.26f, 5971.36f, 2225.34f), -7)),
        new(2133263, new Pose(new Vector3f(13646.76f, 9530.71f, 2809.79f), 103)),
        new(2133265, new Pose(new Vector3f(13708.18f, 10124.99f, 4551.54f), 49))
    ];
    private static readonly Vector3f FinishApproach = new(9952.5f, 9553.4f, 2674.4f);
    private const int AutoSaveKey = 102;
    private const int ManualSaveKey = 101;
    private const int SaveChannelMs = 3000;
    private readonly Dictionary<int, Run> _runs = new();

    internal void Remove(int id) => _runs.Remove(id);

    internal void Join(TcpBattleGateway tcp, ClientSession session, int now)
    {
        _runs[session.PlayerId] = new Run { LastExp = now };
        tcp.SendTo(session, 21, new ResetYawData { Yaw = Spawn.Yaw, Pitch = 0 });
        tcp.SendEmptyTo(session, 66);
    }

    internal Pose? Step(TcpBattleGateway tcp, ClientSession session, PlayerBasicInfo player, int buttons, int previous, int now, bool fell)
    {
        if (!_runs.TryGetValue(player.Id, out var run)) return null;
        if (now - run.LastExp >= 10_000)
        {
            run.LastExp = now;
            tcp.SendEmptyTo(session, 66);
        }
        if (run.Finished) return null;
        int pressed = buttons & ~previous;
        bool interact = (pressed & ButtonConstant.Demolition) != 0;
        var pose = new Pose(new Vector3f(player.PosX, player.PosY, player.PosZ), player.ViewYaw);
        if (run.Started == null)
        {
            if (!interact) return fell ? Spawn : null;
            run.Started = now;
            Send(tcp, session, 1, [2000, 5]);
            SendMarker(tcp, session, AutoSaveKey, Markers[0], 0);
        }

        if (run.NextMarker < Markers.Length && Near(pose.Position, Markers[run.NextMarker].Pose.Position, 230))
        {
            var marker = Markers[run.NextMarker++];
            SendMarker(tcp, session, AutoSaveKey, marker, 1);
            Send(tcp, session, 1, [2000, 12]);
            if (run.NextMarker < Markers.Length)
                SendMarker(tcp, session, AutoSaveKey, Markers[run.NextMarker], 0);
            SendMarker(tcp, session, ManualSaveKey, new Marker(2133269, marker.Pose), run.NextMarker == 1 ? 0 : 1);
            Send(tcp, session, 1, [2000, 12, run.NextMarker == 1 ? 0 : 1, 2]);
        }

        const int move = ButtonConstant.Forward | ButtonConstant.Backward | ButtonConstant.Left | ButtonConstant.Right | ButtonConstant.Jump;
        bool saveHeld = (buttons & ButtonConstant.Q) != 0 && player.OnGround && (buttons & move) == 0 && !fell;
        if (run.Saving is int saving && (!saveHeld || now - saving >= SaveChannelMs))
        {
            run.Saving = null;
            SendSaveProgress(tcp, session, player.PlayerName, 0);
            if (saveHeld) Save(tcp, session, run, pose);
        }
        else if (saveHeld && (pressed & ButtonConstant.Q) != 0)
        {
            run.Saving = now;
            SendSaveProgress(tcp, session, player.PlayerName, SaveChannelMs);
        }
        if (player.OnGround && !fell && (pressed & ButtonConstant.ThrowWeapon) != 0)
            Save(tcp, session, run, pose);

        if (fell || (pressed & ButtonConstant.Skill) != 0)
        {
            if (fell) run.Penalties++;
            run.Reads++;
            Send(tcp, session, 1, [2000, 2, run.Reads]);
            var reset = run.ManualSave ?? (run.NextMarker > 0 ? Markers[run.NextMarker - 1].Pose : Spawn);
            tcp.SendTo(session, 21, new ResetYawData { Yaw = reset.Yaw, Pitch = 0 });
            return reset;
        }

        if (run.NextMarker == Markers.Length)
        {
            if (!run.AnnouncedFinish && Near(pose.Position, new Vector3f(12143.41f, 9099.03f, 4974.41f), 350))
            {
                run.AnnouncedFinish = true;
                Send(tcp, session, 1, [2000, 8]);
            }
            if (interact && Near(pose.Position, FinishApproach, 420))
            {
                run.Finished = true;
                Send(tcp, session, 3, [Math.Max(0, now - run.Started.Value), run.Penalties, run.Saves, run.Reads]);
                Send(tcp, session, 1, [0, 11]);
                // Method 224 calls Process.Kill on the native client. It is not a
                // prerequisite for the Key=3 settlement and the local room stays open.
            }
        }
        return null;
    }

    private static void Save(TcpBattleGateway tcp, ClientSession session, Run run, Pose pose)
    {
        run.ManualSave = pose;
        int id = ++run.Saves % 2 == 1 ? 2133270 : 2133269;
        SendMarker(tcp, session, ManualSaveKey, new Marker(id, pose), run.Saves == 1 ? 0 : 1);
        Send(tcp, session, 1, [2000, 1, run.Saves, 2]);
    }

    private static void SendSaveProgress(TcpBattleGateway tcp, ClientSession session, string name, int time) =>
        tcp.SendTo(session, 15, new ProgressData { Type = ProgressType.SAVEPOINT, Time = time, PlayerName = name });

    private static bool Near(Vector3f a, Vector3f b, float radius)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz <= radius * radius;
    }

    private static void SendMarker(TcpBattleGateway tcp, ClientSession session, int key, Marker marker, int state)
    {
        var point = marker.Pose.Position;
        Send(tcp, session, key, [marker.Id, state], [point.X, point.Y, point.Z]);
    }

    private static void Send(TcpBattleGateway tcp, ClientSession session, int key, int[] values, float[]? coords = null)
    {
        var message = new SimpleProto { Key = key };
        message.Ins.AddRange(values);
        if (coords != null) message.Fs.AddRange(coords);
        tcp.SendTo(session, 100, message);
    }
}

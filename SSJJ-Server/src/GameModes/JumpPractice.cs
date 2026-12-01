using System.Text.Json;
using SSJJ.Server.Physics;

namespace SSJJ.Server.GameModes;

internal sealed class JumpPractice
{
    internal enum Action { None, Start, Checkpoint, Finish, Fall, Restart }
    internal readonly record struct StepResult(Action Action, int Checkpoints, int ElapsedMs, int? BestMs, Vector3f? ResetPosition = null);

    private sealed record Course(int SceneId, string Name, float FallBelow, Platform[] Platforms);
    private sealed record Platform(string Role, float[] Center, float[] Size)
    {
        internal Vector3f Landing => new(Center[0], Center[1], Center[2] + Size[2] / 2 + 2f);

        internal bool ContainsLanding(Vector3f foot)
        {
            return ContainsHorizontal(foot)
                && MathF.Abs(foot.Z - Landing.Z) <= 12f;
        }

        internal bool ContainsHorizontal(Vector3f foot) =>
            MathF.Abs(foot.X - Center[0]) <= Size[0] / 2f && MathF.Abs(foot.Y - Center[1]) <= Size[1] / 2f;
    }

    private sealed class Run
    {
        internal int? StartMs;
        internal int NextCheckpoint;
        internal int? BestMs;
        internal bool Finished;
        internal bool OnStartPad;
    }

    private readonly Dictionary<int, Run> _runs = new();
    private readonly Platform _start;
    private readonly Platform _finish;
    private readonly Platform[] _checkpoints;
    private readonly float _fallBelow;

    private JumpPractice(Course course)
    {
        _start = course.Platforms[0];
        _finish = course.Platforms[^1];
        _checkpoints = course.Platforms.Where(p => p.Role == "checkpoint").ToArray();
        _fallBelow = course.FallBelow;
    }

    internal static JumpPractice Load(string coursePath, int sceneId)
    {
        var course = JsonSerializer.Deserialize<Course>(File.ReadAllText(coursePath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (course == null || course.SceneId != sceneId || !float.IsFinite(course.FallBelow)
            || course.Platforms is not { Length: >= 3 } || course.Platforms[0]?.Role != "start"
            || course.Platforms[^1]?.Role != "finish" || !course.Platforms.Any(p => p?.Role == "checkpoint")
            || course.Platforms.Skip(1).SkipLast(1).Any(p => p?.Role is not ("platform" or "checkpoint"))
            || course.Platforms.Any(p => p == null || p.Center is not { Length: 3 } || p.Size is not { Length: 3 }
                || p.Center.Any(v => !float.IsFinite(v)) || p.Size.Any(v => !float.IsFinite(v) || v <= 0)
                || p.Center[2] - p.Size[2] / 2 <= course.FallBelow))
            throw new InvalidDataException("Jump practice course layout or scene ID is invalid.");

        return new JumpPractice(course);
    }

    internal void Remove(int playerId) => _runs.Remove(playerId);

    internal StepResult Step(int playerId, Vector3f foot, bool grounded, bool restart, int nowMs)
    {
        if (!_runs.TryGetValue(playerId, out var run))
        {
            run = new Run();
            _runs.Add(playerId, run);
        }
        int Elapsed() => run.StartMs is int start ? Math.Max(0, nowMs - start) : 0;

        if (restart)
        {
            run.StartMs = null;
            run.NextCheckpoint = 0;
            run.Finished = false;
            run.OnStartPad = false;
            return new StepResult(Action.Restart, 0, 0, run.BestMs, _start.Landing);
        }
        if (foot.Z < _fallBelow)
        {
            var landing = run.NextCheckpoint > 0 ? _checkpoints[run.NextCheckpoint - 1].Landing : _start.Landing;
            return new StepResult(Action.Fall, run.NextCheckpoint, Elapsed(), run.BestMs, landing);
        }
        if (run.Finished) return default;
        if (run.StartMs == null)
        {
            if (grounded && _start.ContainsLanding(foot)) run.OnStartPad = true;
            if (!run.OnStartPad || _start.ContainsHorizontal(foot)) return default;
            run.StartMs = nowMs;
            return new StepResult(Action.Start, 0, 0, run.BestMs);
        }
        if (!grounded) return default;
        int index = run.NextCheckpoint;
        if (index < _checkpoints.Length)
        {
            if (!_checkpoints[index].ContainsLanding(foot)) return default;
            run.NextCheckpoint++;
            return new StepResult(Action.Checkpoint, run.NextCheckpoint, Elapsed(), run.BestMs);
        }
        if (!_finish.ContainsLanding(foot)) return default;

        int elapsed = Elapsed();
        run.BestMs = Math.Min(run.BestMs ?? elapsed, elapsed);
        run.Finished = true;
        return new StepResult(Action.Finish, run.NextCheckpoint, elapsed, run.BestMs);
    }
}

using System;
using System.Collections.Generic;
using SSJJ.Server.Physics;
using SSJJ.Server.Snapshot;

namespace SSJJ.Server.Bots;

internal sealed class PlayerBotBrain(int id, Random rng, BotProfile profile)
{
	private const int ScanMs = 60;

	private const int MemoryMs = 2000;

	private readonly (int Time, Vector3f Point)[] _samples = new (int, Vector3f)[8];

	private readonly PlayerBasicInfo?[] _candidates = new PlayerBasicInfo[8];

	private readonly float[] _distances = new float[8];

	private int _sampleCount;

	private int _sampleIndex;

	private int _nextScan;

	private int _seenAt;

	private int _fireAt;

	private int _lostAt;

	private int _rememberedId;

	private int _burstRemaining;

	private int _nextBurst;

	private int _scopeReady;

	private bool _lockedBeforeLoss;

	private bool _needsRelease;

	private float _yawBias;

	private float _pitchBias;

	internal PlayerBasicInfo? Target { get; private set; }

	internal Vector3f LastKnownPosition { get; private set; }

	internal int SeenAt => _seenAt;

	internal int BurstNumber { get; private set; }

	internal float BurstScale { get; set; } = 1.0f;

	internal float PauseScale { get; set; } = 1.0f;

	internal int LastDamagedAt { get; private set; }

	internal Vector3f LastDamageOrigin { get; private set; }

	internal bool IsTargetInvincible => Target != null && Target.InvincibleTime > 0;

	internal bool HasMemory(int now)
	{
		if (_rememberedId != 0)
		{
			return now - _lostAt < 2000;
		}
		return false;
	}

	internal void Reset(int now)
	{
		Target = null;
		_rememberedId = 0;
		_lockedBeforeLoss = false;
		LastDamagedAt = 0;
		LastDamageOrigin = default;
		_sampleCount = (_sampleIndex = (_burstRemaining = (_nextBurst = (_scopeReady = 0))));
		_needsRelease = false;
		_nextScan = now + id % 60;
	}

	internal void Observe(int now, PlayerBasicInfo self, List<PlayerBasicInfo> players, bool ffa, Func<Vector3f, Vector3f, bool> lineOfSight)
	{
		PlayerBasicInfo? target = Target;
		if (target != null && (!IsOpponent(target, self, ffa) || !players.Contains(target)))
		{
			Lose(now);
		}
		if (now < _nextScan)
		{
			return;
		}
		_nextScan = now + 60;
		Vector3f vector3f = Eye(self);
		PlayerBasicInfo? target2 = Target;
		if (target2 != null && InsideView(self, vector3f, AimPoint(target2), out var _, isLockedTarget: true) && HasLineOfSightTo(vector3f, target2, lineOfSight))
		{
			Remember(now, target2);
			return;
		}
		if (Target != null)
		{
			Lose(now);
		}
		int num = 0;
		foreach (PlayerBasicInfo player in players)
		{
			if (!IsOpponent(player, self, ffa) || !InsideView(self, vector3f, AimPoint(player), out var distance2))
			{
				continue;
			}
			int num2 = num;
			while (num2 > 0 && distance2 < _distances[num2 - 1])
			{
				num2--;
			}
			if (num2 != _candidates.Length)
			{
				num = Math.Min(num + 1, _candidates.Length);
				for (int num3 = num - 1; num3 > num2; num3--)
				{
					_candidates[num3] = _candidates[num3 - 1];
					_distances[num3] = _distances[num3 - 1];
				}
				_candidates[num2] = player;
				_distances[num2] = distance2;
			}
		}
		for (int i = 0; i < num; i++)
		{
			PlayerBasicInfo? playerBasicInfo = _candidates[i];
			if (playerBasicInfo != null && HasLineOfSightTo(vector3f, playerBasicInfo, lineOfSight))
			{
				bool flag = playerBasicInfo.Id == _rememberedId && _lockedBeforeLoss && now - _lostAt <= 750 && (Feet(playerBasicInfo) - LastKnownPosition).Length() <= 260f;
				Target = playerBasicInfo;
				_seenAt = now;
				_fireAt = now + (flag ? profile.ReacquireMs : rng.Next(profile.ReactionMin, profile.ReactionMax + 1));
				_yawBias = SignedError();
				_pitchBias = SignedError() * 0.6f;
				_sampleCount = (_sampleIndex = 0);
				Remember(now, playerBasicInfo);
				break;
			}
		}
		Array.Clear(_candidates, 0, num);
	}

	internal void Lose(int now)
	{
		if (Target != null)
		{
			_lockedBeforeLoss = now >= _fireAt;
			_rememberedId = Target.Id;
			_lostAt = now;
			Target = null;
			_burstRemaining = 0;
		}
	}

	internal (float Yaw, float Pitch) Aim(int now, PlayerBasicInfo self)
	{
		int num = (_sampleIndex - 1 + _samples.Length) % _samples.Length;
		Vector3f item = _samples[num].Point;
		for (int i = 0; i < _sampleCount; i++)
		{
			item = _samples[num].Point;
			if (_samples[num].Time <= now - profile.TrackingMs)
			{
				break;
			}
			num = (num - 1 + _samples.Length) % _samples.Length;
		}
		(float Yaw, float Pitch) tuple = Angles(item - Eye(self));
		float item2 = tuple.Yaw;
		float item3 = tuple.Pitch;
		float num2 = Math.Clamp(1f - (float)(now - _fireAt) / 950f, 0.16f, 1f);
		return (Yaw: item2 + _yawBias * num2, Pitch: item3 + _pitchBias * num2);
	}

	internal void Turn(PlayerBasicInfo self, float yaw, float pitch, float dt)
	{
		float num = profile.TurnRate * dt;
		self.ViewYaw = Wrap(self.ViewYaw + Math.Clamp(Wrap(yaw - self.ViewYaw), 0f - num, num));
		self.ViewPitch += Math.Clamp(pitch - self.ViewPitch, (0f - num) * 0.7f, num * 0.7f);
	}

	internal bool Ready(int now, PlayerBasicInfo self, float yaw, float pitch, float tolerance, Func<Vector3f, Vector3f, bool> lineOfSight)
	{
		PlayerBasicInfo? target = Target;
		if (target == null || now < _fireAt || Math.Abs(Wrap(yaw - self.ViewYaw)) > tolerance || Math.Abs(pitch - self.ViewPitch) > tolerance)
		{
			return false;
		}
		if (lineOfSight(Eye(self), AimPoint(target)))
		{
			return true;
		}
		Lose(now);
		return false;
	}

	internal bool PullTrigger(int now)
	{
		if (_needsRelease)
		{
			_needsRelease = false;
			return false;
		}
		if (now >= _nextBurst)
		{
			return now >= _scopeReady;
		}
		return false;
	}

	internal void Scoped(int now)
	{
		_scopeReady = now + 200;
	}

	internal bool SteadyForBurst(int now)
	{
		if (now >= _fireAt - 100)
		{
			return now >= _nextBurst - 100;
		}
		return false;
	}

	internal void Fired(int now, bool singleShot)
	{
		float scale = Math.Clamp(BurstScale, 0.5f, 4.0f);
		if (_burstRemaining == 0)
		{
			BurstNumber++;
			if (singleShot)
			{
				_burstRemaining = 1;
			}
			else
			{
				int minB = Math.Max(1, (int)MathF.Round(profile.ShortBurst * scale));
				int maxB = Math.Max(minB, (int)MathF.Round(profile.LongBurst * scale));
				_burstRemaining = rng.Next(minB, maxB + 1);
			}
		}
		_needsRelease = singleShot;
		if (--_burstRemaining == 0)
		{
			float pauseFactor = Math.Clamp(PauseScale, 0.30f, 1.80f);
			int pauseMs = Math.Max(90, (int)MathF.Round(profile.PauseMs * pauseFactor));
			_nextBurst = now + pauseMs + rng.Next(-65, 76);
			_yawBias = SignedError() * 0.65f;
			_pitchBias = SignedError() * 0.4f;
		}
	}

	private void Remember(int now, PlayerBasicInfo player)
	{
		LastKnownPosition = Feet(player);
		_samples[_sampleIndex] = (Time: now, Point: AimPoint(player));
		_sampleIndex = (_sampleIndex + 1) % _samples.Length;
		_sampleCount = Math.Min(_samples.Length, _sampleCount + 1);
	}

	private float SignedError()
	{
		return ((rng.Next(2) == 0) ? (-1f) : 1f) * profile.AimError * (0.55f + rng.NextSingle() * 0.45f);
	}

	private static bool IsOpponent(PlayerBasicInfo p, PlayerBasicInfo self, bool ffa)
	{
		if (p.Id != self.Id && !p.IsDead)
		{
			if (!ffa)
			{
				return p.Team != self.Team;
			}
			return true;
		}
		return false;
	}

	internal void NotifyDamaged(int now, PlayerBasicInfo self, PlayerBasicInfo attacker)
	{
		if (attacker.Id == self.Id || attacker.IsDead)
		{
			return;
		}
		LastDamagedAt = now;
		LastDamageOrigin = Feet(attacker);
		if (Target == null)
		{
			LastKnownPosition = LastDamageOrigin;
			_rememberedId = attacker.Id;
			_lostAt = now;
			_lockedBeforeLoss = true;
		}
	}

	private static bool HasLineOfSightTo(Vector3f origin, PlayerBasicInfo target, Func<Vector3f, Vector3f, bool> lineOfSight)
	{
		return lineOfSight(origin, AimPoint(target)) || lineOfSight(origin, Eye(target));
	}

	private static bool InsideView(PlayerBasicInfo self, Vector3f origin, Vector3f target, out float distance, bool isLockedTarget = false)
	{
		Vector3f offset = target - origin;
		distance = offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z;
		if (distance > 42250000f)
		{
			return false;
		}
		var (num, num2) = Angles(offset);
		float pitchLimit = isLockedTarget ? 70f : 55f;
		if (Math.Abs(num2 - self.ViewPitch) > pitchLimit)
		{
			return false;
		}
		if (isLockedTarget)
		{
			return distance <= 90000f || Math.Abs(Wrap(num - self.ViewYaw)) <= 105f;
		}
		float yawLimit = distance <= 122500f ? 95f : 60f;
		return Math.Abs(Wrap(num - self.ViewYaw)) <= yawLimit;
	}

	internal static Vector3f Feet(PlayerBasicInfo p)
	{
		return new Vector3f(p.PosX, p.PosY, p.PosZ);
	}

	internal static Vector3f Eye(PlayerBasicInfo p)
	{
		return new Vector3f(p.PosX, p.PosY, p.PosZ + p.ViewHeight);
	}

	private static Vector3f AimPoint(PlayerBasicInfo p)
	{
		return new Vector3f(p.PosX, p.PosY, p.PosZ + Math.Min(120f, p.ViewHeight));
	}

	internal static (float Yaw, float Pitch) Angles(Vector3f offset)
	{
		return (Yaw: MathF.Atan2(offset.Y, offset.X) * (180f / (float)Math.PI), Pitch: MathF.Atan2(offset.Z, Math.Max(1f, offset.Length2D())) * (180f / (float)Math.PI));
	}

	internal static float Wrap(float angle)
	{
		return MathF.IEEERemainder(angle, 360f);
	}
}

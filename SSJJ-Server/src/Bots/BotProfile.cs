using System;
using SSJJ.Server.Config;

namespace SSJJ.Server.Bots;

public sealed record BotProfile(int ReactionMin, int ReactionMax, int ReacquireMs, int TrackingMs, int ShortBurst, int LongBurst, int PauseMs, float TurnRate, float AimError)
{
	internal static BotProfile For(string difficulty)
	{
		if (!(difficulty == "easy"))
		{
			if (difficulty == "hard")
			{
				return new BotProfile(250, 420, 200, 90, 3, 6, 350, 335f, 0.8f);
			}
			return new BotProfile(350, 550, 280, 140, 2, 5, 485, 220f, 1.35f);
		}
		return new BotProfile(500, 750, 350, 200, 2, 3, 650, 155f, 2.4f);
	}

	internal static BotProfile ApplyOverride(BotProfile baseProfile, DifficultyOverride? ov)
	{
		if (ov == null) return baseProfile;
		var profile = baseProfile;
		string? normMode = ServerConfig.NormalizeBotDifficulty(ov.Mode);
		if (normMode != null)
		{
			profile = For(normMode);
		}
		int reactionMin = ov.ReactionMin.HasValue ? Math.Clamp(ov.ReactionMin.Value, 80, 2000) : profile.ReactionMin;
		int reactionMax = ov.ReactionMax.HasValue ? Math.Clamp(ov.ReactionMax.Value, reactionMin, 2500) : Math.Max(reactionMin, profile.ReactionMax);
		float turnRate = ov.TurnRate.HasValue && float.IsFinite(ov.TurnRate.Value) ? Math.Clamp(ov.TurnRate.Value, 40f, 720f) : profile.TurnRate;
		float aimError = ov.AimError.HasValue && float.IsFinite(ov.AimError.Value) ? Math.Clamp(ov.AimError.Value, 0f, 10f) : profile.AimError;
		return profile with
		{
			ReactionMin = reactionMin,
			ReactionMax = reactionMax,
			TurnRate = turnRate,
			AimError = aimError
		};
	}
}

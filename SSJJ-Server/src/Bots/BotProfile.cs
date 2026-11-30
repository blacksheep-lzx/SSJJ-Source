namespace SSJJ.Server.Bots;

internal sealed record BotProfile(int ReactionMin, int ReactionMax, int ReacquireMs, int TrackingMs, int ShortBurst, int LongBurst, int PauseMs, float TurnRate, float AimError)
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
}

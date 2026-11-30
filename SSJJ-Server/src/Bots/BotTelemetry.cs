using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SSJJ.Server.Bots;

public sealed class BotTelemetry : IDisposable
{
	private readonly StreamWriter? _writer;

	private readonly Dictionary<int, (int Contact, int Recovery, bool Fired)> _previous = new Dictionary<int, (int, int, bool)>();

	private readonly int[] _tickBuckets = new int[401];

	private int _ticks;

	private int _shots;

	private int _hits;

	private int _kills;

	private int _contacts;

	private int _recoveries;

	public bool Enabled => _writer != null;

	public BotTelemetry(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		try
		{
			string? directoryName = Path.GetDirectoryName(Path.GetFullPath(path));
			if (!string.IsNullOrEmpty(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			_writer = new StreamWriter(path, append: false)
			{
				AutoFlush = true
			};
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("[SSJJ-Server][TELEMETRY] open failed: " + ex.Message);
		}
	}

	public void Write(object record)
	{
		if (_writer == null)
		{
			return;
		}
		try
		{
			_writer.WriteLine(JsonSerializer.Serialize(record));
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine("[SSJJ-Server][TELEMETRY] write failed: " + ex.Message);
		}
	}

	internal void Observe(BotAgent bot, int now)
	{
		(int, int, bool) valueOrDefault = _previous.GetValueOrDefault(bot.Id);
		int contactId = bot.ContactId;
		bool flag = valueOrDefault.Item1 == contactId && valueOrDefault.Item3;
		if (valueOrDefault.Item1 != contactId)
		{
			if (valueOrDefault.Item1 != 0)
			{
				Write(new
				{
					t = now,
					ev = "lost",
					bot = bot.Id,
					target = valueOrDefault.Item1
				});
			}
			if (contactId != 0)
			{
				_contacts++;
				Write(new
				{
					t = now,
					ev = "seen",
					bot = bot.Id,
					target = contactId
				});
			}
		}
		if (bot.ShotThisTick)
		{
			_shots++;
			Write(new
			{
				t = now,
				ev = "shot",
				bot = bot.Id,
				target = contactId,
				weapon = bot.Snap.CurrentWeaponName,
				burst = bot.BurstNumber,
				first = (contactId != 0 && !flag),
				reactionMs = ((contactId != 0 && !flag) ? new int?(bot.ContactAgeMs) : ((int?)null))
			});
			flag = true;
		}
		if (valueOrDefault.Item2 != bot.RecoveryCount)
		{
			_recoveries += bot.RecoveryCount - valueOrDefault.Item2;
			Write(new
			{
				t = now,
				ev = "route_recovery",
				bot = bot.Id,
				stalledMs = 700
			});
		}
		_previous[bot.Id] = (contactId, bot.RecoveryCount, flag);
	}

	internal void RecordHit(int now, int bot, int target, int healthDamage, bool headshot)
	{
		_hits++;
		Write(new
		{
			t = now,
			ev = "hit",
			bot = bot,
			target = target,
			healthDamage = healthDamage,
			headshot = headshot
		});
	}

	internal void RecordKill(int now, int bot, int target)
	{
		_kills++;
		Write(new
		{
			t = now,
			ev = "kill",
			bot = bot,
			target = target
		});
	}

	internal void RecordTick(long start)
	{
		int num = Math.Min(_tickBuckets.Length - 1, (int)(Stopwatch.GetElapsedTime(start).TotalMilliseconds * 20.0));
		_tickBuckets[num]++;
		_ticks++;
	}

	public void Dispose()
	{
		if (Enabled)
		{
			int num = 0;
			int i;
			for (i = 0; i < _tickBuckets.Length - 1; i++)
			{
				num += _tickBuckets[i];
				if ((double)num >= (double)_ticks * 0.95)
				{
					break;
				}
			}
			Write(new
			{
				ev = "summary",
				ticks = _ticks,
				botPhaseP95Ms = (float)(i + 1) / 20f,
				shots = _shots,
				hits = _hits,
				kills = _kills,
				contacts = _contacts,
				recoveries = _recoveries
			});
		}
		_writer?.Dispose();
	}
}

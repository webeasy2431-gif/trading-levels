using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

public static class Harness
{
	static int pass, fail;
	static void Check(bool ok, string name)
	{
		if (ok) pass++; else { fail++; Console.WriteLine("FAIL: " + name); }
	}

	static readonly DateTime T0 = new DateTime(2026, 12, 18, 14, 0, 0);

	// An engine with "normal size" 5 learned from quotes far from the test prices.
	static PsiEngine Warm(out DateTime t)
	{
		PsiEngine e = new PsiEngine();
		e.TickSize = 0.25;
		t = T0;
		for (int i = 0; i < 60; i++) { e.OnBid(t, 90.00, 5); e.OnAsk(t, 90.25, 5); }
		t = t.AddSeconds(1);
		return e;
	}

	static void Quote(PsiEngine e, DateTime t, double bid, long bs, double ask, long @as) { e.OnBid(t, bid, bs); e.OnAsk(t, ask, @as); }

	public static int Main()
	{
		DateTime t;

		// ---------- A. warm-up ----------
		{
			PsiEngine e = new PsiEngine(); e.TickSize = 0.25; t = T0;
			for (int i = 0; i < 40; i++) Quote(e, t, 100.00, 10, 100.25, 10);   // 80 sized quotes: not warmed up
			for (int i = 0; i < 6; i++) { e.OnTrade(t, 100.00, 10); e.OnBid(t, 100.00, 10); }
			Check(!e.WarmedUp && e.NewFinds.Count == 0, "A1 no find before 100 sized quotes");
			Check(e.SizeSamples == 86, "A2 sizes counted (" + e.SizeSamples + ")");
		}

		// ---------- O. normal size = median ----------
		{
			PsiEngine e = new PsiEngine(); e.TickSize = 0.25;
			for (int i = 1; i <= 101; i++) e.OnBid(T0, 90.00, i);
			Check(e.WarmedUp && e.Normal == 50.5, "O1 median of 1..100 = 50.5 (" + e.Normal + ")");
			e.OnAsk(T0, 90.25, 0);
			Check(e.SizeSamples == 101, "O2 zero-size quote not counted");
		}
		{
			PsiEngine e = Warm(out t);
			Check(e.Normal == 5, "O3 warm normal 5");
		}

		// ---------- B. iceberg on the bid ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 10); Check(e.NewFinds.Count == 0, "B1 10 traded: nothing");
			e.OnBid(t, 100.00, 10);
			e.OnTrade(t, 100.00, 10); Check(e.NewFinds.Count == 0, "B2 20 traded (< 3 x 10 shown): nothing");
			e.OnBid(t, 100.00, 10);
			e.OnTrade(t, 100.00, 9); Check(e.NewFinds.Count == 0, "B3 29 traded: nothing");
			e.OnTrade(t.AddSeconds(1), 100.00, 1);
			Check(e.NewFinds.Count == 1, "B4 30 traded = 3 x 10 shown: found");
			PsiOutcome o = e.NewFinds[0];
			Check(o.Side == 1 && o.Price == 100.00 && o.TradedAtFind == 30 && o.MaxShown == 10 && o.Normal == 5, "B5 find details");
			Check(e.Levels.Count == 1 && e.Levels[0].Traded == 30 && e.Levels[0].Hits == 1 && e.Levels[0].Time == t.AddSeconds(1), "B6 level made");
			e.OnTrade(t.AddSeconds(2), 100.00, 5);
			Check(e.NewFinds.Count == 1 && e.Levels[0].Traded == 35, "B7 later trades add to the level, no second find");
			Check(e.Open.Count == 1, "B8 outcome tracking open");
		}

		// ---------- C. bid used up normally: no find ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 40, 100.25, 10);
			e.OnTrade(t, 100.00, 35);
			e.OnBid(t, 100.00, 5);
			e.OnTrade(t, 100.00, 5);
			e.OnBid(t, 99.75, 12);
			e.OnTrade(t, 99.75, 3);
			Check(e.NewFinds.Count == 0, "C1 40 shown, 40 traded, bid gave way: nothing");
		}

		// ---------- D. visible size grows: no find ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnBid(t, 100.00, 50);
			for (int i = 0; i < 6; i++) e.OnTrade(t, 100.00, 10);
			Check(e.NewFinds.Count == 0, "D1 60 traded against 50 shown: nothing");
		}

		// ---------- E. hidden seller at the offer ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 8);
			for (int i = 0; i < 2; i++) { e.OnTrade(t, 100.25, 8); e.OnAsk(t, 100.25, 8); }
			Check(e.NewFinds.Count == 0, "E1 16 lifted: nothing");
			e.OnTrade(t, 100.25, 8);
			Check(e.NewFinds.Count == 1 && e.NewFinds[0].Side == -1 && e.NewFinds[0].Price == 100.25 && e.NewFinds[0].TradedAtFind == 24, "E2 24 lifted vs 8 shown: hidden seller");
		}

		// ---------- size and minimum filters ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 2, 100.25, 10);
			for (int i = 0; i < 7; i++) { e.OnTrade(t, 100.00, 2); e.OnBid(t, 100.00, 2); }
			Check(e.NewFinds.Count == 0, "F1 14 traded vs 2 shown: under the 15 minimum");
			e.OnTrade(t, 100.00, 2);
			Check(e.NewFinds.Count == 0, "F2 16 traded: under 4 x normal 5 = 20");
			e.OnTrade(t, 100.00, 4);
			Check(e.NewFinds.Count == 1 && e.NewFinds[0].TradedAtFind == 20, "F3 20 traded: found");
		}

		// ---------- breaks ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			Check(e.NewFinds.Count == 1, "G0 found");
			PsiLevel lv = e.Levels[0];
			DateTime tb = t.AddMinutes(1);
			e.OnTrade(tb, 99.75, 1); e.OnTrade(tb, 99.50, 1); e.OnTrade(tb, 99.25, 1);
			Check(!lv.Broken && e.NewBreaks.Count == 0, "G1 3 ticks through: not broken");
			e.OnTrade(tb.AddSeconds(1), 99.00, 1);
			Check(lv.Broken && lv.BrokenTime == tb.AddSeconds(1) && e.NewBreaks.Count == 1, "G2 4 ticks through: broken");
			e.OnTrade(tb.AddSeconds(2), 98.00, 1);
			Check(e.NewBreaks.Count == 1, "G3 broken once only");
			// a hidden seller breaks upwards
			PsiEngine s = Warm(out t);
			Quote(s, t, 100.00, 10, 100.25, 5);
			s.OnTrade(t, 100.25, 20);
			Check(s.NewFinds.Count == 1 && s.NewFinds[0].Side == -1, "G4 seller found");
			s.OnTrade(t.AddSeconds(5), 101.00, 1);
			Check(!s.Levels[0].Broken, "G5 seller 3 ticks above: holds");
			s.OnTrade(t.AddSeconds(6), 101.25, 1);
			Check(s.Levels[0].Broken, "G6 seller 4 ticks above: broken");
		}

		// ---------- price comes back ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 20);
			Quote(e, t.AddSeconds(1), 100.25, 5, 100.50, 5);   // bid steps up
			Quote(e, t.AddSeconds(6), 100.00, 10, 100.25, 5);  // and back within 15 s
			e.OnTrade(t.AddSeconds(6), 100.00, 10);
			Check(e.NewFinds.Count == 1 && e.NewFinds[0].TradedAtFind == 30, "H1 back within 15 s: count carries on");

			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 20);
			Quote(e, t.AddSeconds(1), 100.25, 5, 100.50, 5);
			Quote(e, t.AddSeconds(20), 100.00, 10, 100.25, 5);   // back after 19 s
			e.OnTrade(t.AddSeconds(20), 100.00, 10);
			Check(e.NewFinds.Count == 0, "H2 back after 19 s: count starts again");

			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 20);
			e.OnBid(t.AddSeconds(1), 99.75, 8);                     // the bid gave way
			e.OnBid(t.AddSeconds(2), 100.00, 10);                   // and came back
			e.OnTrade(t.AddSeconds(2), 100.00, 10);
			Check(e.NewFinds.Count == 0, "H3 bid gave way and came back: count starts again");

			// a quiet bid that never moved keeps its count however long it sits
			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 20);
			e.OnBid(t.AddMinutes(5), 100.00, 10);
			e.OnTrade(t.AddMinutes(5), 100.00, 10);
			Check(e.NewFinds.Count == 1, "H4 bid never moved: count carries on after 5 minutes");
		}

		// ---------- a sale below the bid we know (quote update late) ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 99.75, 40);                 // traded before 99.75's quote arrived: not counted
			Check(e.NewFinds.Count == 0, "I1 trade before its quote: nothing");
			e.OnBid(t, 99.75, 5);
			e.OnTrade(t, 99.75, 15);
			Check(e.NewFinds.Count == 0, "I2 15 counted after the quote: under 4 x normal");
			e.OnTrade(t, 99.75, 5);
			Check(e.NewFinds.Count == 1 && e.NewFinds[0].TradedAtFind == 20 && e.NewFinds[0].Price == 99.75, "I3 20 counted after the quote: found");
		}

		// ---------- second visit to the same level ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			Quote(e, t.AddSeconds(1), 100.50, 5, 100.75, 5);
			Quote(e, t.AddSeconds(40), 100.00, 12, 100.25, 5);
			e.OnTrade(t.AddSeconds(40), 100.00, 36);
			Check(e.NewFinds.Count == 2 && e.Levels.Count == 1, "J1 second find merges into the same level");
			PsiLevel l = e.Levels[0];
			Check(l.Hits == 2 && l.Traded == 66 && l.MaxShown == 12 && l.LastHit == t.AddSeconds(40) && l.Time == t, "J2 hits 2, traded 66, max shown 12");
			Check(e.NewFinds[1].Hits == 2, "J3 second find knows it is the second");
		}

		// ---------- between the quotes ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.50, 10);
			long before = e.CountedTrades;
			e.OnTrade(t, 100.25, 50);
			Check(e.CountedTrades == before && e.NewFinds.Count == 0, "M1 trade between bid and offer not counted");
		}

		// ---------- outcomes ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			PsiOutcome o = e.Open[0];
			e.OnTrade(t.AddMinutes(1), 102.00, 1);    // +8 ticks
			e.OnTrade(t.AddMinutes(4), 99.25, 1);     // -3
			e.OnTrade(t.AddMinutes(6), 103.00, 1);    // +12
			e.OnTrade(t.AddMinutes(20), 99.50, 1);    // -2
			Check(o.Snapped[0] && o.BestAt[0] == 8 && o.WorstAt[0] == 3, "K1 5 min: +8 / -3");
			Check(o.Snapped[1] && o.BestAt[1] == 12 && o.WorstAt[1] == 3, "K2 15 min: +12 / -3");
			Check(!o.Snapped[2] && e.Finished.Count == 0, "K3 not finished at 20 min");
			e.OnTrade(t.AddMinutes(31), 110.00, 1);
			Check(o.Snapped[2] && o.BestAt[2] == 12 && o.WorstAt[2] == 3 && e.Finished.Count == 1 && e.Open.Count == 0, "K4 30 min: +12 / -3, the 31-minute trade not counted");
			Check(!o.Broken && o.MinutesToBreak < 0, "K5 not broken");

			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			o = e.Open[0];
			e.OnTrade(t.AddMinutes(10), 99.00, 1);
			Check(o.Broken && Math.Abs(o.MinutesToBreak - 10) < 1e-9, "K6 broken after 10 minutes");
			e.OnTrade(t.AddHours(2), 120.00, 1);
			Check(e.Finished.Count == 1 && o.BestAt[0] == 0 && o.WorstAt[0] == 0 && o.WorstAt[1] == 4 && o.BestAt[2] == 0, "K7 windows measured before a late trade");

			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			o = e.Open[0];
			e.OnTrade(t.AddHours(2), 90.00, 1);
			Check(e.Finished.Count == 1 && o.BestAt[2] == 0 && o.WorstAt[2] == 0 && !o.Broken, "K8 nothing traded for 2 hours: zeros, not broken");
			Check(e.Levels[0].Broken, "K9 the level itself still breaks on that trade");

			// a seller's outcome counts down as good
			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 5);
			e.OnTrade(t, 100.25, 20);
			o = e.Open[0];
			e.OnTrade(t.AddMinutes(2), 99.25, 1);    // 4 ticks down: good for a seller
			e.OnTrade(t.AddMinutes(3), 100.75, 1);   // 2 ticks up: against
			e.OnTrade(t.AddMinutes(6), 100.00, 1);
			Check(o.BestAt[0] == 4 && o.WorstAt[0] == 2, "K10 seller: +4 / -2");
		}

		// ---------- pruning ----------
		{
			PsiEngine e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			e.OnTrade(t.AddMinutes(1), 98.00, 1);
			Check(e.Levels.Count == 1 && e.Levels[0].Broken, "N1 broken level kept");
			e.OnTrade(t.AddMinutes(62), 98.00, 1);
			Check(e.Levels.Count == 0, "N2 broken level dropped after 60 minutes");

			e = Warm(out t);
			Quote(e, t, 100.00, 10, 100.25, 10);
			e.OnTrade(t, 100.00, 30);
			e.OnTrade(t.AddHours(23), 101.00, 1);
			Check(e.Levels.Count == 1, "N3 unbroken level kept for 23 h");
			e.OnTrade(t.AddHours(25), 101.00, 1);
			Check(e.Levels.Count == 0, "N4 unbroken level dropped after 24 h");
		}

		// ---------- levels from the log ----------
		{
			PsiEngine e = new PsiEngine(); e.TickSize = 0.25;
			PsiLevel a = e.AddLogged(1, 100.00, T0, 30, 10);
			PsiLevel b = e.AddLogged(1, 100.00, T0.AddMinutes(5), 25, 12);
			PsiLevel c = e.AddLogged(-1, 100.00, T0, 20, 5);
			Check(a == b && a != c && e.Levels.Count == 2, "Q1 same side and price merge; other side separate");
			Check(a.Hits == 2 && a.Traded == 55 && a.MaxShown == 12 && a.Time == T0 && a.LastHit == T0.AddMinutes(5) && a.FromLog, "Q2 merged values");
		}

		// ---------- random streams: every find meets the rules ----------
		{
			Random rnd = new Random(7);
			int finds = 0, runs = 0;
			for (int run = 0; run < 300; run++)
			{
				PsiEngine e = new PsiEngine(); e.TickSize = 0.25;
				e.RefillRatio = 1 + rnd.Next(4); e.SizeMultiple = rnd.Next(6); e.MinLots = 1 + rnd.Next(30); e.BreakTicks = 1 + rnd.Next(6);
				double bid = 100.00; long bs = 5, @as = 5;
				DateTime tt = T0;
				for (int step = 0; step < 3000; step++)
				{
					tt = tt.AddMilliseconds(rnd.Next(1, 3000));
					int r = rnd.Next(100);
					if (r < 10) bid += 0.25 * (rnd.Next(3) - 1);
					if (r < 40) { bs = rnd.Next(1, 25); @as = rnd.Next(1, 25); e.OnBid(tt, bid, bs); e.OnAsk(tt, bid + 0.25, @as); }
					else
					{
						bool sell = rnd.Next(2) == 0;
						int before = e.NewFinds.Count;
						e.OnTrade(tt, sell ? bid : bid + 0.25, rnd.Next(1, 15));
						if (e.NewFinds.Count > before)
						{
							PsiOutcome o = e.NewFinds[e.NewFinds.Count - 1];
							finds++;
							bool ok = o.TradedAtFind >= e.MinLots && o.TradedAtFind >= e.RefillRatio * o.MaxShown && o.TradedAtFind >= e.SizeMultiple * o.Normal
								&& o.Side == (sell ? 1 : -1) && o.Price == (sell ? bid : bid + 0.25) && o.Time == tt;
							if (!ok) { Check(false, "R1 run " + run + " step " + step + " find breaks the rules"); break; }
						}
					}
				}
				foreach (PsiLevel l in e.Levels) if (l.Broken && l.BrokenTime < l.Time) Check(false, "R2 broken before found");
				runs++;
			}
			Check(finds > 50, "R3 random streams produced finds to check (" + finds + ")");
			Console.WriteLine("random streams: " + runs + " runs, " + finds + " finds checked");
		}

		IndicatorTests();

		Console.WriteLine((fail == 0 ? "ALL PASSED" : "FAILURES: " + fail) + " (" + pass + " passed)");
		return fail == 0 ? 0 : 1;
	}

	static MarketDataEventArgs Md(MarketDataType type, DateTime t, double price, long vol)
	{
		MarketDataEventArgs e = new MarketDataEventArgs(); e.MarketDataType = type; e.Time = t; e.Price = price; e.Volume = vol; return e;
	}

	static PropSimIceberg NewIndicator(string folder)
	{
		NinjaTrader.Core.Globals.UserDataDir = folder;
		NinjaTrader.Core.Globals.InstallDir = "/nt";
		NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = TimeZoneInfo.Utc;
		PropSimIceberg ind = new PropSimIceberg();
		ind.SetState(State.SetDefaults);
		ind.TickSize = 0.25;
		NinjaTrader.Cbi.MasterInstrument mi = new NinjaTrader.Cbi.MasterInstrument(); mi.Name = "MNQ"; mi.TickSize = 0.25;
		ind.Instrument = new NinjaTrader.Cbi.Instrument(); ind.Instrument.FullName = "MNQ 03-27"; ind.Instrument.MasterInstrument = mi;
		ind.Bars = new NinjaTrader.Data.Bars();
		return ind;
	}

	static void WarmFeed(PropSimIceberg ind, DateTime t)
	{
		for (int i = 0; i < 60; i++) { ind.Feed(Md(MarketDataType.Bid, t, 90.00, 5)); ind.Feed(Md(MarketDataType.Ask, t, 90.25, 5)); }
	}

	static void IndicatorTests()
	{
		string folder = Path.Combine(Path.GetTempPath(), "psi_test_" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		string log = Path.Combine(Path.Combine(folder, "PropSimIceberg"), "iceberg_log.csv");
		DateTime now = DateTime.UtcNow;
		DateTime t = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(-30);   // chart time zone is UTC here

		PropSimIceberg ind = NewIndicator(folder);
		Check(ind.Name == "PropSim Iceberg" && ind.RefillRatio == 3 && ind.SizeMultiple == 4 && ind.MinLots == 15 && ind.BreakTicks == 4 && ind.LogToFile, "S1 defaults");
		ind.SetState(State.DataLoaded);
		ind.Feed(Md(MarketDataType.Bid, t, 100, 10));
		Check(ind.Alerts.Count == 0, "S2 nothing before live data");
		ind.SetState(State.Realtime);
		WarmFeed(ind, t);
		ind.Feed(Md(MarketDataType.Bid, t, 100.00, 10)); ind.Feed(Md(MarketDataType.Ask, t, 100.25, 10));
		for (int i = 0; i < 3; i++) { ind.Feed(Md(MarketDataType.Last, t, 100.00, 10)); ind.Feed(Md(MarketDataType.Bid, t, 100.00, 10)); }
		Check(ind.Alerts.Count == 1 && ind.Alerts[0].StartsWith("MNQ: hidden buyer at 100.00 (30 traded, never more than 10 showing)"), "S3 alert on find: " + (ind.Alerts.Count > 0 ? ind.Alerts[0] : "none"));
		Check(ind.Alerts[0].EndsWith(Path.Combine(Path.Combine("/nt", "sounds"), "Alert2.wav")), "S4 alert sound path");
		Check(File.Exists(log), "S5 log file written");
		string[] lines = File.ReadAllLines(log);
		Check(lines.Length == 2 && lines[0].StartsWith("time_utc,time_ny,instrument,event,side,price,traded,max_shown"), "S6 header + one line");
		string[] f = lines[1].Split(',');
		TimeZoneInfo ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
		Check(f[0] == t.ToString("yyyy-MM-ddTHH:mm:ssZ") && f[1] == TimeZoneInfo.ConvertTimeFromUtc(t, ny).ToString("yyyy-MM-dd HH:mm:ss"), "S7 times UTC and New York: " + f[0] + " " + f[1]);
		Check(f[2] == "MNQ 03-27" && f[3] == "detect" && f[4] == "buyer" && f[5] == "100" && f[6] == "30" && f[7] == "10" && f[8] == "5" && f[9] == "1", "S8 detect fields: " + lines[1]);
		Check(f.Length == 19 && f[18] == "ratio 3; x normal 4; min 15; break 4 ticks", "S9 settings column");

		// the same events on a second chart: no duplicate log lines
		PropSimIceberg twin = NewIndicator(folder);
		twin.SetState(State.DataLoaded); twin.SetState(State.Realtime);
		WarmFeed(twin, t);
		twin.Feed(Md(MarketDataType.Bid, t, 100.00, 10)); twin.Feed(Md(MarketDataType.Ask, t, 100.25, 10));
		for (int i = 0; i < 3; i++) { twin.Feed(Md(MarketDataType.Last, t, 100.00, 10)); twin.Feed(Md(MarketDataType.Bid, t, 100.00, 10)); }
		Check(twin.Alerts.Count == 1 && File.ReadAllLines(log).Length == 2, "S10 second chart alerts but does not duplicate the log line");

		// break, outcome
		DateTime tb = t.AddMinutes(7);
		ind.Feed(Md(MarketDataType.Last, t.AddMinutes(2), 102.00, 1));
		ind.Feed(Md(MarketDataType.Last, tb, 99.00, 1));
		Check(ind.Alerts.Count == 2 && ind.Alerts[1].StartsWith("MNQ: hidden buyer at 100.00 broken"), "S11 alert on break");
		lines = File.ReadAllLines(log);
		Check(lines.Length == 3 && lines[2].Split(',')[3] == "break" && lines[2].Split(',')[0] == tb.ToString("yyyy-MM-ddTHH:mm:ssZ"), "S12 break logged");
		ind.Feed(Md(MarketDataType.Last, t.AddMinutes(31), 101.00, 1));
		lines = File.ReadAllLines(log);
		f = lines[3].Split(',');
		Check(f[3] == "result" && f[10] == "8" && f[11] == "0" && f[12] == "8" && f[13] == "4" && f[14] == "8" && f[15] == "4" && f[16] == "yes" && f[17] == "7.0", "S13 result line: " + lines[3]);

		// a find still open when the chart closes: partial line
		DateTime t2 = t.AddMinutes(40);
		ind.Feed(Md(MarketDataType.Bid, t2, 101.00, 9)); ind.Feed(Md(MarketDataType.Ask, t2, 101.25, 6));
		ind.Feed(Md(MarketDataType.Last, t2, 101.25, 24));
		Check(ind.Alerts.Count == 3 && ind.Alerts[2].StartsWith("MNQ: hidden seller at 101.25 (24 traded, never more than 6 showing)"), "S14 hidden seller alert");
		ind.Feed(Md(MarketDataType.Last, t2.AddMinutes(3), 100.75, 1));   // 2 ticks down: good for a seller
		ind.Feed(Md(MarketDataType.Last, t2.AddMinutes(6), 101.00, 1));   // after 5 minutes: the 5-minute window is measured
		ind.SetState(State.Terminated);
		lines = File.ReadAllLines(log);
		f = lines[lines.Length - 1].Split(',');
		Check(f[3] == "partial" && f[4] == "seller" && f[10] == "2" && f[11] == "0" && f[12] == "" && f[16] == "no", "S15 partial line on close: " + lines[lines.Length - 1]);

		// reload: a new chart draws the levels from the log
		PropSimIceberg re = NewIndicator(folder);
		NinjaTrader.Data.Bars bars = re.Bars;
		for (int i = 0; i <= 120; i++) { bars.Times.Add(t.AddMinutes(i - 60)); bars.Lows.Add(100.5); bars.Highs.Add(101.0); }
		bars.Highs[60 + 40] = 103.00;  // the candle that closes at t+40 started before the seller was found: ignored
		bars.Highs[60 + 50] = 102.25;  // closes at t+50: 4 ticks over 101.25 -> the seller breaks
		re.SetState(State.DataLoaded); re.SetState(State.Realtime);
		PsiEngine eng = (PsiEngine)typeof(PropSimIceberg).GetField("engine", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(re);
		Check(eng.Levels.Count == 2, "S16 two levels back from the log (" + eng.Levels.Count + ")");
		PsiLevel buyer = eng.Levels.FirstOrDefault(x => x.Side == 1), seller = eng.Levels.FirstOrDefault(x => x.Side == -1);
		Check(buyer != null && buyer.Broken && buyer.BrokenTime == tb && buyer.Time == t && buyer.Traded == 30, "S17 buyer: broken at the logged time");
		Check(seller != null && seller.Broken && seller.BrokenTime == t.AddMinutes(50), "S18 seller: broken from the candles after it (" + (seller != null ? seller.BrokenTime.ToString("HH:mm") : "-") + ")");

		// rendering
		NinjaTrader.Gui.Chart.ChartControl cc = new NinjaTrader.Gui.Chart.ChartControl(); cc.Origin = t.AddMinutes(-10); cc.PixelsPerMinute = 4;
		NinjaTrader.Gui.Chart.ChartScale cs = new NinjaTrader.Gui.Chart.ChartScale(); cs.Top = 110; cs.PixelsPerPoint = 10;
		re.ChartPanel = new NinjaTrader.Gui.Chart.ChartPanel(); re.ChartPanel.X = 0; re.ChartPanel.Y = 0; re.ChartPanel.W = 600; re.ChartPanel.H = 400;
		re.ChartBars = new NinjaTrader.Gui.Chart.ChartBars();
		re.RenderTarget = new SharpDX.Direct2D1.RenderTarget();
		seller.Broken = false;   // show one live level and one broken one
		re.Render(cc, cs);
		List<string> calls = re.RenderTarget.Calls;
		Check(calls.Contains("line 40 100 68 100 Gray 1"), "S19 broken buyer: grey line from find (t) to break (t+7): " + string.Join(" / ", calls.ToArray()));
		Check(calls.Contains("line 200 88 600 88 HotPink 2"), "S20 live seller: pink line from find (t+40) to the right edge");
		Check(calls.Any(c => c.StartsWith("text Gray 42 101 Hidden buyer 30 (max 10 shown) broken")), "S21 buyer label under the line");
		Check(calls.Any(c => c.StartsWith("text HotPink 202 72 Hidden seller 24 (max 6 shown)")), "S22 seller label above the line");
		Check(calls.Any(c => c.StartsWith("text White") && c.Contains("Iceberg: waiting for live data")), "S23 readout before live data");

		// readout once live
		WarmFeed(re, t.AddMinutes(60));
		re.RenderTarget.Calls.Clear();
		re.Render(cc, cs);
		Check(re.RenderTarget.Calls.Any(c => c.Contains("Iceberg: live since " + t.AddMinutes(60).ToString("HH:mm") + " | normal size 5 | holding: 0 buyer, 1 seller | broken: 1 | 2 from log")), "S24 live readout: " + string.Join(" / ", re.RenderTarget.Calls.ToArray()));

		PropSimIceberg fresh = NewIndicator(Path.Combine(folder, "other"));
		fresh.SetState(State.DataLoaded); fresh.SetState(State.Realtime);
		for (int i = 0; i < 10; i++) fresh.Feed(Md(MarketDataType.Bid, t, 100, 3));
		fresh.ChartPanel = re.ChartPanel; fresh.ChartBars = re.ChartBars; fresh.RenderTarget = new SharpDX.Direct2D1.RenderTarget();
		fresh.Render(cc, cs);
		Check(fresh.RenderTarget.Calls.Any(c => c.Contains("learning the normal size at the best price (10 of 100 quotes)")), "S25 warming-up readout");

		try { Directory.Delete(folder, true); } catch { }
	}
}

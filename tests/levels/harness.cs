// Tests for the full-size contract VWAP / DD centre in ninjatrader/PropSimLevels.cs, run under Mono with the
// stand-ins in stubs.cs. The current file is checked against prices worked out here from the bars, and against
// the previous version of the file (psl_old.dll) where nothing should have changed.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;

class Harness
{
	static int pass, fail;
	static void Check(bool ok, string what) { if (ok) pass++; else { fail++; Console.WriteLine("FAIL " + what); } }
	static bool Near(double a, double b) { return Math.Abs(a - b) < 1e-6; }

	static TimeZoneInfo Ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
	const double Ri = 29.8;

	// ---------- data ----------
	// 1-minute bars (end times, New York) from Tuesday 15 Dec 18:01 to Friday 18 Dec 06:05, with the 5-6 PM break.
	static List<DateTime> Minutes()
	{
		List<DateTime> m = new List<DateTime>();
		for (DateTime t = new DateTime(2026, 12, 15, 18, 1, 0); t <= new DateTime(2026, 12, 18, 6, 5, 0); t = t.AddMinutes(1))
		{
			if (t.Hour == 17 && t.Minute > 0) continue;
			if (t.Hour == 18 && t.Minute == 0) continue;
			m.Add(t);
		}
		return m;
	}

	// Gold-like prices: a random walk on a 0.1 tick. The micro shares the path with a little noise; volume is spread
	// differently through the day, so the two VWAPs come apart (as they did on 18 Dec).
	static void MakeGold(int seed, out Bars gc, out Bars mgc)
	{
		Random r = new Random(seed);
		gc = new Bars(); mgc = new Bars();
		double p = 3700;
		foreach (DateTime t in Minutes())
		{
			double o = p;
			bool day = t.Hour >= 3 && t.Hour < 12;
			p = Math.Round((p + (r.NextDouble() - 0.5) * 3 - (day ? 0.4 : 0)) * 10) / 10;     // sells off from London to New York
			double h = Math.Round((Math.Max(o, p) + r.NextDouble()) * 10) / 10, l = Math.Round((Math.Min(o, p) - r.NextDouble()) * 10) / 10;
			gc.Add(t, o, h, l, p, (day ? 200 : 10) + r.Next(20));
			double n = r.Next(3) == 0 || (t.Hour == 17 && t.Minute == 0) ? 0.1 : 0;     // the micro's last trade before 5 PM differs
			mgc.Add(t, o, h + n, l, p + n, (day ? 60 : 120) + r.Next(40));
		}
	}

	static Bars Copy(Bars b, Func<DateTime, bool> keep)
	{
		Bars c = new Bars();
		for (int i = 0; i < b.Count; i++) if (keep(b.GetTime(i))) c.Add(b.GetTime(i), b.GetOpen(i), b.GetHigh(i), b.GetLow(i), b.GetClose(i), b.GetVolume(i));
		return c;
	}

	// Bars of `minutes` length built from 1-minute bars, stamped with their end time (as NinjaTrader's).
	static Bars Group(Bars b, int minutes)
	{
		Bars c = new Bars();
		int i = 0;
		while (i < b.Count)
		{
			DateTime t = b.GetTime(i);
			DateTime start = t.AddMinutes(-1);
			int k = (start.Hour * 60 + start.Minute) / minutes;
			DateTime end = start.Date.AddMinutes((k + 1) * minutes);
			double o = b.GetOpen(i), h = b.GetHigh(i), l = b.GetLow(i), cl = b.GetClose(i); long v = 0;
			while (i < b.Count && b.GetTime(i) <= end && b.GetTime(i) > end.AddMinutes(-minutes))
			{
				h = Math.Max(h, b.GetHigh(i)); l = Math.Min(l, b.GetLow(i)); cl = b.GetClose(i); v += b.GetVolume(i); i++;
			}
			c.Add(end, o, h, l, cl, v);
		}
		return c;
	}

	// ---------- expected values, worked out here ----------
	static DateTime AnchorFor(DateTime t)      // 6 PM New York before the session `t` is in
	{
		DateTime d = t.Hour >= 18 ? t.Date : t.Date.AddDays(-1);
		return d.AddHours(18);
	}
	static double Vwap(Bars b, DateTime upto, bool minOne)
	{
		DateTime a = AnchorFor(upto);
		double pv = 0, v = 0;
		for (int i = 0; i < b.Count; i++)
		{
			DateTime t = b.GetTime(i);
			if (t <= a || t > upto) continue;
			double vol = minOne ? Math.Max(1, b.GetVolume(i)) : b.GetVolume(i);
			if (vol <= 0) continue;
			pv += (b.GetHigh(i) + b.GetLow(i) + b.GetClose(i)) / 3.0 * vol; v += vol;
		}
		return v > 0 ? pv / v : double.NaN;
	}
	static double PrevClose(Bars b, DateTime t)    // last close at or before the previous session's 5 PM
	{
		DateTime end = AnchorFor(t).AddHours(-1);
		double c = double.NaN;
		for (int i = 0; i < b.Count && b.GetTime(i) <= end; i++) c = b.GetClose(i);
		return c;
	}

	// ---------- running the indicator ----------
	static Indicator Make(Assembly asm, string full, string root, double tick, double pv, Dictionary<string, object> props)
	{
		Indicator ind = (Indicator)Activator.CreateInstance(asm.GetType("NinjaTrader.NinjaScript.Indicators.PropSimLevels"));
		ind.Instrument = new Instrument { FullName = full, MasterInstrument = new MasterInstrument { Name = root, TickSize = tick, PointValue = pv } };
		ind.SetState(State.SetDefaults);
		Set(ind, "ShowChartButtons", false);
		Set(ind, "FileUrl", "");
		Set(ind, "PasteLevels", "RI " + Ri.ToString(System.Globalization.CultureInfo.InvariantCulture));
		if (props != null) foreach (var kv in props) Set(ind, kv.Key, kv.Value);
		ind.SetState(State.Configure);
		return ind;
	}
	static void Set(object o, string name, object v)
	{
		PropertyInfo p = o.GetType().GetProperty(name);
		if (p == null) throw new Exception("no property " + name);
		p.SetValue(o, v, null);
	}
	static object Field(object o, string name)
	{
		object v = o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);
		string s = v as string;
		return s == null ? v : string.Join(" ", s.Split(new[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));   // info box text, line wrapping removed
	}

	// Both series in time order; the chart's bar first when the times are equal (NinjaTrader's order).
	// stopBefore: leave the chart's last `stopBefore` bars unprocessed (still forming in real time).
	static void Run(Indicator ind, Bars main, Bars full, int stopBefore = 0)
	{
		ind.BarList[0] = main;
		if (ind.BarList.Count > 1 && full != null) ind.BarList[1] = full;
		ind.SetState(State.DataLoaded);
		ind.SetState(State.Historical);
		Bars fb = ind.BarList.Count > 1 ? ind.BarList[1] : null;
		int i = 0, j = 0, last = main.Count - stopBefore;
		while (i < last)
		{
			bool takeMain = fb == null || j >= fb.Count || main.GetTime(i) <= fb.GetTime(j);
			if (takeMain) { ind.Step(0, i); i++; }
			else { ind.Step(1, j); j++; }
		}
	}

	static double V(Indicator ind, int plot, int bar)
	{
		Series<double> s = ind.Values[plot];
		return s.IsValidDataPointAt(bar) ? s.GetValueAt(bar) : double.NaN;
	}

	static void Main(string[] args)
	{
		NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = Ny;
		Assembly cur = Assembly.LoadFrom(args[0]), old = Assembly.LoadFrom(args[1]);
		Bars gc, mgc;
		MakeGold(11, out gc, out mgc);
		DateTime fri = new DateTime(2026, 12, 18, 6, 5, 0);
		Check(Math.Abs(Vwap(gc, fri, false) - Vwap(mgc, fri, true)) > 0.5, "test data: the two VWAPs differ (" + Vwap(gc, fri, false) + " / " + Vwap(mgc, fri, true) + ")");

		// 1. MGC chart, GC data: VWAP, bands and DD centre from GC.
		{
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Check(ind.Added.Count == 1 && ind.Added[0] == "GC 02-27 Minute 1", "1 adds GC 02-27 1-minute bars: " + string.Join(",", ind.Added));
			Run(ind, mgc, gc);
			int bad = 0, n = 0, badDd = 0, nDd = 0;
			for (int i = 1; i < mgc.Count; i++)     // bar 0: the indicator starts on the second bar
			{
				DateTime t = mgc.GetTime(i);
				double e = Vwap(gc, t, false), got = V(ind, 0, i);
				n++; if (!Near(e, got)) { if (bad++ < 3) Console.WriteLine("  bar " + t + " vwap " + got + " expected " + e); }
				if (!Near(V(ind, 1, i), e + Ri / 2) || !Near(V(ind, 10, i), e - 2 * Ri / 3)) bad++;
				if (t > new DateTime(2026, 12, 16, 18, 0, 0))
				{
					double c = PrevClose(gc, t);
					nDd++; if (!Near(V(ind, 3, i), c + Ri) || !Near(V(ind, 4, i), c - Ri)) { if (badDd++ < 3) Console.WriteLine("  bar " + t + " DD " + V(ind, 3, i) + " expected " + (c + Ri)); }
				}
			}
			Check(bad == 0 && n > 3000, "1 VWAP and bands equal GC's VWAP on every bar (" + n + " bars, " + bad + " wrong)");
			Check(badDd == 0 && nDd > 2000, "1 DD lines = GC's last price before 5 PM +/- RI (" + nDd + " bars, " + badDd + " wrong)");
			Check(!Near(PrevClose(gc, fri), PrevClose(mgc, fri)), "1 test data: GC and MGC closed at different prices on Thursday");
			string text = (string)Field(ind, "recapText");
			Check(text != null && text.Contains("VWAP: from GC 02-27 (full-size)"), "1 info box names GC 02-27");
			Check(text != null && text.Contains("(GC 02-27) +/- RI"), "1 info box DD line names GC 02-27");
		}

		// 2. 3-minute MGC chart with 1-minute GC: VWAP at each 3-minute candle = GC's VWAP to its end time.
		{
			Bars m3 = Group(mgc, 3);
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind, m3, gc);
			int bad = 0;
			for (int i = 1; i < m3.Count; i++) if (!Near(V(ind, 0, i), Vwap(gc, m3.GetTime(i), false))) bad++;
			Check(bad == 0 && m3.Count > 1000, "2 3-minute chart: VWAP = GC's to each candle's end (" + m3.Count + " candles, " + bad + " wrong)");
		}

		// 3. GC missing for the first 10 minutes of Thursday 6 PM: this chart's VWAP until GC trades, then GC's.
		{
			DateTime from = new DateTime(2026, 12, 17, 18, 0, 0), to = new DateTime(2026, 12, 17, 18, 10, 0);
			Bars gcGap = Copy(gc, t => !(t > from && t <= to));
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind, mgc, gcGap);
			int bad = 0, early = 0;
			for (int i = 0; i < mgc.Count; i++)
			{
				DateTime t = mgc.GetTime(i);
				if (t <= from) continue;
				double e = t <= to ? Vwap(mgc, t, true) : Vwap(gcGap, t, false);
				if (t <= to) early++;
				if (!Near(V(ind, 0, i), e)) bad++;
			}
			Check(bad == 0 && early == 10, "3 chart VWAP for the 10 minutes before GC trades, GC's after (" + bad + " wrong)");
		}

		// 4. GC bars stop at 4 PM Thursday: the DD centre falls back to this chart's close (GC does not reach 5 PM).
		{
			DateTime cut = new DateTime(2026, 12, 17, 16, 0, 0), open = new DateTime(2026, 12, 17, 18, 0, 0);
			Bars gcCut = Copy(gc, t => !(t > cut && t <= open));
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind, mgc, gcCut);
			int i = mgc.Count - 1;
			double c = PrevClose(mgc, mgc.GetTime(i));
			Check(Near(V(ind, 3, i), c + Ri) && Near(V(ind, 4, i), c - Ri), "4 DD from MGC's close when GC's bars stop early (" + V(ind, 3, i) + " vs " + (c + Ri) + ")");
			string text = (string)Field(ind, "recapText");
			Check(text != null && !text.Contains("(GC 02-27) +/- RI"), "4 info box DD line does not name GC");
		}

		// 5. No GC data at all: everything as before (same values as the previous version of the file).
		{
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind, mgc, new Bars());
			Indicator was = Make(old, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(was, mgc, null);
			Check(Same(ind, was, mgc.Count) == 0, "5 no GC data: every plot equals the previous version");
			string text = (string)Field(ind, "recapText");
			Check(text != null && text.Contains("no GC 02-27 data yet"), "5 info box says no GC data");
		}

		// 6. Setting off: no second series, every plot equals the previous version.
		{
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, new Dictionary<string, object> { { "FullSizeVwap", false } });
			Check(ind.Added.Count == 0, "6 setting off: no second series");
			Run(ind, mgc, gc);
			Indicator was = Make(old, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(was, mgc, null);
			Check(Same(ind, was, mgc.Count) == 0, "6 setting off: every plot equals the previous version");
			string text = (string)Field(ind, "recapText");
			Check(text != null && !text.Contains("VWAP: from"), "6 setting off: no VWAP line in the info box");
		}

		// 7. A full-size chart (GC, NQ): no second series, same as before.
		foreach (string[] c in new[] { new[] { "GC 02-27", "GC" }, new[] { "NQ 03-27", "NQ" } })
		{
			Indicator ind = Make(cur, c[0], c[1], c[1] == "GC" ? 0.1 : 0.25, c[1] == "GC" ? 100 : 20, null);
			Check(ind.Added.Count == 0, "7 " + c[1] + " chart: no second series");
			Run(ind, gc, null);
			Indicator was = Make(old, c[0], c[1], c[1] == "GC" ? 0.1 : 0.25, c[1] == "GC" ? 100 : 20, null);
			Run(was, gc, null);
			Check(Same(ind, was, gc.Count) == 0, "7 " + c[1] + " chart: every plot equals the previous version");
		}

		// 8. Micro to full-size names.
		{
			Instrument.Known = new HashSet<string>();
			foreach (string[] c in new[] { new[] { "MNQ 03-27", "MNQ", "NQ 03-27" }, new[] { "MES 03-27", "MES", "ES 03-27" }, new[] { "MYM 03-27", "MYM", "YM 03-27" },
				new[] { "M2K 03-27", "M2K", "RTY 03-27" }, new[] { "MCL 02-27", "MCL", "CL 02-27" }, new[] { "SIL 03-27", "SIL", "SI 03-27" }, new[] { "MBT 01-27", "MBT", "BTC 01-27" } })
			{
				Indicator ind = Make(cur, c[0], c[1], 0.25, 2, null);
				Check(ind.Added.Count == 1 && ind.Added[0] == c[2] + " Minute 1", "8 " + c[0] + " -> " + c[2] + ": " + string.Join(",", ind.Added));
			}
			// Not in NinjaTrader's instrument list: no series, a note in the info box, the chart's own VWAP.
			Instrument.Known = new HashSet<string> { "MGC 02-27" };
			Indicator x = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Check(x.Added.Count == 0, "8 GC not in the instrument list: no series");
			Run(x, mgc, null);
			Indicator was = Make(old, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(was, mgc, null);
			Check(Same(x, was, mgc.Count) == 0, "8 GC not in the instrument list: plots equal the previous version");
			string text = (string)Field(x, "recapText");
			Check(text != null && text.Contains("not in NinjaTrader's instrument list"), "8 info box says GC is not in the list");
			Instrument.Known = new HashSet<string>();
		}

		// 9. Real time: the forming candle's live VWAP adds the GC bars after the last closed candle (the forming one too).
		{
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind, mgc, gc, 1);
			ind.SetState(State.Realtime);
			MethodInfo lv = ind.GetType().GetMethod("LiveValues", BindingFlags.NonPublic | BindingFlags.Instance);
			object[] a = new object[] { 0 };
			double[] live = (double[])lv.Invoke(ind, a);
			double e = Vwap(gc, gc.GetTime(gc.Count - 1), false);
			Check(live != null && Near(live[0], e), "9 live VWAP on the forming candle = GC's VWAP with its newest bar (" + (live == null ? "null" : live[0].ToString()) + " vs " + e + ")");
			Check(live != null && Near(live[3], V(ind, 3, mgc.Count - 2)), "9 live DD line stays flat");
			Check(live != null && Near(live[1], e + Ri / 2), "9 live half band follows the live VWAP");
			// The forming candle closes: its VWAP is GC's to its end.
			ind.Step(0, mgc.Count - 1);
			Check(Near(V(ind, 0, mgc.Count - 1), e), "9 closed candle VWAP = GC's to its end");
			// Without GC bars the live piece is the chart's own, as before.
			Indicator ind2 = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Run(ind2, mgc, new Bars(), 1);
			ind2.SetState(State.Realtime);
			double[] live2 = (double[])lv.Invoke(ind2, new object[] { 0 });
			Check(live2 != null && Near(live2[0], Vwap(mgc, mgc.GetTime(mgc.Count - 1), true)), "9 no GC bars: live VWAP is the chart's");
		}

		Survival(cur, old, mgc, gc);

		Console.WriteLine(fail == 0 ? "ALL PASSED (" + pass + " passed)" : fail + " FAILED, " + pass + " passed");
		Environment.Exit(fail == 0 ? 0 : 1);
	}

	// An error that leaves the indicator's code makes NinjaTrader switch the indicator off and clear its lines.
	static string Escapes(Action a)
	{
		try { a(); return null; }
		catch (Exception e) { while (e is TargetInvocationException && e.InnerException != null) e = e.InnerException; return e.GetType().Name + ": " + e.Message; }
	}
	static void Redraw(Indicator ind) { ind.GetType().GetMethod("Redraw", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(ind, null); }
	static Indicator Live(Assembly asm, Bars main, Bars full, int stopBefore, Dictionary<string, object> props = null)
	{
		Dictionary<string, object> p = new Dictionary<string, object> { { "PasteLevels", "RI 29.8, HP 3690, MHP 3710" }, { "ShowFib", true } };
		if (props != null) foreach (var kv in props) p[kv.Key] = kv.Value;
		Indicator ind = Make(asm, "MGC 02-27", "MGC", 0.1, 10, p);
		Run(ind, main, full, stopBefore);
		ind.SetState(State.Realtime);
		return ind;
	}

	// 10 to 14. The lines stay on the chart whatever goes wrong.
	static void Survival(Assembly cur, Assembly old, Bars mgc, Bars gc)
	{
		Bars m5 = Group(mgc, 5);
		// 10. Hidden tabs and minimized charts keep running (alerts need it), also on charts saved with an older version.
		{
			Indicator ind = Make(cur, "MGC 02-27", "MGC", 0.1, 10, null);
			Check(!ind.IsSuspendedWhileInactive, "10 not suspended on hidden charts");
			ind.IsSuspendedWhileInactive = true; ind.SetState(State.Configure);
			Check(!ind.IsSuspendedWhileInactive, "10 not suspended on a chart saved with an older version");
		}
		// 11. A redraw from the file timer or the toolbar list puts every line where the candle close put it, even if
		// NinjaTrader lines such code up with the last series that updated (GC's 1-minute bars) when no series is named.
		foreach (int series in new[] { 0, 1 })
		{
			NinjaTrader.NinjaScript.DrawingTools.Draw.Start.Clear();
			Indicator ind = Live(cur, m5, gc, 1);
			ind.Step(0, m5.Count - 1);
			Dictionary<string, int> want = new Dictionary<string, int>(NinjaTrader.NinjaScript.DrawingTools.Draw.Start);
			NinjaTrader.NinjaScript.DrawingTools.Draw.Start.Clear();
			Indicator.DefaultEventSeries = series;
			string err = Escapes(() => Redraw(ind));
			var got = NinjaTrader.NinjaScript.DrawingTools.Draw.Start;
			int wrong = got.Count(kv => !want.ContainsKey(kv.Key) || want[kv.Key] != kv.Value);
			Check(err == null && got.Count > 10 && wrong == 0 && ind.Logged.Count == 0, "11 redraw, default series " + series + ": " + got.Count + " lines, " + wrong + " moved, " + (err ?? "no error") + ", " + string.Join("|", ind.Logged));
			Indicator was = Live(old, m5, gc, 0);
			NinjaTrader.NinjaScript.DrawingTools.Draw.Start.Clear();
			err = Escapes(() => Redraw(was));
			Console.WriteLine("  (previous version, default series " + series + ": " + NinjaTrader.NinjaScript.DrawingTools.Draw.Start.Count(kv => !want.ContainsKey(kv.Key) || want[kv.Key] != kv.Value) + " lines moved, "
				+ (err ?? (was.Printed.Count > 0 ? was.Printed[was.Printed.Count - 1] : "no error")) + ")");
			Indicator.DefaultEventSeries = 0;
		}
		// 12. An error in any one drawing part: nothing escapes, the other parts are still drawn, it is logged once, the
		// info box says so, and the next clean candle is back to normal.
		foreach (string part in new[] { "PSL_SO", "PSL_ZU", "PSL_SR0", "PSL_FIB0", "PSL_P0", "PSL_PDH", "PSL_" })
		{
			string key = part;
			Indicator ind = Live(cur, m5, gc, 4);
			var draw = NinjaTrader.NinjaScript.DrawingTools.Draw.Start;
			ind.Step(0, m5.Count - 4);
			int all = draw.Count;
			NinjaTrader.NinjaScript.DrawingTools.Draw.Fail = t => key == "PSL_" || t == key;
			draw.Clear();
			string err = Escapes(() => { ind.Step(0, m5.Count - 3); ind.Step(0, m5.Count - 2); Redraw(ind); });
			string text = (string)Field(ind, "recapText");
			Check(err == null, "12 " + key + ": no error gets out (" + err + ")");
			Check(ind.Logged.Count >= 1 && ind.Logged.Count <= 8 && ind.Logged.Distinct().Count() == ind.Logged.Count, "12 " + key + ": logged once each (" + ind.Logged.Count + ")");
			Check(text != null && text.StartsWith("PropSim Levels hit an error and carried on") && text.Contains("test error in"), "12 " + key + ": info box says so");
			if (key == "PSL_SO" || key == "PSL_ZU" || key == "PSL_SR0" || key == "PSL_FIB0") Check(draw.ContainsKey("PSL_P0") && draw.ContainsKey("PSL_P1") && draw.ContainsKey("PSL_PDH"), "12 " + key + ": pasted and session levels still drawn");
			NinjaTrader.NinjaScript.DrawingTools.Draw.Fail = null;
			draw.Clear();
			ind.Step(0, m5.Count - 1);
			text = (string)Field(ind, "recapText");
			Check(text != null && !text.Contains("hit an error") && draw.Count >= all - 3 && draw.ContainsKey("PSL_P1"), "12 " + key + ": next candle back to normal (" + draw.Count + " of " + all + " lines)");
			if (key == "PSL_SR0")
			{
				NinjaTrader.NinjaScript.DrawingTools.Draw.Fail = t => t == key;
				Indicator was = Make(old, "MGC 02-27", "MGC", 0.1, 10, null);
				err = Escapes(() => Run(was, m5, gc));
				Console.WriteLine("  (previous version with the same error: " + (err == null ? "nothing got out" : "switched off by " + err) + ")");
				Check(err != null, "12 the previous version let the error out");
				NinjaTrader.NinjaScript.DrawingTools.Draw.Fail = null;
			}
		}
		// 13. An error while reading a candle, live and in the history: the lines stay and later candles are right.
		{
			Bars bad = Copy(m5, t => true); int at = bad.Count - 3; bool on = true;
			bad.Fail = i => on && i == at;
			Indicator ind = Live(cur, bad, gc, 3);
			string err = Escapes(() => ind.Step(0, at));
			Check(err == null && ind.Logged.Count >= 1, "13 live candle error: nothing gets out (" + err + ")");
			on = false;
			ind.Step(0, bad.Count - 2); ind.Step(0, bad.Count - 1);
			Check(Near(V(ind, 0, bad.Count - 1), Vwap(gc, bad.GetTime(bad.Count - 1), false)), "13 VWAP right again after it");
			Check(!((string)Field(ind, "recapText")).Contains("hit an error"), "13 info box clear again");
			Bars bad2 = Copy(m5, t => true); bad2.Fail = i => i == 200;
			err = Escapes(() => { Indicator h = Live(cur, bad2, gc, 0); if (h.Logged.Count == 0) throw new Exception("not logged"); });
			Check(err == null, "13 error in the history: nothing gets out (" + err + ")");
		}
		// 14. The file timer redrawing on its own thread while candles close.
		{
			Indicator ind = Live(cur, m5, gc, 400);
			bool stop = false; int redraws = 0; string err2 = null;
			System.Threading.Thread th = new System.Threading.Thread(() => { while (!stop) { string e = Escapes(() => Redraw(ind)); if (e != null) err2 = e; redraws++; } });
			th.Start();
			string err = Escapes(() => { for (int i = m5.Count - 400; i < m5.Count; i++) { ind.Step(0, i); System.Threading.Thread.Sleep(1); } });
			stop = true; th.Join();
			int bad = 0;
			for (int i = m5.Count - 300; i < m5.Count; i++) if (!Near(V(ind, 0, i), Vwap(gc, m5.GetTime(i), false))) bad++;
			Check(err == null && err2 == null && redraws > 50 && ind.Logged.Count == 0 && bad == 0, "14 " + redraws + " redraws during 400 candles: " + (err ?? err2 ?? "no error") + ", " + bad + " wrong VWAPs, " + string.Join("|", ind.Logged.Take(2)) + string.Join("|", ind.Printed.Take(2)));
		}
	}

	// Number of plot values (any of the 11 plots, any bar) that differ between two runs.
	static int Same(Indicator a, Indicator b, int bars)
	{
		int diff = 0;
		for (int p = 0; p < a.Values.Length; p++)
			for (int i = 0; i < bars; i++)
			{
				double x = V(a, p, i), y = V(b, p, i);
				if (double.IsNaN(x) != double.IsNaN(y) || (!double.IsNaN(x) && x != y)) { if (diff++ < 3) Console.WriteLine("  plot " + p + " bar " + i + ": " + x + " vs " + y); }
			}
		return diff;
	}
}

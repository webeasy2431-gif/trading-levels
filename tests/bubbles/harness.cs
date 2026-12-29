using System;
using System.Collections.Generic;
using System.Linq;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.Indicators;
using SharpDX.Direct2D1;

public static class Harness
{
	static int pass, fail;
	static void Check(bool ok, string name) { if (ok) pass++; else { fail++; Console.WriteLine("FAIL: " + name); } }
	static readonly DateTime T0 = new DateTime(2026, 12, 28, 19, 0, 0);

	struct Tr { public DateTime T; public double P, Bid, Ask; public long V; }

	static T Make<T>(Action<T> set = null) where T : Indicator, new()
	{
		T x = new T(); x.SetState(State.SetDefaults); if (set != null) set(x);
		x.SetState(State.Configure); x.SetState(State.DataLoaded); x.SetState(State.Historical); return x;
	}

	// Random but repeatable trades: quiet minutes, with a surge now and then.
	static List<Tr> Trades(int seed, int minutes)
	{
		Random r = new Random(seed); List<Tr> o = new List<Tr>(); double p = 1000;
		for (int m = 0; m < minutes; m++)
		{
			if (m > 25 && r.Next(40) == 0) continue;                      // a minute without trades
			int n = 20 + r.Next(60); bool surge = r.Next(6) == 0; int at = r.Next(50), dir = r.Next(2) * 2 - 1;
			List<double> secs = Enumerable.Range(0, n).Select(i => r.NextDouble() * 59.9).ToList();
			if (surge) secs.AddRange(Enumerable.Range(0, 80).Select(i => at + r.NextDouble() * 4));
			secs.Sort();
			foreach (double s in secs)
			{
				bool hot = surge && s >= at && s < at + 4; int side = hot && r.Next(10) < 8 ? dir : r.Next(2) * 2 - 1;
				if (r.Next(3) == 0) p += side * 0.25;
				o.Add(new Tr { T = T0.AddMinutes(m).AddSeconds(s), P = p, V = 1 + r.Next(hot ? 12 : 4), Bid = side > 0 ? p - 0.25 : p, Ask = side > 0 ? p : p + 0.25 });
			}
		}
		return o;
	}

	static void Play(Indicator x, IEnumerable<Tr> ts) { foreach (Tr t in ts) x.Tick(t.T, t.P, t.V, t.Bid, t.Ask); }
	static List<Circle> Draw(Indicator x) { x.RenderTarget.Filled.Clear(); x.RenderTarget.Outlined.Clear(); x.RenderTarget.Texts.Clear(); x.Render(0, x.CurrentBar); return x.RenderTarget.Filled; }
	static float R(double times, double from, double big, double small, double large) { double s = Math.Max(0, Math.Min(1, (times - from) / (big - from))); return (float)((small + (large - small) * s) / 2); }

	// The same reading worked out the slow way: every 5-second stretch ending at each trade.
	class Slow { public double Pace = 0, PaceEnd, Burst = -1, BurstEnd; public long Pb, Ps, Bb, Bs; }
	static Dictionary<int, Slow> SlowWay(List<Tr> ts)
	{
		Dictionary<int, Slow> o = new Dictionary<int, Slow>(); int bar = -1; DateTime min = DateTime.MinValue; List<Tr> cur = null;
		foreach (Tr t in ts)
		{
			DateTime m = t.T.Date.AddMinutes(Math.Floor(t.T.TimeOfDay.TotalMinutes));
			if (m != min) { bar++; min = m; cur = new List<Tr>(); o[bar] = new Slow(); }
			cur.Add(t);
			List<Tr> w = cur.Where(z => z.T >= t.T.AddSeconds(-5)).ToList(); Slow s = o[bar];
			long b = w.Where(z => z.P >= z.Ask).Sum(z => z.V), a = w.Where(z => z.P <= z.Bid).Sum(z => z.V);
			if ((a + b) / 5.0 > s.Pace) { s.Pace = (a + b) / 5.0; s.PaceEnd = t.P; s.Pb = b; s.Ps = a; }
			double mv = w.Max(z => z.P) - w.Min(z => z.P);
			if (mv > s.Burst) { s.Burst = mv; s.BurstEnd = t.P; s.Bb = b; s.Bs = a; }
		}
		return o;
	}
	static double Med(IEnumerable<double> v) { List<double> s = v.OrderBy(z => z).ToList(); int n = s.Count; return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2; }
	static string Col(long b, long s) { double h = b + s > 0 ? (double)b / (b + s) : 0.5; return h >= 0.6 ? "LimeGreen" : h <= 0.4 ? "OrangeRed" : "Gold"; }

	public static int Main()
	{
		for (int seed = 1; seed <= 5; seed++)
		{
			List<Tr> ts = Trades(seed, 150); Dictionary<int, Slow> slow = SlowWay(ts);
			PropSimVelocity v = Make<PropSimVelocity>(); Play(v, ts);

			// ---------- 1. volume surge (default) ----------
			PropSimBubbles b = Make<PropSimBubbles>(); Play(b, ts);
			Dictionary<int, Circle> got = Draw(b).ToDictionary(c => (int)Math.Round(c.X / 5)); int want = 0, last = b.CurrentBar;
			for (int i = 0; i < last; i++)
			{
				if (i < 10) { Check(!got.ContainsKey(i), "1a no bubble before 10 candles"); continue; }
				double times = slow[i].Pace / Math.Max(Med(Enumerable.Range(Math.Max(0, i - 20), Math.Min(20, i)).Select(k => slow[k].Pace)), 0.2);
				Check(Math.Abs(times - v.Values[1].At[i]) < 1e-9, "1b slow way = PropSim Velocity's Pace, candle " + i);
				Check(got.ContainsKey(i) == times >= 2.0, "1c bubble exactly when Pace >= 2, candle " + i + " " + times);
				if (!got.ContainsKey(i)) continue;
				want++; Circle c = got[i];
				Check(Math.Abs(c.R - R(times, 2, 6, 6, 20)) < 1e-4, "1d size, candle " + i);
				Check(c.Y == (int)Math.Round((1100 - slow[i].PaceEnd) * 2), "1e height = where the surge ended, candle " + i);
				Check(c.Colour == Col(slow[i].Pb, slow[i].Ps), "1f colour, candle " + i + " " + c.Colour);
				Check(Math.Abs(c.Opacity - 0.75) < 1e-6 && c.Mode == AntialiasMode.PerPrimitive, "1g opacity and round edges");
			}
			Check(want >= 10, "1h enough bubbles to test (" + want + ")");
			Check(b.RenderTarget.Outlined.Count == b.RenderTarget.Filled.Count && b.RenderTarget.Outlined.All(c => c.Colour == "White"), "1i outlines");
			Check(b.RenderTarget.AntialiasMode == AntialiasMode.Aliased, "1j drawing mode put back");
			Check(b.Alerts.Count == 0, "1k no alerts on past candles");
			Check(b.Logged.Count == 0, "1l no problems logged");

			// ---------- 2. speed ----------
			PropSimBubbles s = Make<PropSimBubbles>(x => { x.SizeBy = PsbSize.Speed; x.ShowFrom = 1.4; x.BiggestAt = 4; }); Play(s, ts);
			got = Draw(s).ToDictionary(c => (int)Math.Round(c.X / 5));
			for (int i = 10; i < last; i++)
			{
				double times = v.Values[0].At[i]; string bar = v.BarBrushes.At[i].Name;
				Check(got.ContainsKey(i) == times >= 1.4, "2a bubble exactly on the candles PropSim Velocity colours, candle " + i);
				if (!got.ContainsKey(i)) continue;
				Check(Math.Abs(got[i].R - R(times, 1.4, 4, 6, 20)) < 1e-4, "2b size, candle " + i);
				Check(got[i].Y == (int)Math.Round((1100 - slow[i].BurstEnd) * 2), "2c height, candle " + i);
				Check(got[i].Colour == Col(slow[i].Bb, slow[i].Bs), "2d colour, candle " + i);
				if (times >= 2) Check(got[i].Colour == bar, "2e same colour as PropSim Velocity's candle, candle " + i);
			}

			// ---------- 3. candle volume, also without Tick Replay ----------
			PropSimBubbles q = Make<PropSimBubbles>(x => { x.SizeBy = PsbSize.CandleVolume; x.Bars.IsTickReplay = false; }); Play(q, ts);
			got = Draw(q).ToDictionary(c => (int)Math.Round(c.X / 5));
			for (int i = 10; i < last; i++)
			{
				double times = q.Bars.V[i] / Med(q.Bars.V.Skip(Math.Max(0, i - 20)).Take(Math.Min(20, i)));
				Check(got.ContainsKey(i) == times >= 2, "3a bubble exactly when volume >= 2x, candle " + i);
				if (!got.ContainsKey(i)) continue;
				double o = q.Bars.O[i], cl = q.Bars.C[i];
				Check(got[i].Y == (int)Math.Round((1100 - cl) * 2) && got[i].Colour == (cl > o ? "LimeGreen" : cl < o ? "OrangeRed" : "Gold"), "3b at the close, up / down colour, candle " + i);
			}
			Check(q.RenderTarget.Texts.Count == 0, "3c no Tick Replay note for candle volume");
		}

		// ---------- 4. live: the bubble appears during the surge, grows, alerts once ----------
		{
			PropSimBubbles b = Make<PropSimBubbles>(); List<Tr> calm = new List<Tr>();
			for (int m = 0; m < 30; m++) for (int i = 0; i < 12; i++) calm.Add(new Tr { T = T0.AddMinutes(m).AddSeconds(i * 5 + 0.5), P = 1000 + (i % 2) * 0.25, V = 2, Bid = 999.75 + (i % 2) * 0.25, Ask = 1000.25 });
			Play(b, calm); b.SetState(State.Transition); b.SetState(State.Realtime);
			Check(Draw(b).Count == 0, "4a calm market: no bubbles");
			DateTime t = T0.AddMinutes(30); double p = 1000; float before = 0; bool grew = true; int shownAt = -1;
			for (int i = 0; i < 40; i++)
			{
				p -= 0.25; b.Tick(t.AddMilliseconds(i * 50), p, 1, p, p + 0.25);
				List<Circle> d = Draw(b);
				if (d.Count > 0) { if (shownAt < 0) shownAt = i; if (d[0].R < before) grew = false; before = d[0].R; }
			}
			Check(shownAt >= 0 && shownAt <= 9, "4b on the chart within half a second of the surge (trade " + shownAt + ")");
			Check(grew && before == 10f, "4c only grows, up to the largest (" + before + ")");
			Check(b.RenderTarget.Filled.Count == 1 && b.RenderTarget.Filled[0].Colour == "OrangeRed", "4d one red bubble");
			Check(b.Alerts.Count == 1 && b.Alerts[0].StartsWith("MNQ volume surge: 5.0x normal at ") && b.Alerts[0].Contains("sellers more aggressive") && b.Alerts[0].EndsWith("Alert2.wav"), "4e one alert: " + string.Join(" / ", b.Alerts));
			PropSimBubbles off = Make<PropSimBubbles>(x => x.AlertOnBig = false); Play(off, calm); off.SetState(State.Realtime);
			for (int i = 0; i < 40; i++) off.Tick(t.AddMilliseconds(i * 50), 1000, 1, 1000, 1000.25);
			Check(off.Alerts.Count == 0 && Draw(off).Count == 1, "4f alert off: bubble, no alert");
		}

		// ---------- 5. history without real bid/ask: tick rule ----------
		{
			List<Tr> ts = Trades(9, 60).Select(t => new Tr { T = t.T, P = t.P, V = t.V, Bid = t.P, Ask = t.P + 0.25 }).ToList();
			PropSimBubbles a = Make<PropSimBubbles>(), f = Make<PropSimBubbles>(x => x.Aggressor = PsbAggressor.TickRule), bad = Make<PropSimBubbles>(x => x.Aggressor = PsbAggressor.BidAsk);
			Play(a, ts); Play(f, ts); Play(bad, ts);
			string ca = string.Join(",", Draw(a).Select(c => c.Colour)), cf = string.Join(",", Draw(f).Select(c => c.Colour)), cb = string.Join(",", Draw(bad).Select(c => c.Colour));
			Check(ca == cf && ca.Contains("LimeGreen") && !cb.Contains("LimeGreen"), "5 fake quotes: Auto = tick rule");
		}

		// ---------- 6. errors never escape ----------
		{
			List<Tr> ts = Trades(3, 60); PropSimBubbles b = Make<PropSimBubbles>(); Play(b, ts.Take(1500)); int n = Draw(b).Count;
			b.Volume.Fail = true; Play(b, ts.Skip(1500).Take(400)); b.Volume.Fail = false; Play(b, ts.Skip(1900));
			Check(Draw(b).Count >= n && b.Logged.Count == 1 && b.Logged[0].StartsWith("Warning PropSim Bubbles (candle update)"), "6a data error: carried on, logged once (" + b.Logged.Count + ")");
			b.RenderTarget.Fail = true; Draw(b); Draw(b); b.RenderTarget.Fail = false;
			Check(b.Logged.Count == 2 && b.RenderTarget.AntialiasMode == AntialiasMode.Aliased, "6b drawing error: logged once, mode put back");
			Check(Draw(b).Count >= n, "6c drawing works again");
			b.RenderTarget = new RenderTarget(); b.OnRenderTargetChanged();
			Check(Draw(b).Count >= n && b.Logged.Count == 2, "6d new drawing surface: new brushes");
			int alive = Brush.Alive; b.SetState(State.Terminated); Check(alive - Brush.Alive == 4, "6e brushes released when removed");
		}

		// ---------- 7. settings and notes ----------
		{
			List<Tr> ts = Trades(4, 80);
			PropSimBubbles b = Make<PropSimBubbles>(x => { x.ShowOutline = false; x.Bars.IsTickReplay = false; x.ShowFrom = 5; x.BiggestAt = 3; x.SmallestPixels = 40; x.LargestPixels = 10; }); Play(b, ts);
			Draw(b); Check(b.RenderTarget.Outlined.Count == 0 && b.RenderTarget.Texts.Count == 1 && b.RenderTarget.Filled.All(c => c.R == 20f), "7a outline off, Tick Replay note, mixed-up sizes handled");
			PropSimBubbles all = Make<PropSimBubbles>(); Play(all, ts); int n = Draw(all).Count; all.RenderTarget.Filled.Clear(); all.Render(20, 30);
			Check(n > all.RenderTarget.Filled.Count && all.RenderTarget.Filled.All(c => c.X >= 100 && c.X <= 150), "7b only the visible candles are drawn");
			PropSimBubbles none = Make<PropSimBubbles>(); Draw(none); Check(none.RenderTarget.Filled.Count == 0 && none.Logged.Count == 0, "7c empty chart");
		}

		// ---------- 8. drawing while trades come in ----------
		{
			PropSimBubbles b = Make<PropSimBubbles>(); List<Tr> ts = Trades(6, 400); Exception err = null; bool done = false;
			System.Threading.Thread th = new System.Threading.Thread(() => { try { while (!done) { b.RenderTarget.Filled.Clear(); b.RenderTarget.Outlined.Clear(); b.Render(0, 500); } } catch (Exception ex) { err = ex; } });
			th.Start(); Play(b, ts); done = true; th.Join();
			Check(err == null && b.Logged.Count == 0, "8 two threads: " + err + string.Join("/", b.Logged));
		}

		Console.WriteLine(fail == 0 ? "ALL PASSED (" + pass + ")" : fail + " FAILED, " + pass + " passed");
		return fail == 0 ? 0 : 1;
	}
}

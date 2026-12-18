// PropSim Iceberg for NinjaTrader 8
// Finds prices where far more contracts traded than were ever showing in the order book, while the
// price held: a refilling or hidden ("iceberg") order.
//   * Hidden buyer (green line): sellers kept hitting the bid at one price, many times more than the
//     bid ever showed, and the bid did not give way. Someone is buying there: support.
//   * Hidden seller (pink line): buyers kept lifting the offer at one price, many times more than the
//     offer ever showed, and it did not give way. Someone is selling there: resistance.
//   * The line runs to the right while the level holds. When price trades BreakTicks or more through
//     it, the level is broken: the line stops there and turns grey (the hidden order was used up or
//     pulled). Alerts when a level is found and when one breaks.
// Only trades that actually happened count, so orders that are shown and then pulled cannot fool it.
// It needs only the best bid / offer and their sizes (Level 1); no market depth.
//
// Live only: NinjaTrader keeps no history of order-book sizes, so levels can only be found while the
// chart runs on live data. Every level found is written to a log file (Documents\NinjaTrader 8\
// PropSimIceberg\iceberg_log.csv) and drawn again when the chart reloads. Each find also gets an
// outcome line 30 minutes later (how far price went for and against it after 5, 15 and 30 minutes,
// and whether it broke), so the log shows over time whether these levels are worth trading.
//
// Our own measure, not a copy of any other product. Drawing only: it never places, changes or
// cancels orders.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
using NinjaTrader.NinjaScript.DrawingTools;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public enum PsiReadoutPosition { TopLeft, TopRight, BottomLeft, BottomRight }

	// A price where a hidden order was found.
	public sealed class PsiLevel
	{
		public int Side;            // +1 hidden buyer at the bid (support), -1 hidden seller at the offer (resistance)
		public long Key;            // price in ticks
		public double Price;
		public DateTime Time;       // first found (chart time)
		public DateTime LastHit;
		public long Traded;         // contracts traded into it while it held, every visit added up
		public long MaxShown;       // the most contracts ever showing there at once
		public int Hits = 1;        // separate visits where it was found
		public bool Broken;
		public DateTime BrokenTime;
		public bool FromLog;        // drawn again from the log after a reload

		public PsiLevel Copy() { return (PsiLevel)MemberwiseClone(); }
	}

	// What price did after one find, for the log.
	public sealed class PsiOutcome
	{
		public PsiLevel Level;
		public int Side;
		public long Key;
		public double Price;
		public DateTime Time;
		public long TradedAtFind, MaxShown;
		public double Normal;
		public int Hits;
		public long Best, Worst;                       // ticks for the level (up from a buyer, down from a seller) / against it, so far
		public readonly long[] BestAt = new long[3], WorstAt = new long[3];
		public readonly bool[] Snapped = new bool[3];
		public bool Broken;
		public double MinutesToBreak = -1;
		public long TradedAtEnd;
	}

	// The detection itself, free of NinjaTrader types so it can be tested on its own.
	public sealed class PsiEngine
	{
		private sealed class Stat
		{
			public long Traded;     // contracts that traded into this price while it was the best bid (or offer)
			public long MaxShown;   // most contracts showing there at once
			public bool SizeSeen;   // a quote with a size has been seen at this price
			public DateTime Last;   // last time it was the best price
			public PsiLevel Flag;   // the level this visit was found as
		}

		public static readonly int[] OutcomeMinutes = { 5, 15, 30 };

		public double TickSize = 0.25;
		public double RefillRatio = 3;      // traded must be at least this many times the most ever showing
		public double SizeMultiple = 4;     // ... and this many times the normal size at the best price
		public long MinLots = 15;           // ... and at least this many contracts
		public int BreakTicks = 4;          // a trade this many ticks through the level breaks it
		public int ResumeSeconds = 15;      // price that comes back to a level within this many seconds continues the count
		public int WarmupSamples = 100;     // quote sizes needed before "normal size" is trusted
		public double KeepHours = 24;       // an unbroken level is dropped this long after its last hit
		public double BrokenShowMinutes = 60;

		public readonly List<PsiLevel> Levels = new List<PsiLevel>();
		public readonly List<PsiOutcome> Open = new List<PsiOutcome>();
		// Filled by the calls below; the indicator empties them (alerts, log lines).
		public readonly List<PsiOutcome> NewFinds = new List<PsiOutcome>();
		public readonly List<PsiLevel> NewBreaks = new List<PsiLevel>();
		public readonly List<PsiOutcome> Finished = new List<PsiOutcome>();

		private readonly Dictionary<long, Stat> bidStats = new Dictionary<long, Stat>(), askStats = new Dictionary<long, Stat>();
		private bool haveBid, haveAsk;
		private long bidKey, askKey;
		private readonly long[] sizes = new long[3000];
		private int sizeCount, sizeNext, sinceMedian;
		private double normal;
		private DateTime lastPrune;

		public long QuoteUpdates, SizedQuotes, Trades, CountedTrades;

		public double Normal { get { return normal; } }
		public bool WarmedUp { get { return sizeCount >= WarmupSamples && normal > 0; } }
		public int SizeSamples { get { return sizeCount; } }

		public long Key(double price) { return (long)Math.Round(price / TickSize); }

		// The quote stream broke (reconnect): forget the order book, keep the levels.
		public void ResetBook()
		{
			bidStats.Clear(); askStats.Clear();
			haveBid = false; haveAsk = false;
		}

		public void OnBid(DateTime t, double price, long size) { OnQuote(1, t, price, size); }
		public void OnAsk(DateTime t, double price, long size) { OnQuote(-1, t, price, size); }

		private void OnQuote(int side, DateTime t, double price, long size)
		{
			if (price <= 0) return;
			QuoteUpdates++;
			long key = Key(price);
			Dictionary<long, Stat> stats = side > 0 ? bidStats : askStats;
			bool have = side > 0 ? haveBid : haveAsk;
			long cur = side > 0 ? bidKey : askKey;
			bool same = have && key == cur;
			if (have && !same)
			{
				Stat old;
				if (stats.TryGetValue(cur, out old)) old.Last = t;                 // the time it stopped being the best price
				if (side > 0 ? key < cur : key > cur) TakenOut(stats, key, side);  // the bid dropped (offer rose): the prices it left are gone
			}
			if (side > 0) { haveBid = true; bidKey = key; } else { haveAsk = true; askKey = key; }
			Stat s = Get(stats, key, t, same);
			s.Last = t;
			if (size > 0)
			{
				SizedQuotes++;
				s.SizeSeen = true;
				if (size > s.MaxShown) s.MaxShown = size;
				AddSize(size);
			}
		}

		public void OnTrade(DateTime t, double price, long volume)
		{
			if (price <= 0 || volume <= 0) return;
			Trades++;
			long key = Key(price);
			UpdateOutcomes(t, key);
			UpdateBreaks(t, key);
			if ((t - lastPrune).TotalSeconds >= 10) { Prune(t); lastPrune = t; }

			bool atBid = haveBid && key <= bidKey, atAsk = haveAsk && key >= askKey;
			if (atBid == atAsk) return;   // between the bid and the offer, or quotes out of date: not counted
			CountedTrades++;
			if (atBid)
			{
				// A sale below the bid we know of: that bid was used up before its update arrived.
				bool same = key == bidKey;
				if (!same) { TakenOut(bidStats, key, 1); bidKey = key; }
				Absorb(Get(bidStats, key, t, same), 1, key, price, t, volume);
			}
			else
			{
				bool same = key == askKey;
				if (!same) { TakenOut(askStats, key, -1); askKey = key; }
				Absorb(Get(askStats, key, t, same), -1, key, price, t, volume);
			}
		}

		// The stats for a price: carried on if price is still there or came back within ResumeSeconds.
		private Stat Get(Dictionary<long, Stat> stats, long key, DateTime t, bool continuing)
		{
			Stat s;
			if (stats.TryGetValue(key, out s) && (continuing || (t - s.Last).TotalSeconds <= ResumeSeconds)) return s;
			if (stats.Count > 64)
			{
				List<long> stale = new List<long>();
				foreach (KeyValuePair<long, Stat> kv in stats)
					if ((t - kv.Value.Last).TotalSeconds > ResumeSeconds) stale.Add(kv.Key);
				foreach (long k in stale) stats.Remove(k);
			}
			s = new Stat();
			s.Last = t;
			stats[key] = s;
			return s;
		}

		private static void TakenOut(Dictionary<long, Stat> stats, long newKey, int side)
		{
			List<long> gone = null;
			foreach (long k in stats.Keys)
				if (side > 0 ? k > newKey : k < newKey)
				{
					if (gone == null) gone = new List<long>();
					gone.Add(k);
				}
			if (gone != null) foreach (long k in gone) stats.Remove(k);
		}

		private void Absorb(Stat s, int side, long key, double price, DateTime t, long volume)
		{
			s.Last = t;
			if (!s.SizeSeen) return;   // traded before the first quote at this price arrived: the size there is unknown, so it is not counted
			s.Traded += volume;
			if (s.Flag != null)
			{
				if (!s.Flag.Broken) { s.Flag.Traded += volume; s.Flag.LastHit = t; }
				return;
			}
			if (!WarmedUp) return;
			if (s.Traded < MinLots || s.Traded < RefillRatio * s.MaxShown || s.Traded < SizeMultiple * normal) return;

			PsiLevel lv = null;
			foreach (PsiLevel l in Levels)
				if (!l.Broken && l.Side == side && l.Key == key) { lv = l; break; }
			if (lv == null)
			{
				lv = new PsiLevel();
				lv.Side = side; lv.Key = key; lv.Price = price; lv.Time = t; lv.LastHit = t;
				lv.Traded = s.Traded; lv.MaxShown = s.MaxShown;
				Levels.Add(lv);
			}
			else
			{
				lv.Hits++;
				lv.Traded += s.Traded;
				lv.LastHit = t;
				if (s.MaxShown > lv.MaxShown) lv.MaxShown = s.MaxShown;
			}
			s.Flag = lv;

			PsiOutcome o = new PsiOutcome();
			o.Level = lv; o.Side = side; o.Key = key; o.Price = price; o.Time = t;
			o.TradedAtFind = s.Traded; o.MaxShown = s.MaxShown; o.Normal = normal; o.Hits = lv.Hits;
			Open.Add(o);
			NewFinds.Add(o);
		}

		// Windows that ended before this trade are measured first, so a trade after a quiet spell
		// (or the next session) never counts in a window it came after.
		private void UpdateOutcomes(DateTime t, long key)
		{
			for (int i = 0; i < Open.Count; i++)
			{
				PsiOutcome o = Open[i];
				double mins = (t - o.Time).TotalMinutes;
				for (int w = 0; w < OutcomeMinutes.Length; w++)
					if (!o.Snapped[w] && mins >= OutcomeMinutes[w]) { o.Snapped[w] = true; o.BestAt[w] = o.Best; o.WorstAt[w] = o.Worst; }
				if (o.Snapped[OutcomeMinutes.Length - 1])
				{
					o.TradedAtEnd = TradedSince(o);
					Finished.Add(o);
					Open.RemoveAt(i);
					i--;
					continue;
				}
				long move = o.Side > 0 ? key - o.Key : o.Key - key;
				if (move > o.Best) o.Best = move;
				if (-move > o.Worst) o.Worst = -move;
				if (!o.Broken && -move >= BreakTicks) { o.Broken = true; o.MinutesToBreak = mins; }
			}
		}

		private static long TradedSince(PsiOutcome o)
		{
			return o.Level != null ? o.Level.Traded : o.TradedAtFind;
		}

		private void UpdateBreaks(DateTime t, long key)
		{
			foreach (PsiLevel l in Levels)
			{
				if (l.Broken || t < l.Time) continue;
				if (l.Side > 0 ? l.Key - key >= BreakTicks : key - l.Key >= BreakTicks)
				{
					l.Broken = true;
					l.BrokenTime = t;
					NewBreaks.Add(l);
				}
			}
		}

		public void Prune(DateTime t)
		{
			for (int i = Levels.Count - 1; i >= 0; i--)
			{
				PsiLevel l = Levels[i];
				if (l.Broken ? (t - l.BrokenTime).TotalMinutes > BrokenShowMinutes : (t - l.LastHit).TotalHours > KeepHours) Levels.RemoveAt(i);
			}
		}

		// A level from the log, after a reload. Merged into an unbroken one at the same price and side.
		public PsiLevel AddLogged(int side, double price, DateTime time, long traded, long maxShown)
		{
			long key = Key(price);
			foreach (PsiLevel l in Levels)
				if (!l.Broken && l.Side == side && l.Key == key)
				{
					if (time < l.Time) l.Time = time;
					if (time > l.LastHit) l.LastHit = time;
					l.Hits++;
					l.Traded += traded;
					if (maxShown > l.MaxShown) l.MaxShown = maxShown;
					return l;
				}
			PsiLevel n = new PsiLevel();
			n.Side = side; n.Key = key; n.Price = price; n.Time = time; n.LastHit = time;
			n.Traded = traded; n.MaxShown = maxShown; n.FromLog = true;
			Levels.Add(n);
			return n;
		}

		private void AddSize(long size)
		{
			sizes[sizeNext] = size;
			sizeNext = (sizeNext + 1) % sizes.Length;
			if (sizeCount < sizes.Length) sizeCount++;
			sinceMedian++;
			if (sizeCount >= WarmupSamples && (normal <= 0 || sinceMedian >= 100))
			{
				long[] copy = new long[sizeCount];
				Array.Copy(sizes, copy, sizeCount);
				Array.Sort(copy);
				int n = copy.Length;
				normal = n % 2 == 1 ? copy[n / 2] : (copy[n / 2 - 1] + copy[n / 2]) / 2.0;
				sinceMedian = 0;
			}
		}
	}

	public class PropSimIceberg : Indicator
	{
		private readonly object sync = new object();
		private PsiEngine engine;
		private TimeZoneInfo chartTz, nyTz;
		private string logPath;
		private DateTime liveSince;
		private bool live;
		private int reloadedCount;
		private string reloadNote;
		private SharpDX.Direct2D1.Brush dxBuyer, dxSeller, dxBroken, dxText, dxBack;
		private SharpDX.DirectWrite.TextFormat fmt;

		private static readonly object logGate = new object();
		private static readonly HashSet<string> logged = new HashSet<string>();   // shared by every chart: one log line per event
		private const string LogHeader = "time_utc,time_ny,instrument,event,side,price,traded,max_shown,normal_shown,hits,best5,worst5,best15,worst15,best30,worst30,broken,minutes_to_break,settings";

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Hidden buyers and sellers: prices where far more contracts traded than the order book ever showed, while price held. Live data only; levels are logged and redrawn after a reload. Drawing only.";
				Name = "PropSim Iceberg";
				Calculate = Calculate.OnBarClose;
				IsOverlay = true;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = false;   // it must see every quote and trade, even while the chart is hidden

				RefillRatio = 3.0;
				SizeMultiple = 4.0;
				MinLots = 15;
				ResumeSeconds = 15;
				BreakTicks = 4;

				KeepHours = 24;
				BrokenShowMinutes = 60;
				ShowLabels = true;
				ShowReadout = true;
				ReadoutPosition = PsiReadoutPosition.BottomLeft;
				LineWidth = 2;
				FontSize = 11;

				AlertOnFind = true;
				AlertOnBreak = true;
				AlertSound = "Alert2.wav";
				LogToFile = true;
				ReloadFromLog = true;

				BuyerBrush = Brushes.LimeGreen;
				SellerBrush = Brushes.HotPink;
				BrokenBrush = Brushes.Gray;
			}
			else if (State == State.DataLoaded)
			{
				engine = new PsiEngine();
				engine.TickSize = TickSize;
				engine.RefillRatio = RefillRatio;
				engine.SizeMultiple = SizeMultiple;
				engine.MinLots = MinLots;
				engine.ResumeSeconds = ResumeSeconds;
				engine.BreakTicks = BreakTicks;
				engine.KeepHours = KeepHours;
				engine.BrokenShowMinutes = BrokenShowMinutes;
				chartTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				nyTz = FindZone("Eastern Standard Time", "America/New_York");
				logPath = Path.Combine(Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "PropSimIceberg"), "iceberg_log.csv");
			}
			else if (State == State.Realtime)
			{
				if (ReloadFromLog) ReloadLevels();
			}
			else if (State == State.Terminated)
			{
				LogUnfinished();
				DisposeDx();
				if (fmt != null) { fmt.Dispose(); fmt = null; }
			}
		}

		private static TimeZoneInfo FindZone(string windowsId, string ianaId)
		{
			try { return TimeZoneInfo.FindSystemTimeZoneById(windowsId); }
			catch (Exception) { }
			try { return TimeZoneInfo.FindSystemTimeZoneById(ianaId); }
			catch (Exception) { }
			return TimeZoneInfo.Utc;
		}

		protected override void OnBarUpdate()
		{
			// Everything happens in OnMarketData (live quotes and trades).
		}

		protected override void OnMarketData(MarketDataEventArgs e)
		{
			if (State != State.Realtime || engine == null) return;
			List<PsiOutcome> finds = null, finished = null;
			List<PsiLevel> breaks = null;
			lock (sync)
			{
				if (e.MarketDataType == MarketDataType.Bid) engine.OnBid(e.Time, e.Price, e.Volume);
				else if (e.MarketDataType == MarketDataType.Ask) engine.OnAsk(e.Time, e.Price, e.Volume);
				else if (e.MarketDataType == MarketDataType.Last) engine.OnTrade(e.Time, e.Price, e.Volume);
				else return;
				if (!live) { live = true; liveSince = e.Time; }
				if (engine.NewFinds.Count > 0) { finds = new List<PsiOutcome>(engine.NewFinds); engine.NewFinds.Clear(); }
				if (engine.NewBreaks.Count > 0) { breaks = new List<PsiLevel>(); foreach (PsiLevel l in engine.NewBreaks) breaks.Add(l.Copy()); engine.NewBreaks.Clear(); }
				if (engine.Finished.Count > 0) { finished = new List<PsiOutcome>(engine.Finished); engine.Finished.Clear(); }
			}
			if (finds == null && breaks == null && finished == null) return;

			string sound = Path.Combine(Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds"), AlertSound ?? "");
			if (finds != null)
				foreach (PsiOutcome o in finds)
				{
					WriteLog("detect", o.Side, o.Price, o.Time, o.TradedAtFind, o.MaxShown, o.Normal, o.Hits, null);
					if (AlertOnFind)
						Alert("PSI_F_" + o.Side + "_" + o.Key + "_" + o.Time.Ticks, Priority.Medium,
							Instrument.MasterInstrument.Name + ": " + SideName(o.Side) + " at " + Fmt(o.Price) + " (" + o.TradedAtFind + " traded, never more than " + o.MaxShown + " showing)",
							sound, 5, Brushes.Black, o.Side > 0 ? BuyerBrush : SellerBrush);
				}
			if (breaks != null)
				foreach (PsiLevel l in breaks)
				{
					WriteLog("break", l.Side, l.Price, l.BrokenTime, l.Traded, l.MaxShown, 0, l.Hits, null);
					if (AlertOnBreak)
						Alert("PSI_B_" + l.Side + "_" + l.Key + "_" + l.BrokenTime.Ticks, Priority.Medium,
							Instrument.MasterInstrument.Name + ": " + SideName(l.Side) + " at " + Fmt(l.Price) + " broken (price traded " + BreakTicks + " ticks through it)",
							sound, 5, Brushes.Black, BrokenBrush);
				}
			if (finished != null)
				foreach (PsiOutcome o in finished) WriteLog("result", o.Side, o.Price, o.Time, o.TradedAtEnd, o.MaxShown, o.Normal, o.Hits, o);
			ForceRefresh();
		}

		private static string SideName(int side) { return side > 0 ? "hidden buyer" : "hidden seller"; }

		private string Fmt(double price) { return Instrument.MasterInstrument.FormatPrice(price); }

		#region Log file
		private static string Num(double v) { return v.ToString("0.#####", CultureInfo.InvariantCulture); }

		private void WriteLog(string evt, int side, double price, DateTime chartTime, long traded, long maxShown, double normal, int hits, PsiOutcome o)
		{
			if (!LogToFile || logPath == null) return;
			try
			{
				DateTime local = DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified);
				DateTime utc = TimeZoneInfo.ConvertTimeToUtc(local, chartTz);
				DateTime ny = TimeZoneInfo.ConvertTimeFromUtc(utc, nyTz);
				string inst = Instrument.FullName;
				string utcText = utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
				StringBuilder sb = new StringBuilder();
				sb.Append(utcText).Append(',').Append(ny.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append(',')
					.Append(inst).Append(',').Append(evt).Append(',').Append(side > 0 ? "buyer" : "seller").Append(',')
					.Append(Num(price)).Append(',').Append(traded).Append(',').Append(maxShown).Append(',').Append(Num(normal)).Append(',').Append(hits);
				for (int w = 0; w < PsiEngine.OutcomeMinutes.Length; w++)
				{
					if (o != null && o.Snapped[w]) sb.Append(',').Append(o.BestAt[w]).Append(',').Append(o.WorstAt[w]);
					else sb.Append(",,");
				}
				if (o != null) sb.Append(',').Append(o.Broken ? "yes" : "no").Append(',').Append(o.Broken ? o.MinutesToBreak.ToString("0.0", CultureInfo.InvariantCulture) : "");
				else sb.Append(",,");
				sb.Append(',').Append(string.Format(CultureInfo.InvariantCulture, "ratio {0}; x normal {1}; min {2}; break {3} ticks", Num(RefillRatio), Num(SizeMultiple), MinLots, BreakTicks));

				string id = inst + "|" + evt + "|" + side + "|" + Num(price) + "|" + utcText;
				lock (logGate)
				{
					if (!logged.Add(id)) return;   // another chart of the same instrument already wrote it
					string dir = Path.GetDirectoryName(logPath);
					if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
					bool fresh = !File.Exists(logPath);
					File.AppendAllText(logPath, (fresh ? LogHeader + "\r\n" : "") + sb.ToString() + "\r\n");
				}
			}
			catch (Exception ex)
			{
				Print("PropSim Iceberg: could not write the log (" + ex.Message + ")");
			}
		}

		// Finds still waiting for their 30 minutes when the chart closes or reloads: write what is known.
		private void LogUnfinished()
		{
			if (engine == null) return;
			List<PsiOutcome> open;
			lock (sync) { open = new List<PsiOutcome>(engine.Open); engine.Open.Clear(); }
			foreach (PsiOutcome o in open) WriteLog("partial", o.Side, o.Price, o.Time, TradedOf(o), o.MaxShown, o.Normal, o.Hits, o);
		}

		private static long TradedOf(PsiOutcome o) { return o.Level != null ? o.Level.Traded : o.TradedAtFind; }

		private void ReloadLevels()
		{
			reloadedCount = 0;
			try
			{
				if (logPath == null || !File.Exists(logPath)) return;
				string[] lines;
				lock (logGate) lines = File.ReadAllLines(logPath);
				if (lines.Length < 2) return;
				string[] head = lines[0].Split(',');
				Dictionary<string, int> col = new Dictionary<string, int>();
				for (int i = 0; i < head.Length; i++) col[head[i].Trim()] = i;
				string[] need = { "time_utc", "instrument", "event", "side", "price", "traded", "max_shown" };
				foreach (string n in need) if (!col.ContainsKey(n)) { reloadNote = "log file has an unexpected header"; return; }

				DateTime nowUtc = DateTime.UtcNow;
				List<PsiLevel> fromLog = new List<PsiLevel>();
				List<string[]> breakRows = new List<string[]>();
				HashSet<string> seen = new HashSet<string>();
				lock (sync)
				{
					foreach (string line in lines)
					{
						string[] f = line.Split(',');
						if (f.Length < head.Length - 1 || f[col["instrument"]] != Instrument.FullName) continue;
						string evt = f[col["event"]];
						if (evt != "detect" && evt != "break") continue;
						if (!seen.Add(evt + "|" + f[col["side"]] + "|" + f[col["price"]] + "|" + f[col["time_utc"]])) continue;
						DateTime utc;
						if (!DateTime.TryParse(f[col["time_utc"]], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc)) continue;
						if ((nowUtc - utc).TotalHours > KeepHours) continue;
						if (evt == "break") { breakRows.Add(f); continue; }
						double price; long traded, shown;
						if (!double.TryParse(f[col["price"]], NumberStyles.Float, CultureInfo.InvariantCulture, out price)) continue;
						long.TryParse(f[col["traded"]], NumberStyles.Integer, CultureInfo.InvariantCulture, out traded);
						long.TryParse(f[col["max_shown"]], NumberStyles.Integer, CultureInfo.InvariantCulture, out shown);
						int side = f[col["side"]] == "buyer" ? 1 : -1;
						PsiLevel l = engine.AddLogged(side, price, TimeZoneInfo.ConvertTimeFromUtc(utc, chartTz), traded, shown);
						if (!fromLog.Contains(l)) fromLog.Add(l);
					}
					// Breaks seen while the chart was running.
					foreach (string[] f in breakRows)
					{
						DateTime utc; double price;
						if (!DateTime.TryParse(f[col["time_utc"]], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out utc)) continue;
						if (!double.TryParse(f[col["price"]], NumberStyles.Float, CultureInfo.InvariantCulture, out price)) continue;
						int side = f[col["side"]] == "buyer" ? 1 : -1;
						long key = engine.Key(price);
						DateTime t = TimeZoneInfo.ConvertTimeFromUtc(utc, chartTz);
						foreach (PsiLevel l in fromLog)
							if (l.Side == side && l.Key == key && t >= l.Time && (!l.Broken || t < l.BrokenTime)) { l.Broken = true; l.BrokenTime = t; }
					}
					// Breaks while the chart was closed: from the candles after each find.
					foreach (PsiLevel l in fromLog) if (!l.Broken) BreakFromBars(l);
					reloadedCount = fromLog.Count;
					engine.Prune(DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, chartTz), DateTimeKind.Unspecified));
				}
			}
			catch (Exception ex)
			{
				reloadNote = "could not read the log (" + ex.Message + ")";
			}
		}

		// The first candle that starts after the find and trades BreakTicks through the level.
		private void BreakFromBars(PsiLevel l)
		{
			if (Bars == null || Bars.Count < 2) return;
			double limit = BreakTicks * TickSize - TickSize / 2.0;
			for (int i = 1; i < Bars.Count; i++)
			{
				if (Bars.GetTime(i - 1) < l.Time) continue;   // candle i starts at the previous candle's close time
				bool broke = l.Side > 0 ? l.Price - Bars.GetLow(i) >= limit : Bars.GetHigh(i) - l.Price >= limit;
				if (broke) { l.Broken = true; l.BrokenTime = Bars.GetTime(i); return; }
			}
		}
		#endregion

		#region Rendering
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		private void CreateDx()
		{
			DisposeDx();
			if (RenderTarget == null) return;
			dxBuyer = BuyerBrush.ToDxBrush(RenderTarget);
			dxSeller = SellerBrush.ToDxBrush(RenderTarget);
			dxBroken = BrokenBrush.ToDxBrush(RenderTarget);
			dxText = Brushes.White.ToDxBrush(RenderTarget);
			dxBack = Brushes.Black.ToDxBrush(RenderTarget);
			dxBack.Opacity = 0.65f;
		}

		private void DisposeDx()
		{
			SharpDX.Direct2D1.Brush[] all = new SharpDX.Direct2D1.Brush[] { dxBuyer, dxSeller, dxBroken, dxText, dxBack };
			foreach (SharpDX.Direct2D1.Brush b in all) if (b != null && !b.IsDisposed) b.Dispose();
			dxBuyer = null; dxSeller = null; dxBroken = null; dxText = null; dxBack = null;
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartBars == null || engine == null) return;
			if (dxText == null) CreateDx();
			if (dxText == null) return;
			if (fmt == null)
			{
				fmt = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, FontSize);
				fmt.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
			}

			List<PsiLevel> show = new List<PsiLevel>();
			string readout;
			lock (sync)
			{
				foreach (PsiLevel l in engine.Levels) show.Add(l.Copy());
				readout = ReadoutText();
			}

			float left = ChartPanel.X, right = ChartPanel.X + ChartPanel.W, top = ChartPanel.Y, bottom = ChartPanel.Y + ChartPanel.H;
			float charW = FontSize * 0.6f, lineH = FontSize + 4;
			foreach (PsiLevel l in show)
			{
				float y = chartScale.GetYByValue(l.Price);
				if (y < top || y > bottom) continue;
				float x1 = chartControl.GetXByTime(l.Time);
				float x2 = l.Broken ? chartControl.GetXByTime(l.BrokenTime) : right;
				if (x2 < left || x1 > right) continue;
				x1 = Math.Max(left, x1);
				x2 = Math.Min(right, Math.Max(x2, x1 + 8));
				SharpDX.Direct2D1.Brush b = l.Broken ? dxBroken : l.Side > 0 ? dxBuyer : dxSeller;
				RenderTarget.DrawLine(new SharpDX.Vector2(x1, y), new SharpDX.Vector2(x2, y), b, l.Broken ? 1f : LineWidth);
				if (ShowLabels)
				{
					string text = LabelOf(l);
					float w = text.Length * charW + 4;
					float tx = Math.Min(x1 + 2, right - w);
					RenderTarget.DrawText(text, fmt, new SharpDX.RectangleF(tx, l.Side > 0 ? y + 1 : y - lineH - 1, w, lineH), b);
				}
			}

			if (ShowReadout && !string.IsNullOrEmpty(readout))
			{
				float w = readout.Length * charW + 10, h = lineH + 4;
				bool rightSide = ReadoutPosition == PsiReadoutPosition.TopRight || ReadoutPosition == PsiReadoutPosition.BottomRight;
				bool topSide = ReadoutPosition == PsiReadoutPosition.TopLeft || ReadoutPosition == PsiReadoutPosition.TopRight;
				float x = rightSide ? right - w - 70 : left + 6;    // clear of the price axis labels
				float y = topSide ? top + 24 : bottom - h - 22;     // clear of the chart title and the copyright line
				RenderTarget.FillRectangle(new SharpDX.RectangleF(x, y, w, h), dxBack);
				RenderTarget.DrawText(readout, fmt, new SharpDX.RectangleF(x + 5, y + 2, w, lineH), dxText);
			}
		}

		// Hidden buyer labels sit under the line, hidden seller labels above it.
		private string LabelOf(PsiLevel l)
		{
			StringBuilder sb = new StringBuilder();
			sb.Append(l.Side > 0 ? "Hidden buyer " : "Hidden seller ").Append(l.Traded.ToString("N0", CultureInfo.InvariantCulture));
			sb.Append(" (max ").Append(l.MaxShown.ToString("N0", CultureInfo.InvariantCulture)).Append(" shown)");
			if (l.Hits > 1) sb.Append(" x").Append(l.Hits);
			if (l.Broken) sb.Append(" broken");
			return sb.ToString();
		}

		private string ReadoutText()
		{
			string note = reloadNote != null ? " | " + reloadNote : "";
			if (State != State.Realtime || !live)
				return "Iceberg: waiting for live data (past candles have no order-book sizes)" + note;
			if (engine.SizedQuotes == 0)
				return "Iceberg: no bid/ask sizes from this connection yet" + note;
			if (!engine.WarmedUp)
				return "Iceberg: learning the normal size at the best price (" + engine.SizeSamples + " of " + engine.WarmupSamples + " quotes)" + note;
			int buyers = 0, sellers = 0, broken = 0;
			foreach (PsiLevel l in engine.Levels)
			{
				if (l.Broken) broken++;
				else if (l.Side > 0) buyers++;
				else sellers++;
			}
			return string.Format(CultureInfo.InvariantCulture, "Iceberg: live since {0:HH:mm} | normal size {1} | holding: {2} buyer, {3} seller | broken: {4}{5}{6}",
				liveSince, Num(engine.Normal), buyers, sellers, broken, reloadedCount > 0 ? " | " + reloadedCount + " from log" : "", note);
		}
		#endregion

		#region Properties
		[Range(1.0, 100.0)]
		[Display(Name = "Traded vs most shown (x)", Description = "A price counts when the contracts that traded into it reach at least this many times the most that were ever showing there at once, while price held. 3 = three times more traded than was ever visible.", Order = 1, GroupName = "1. Detection")]
		public double RefillRatio { get; set; }

		[Range(0.0, 1000.0)]
		[Display(Name = "Traded vs normal size (x)", Description = "... and at least this many times the normal size at the best bid / offer (the median of recent quotes on this instrument), so busy prices on a deep book do not count.", Order = 2, GroupName = "1. Detection")]
		public double SizeMultiple { get; set; }

		[Range(1, 1000000)]
		[Display(Name = "Minimum contracts traded", Description = "... and at least this many contracts.", Order = 3, GroupName = "1. Detection")]
		public int MinLots { get; set; }

		[Range(0, 600)]
		[Display(Name = "Price comes back within (seconds)", Description = "If the bid (or offer) moves away from a price and comes back within this many seconds without breaking it, the count there carries on.", Order = 4, GroupName = "1. Detection")]
		public int ResumeSeconds { get; set; }

		[Range(1, 1000)]
		[Display(Name = "Broken when traded through by (ticks)", Description = "A level is broken when price trades this many ticks through it.", Order = 5, GroupName = "1. Detection")]
		public int BreakTicks { get; set; }

		[Range(0.1, 240.0)]
		[Display(Name = "Keep unbroken levels (hours)", Description = "An unbroken level is removed this many hours after it was last hit.", Order = 1, GroupName = "2. Display")]
		public double KeepHours { get; set; }

		[Range(0.0, 1440.0)]
		[Display(Name = "Keep broken levels (minutes)", Description = "A broken level stays on the chart (grey) this many minutes after it broke.", Order = 2, GroupName = "2. Display")]
		public double BrokenShowMinutes { get; set; }

		[Display(Name = "Show labels", Description = "Text on each level: contracts traded there, the most ever shown, visits, broken.", Order = 3, GroupName = "2. Display")]
		public bool ShowLabels { get; set; }

		[Display(Name = "Show readout", Description = "A line of text with the status: live or waiting, the normal size, levels holding and broken.", Order = 4, GroupName = "2. Display")]
		public bool ShowReadout { get; set; }

		[Display(Name = "Readout position", Order = 5, GroupName = "2. Display")]
		public PsiReadoutPosition ReadoutPosition { get; set; }

		[Range(1, 10)]
		[Display(Name = "Line width", Order = 6, GroupName = "2. Display")]
		public int LineWidth { get; set; }

		[Range(7, 30)]
		[Display(Name = "Font size", Order = 7, GroupName = "2. Display")]
		public int FontSize { get; set; }

		[Display(Name = "Alert when a level is found", Description = "Alerts window and sound.", Order = 1, GroupName = "3. Alerts and log")]
		public bool AlertOnFind { get; set; }

		[Display(Name = "Alert when a level breaks", Order = 2, GroupName = "3. Alerts and log")]
		public bool AlertOnBreak { get; set; }

		[Display(Name = "Alert sound file", Description = "A file in NinjaTrader's sounds folder.", Order = 3, GroupName = "3. Alerts and log")]
		public string AlertSound { get; set; }

		[Display(Name = "Write the log file", Description = "Every find, break and its outcome 30 minutes later go to Documents\\NinjaTrader 8\\PropSimIceberg\\iceberg_log.csv (one line per event, even with several charts open).", Order = 4, GroupName = "3. Alerts and log")]
		public bool LogToFile { get; set; }

		[Display(Name = "Redraw levels from the log", Description = "When the chart loads, draw the levels from the log found in the last 'Keep unbroken levels' hours on this instrument and contract month.", Order = 5, GroupName = "3. Alerts and log")]
		public bool ReloadFromLog { get; set; }

		[XmlIgnore][Display(Name = "Hidden buyer", Order = 1, GroupName = "4. Colours")] public Brush BuyerBrush { get; set; }
		[Browsable(false)] public string BuyerBrushSerialize { get { return Serialize.BrushToString(BuyerBrush); } set { BuyerBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Hidden seller", Order = 2, GroupName = "4. Colours")] public Brush SellerBrush { get; set; }
		[Browsable(false)] public string SellerBrushSerialize { get { return Serialize.BrushToString(SellerBrush); } set { SellerBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Broken level", Order = 3, GroupName = "4. Colours")] public Brush BrokenBrush { get; set; }
		[Browsable(false)] public string BrokenBrushSerialize { get { return Serialize.BrushToString(BrokenBrush); } set { BrokenBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

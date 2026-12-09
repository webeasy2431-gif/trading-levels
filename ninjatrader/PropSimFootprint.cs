// PropSim Footprint for NinjaTrader 8
// A footprint (bid x ask) chart modelled on what Chris Creamer describes using on 5-minute candles:
//   * bid x ask volume at each price (aggressive sellers on the left, aggressive buyers on the right),
//     or a "ladder of delta at each price";
//   * numbers in BOLD (and coloured) when there is an imbalance of 400% or more (diagonal);
//   * each candle's point of control (POC), and a marker when the POC sits in a wick;
//   * delta and volume under every candle, greyed out below a participation threshold
//     (20,000 contracts per 5-minute MNQ candle by default);
//   * markers for his entry sequence (sellers aggressive at a low -> first buyer flip: wait ->
//     sellers try again and fail -> second flip), and a trail guide that only moves up while
//     buyer aggression keeps producing higher closes. Mirrored for shorts.
// Drawing only: it never places, changes or cancels orders.
//
// Setup (see README.md in this folder):
//   1. Tools > Options > Market data: tick "Show Tick Replay". Then in the chart's
//      Data Series window tick "Tick Replay" so past candles get their footprint.
//   2. Chart properties: Bar distance about 120-160, candle bar width 1-3,
//      so each candle is a thin line with the numbers either side.
//   3. Add "PropSim Footprint" to a 5-minute MNQ chart.
//
// How a trade is classified: a trade at or above the ask is an aggressive buyer, at or below the
// bid an aggressive seller (using the best bid/ask at the time of the trade). Between them, the
// tick rule (up-tick = buyer). If the historical data has no real bid/ask (NinjaTrader then fills
// in Bid = trade price, Ask = Bid + 1 tick, which would make every trade look like a sell), the
// indicator detects it and uses the tick rule for those candles, and says so on the chart.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq;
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
	public enum PsfDisplayMode { BidByAsk, DeltaLadder }
	public enum PsfAggressor { Auto, BidAsk, TickRule }

	public class PropSimFootprint : Indicator
	{
		#region Data
		// Volume at one price row, counted two ways: by the bid/ask at the trade (Q) and by the tick rule (T).
		private class Row { public long BidQ, AskQ, BidT, AskT; }

		private class Foot
		{
			public SortedDictionary<long, Row> Rows = new SortedDictionary<long, Row>();
			public long Volume, DeltaQ, DeltaT;
			public long Trades, HistTrades, FakeQuoteTrades;   // FakeQuoteTrades: Bid == price and Ask == price + 1 tick
			public long MinKey = long.MaxValue, MaxKey = long.MinValue;
			// Filled in when the candle closes:
			public bool Final, Partial, AnalysedTick;
			public long Delta, BuyImb, SellImb;
			public long PocKey = long.MinValue;
			public HashSet<long> BuyImbKeys = new HashSet<long>();
			public HashSet<long> SellImbKeys = new HashSet<long>();
			public double TrailLong, TrailShort;                  // trail guide in force after this candle (0 = none)
		}

		private readonly Dictionary<int, Foot> foots = new Dictionary<int, Foot>();
		private readonly object sync = new object();
		private double lastTradePrice;
		private int lastDir = 1;                              // tick rule memory: +1 buy, -1 sell
		private int rowTicks = 4;
		private double rowSize;
		private long histTrades, histFakeQuoteTrades;         // whole-chart check of the historical bid/ask

		// Entry-sequence state. 0 idle, 1 aggression at an extreme, 2 first flip seen.
		private int longState, shortState;
		private double longExtreme, shortExtreme, longLowest, shortHighest;
		private int longStateBar, shortStateBar;
		private bool longRetest, shortRetest;
		private double trailLong, trailShort;

		// A finished copy of the sequence state after the last closed candle, for the "2nd flip forming"
		// preview, which the chart's own thread works out while drawing (it never sees a half-updated state).
		private class SeqState
		{
			public int Bar;
			public int LongState, ShortState, LongStateBar, ShortStateBar;
			public double LongExtreme, ShortExtreme, LongLowest, ShortHighest;
			public bool LongRetest, ShortRetest;
		}
		private volatile SeqState seqAfter;

		// Rendering resources.
		private SharpDX.DirectWrite.TextFormat fmtNormal, fmtBold, fmtStats, fmtImb;
		private TimeZoneInfo chartTz, nyTz;                    // for the New York hours participation rule
		private SharpDX.Direct2D1.Brush dxText, dxBuy, dxSell, dxPoc, dxProfile, dxDim, dxBack;
		private System.Windows.Media.Color madeForBackground;   // chart background the brushes were made for
		private System.Windows.Media.Color madeForText;         // chart text colour the brushes were made for
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Footprint (bid x ask) with bold 400% imbalances, POC, delta and volume per candle, and Chris Creamer's entry sequence markers. Drawing only.";
				Name = "PropSim Footprint";
				Calculate = Calculate.OnEachTick;
				IsOverlay = true;
				DrawOnPricePanel = true;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsAutoScale = false;
				IsSuspendedWhileInactive = false;   // it must see every trade, even while the chart is hidden
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;

				DisplayMode = PsfDisplayMode.BidByAsk;
				TicksPerRow = 0;
				Aggressor = PsfAggressor.Auto;
				ShowProfileShading = true;
				ShowPoc = true;
				ShowPocInWick = true;
				ShowStats = true;
				ParticipationThreshold = 20000;
				ParticipationThresholdOther = 0;
				DimLowParticipation = true;

				ImbalanceRatio = 4.0;
				ImbalanceMinVolume = 10;
				DiagonalImbalance = true;
				ShowStackedZones = false;
				StackedCount = 3;
				StackExtendBars = 12;

				ShowSequence = true;
				SequenceLookback = 6;
				SequenceMaxBars = 12;
				ShiftMinImbalances = 2;
				RetestZoneTicks = 40;
				BreakToleranceTicks = 4;
				ShowTrail = true;
				SequenceAlerts = true;
				ShowForming = true;

				MinRowPixels = 9;
				MinColumnPixels = 26;
				NumberFontSize = 10;
				ImbalanceFontBoost = 2;
				ShadeImbalances = true;
				MaxStoredBars = 3000;
				ThinCandles = true;
				MatchChartColours = true;

				TextBrush = Brushes.Gainsboro;
				BuyBrush = Brushes.LimeGreen;
				SellBrush = Brushes.OrangeRed;
				PocBrush = Brushes.Gold;
				ProfileBrush = Brushes.SteelBlue;
			}
			else if (State == State.Configure)
			{
				Calculate = Calculate.OnEachTick;   // the per-candle bookkeeping relies on tick-by-tick updates
			}
			else if (State == State.DataLoaded)
			{
				rowTicks = TicksPerRow > 0 ? TicksPerRow : AutoTicksPerRow();
				rowSize = TickSize * rowTicks;
				fmtNormal = MakeFormat(SharpDX.DirectWrite.FontWeight.Normal, NumberFontSize);
				fmtBold = MakeFormat(SharpDX.DirectWrite.FontWeight.Bold, NumberFontSize);
				fmtStats = MakeFormat(SharpDX.DirectWrite.FontWeight.Bold, NumberFontSize + 2);
				fmtImb = MakeFormat(SharpDX.DirectWrite.FontWeight.Bold, NumberFontSize + ImbalanceFontBoost);
				chartTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); } catch { nyTz = null; }
			}
			else if (State == State.Terminated)
			{
				DisposeBrushes();
				if (fmtNormal != null) { fmtNormal.Dispose(); fmtNormal = null; }
				if (fmtBold != null) { fmtBold.Dispose(); fmtBold = null; }
				if (fmtStats != null) { fmtStats.Dispose(); fmtStats = null; }
				if (fmtImb != null) { fmtImb.Dispose(); fmtImb = null; }
			}
		}

		private int AutoTicksPerRow()
		{
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			if (r == "NQ" || r == "MNQ") return 4;     // 1 point per row keeps Nasdaq readable
			if (r == "RTY" || r == "M2K") return 2;
			return 1;
		}

		// New York hours: candles ending after 9:30 and by 16:00 New York time, Monday to Friday.
		private bool InNyHours(DateTime barTime)
		{
			if (nyTz == null || chartTz == null) return true;
			DateTime ny = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(barTime, DateTimeKind.Unspecified), chartTz, nyTz);
			if (ny.DayOfWeek == DayOfWeek.Saturday || ny.DayOfWeek == DayOfWeek.Sunday) return false;
			return ny.TimeOfDay > new TimeSpan(9, 30, 0) && ny.TimeOfDay <= new TimeSpan(16, 0, 0);
		}

		// Under the participation threshold for its time of day (New York hours or outside them).
		private bool LowParticipation(int barIndex, long barVol)
		{
			int threshold = InNyHours(Bars.GetTime(barIndex)) ? ParticipationThreshold : ParticipationThresholdOther;
			return threshold > 0 && barVol < threshold;
		}

		private static SharpDX.DirectWrite.TextFormat MakeFormat(SharpDX.DirectWrite.FontWeight weight, float size)
		{
			SharpDX.DirectWrite.TextFormat f = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Consolas", weight, SharpDX.DirectWrite.FontStyle.Normal, size);
			f.ParagraphAlignment = SharpDX.DirectWrite.ParagraphAlignment.Center;
			f.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
			return f;
		}

		#region Collecting trades
		private bool TimeBased()
		{
			BarsPeriodType t = BarsPeriod.BarsPeriodType;
			return t == BarsPeriodType.Minute || t == BarsPeriodType.Second;
		}

		protected override void OnMarketData(MarketDataEventArgs e)
		{
			if (e.MarketDataType != MarketDataType.Last || e.Volume <= 0 || CurrentBar < 0) return;

			// NinjaTrader calls OnMarketData after the OnBarUpdate that builds the bar, so CurrentBar is
			// the trade's candle. Safety net for time-based charts: a trade stamped after the current
			// candle's end time belongs to the next candle.
			int idx = CurrentBar;
			if (TimeBased() && e.Time > Time[0]) idx = CurrentBar + 1;

			// Tick rule (always kept, used when the bid/ask is missing or not real).
			int tickDir;
			if (lastTradePrice <= 0 || e.Price == lastTradePrice) tickDir = lastDir;
			else tickDir = e.Price > lastTradePrice ? 1 : -1;
			lastDir = tickDir;
			lastTradePrice = e.Price;

			// Bid/ask at the time of the trade.
			int quoteDir;
			if (e.Ask > 0 && e.Price >= e.Ask) quoteDir = 1;
			else if (e.Bid > 0 && e.Price <= e.Bid) quoteDir = -1;
			else quoteDir = tickDir;

			bool fakeLooking = e.Bid > 0 && Math.Abs(e.Bid - e.Price) < TickSize / 4 && Math.Abs(e.Ask - (e.Price + TickSize)) < TickSize / 4;
			bool hist = State == State.Historical;
			if (hist) { histTrades++; if (fakeLooking) histFakeQuoteTrades++; }

			long key = RowKey(e.Price);
			lock (sync)
			{
				Foot f;
				if (!foots.TryGetValue(idx, out f)) { f = new Foot(); foots[idx] = f; }
				Row row;
				if (!f.Rows.TryGetValue(key, out row)) { row = new Row(); f.Rows[key] = row; }
				if (key < f.MinKey) f.MinKey = key;
				if (key > f.MaxKey) f.MaxKey = key;
				if (quoteDir > 0) { row.AskQ += e.Volume; f.DeltaQ += e.Volume; }
				else { row.BidQ += e.Volume; f.DeltaQ -= e.Volume; }
				if (tickDir > 0) { row.AskT += e.Volume; f.DeltaT += e.Volume; }
				else { row.BidT += e.Volume; f.DeltaT -= e.Volume; }
				f.Volume += e.Volume;
				f.Trades++;
				if (hist) f.HistTrades++;
				if (fakeLooking) f.FakeQuoteTrades++;
			}
		}

		private long RowKey(double price)
		{
			long ticks = (long)Math.Round(price / TickSize);
			return (long)Math.Floor((double)ticks / rowTicks);
		}

		private double RowLow(long key) { return key * rowTicks * TickSize; }
		private double RowCenter(long key) { return RowLow(key) + (rowTicks - 1) * TickSize / 2.0; }

		// Historical data without real bid/ask: NinjaTrader substitutes Bid = trade price, Ask = Bid + 1 tick,
		// so every trade would sit "at the bid". Real data has plenty of trades at the ask.
		private bool HistoryQuotesFake()
		{
			if (histTrades >= 300) return histFakeQuoteTrades >= histTrades * 0.98;
			return histTrades >= 100 && histFakeQuoteTrades == histTrades;
		}

		private bool UseTickRule(Foot f)
		{
			if (Aggressor == PsfAggressor.TickRule) return true;
			if (Aggressor == PsfAggressor.BidAsk) return false;
			if (f.HistTrades > 0 && HistoryQuotesFake()) return true;
			return f.Trades >= 50 && f.FakeQuoteTrades >= f.Trades * 0.98;   // the same check on the candle itself
		}

		private static long BidOf(Row r, bool tick) { return tick ? r.BidT : r.BidQ; }
		private static long AskOf(Row r, bool tick) { return tick ? r.AskT : r.AskQ; }
		#endregion

		#region Closed-candle analysis
		protected override void OnBarUpdate()
		{
			// Thin candles: hide the chart's own (wide) candle; OnRender draws a thin one between the numbers.
			if (ThinCandles) { BarBrush = Brushes.Transparent; CandleOutlineBrush = Brushes.Transparent; }
			if (CurrentBar < 1 || !IsFirstTickOfBar) return;
			int closed = CurrentBar - 1;
			Foot f;
			Snap snap = new Snap();
			lock (sync)
			{
				if (!foots.TryGetValue(closed, out f)) return;
				Finalise(f, closed);
				snap.Delta = f.Delta; snap.BuyImb = f.BuyImb; snap.SellImb = f.SellImb; snap.Partial = f.Partial;
				snap.BuyKeys = f.BuyImbKeys.ToList(); snap.SellKeys = f.SellImbKeys.ToList();
				if (foots.Count > MaxStoredBars + 50)
				{
					int cut = CurrentBar - MaxStoredBars;
					foreach (int k in foots.Keys.Where(k => k < cut).ToList()) foots.Remove(k);
				}
			}
			if (ShowSequence)
			{
				EvaluateSequence(snap, closed);
				f.TrailLong = trailLong;
				f.TrailShort = trailShort;
				seqAfter = new SeqState
				{
					Bar = closed, LongState = longState, ShortState = shortState, LongStateBar = longStateBar, ShortStateBar = shortStateBar,
					LongExtreme = longExtreme, ShortExtreme = shortExtreme, LongLowest = longLowest, ShortHighest = shortHighest,
					LongRetest = longRetest, ShortRetest = shortRetest,
				};
			}
		}

		// Copy of a closed candle's results, so the signal logic never reads data the chart thread is using.
		private class Snap
		{
			public long Delta, BuyImb, SellImb;
			public bool Partial;
			public List<long> BuyKeys, SellKeys;
		}

		// Imbalances, POC and delta for a finished candle, using the classification currently in force.
		private void Finalise(Foot f, int barIndex)
		{
			bool tick = UseTickRule(f);
			f.AnalysedTick = tick;
			f.Delta = tick ? f.DeltaT : f.DeltaQ;
			f.BuyImbKeys.Clear(); f.SellImbKeys.Clear();
			f.PocKey = PocOf(f);
			foreach (long k in f.Rows.Keys)
			{
				if (IsBuyImbalance(f, k, tick)) f.BuyImbKeys.Add(k);
				if (IsSellImbalance(f, k, tick)) f.SellImbKeys.Add(k);
			}
			f.BuyImb = f.BuyImbKeys.Count;
			f.SellImb = f.SellImbKeys.Count;
			// Fewer trades counted than the candle's volume: the footprint started part-way through it.
			if (!f.Final) f.Partial = f.Volume < Bars.GetVolume(barIndex) * 0.98;
			f.Final = true;
		}

		private static long PocOf(Foot f)
		{
			long best = -1, key = long.MinValue;
			foreach (KeyValuePair<long, Row> kv in f.Rows)
			{
				long t = kv.Value.BidQ + kv.Value.AskQ;
				if (t > best) { best = t; key = kv.Key; }
			}
			return key;
		}

		// Buy imbalance at a row: ask volume there against bid volume one row lower (diagonal) or at the
		// same row (horizontal). Sell imbalance: bid volume against ask volume one row higher.
		// Rows outside the candle's range are not compared (no false imbalances at the high / low).
		private bool IsBuyImbalance(Foot f, long key, bool tick)
		{
			Row r;
			if (!f.Rows.TryGetValue(key, out r) || AskOf(r, tick) < ImbalanceMinVolume) return false;
			long otherKey = DiagonalImbalance ? key - 1 : key;
			if (otherKey < f.MinKey) return false;
			Row o;
			long other = f.Rows.TryGetValue(otherKey, out o) ? BidOf(o, tick) : 0;
			return AskOf(r, tick) >= ImbalanceRatio * Math.Max(1, other);
		}

		private bool IsSellImbalance(Foot f, long key, bool tick)
		{
			Row r;
			if (!f.Rows.TryGetValue(key, out r) || BidOf(r, tick) < ImbalanceMinVolume) return false;
			long otherKey = DiagonalImbalance ? key + 1 : key;
			if (otherKey > f.MaxKey) return false;
			Row o;
			long other = f.Rows.TryGetValue(otherKey, out o) ? AskOf(o, tick) : 0;
			return BidOf(r, tick) >= ImbalanceRatio * Math.Max(1, other);
		}

		// Chris Creamer's sequence, for longs (shorts mirrored):
		//  1. sellers aggressive at an extreme: a new low of the lookback with negative delta;
		//  2. first flip: positive delta with bold buy imbalances while the low holds -> WAIT (whiplash);
		//  3. sellers try again near that low (negative delta, or bold sell imbalances in the retest zone)
		//     and fail to break it;
		//  4. buyers flip again (positive delta, bold buy imbalances, up close) -> "2nd flip".
		//     Steps 3 and 4 can happen in one candle (bold selling in the zone, then the candle flips).
		// A break beyond the extreme ends the sequence (a fresh one starts if that candle was aggressive).
		// Candles below the participation threshold, or with a partial footprint, give no signal.
		private void EvaluateSequence(Snap f, int bar)
		{
			if (bar < SequenceLookback + 1) return;
			int ago = CurrentBar - bar;
			double hi = High[ago], lo = Low[ago], op = Open[ago], cl = Close[ago], prevCl = Close[ago + 1];
			double tol = BreakToleranceTicks * TickSize, zone = RetestZoneTicks * TickSize;
			double lookLow = lo, lookHigh = hi;
			for (int i = 1; i < SequenceLookback; i++) { lookLow = Math.Min(lookLow, Low[ago + i]); lookHigh = Math.Max(lookHigh, High[ago + i]); }
			bool newLow = lo <= lookLow;
			bool newHigh = hi >= lookHigh;
			bool buyFlip = f.Delta > 0 && f.BuyImb >= ShiftMinImbalances;
			bool sellFlip = f.Delta < 0 && f.SellImb >= ShiftMinImbalances;
			long barVol = Bars.GetVolume(bar);
			bool lowPart = LowParticipation(bar, barVol);
			bool usable = !f.Partial;
			SimpleFont font = new SimpleFont("Arial", 9);

			// ---- trail guides from earlier signals ----
			if (trailLong > 0)
			{
				if (lo <= trailLong) { Mark("PSF_LTX_" + bar, "LONG: trail hit", ago, lo - 3 * rowSize, Brushes.Gray, font); trailLong = 0; }
				else if (f.Delta > 0 && cl > prevCl) trailLong = Math.Max(trailLong, lo - TickSize);   // effort produced progress
			}
			if (trailShort > 0)
			{
				if (hi >= trailShort) { Mark("PSF_STX_" + bar, "SHORT: trail hit", ago, hi + 3 * rowSize, Brushes.Gray, font); trailShort = 0; }
				else if (f.Delta < 0 && cl < prevCl) trailShort = Math.Min(trailShort, hi + TickSize);
			}

			// ---- longs ----
			if (longState > 0 && bar - longStateBar > SequenceMaxBars) longState = 0;
			if (longState > 0 && lo < longExtreme - tol) longState = 0;                       // the low broke
			if (longState > 0) longLowest = Math.Min(longLowest, lo);
			if (usable && longState == 0 && newLow && f.Delta < 0)
			{
				longState = 1; longExtreme = lo; longLowest = lo; longStateBar = bar; longRetest = false;
				Mark("PSF_LA_" + bar, "LONG: sell aggr.", ago, lo - 3 * rowSize, BuyBrush, font);
			}
			else if (usable && longState == 1 && buyFlip)
			{
				longState = 2; longStateBar = bar; longRetest = false;
				Mark("PSF_L1_" + bar, "LONG: 1st flip, wait", ago, lo - 3 * rowSize, BuyBrush, font);
			}
			else if (usable && longState == 2)
			{
				bool inZone = lo <= longExtreme + zone;
				bool boldSellInZone = f.SellKeys.Any(k => RowLow(k) <= longExtreme + zone);
				bool sellersTry = inZone && (f.Delta < 0 || boldSellInZone);
				if ((longRetest || (inZone && boldSellInZone)) && buyFlip && cl > op)
				{
					double stop = longLowest - TickSize;
					if (lowPart)
						Mark("PSF_L2_" + bar, "LONG: 2nd flip (low volume)", ago, lo - 3 * rowSize, Brushes.Gray, font);
					else
					{
						Draw.ArrowUp(this, "PSF_L2a_" + bar, false, ago, lo - 2 * rowSize, BuyBrush);
						Mark("PSF_L2_" + bar, "LONG: 2nd flip  stop " + Instrument.MasterInstrument.FormatPrice(stop), ago, lo - 4 * rowSize, BuyBrush, font);
						if (ShowTrail) trailLong = stop;
						if (SequenceAlerts && State == State.Realtime)
							Alert("PSF_L2", Priority.Medium, Instrument.MasterInstrument.Name + ": second buyer flip after sellers failed (stop below " + Instrument.MasterInstrument.FormatPrice(stop) + ")",
								System.IO.Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert2.wav"), 60, Brushes.Black, BuyBrush);
					}
					longState = 0;
				}
				else if (sellersTry) longRetest = true;
			}

			// ---- shorts ----
			if (shortState > 0 && bar - shortStateBar > SequenceMaxBars) shortState = 0;
			if (shortState > 0 && hi > shortExtreme + tol) shortState = 0;                    // the high broke
			if (shortState > 0) shortHighest = Math.Max(shortHighest, hi);
			if (usable && shortState == 0 && newHigh && f.Delta > 0)
			{
				shortState = 1; shortExtreme = hi; shortHighest = hi; shortStateBar = bar; shortRetest = false;
				Mark("PSF_SA_" + bar, "SHORT: buy aggr.", ago, hi + 3 * rowSize, SellBrush, font);
			}
			else if (usable && shortState == 1 && sellFlip)
			{
				shortState = 2; shortStateBar = bar; shortRetest = false;
				Mark("PSF_S1_" + bar, "SHORT: 1st flip, wait", ago, hi + 3 * rowSize, SellBrush, font);
			}
			else if (usable && shortState == 2)
			{
				bool inZone = hi >= shortExtreme - zone;
				bool boldBuyInZone = f.BuyKeys.Any(k => RowLow(k) + rowSize - TickSize >= shortExtreme - zone);
				bool buyersTry = inZone && (f.Delta > 0 || boldBuyInZone);
				if ((shortRetest || (inZone && boldBuyInZone)) && sellFlip && cl < op)
				{
					double stop = shortHighest + TickSize;
					if (lowPart)
						Mark("PSF_S2_" + bar, "SHORT: 2nd flip (low volume)", ago, hi + 3 * rowSize, Brushes.Gray, font);
					else
					{
						Draw.ArrowDown(this, "PSF_S2a_" + bar, false, ago, hi + 2 * rowSize, SellBrush);
						Mark("PSF_S2_" + bar, "SHORT: 2nd flip  stop " + Instrument.MasterInstrument.FormatPrice(stop), ago, hi + 4 * rowSize, SellBrush, font);
						if (ShowTrail) trailShort = stop;
						if (SequenceAlerts && State == State.Realtime)
							Alert("PSF_S2", Priority.Medium, Instrument.MasterInstrument.Name + ": second seller flip after buyers failed (stop above " + Instrument.MasterInstrument.FormatPrice(stop) + ")",
								System.IO.Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert2.wav"), 60, Brushes.Black, SellBrush);
					}
					shortState = 0;
				}
				else if (buyersTry) shortRetest = true;
			}
		}

		private void Mark(string tag, string text, int ago, double y, System.Windows.Media.Brush brush, SimpleFont font)
		{
			Draw.Text(this, tag, false, text, ago, y, 0, brush, font, System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
		}

		// What EvaluateSequence would say about the candle still forming if it closed now: the label for a
		// second flip, or null. The same rules as the last step there (resets, partial footprint, retest,
		// flip, close direction), without changing any state. Called under the sync lock.
		private string FormingFlip(SeqState s, Foot f, int idx, out bool isLong)
		{
			isLong = false;
			if (s == null || idx != s.Bar + 1 || idx < SequenceLookback + 1) return null;
			long barVol = Bars.GetVolume(idx);
			if (f.Volume < barVol * 0.98) return null;                      // partial footprint: never a signal
			bool tick = UseTickRule(f);
			long delta = tick ? f.DeltaT : f.DeltaQ;
			List<long> buyKeys = new List<long>(), sellKeys = new List<long>();
			foreach (long k in f.Rows.Keys)
			{
				if (IsBuyImbalance(f, k, tick)) buyKeys.Add(k);
				if (IsSellImbalance(f, k, tick)) sellKeys.Add(k);
			}
			double hi = Bars.GetHigh(idx), lo = Bars.GetLow(idx), op = Bars.GetOpen(idx), cl = Bars.GetClose(idx);
			double tol = BreakToleranceTicks * TickSize, zone = RetestZoneTicks * TickSize;
			bool buyFlip = delta > 0 && buyKeys.Count >= ShiftMinImbalances;
			bool sellFlip = delta < 0 && sellKeys.Count >= ShiftMinImbalances;
			double stop = 0;
			if (s.LongState == 2 && idx - s.LongStateBar <= SequenceMaxBars && lo >= s.LongExtreme - tol)
			{
				bool inZone = lo <= s.LongExtreme + zone;
				bool boldSellInZone = sellKeys.Any(k => RowLow(k) <= s.LongExtreme + zone);
				if ((s.LongRetest || (inZone && boldSellInZone)) && buyFlip && cl > op) { isLong = true; stop = Math.Min(s.LongLowest, lo) - TickSize; }
			}
			if (stop == 0 && s.ShortState == 2 && idx - s.ShortStateBar <= SequenceMaxBars && hi <= s.ShortExtreme + tol)
			{
				bool inZone = hi >= s.ShortExtreme - zone;
				bool boldBuyInZone = buyKeys.Any(k => RowLow(k) + rowSize - TickSize >= s.ShortExtreme - zone);
				if ((s.ShortRetest || (inZone && boldBuyInZone)) && sellFlip && cl < op) stop = Math.Max(s.ShortHighest, hi) + TickSize;
			}
			if (stop == 0) return null;
			string text = (isLong ? "LONG" : "SHORT") + ": 2nd flip forming?  stop " + Instrument.MasterInstrument.FormatPrice(stop);
			if (LowParticipation(idx, barVol))
			{
				int threshold = InNyHours(Bars.GetTime(idx)) ? ParticipationThreshold : ParticipationThresholdOther;
				text += "  (volume " + barVol.ToString("N0", CultureInfo.InvariantCulture) + " of " + threshold.ToString("N0", CultureInfo.InvariantCulture) + " so far)";
			}
			return text;
		}
		#endregion

		#region Rendering
		public override void OnRenderTargetChanged()
		{
			CreateBrushes();
		}

		// With "Match chart colours" on, numbers use the chart's own text colour and light buy / sell colours are
		// darkened on a light background, so everything stays readable on a white or a black chart.
		private void CreateBrushes()
		{
			DisposeBrushes();
			if (RenderTarget == null) return;
			System.Windows.Media.Brush text = TextBrush, buy = BuyBrush, sell = SellBrush;
			bool light = false;
			madeForBackground = ChartBackgroundColor();
			if (MatchChartColours && ChartControl != null)
			{
				light = Luma(madeForBackground) > 0.5;
				if (ChartControl.Properties.ChartText != null) text = ChartControl.Properties.ChartText;
				// Chart text too close to the background (e.g. background made black, text left black): use one that reads.
				System.Windows.Media.SolidColorBrush st = text as System.Windows.Media.SolidColorBrush;
				if (st != null && Math.Abs(Luma(st.Color) - Luma(madeForBackground)) < 0.3) text = light ? Brushes.Black : Brushes.Gainsboro;
				if (light) { buy = Darken(BuyBrush); sell = Darken(SellBrush); }
			}
			madeForText = ChartTextColor();
			dxText = text.ToDxBrush(RenderTarget);
			dxBuy = buy.ToDxBrush(RenderTarget);
			dxSell = sell.ToDxBrush(RenderTarget);
			dxPoc = PocBrush.ToDxBrush(RenderTarget);
			dxProfile = ProfileBrush.ToDxBrush(RenderTarget);
			dxDim = Brushes.Gray.ToDxBrush(RenderTarget);
			dxBack = (light ? Brushes.Gainsboro : Brushes.Black).ToDxBrush(RenderTarget);
		}

		private System.Windows.Media.Color ChartBackgroundColor()
		{
			if (ChartControl == null) return System.Windows.Media.Colors.Black;
			System.Windows.Media.SolidColorBrush b = ChartControl.Properties.ChartBackground as System.Windows.Media.SolidColorBrush;
			return b != null ? b.Color : System.Windows.Media.Colors.Black;
		}

		private System.Windows.Media.Color ChartTextColor()
		{
			if (ChartControl == null) return System.Windows.Media.Colors.Transparent;
			System.Windows.Media.SolidColorBrush b = ChartControl.Properties.ChartText as System.Windows.Media.SolidColorBrush;
			return b != null ? b.Color : System.Windows.Media.Colors.Transparent;
		}

		private static double Luma(System.Windows.Media.Color c)
		{
			return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
		}

		// A darker copy of a light colour (e.g. LimeGreen) for use on a white background.
		private static System.Windows.Media.Brush Darken(System.Windows.Media.Brush brush)
		{
			System.Windows.Media.SolidColorBrush s = brush as System.Windows.Media.SolidColorBrush;
			if (s == null || Luma(s.Color) < 0.45) return brush;
			System.Windows.Media.Color c = s.Color;
			System.Windows.Media.SolidColorBrush d = new System.Windows.Media.SolidColorBrush(
				System.Windows.Media.Color.FromArgb(c.A, (byte)(c.R * 0.62), (byte)(c.G * 0.62), (byte)(c.B * 0.62)));
			d.Freeze();
			return d;
		}

		private void DisposeBrushes()
		{
			SharpDX.Direct2D1.Brush[] all = new SharpDX.Direct2D1.Brush[] { dxText, dxBuy, dxSell, dxPoc, dxProfile, dxDim, dxBack };
			foreach (SharpDX.Direct2D1.Brush b in all) if (b != null && !b.IsDisposed) b.Dispose();
			dxText = null; dxBuy = null; dxSell = null; dxPoc = null; dxProfile = null; dxDim = null; dxBack = null;
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartBars == null || fmtNormal == null || rowSize <= 0) return;
			if (dxText == null || (MatchChartColours && (ChartBackgroundColor() != madeForBackground || ChartTextColor() != madeForText))) CreateBrushes();
			if (dxText == null) return;

			float barDist = (float)chartControl.Properties.BarDistance;
			float colW = barDist * 0.45f;                  // bid column left of the candle, ask column right
			float gap = Math.Max(2f, barDist * 0.04f);
			SharpDX.Direct2D1.AntialiasMode oldAa = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.Aliased;

			float rowPx = Math.Abs(chartScale.GetYByValue(chartScale.MaxValue - rowSize) - chartScale.GetYByValue(chartScale.MaxValue));
			bool numbers = rowPx >= MinRowPixels && colW >= MinColumnPixels;
			float lineH = NumberFontSize + 6;
			float statsLineH = NumberFontSize + 10;
			float statsH = ShowStats ? statsLineH * 2 : 0;
			float statsTop = ChartPanel.Y + ChartPanel.H - statsH - (ShowStats ? 18 : 0);   // clear of NinjaTrader's copyright line
			bool anyTickRule = false, anyQuotes = false, anyPartial = false;

			lock (sync)
			{
				int from = Math.Max(0, ChartBars.FromIndex - (ShowStackedZones ? StackExtendBars : 0));
				for (int idx = from; idx <= ChartBars.ToIndex; idx++)
				{
					Foot f;
					if (!foots.TryGetValue(idx, out f) || f.Rows.Count == 0)
					{
						if (ThinCandles && idx >= ChartBars.FromIndex) DrawThinCandle(idx, chartScale, chartControl.GetXByBarIndex(ChartBars, idx), gap, statsTop);
						continue;
					}
					if (f.Final && UseTickRule(f) != f.AnalysedTick) Finalise(f, idx);   // classification decided after it closed
					bool tick = f.Final ? f.AnalysedTick : UseTickRule(f);
					if (tick) anyTickRule = true; else anyQuotes = true;
					float x = chartControl.GetXByBarIndex(ChartBars, idx);

					if (ShowStackedZones && f.Final) DrawStacks(f, chartScale, x, barDist, colW, gap, statsTop);
					if (idx < ChartBars.FromIndex) continue;

					long barVol = Bars.GetVolume(idx);
					bool partial = f.Final ? f.Partial : f.Volume < barVol * 0.98;
					if (partial) anyPartial = true;
					bool lowPart = f.Final && LowParticipation(idx, barVol);
					long poc = f.Final ? f.PocKey : PocOf(f);
					long maxRow = 1;
					foreach (Row r in f.Rows.Values) maxRow = Math.Max(maxRow, r.BidQ + r.AskQ);
					float opacity = lowPart && DimLowParticipation ? 0.6f : 1f;

					foreach (KeyValuePair<long, Row> kv in f.Rows)
					{
						float yTop = chartScale.GetYByValue(RowLow(kv.Key) + rowSize - TickSize / 2.0);
						float yBot = chartScale.GetYByValue(RowLow(kv.Key) - TickSize / 2.0);
						if (yBot < ChartPanel.Y || yTop > statsTop) continue;
						float h = Math.Max(1f, yBot - yTop);
						long bid = BidOf(kv.Value, tick), ask = AskOf(kv.Value, tick), total = bid + ask;

						if (ShowProfileShading)
						{
							dxProfile.Opacity = 0.10f + 0.40f * total / maxRow;
							float w = (colW * 2 + gap * 2) * total / maxRow;
							RenderTarget.FillRectangle(new SharpDX.RectangleF(x - w / 2, yTop, w, Math.Max(1f, h - 1f)), dxProfile);
							dxProfile.Opacity = 1f;
						}
						if (ShowPoc && kv.Key == poc)
							RenderTarget.DrawRectangle(new SharpDX.RectangleF(x - colW - gap, yTop, colW * 2 + gap * 2, h), dxPoc, 1.5f);

						if (!numbers) continue;
						bool buyImb = f.Final ? f.BuyImbKeys.Contains(kv.Key) : IsBuyImbalance(f, kv.Key, tick);
						bool sellImb = f.Final ? f.SellImbKeys.Contains(kv.Key) : IsSellImbalance(f, kv.Key, tick);
						if (DisplayMode == PsfDisplayMode.BidByAsk)
						{
							string bs = bid.ToString(CultureInfo.InvariantCulture), asks = ask.ToString(CultureInfo.InvariantCulture);
							SharpDX.RectangleF bidRect = new SharpDX.RectangleF(x - gap - colW, yTop, colW, h), askRect = new SharpDX.RectangleF(x + gap, yTop, colW, h);
							if (sellImb) DrawImbalance(bs, bidRect, dxSell, SharpDX.DirectWrite.TextAlignment.Trailing, opacity);
							else DrawCell(bs, bidRect, false, dxText, SharpDX.DirectWrite.TextAlignment.Trailing, opacity);
							if (buyImb) DrawImbalance(asks, askRect, dxBuy, SharpDX.DirectWrite.TextAlignment.Leading, opacity);
							else DrawCell(asks, askRect, false, dxText, SharpDX.DirectWrite.TextAlignment.Leading, opacity);
						}
						else
						{
							long d = ask - bid;
							string s = (d > 0 ? "+" : "") + d.ToString(CultureInfo.InvariantCulture);
							SharpDX.RectangleF cell = new SharpDX.RectangleF(x - colW - gap, yTop, colW * 2 + gap * 2, h);
							SharpDX.Direct2D1.Brush db = d > 0 ? dxBuy : d < 0 ? dxSell : dxText;
							if (buyImb || sellImb) DrawImbalance(s, cell, db, SharpDX.DirectWrite.TextAlignment.Center, opacity);
							else DrawCell(s, cell, false, db, SharpDX.DirectWrite.TextAlignment.Center, opacity);
						}
					}

					if (ThinCandles) DrawThinCandle(idx, chartScale, x, gap, statsTop);

					// POC outside the candle body (in a wick): a sign of absorption at that end.
					if (ShowPocInWick && f.Final && poc != long.MinValue)
					{
						double pocPrice = RowCenter(poc);
						double bodyTop = Math.Max(Bars.GetOpen(idx), Bars.GetClose(idx));
						double bodyBot = Math.Min(Bars.GetOpen(idx), Bars.GetClose(idx));
						if (pocPrice > bodyTop + TickSize / 2 || pocPrice < bodyBot - TickSize / 2)
						{
							float y = chartScale.GetYByValue(pocPrice);
							RenderTarget.FillRectangle(new SharpDX.RectangleF(x - colW - gap - 10, y - 4, 8, 8), dxPoc);
						}
					}

					// Trail guide in force after this candle.
					if (ShowTrail && f.Final)
					{
						if (f.TrailLong > 0) { float y = chartScale.GetYByValue(f.TrailLong); RenderTarget.DrawLine(new SharpDX.Vector2(x, y), new SharpDX.Vector2(x + barDist, y), dxBuy, 2f); }
						if (f.TrailShort > 0) { float y = chartScale.GetYByValue(f.TrailShort); RenderTarget.DrawLine(new SharpDX.Vector2(x, y), new SharpDX.Vector2(x + barDist, y), dxSell, 2f); }
					}

					if (ShowStats)
					{
						long delta = f.Final ? f.Delta : (tick ? f.DeltaT : f.DeltaQ);
						float cellW = Math.Max(4f, barDist - 2f);
						dxBack.Opacity = 0.8f;
						RenderTarget.FillRectangle(new SharpDX.RectangleF(x - cellW / 2, statsTop, cellW, statsH), dxBack);
						dxBack.Opacity = 1f;
						SharpDX.Direct2D1.Brush deltaBrush = delta > 0 ? dxBuy : delta < 0 ? dxSell : dxText;
						if (delta != 0)
						{
							deltaBrush.Opacity = 0.16f;     // tint the delta cell green / red
							RenderTarget.FillRectangle(new SharpDX.RectangleF(x - cellW / 2, statsTop, cellW, statsLineH), deltaBrush);
							deltaBrush.Opacity = 1f;
						}
						string ds = (delta > 0 ? "+" : "") + delta.ToString("N0", CultureInfo.InvariantCulture) + (partial ? "*" : "");
						DrawStat(ds, new SharpDX.RectangleF(x - cellW / 2, statsTop, cellW, statsLineH), deltaBrush, partial ? 0.6f : 1f);
						DrawStat(barVol.ToString("N0", CultureInfo.InvariantCulture), new SharpDX.RectangleF(x - cellW / 2, statsTop + statsLineH, cellW, statsLineH), lowPart ? dxDim : dxText, 1f);
					}
				}
			}

			// A second flip forming on the live candle: a boxed label where its arrow would go. It can still
			// change before the close; only the arrow at the close is the signal.
			if (ShowSequence && ShowForming && State == State.Realtime && Bars.Count > 0)
			{
				int fIdx = Bars.Count - 1;
				string forming = null; bool formingLong = false;
				lock (sync)
				{
					Foot ff;
					if (fIdx >= ChartBars.FromIndex && fIdx <= ChartBars.ToIndex && foots.TryGetValue(fIdx, out ff) && !ff.Final && ff.Rows.Count > 0)
						forming = FormingFlip(seqAfter, ff, fIdx, out formingLong);
				}
				if (forming != null) DrawForming(chartControl, chartScale, fIdx, forming, formingLong, statsTop);
			}

			// Status line: how trades are being classified, and anything that limits the footprint.
			List<string> notes = new List<string>();
			if (anyTickRule && !anyQuotes) notes.Add(Aggressor == PsfAggressor.TickRule ? "Aggressor: tick rule (chosen in settings)" : "Aggressor: tick rule - the historical data has no real bid/ask");
			else if (anyTickRule) notes.Add("Aggressor: tick rule on older candles (history has no real bid/ask), bid/ask on live candles");
			if (!Bars.IsTickReplay) notes.Add("Tick Replay is off: only candles since loading have a footprint (Data Series > Tick Replay)");
			if (ShowStats && anyPartial) notes.Add("* = footprint started part-way through that candle (its delta is incomplete)");
			if (!numbers && ChartBars.ToIndex >= ChartBars.FromIndex) notes.Add("Zoom in or raise Bar distance to see the numbers");
			float ny = statsTop - 4 - lineH * notes.Count;
			foreach (string n in notes)
			{
				DrawCell(n, new SharpDX.RectangleF(ChartPanel.X + 6, ny, ChartPanel.W - 12, lineH), false, dxDim, SharpDX.DirectWrite.TextAlignment.Leading, 1f);
				ny += lineH;
			}
			RenderTarget.AntialiasMode = oldAa;
		}

		// A thin candle (wick and narrow body) in the gap between the bid and ask columns, so it never covers the numbers.
		private void DrawThinCandle(int idx, ChartScale chartScale, float x, float gap, float statsTop)
		{
			double o = Bars.GetOpen(idx), hi = Bars.GetHigh(idx), lo = Bars.GetLow(idx), c = Bars.GetClose(idx);
			float yHigh = chartScale.GetYByValue(hi);
			if (yHigh >= statsTop) return;
			float yLow = Math.Min(statsTop, (float)chartScale.GetYByValue(lo));
			SharpDX.Direct2D1.Brush b = c > o ? dxBuy : c < o ? dxSell : dxText;
			RenderTarget.DrawLine(new SharpDX.Vector2(x, yHigh), new SharpDX.Vector2(x, yLow), b, 1f);
			float yTop = chartScale.GetYByValue(Math.Max(o, c));
			float yBot = Math.Min(statsTop, (float)chartScale.GetYByValue(Math.Min(o, c)));
			float w = Math.Max(3f, gap * 2f - 2f);
			RenderTarget.FillRectangle(new SharpDX.RectangleF(x - w / 2f, yTop, w, Math.Max(1f, yBot - yTop)), b);
		}

		// Three or more imbalances in a row on one side: shaded and extended to the right.
		private void DrawStacks(Foot f, ChartScale chartScale, float x, float barDist, float colW, float gap, float statsTop)
		{
			for (int side = 0; side < 2; side++)
			{
				List<long> keys = (side == 0 ? f.BuyImbKeys : f.SellImbKeys).OrderBy(k => k).ToList();
				SharpDX.Direct2D1.Brush b = side == 0 ? dxBuy : dxSell;
				int run = 1;
				for (int i = 1; i <= keys.Count; i++)
				{
					if (i < keys.Count && keys[i] == keys[i - 1] + 1) { run++; continue; }
					if (run >= StackedCount)
					{
						long lo = keys[i - run], hi = keys[i - 1];
						float yTop = chartScale.GetYByValue(RowLow(hi) + rowSize - TickSize / 2.0);
						float yBot = Math.Min(statsTop, chartScale.GetYByValue(RowLow(lo) - TickSize / 2.0));
						if (yBot > yTop)
						{
							float left = x - colW - gap, right = Math.Min(ChartPanel.X + ChartPanel.W, x + barDist * StackExtendBars);
							b.Opacity = 0.15f;
							RenderTarget.FillRectangle(new SharpDX.RectangleF(left, yTop, right - left, yBot - yTop), b);
							b.Opacity = 1f;
						}
					}
					run = 1;
				}
			}
		}

		private void DrawForming(ChartControl cc, ChartScale cs, int idx, string text, bool isLong, float statsTop)
		{
			SharpDX.Direct2D1.Brush b = isLong ? dxBuy : dxSell;
			float h = NumberFontSize + 10, w = text.Length * (NumberFontSize + 2) * 0.56f + 12;   // Consolas: 0.55 em per character
			float x = cc.GetXByBarIndex(ChartBars, idx);
			float y = cs.GetYByValue(isLong ? Bars.GetLow(idx) - 3 * rowSize : Bars.GetHigh(idx) + 3 * rowSize) - h / 2;
			y = Math.Max(ChartPanel.Y + 2, Math.Min(y, statsTop - h - 2));
			SharpDX.RectangleF r = new SharpDX.RectangleF(x - w / 2, y, w, h);
			dxBack.Opacity = 0.85f;
			RenderTarget.FillRectangle(r, dxBack);
			dxBack.Opacity = 1f;
			RenderTarget.DrawRectangle(r, b, 1f);
			DrawStat(text, r, b, 1f);
		}

		private void DrawStat(string text, SharpDX.RectangleF rect, SharpDX.Direct2D1.Brush brush, float opacity)
		{
			SharpDX.DirectWrite.TextFormat fmt = fmtStats ?? fmtBold;
			fmt.TextAlignment = SharpDX.DirectWrite.TextAlignment.Center;
			brush.Opacity = opacity;
			RenderTarget.DrawText(text, fmt, rect, brush);
			brush.Opacity = 1f;
		}

		// An imbalance number: a tinted box behind it, and a larger bold font when the row and column have room for it
		// (otherwise the normal-size bold font, so it never runs into the next row).
		private void DrawImbalance(string text, SharpDX.RectangleF rect, SharpDX.Direct2D1.Brush brush, SharpDX.DirectWrite.TextAlignment align, float opacity)
		{
			if (ShadeImbalances)
			{
				brush.Opacity = 0.25f * opacity;
				RenderTarget.FillRectangle(new SharpDX.RectangleF(rect.X, rect.Y + 0.5f, rect.Width, Math.Max(1f, rect.Height - 1f)), brush);
				brush.Opacity = 1f;
			}
			float size = NumberFontSize + ImbalanceFontBoost;
			bool fits = fmtImb != null && rect.Height >= size + 1 && rect.Width >= text.Length * size * 0.6f;
			SharpDX.DirectWrite.TextFormat fmt = fits ? fmtImb : fmtBold;
			fmt.TextAlignment = align;
			brush.Opacity = opacity;
			RenderTarget.DrawText(text, fmt, rect, brush);
			brush.Opacity = 1f;
		}

		private void DrawCell(string text, SharpDX.RectangleF rect, bool bold, SharpDX.Direct2D1.Brush brush, SharpDX.DirectWrite.TextAlignment align, float opacity)
		{
			SharpDX.DirectWrite.TextFormat fmt = bold ? fmtBold : fmtNormal;
			fmt.TextAlignment = align;
			brush.Opacity = opacity;
			RenderTarget.DrawText(text, fmt, rect, brush);
			brush.Opacity = 1f;
		}
		#endregion

		#region Properties
		[Display(Name = "Display", Description = "Bid x Ask (aggressive sellers left, aggressive buyers right) or a ladder of delta (ask minus bid) at each price.", Order = 1, GroupName = "1. Footprint")]
		public PsfDisplayMode DisplayMode { get; set; }

		[Range(0, 100)]
		[Display(Name = "Ticks per row (0 = auto)", Description = "Auto: 4 ticks (1 point) for NQ / MNQ, 2 for RTY / M2K, otherwise 1. Imbalances are compared on these rows.", Order = 2, GroupName = "1. Footprint")]
		public int TicksPerRow { get; set; }

		[Display(Name = "Aggressor", Description = "Auto: bid/ask at each trade, or the tick rule where the data has no real bid/ask. BidAsk / TickRule force one method.", Order = 3, GroupName = "1. Footprint")]
		public PsfAggressor Aggressor { get; set; }

		[Display(Name = "Volume profile shading", Order = 4, GroupName = "1. Footprint")]
		public bool ShowProfileShading { get; set; }

		[Display(Name = "Point of control (POC)", Order = 5, GroupName = "1. Footprint")]
		public bool ShowPoc { get; set; }

		[Display(Name = "Mark POC in a wick", Description = "A gold square beside candles whose POC is outside the body.", Order = 6, GroupName = "1. Footprint")]
		public bool ShowPocInWick { get; set; }

		[Display(Name = "Delta and volume under candles", Order = 7, GroupName = "1. Footprint")]
		public bool ShowStats { get; set; }

		[Range(0, int.MaxValue)]
		[Display(Name = "Participation threshold, New York hours (contracts per candle, 0 = off)", Description = "For candles ending between 9:30 and 16:00 New York time. Candles with less volume give no entry signal (and are greyed out if that setting is on). Chris Creamer: about 20,000 per 5-minute MNQ candle.", Order = 8, GroupName = "1. Footprint")]
		public int ParticipationThreshold { get; set; }

		[Range(0, int.MaxValue)]
		[Display(Name = "Participation threshold, outside New York hours (0 = off)", Description = "For candles outside 9:30-16:00 New York time (Asia, London, after the cash close). 0 = no threshold, so those candles can give signals.", Order = 9, GroupName = "1. Footprint")]
		public int ParticipationThresholdOther { get; set; }

		[Display(Name = "Grey out low-participation candles", Description = "Fade the numbers of candles under the participation threshold.", Order = 10, GroupName = "1. Footprint")]
		public bool DimLowParticipation { get; set; }

		[Range(1.01, 100)]
		[Display(Name = "Imbalance ratio (4 = 400%)", Order = 1, GroupName = "2. Imbalances (bold numbers)")]
		public double ImbalanceRatio { get; set; }

		[Range(0, int.MaxValue)]
		[Display(Name = "Minimum volume for an imbalance", Order = 2, GroupName = "2. Imbalances (bold numbers)")]
		public int ImbalanceMinVolume { get; set; }

		[Display(Name = "Diagonal comparison", Description = "On: ask at a price against bid one row lower (the usual footprint method). Off: ask against bid at the same price.", Order = 3, GroupName = "2. Imbalances (bold numbers)")]
		public bool DiagonalImbalance { get; set; }

		[Display(Name = "Stacked imbalance zones", Order = 4, GroupName = "2. Imbalances (bold numbers)")]
		public bool ShowStackedZones { get; set; }

		[Range(2, 20)]
		[Display(Name = "Rows in a stack", Order = 5, GroupName = "2. Imbalances (bold numbers)")]
		public int StackedCount { get; set; }

		[Range(1, 200)]
		[Display(Name = "Extend stacks (candles)", Order = 6, GroupName = "2. Imbalances (bold numbers)")]
		public int StackExtendBars { get; set; }

		[Display(Name = "Entry sequence markers", Description = "LONG: sell aggr. -> LONG: 1st flip, wait -> LONG: 2nd flip (arrow). SHORT: the mirror image. Long-setup labels are green below the candle, short-setup labels red above it.", Order = 1, GroupName = "3. Creamer entry sequence")]
		public bool ShowSequence { get; set; }

		[Range(2, 100)]
		[Display(Name = "Extreme lookback (candles)", Order = 2, GroupName = "3. Creamer entry sequence")]
		public int SequenceLookback { get; set; }

		[Range(2, 200)]
		[Display(Name = "Reset after (candles)", Order = 3, GroupName = "3. Creamer entry sequence")]
		public int SequenceMaxBars { get; set; }

		[Range(1, 50)]
		[Display(Name = "Bold imbalances needed for a flip", Order = 4, GroupName = "3. Creamer entry sequence")]
		public int ShiftMinImbalances { get; set; }

		[Range(0, 10000)]
		[Display(Name = "Retest zone (ticks from the extreme)", Order = 5, GroupName = "3. Creamer entry sequence")]
		public int RetestZoneTicks { get; set; }

		[Range(0, 10000)]
		[Display(Name = "Break tolerance (ticks)", Order = 6, GroupName = "3. Creamer entry sequence")]
		public int BreakToleranceTicks { get; set; }

		[Display(Name = "Trail guide after a signal", Description = "Moves only when the candle's delta is with the trade and it closes further in that direction.", Order = 7, GroupName = "3. Creamer entry sequence")]
		public bool ShowTrail { get; set; }

		[Display(Name = "Alert on second flip", Order = 8, GroupName = "3. Creamer entry sequence")]
		public bool SequenceAlerts { get; set; }

		[Display(Name = "Show a 2nd flip forming on the live candle", Description = "While the candle still forming meets every second-flip condition so far, a boxed 'LONG / SHORT: 2nd flip forming?' with the stop shows where its arrow would go, so you can get ready. It can still change before the close: only the arrow at the close is the signal. Live data only.", Order = 9, GroupName = "3. Creamer entry sequence")]
		public bool ShowForming { get; set; }

		[Range(4, 60)]
		[Display(Name = "Minimum row height for numbers (px)", Order = 1, GroupName = "4. Display")]
		public int MinRowPixels { get; set; }

		[Range(10, 300)]
		[Display(Name = "Minimum column width for numbers (px)", Order = 2, GroupName = "4. Display")]
		public int MinColumnPixels { get; set; }

		[Range(6, 30)]
		[Display(Name = "Font size", Order = 3, GroupName = "4. Display")]
		public int NumberFontSize { get; set; }

		[Range(0, 8)]
		[Display(Name = "Imbalance numbers: extra size", Description = "Points added to the font size for imbalance numbers, so they stand out. Used only where the row is tall enough; otherwise they stay bold at the normal size.", Order = 6, GroupName = "4. Display")]
		public int ImbalanceFontBoost { get; set; }

		[Display(Name = "Imbalance numbers: tinted box", Description = "A light green / red box behind each imbalance number.", Order = 7, GroupName = "4. Display")]
		public bool ShadeImbalances { get; set; }

		[Range(100, 100000)]
		[Display(Name = "Candles kept in memory", Order = 4, GroupName = "4. Display")]
		public int MaxStoredBars { get; set; }

		[Display(Name = "Thin candles", Description = "Hide the chart's own candle and draw a thin one between the bid and ask numbers, so it never covers them. Off: the chart's normal candles.", Order = 5, GroupName = "4. Display")]
		public bool ThinCandles { get; set; }

		[Display(Name = "Match chart colours", Description = "On: numbers use the chart's text colour, and light buy / sell colours are darkened on a light background, so they read on a white or a black chart. Off: the colours below exactly.", Order = 0, GroupName = "5. Colours")]
		public bool MatchChartColours { get; set; }

		[XmlIgnore]
		[Display(Name = "Numbers", Order = 1, GroupName = "5. Colours")]
		public System.Windows.Media.Brush TextBrush { get; set; }
		[Browsable(false)]
		public string TextBrushSerialize { get { return Serialize.BrushToString(TextBrush); } set { TextBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Buyers / buy imbalance", Order = 2, GroupName = "5. Colours")]
		public System.Windows.Media.Brush BuyBrush { get; set; }
		[Browsable(false)]
		public string BuyBrushSerialize { get { return Serialize.BrushToString(BuyBrush); } set { BuyBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Sellers / sell imbalance", Order = 3, GroupName = "5. Colours")]
		public System.Windows.Media.Brush SellBrush { get; set; }
		[Browsable(false)]
		public string SellBrushSerialize { get { return Serialize.BrushToString(SellBrush); } set { SellBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "POC", Order = 4, GroupName = "5. Colours")]
		public System.Windows.Media.Brush PocBrush { get; set; }
		[Browsable(false)]
		public string PocBrushSerialize { get { return Serialize.BrushToString(PocBrush); } set { PocBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Profile shading", Order = 5, GroupName = "5. Colours")]
		public System.Windows.Media.Brush ProfileBrush { get; set; }
		[Browsable(false)]
		public string ProfileBrushSerialize { get { return Serialize.BrushToString(ProfileBrush); } set { ProfileBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

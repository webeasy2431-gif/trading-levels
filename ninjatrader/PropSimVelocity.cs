// PropSim Velocity for NinjaTrader 8
// How fast the market moves inside each candle, worked out from the individual trades:
//   * Velocity (bars in the panel): the biggest price move in any 5-second stretch inside the candle,
//     compared with normal (the median of the last 20 candles). 1 = normal speed, 3 = three times
//     faster than normal. A fast bar is coloured by who pushed during that stretch: green = aggressive
//     buyers, red = aggressive sellers, gold = about even. Grey = normal speed, dark grey = quiet.
//   * Pace (line in the panel): contracts traded in the busiest 5 seconds, compared with normal the
//     same way.
//   * Fast candles are coloured on the price chart (buyers green, sellers red), a bit-fast ones
//     (medium, 1.4x) in a muted green / red, and quiet ones dimmed. Normal candles turn grey so the
//     coloured ones stand out (setting; off = the chart's own colours).
//   * Chop: grey shading where the last 15 candles went back and forth and ended up close to where
//     they started (net move under 30% of the distance travelled close to close).
//   * A readout in the panel, and an optional alert when a candle turns fast.
// This is our own measure of "velocity", built from what the word means. It is not a copy of anyone
// else's indicator. Drawing only: it never places, changes or cancels orders.
//
// Setup (see README.md in this folder): tick Tick Replay in the chart's Data Series window so past
// candles get a reading. Without it, only candles since the chart loaded have one.
//
// How a trade is classified: a trade at or above the ask is an aggressive buyer, at or below the bid
// an aggressive seller. Between them, the tick rule (up-tick = buyer). If the historical data has no
// real bid/ask (NinjaTrader then fills in Bid = trade price, Ask = Bid + 1 tick), the indicator
// detects it, uses the tick rule for those candles and says so in the readout.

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
	public enum PsvAggressor { Auto, BidAsk, TickRule }

	public class PropSimVelocity : Indicator
	{
		#region Data
		private struct TradeRec
		{
			public DateTime Time;
			public double Price;
			public long Volume;
			public int Quote;   // +1 buyer / -1 seller by the bid/ask at the trade
			public int Tick;    // +1 buyer / -1 seller by the tick rule
		}

		private class Cand
		{
			public double Burst = -1;                                  // biggest move (points) in any window inside the candle
			public int BurstDir;                                       // +1 up, -1 down, 0 flat
			public long BurstBuyQ, BurstSellQ, BurstBuyT, BurstSellT;  // aggressive volume in that window
			public double Pace;                                        // most contracts per second in any window
			public long Trades, HistTrades, FakeQuoteTrades;           // FakeQuoteTrades: Bid == price and Ask == price + 1 tick
		}

		// Rolling window of the trades in the last BurstSeconds, inside the current candle only.
		private readonly List<TradeRec> win = new List<TradeRec>();
		private int winStart;
		private readonly List<int> maxQ = new List<int>(), minQ = new List<int>();   // indexes into win: falling highs, rising lows
		private int maxStart, minStart;
		private long winVol, winBuyQ, winSellQ, winBuyT, winSellT;
		private int winCandle = int.MinValue;

		private readonly Dictionary<int, Cand> cands = new Dictionary<int, Cand>();
		private readonly List<double> pastBursts = new List<double>(), pastPaces = new List<double>();
		private double normBurst, normPace;   // normal for the forming candle, from closed candles only
		private bool haveNormal;

		private double lastTradePrice;
		private int lastDir = 1;                     // tick rule memory: +1 buy, -1 sell
		private long histTrades, histFakeQuoteTrades; // whole-chart check of the historical bid/ask
		private int alertedBar = -1;
		private string lastReadout, chopText;
		private Brush chopFill, midBuy, midSell, midMixed;
		private SimpleFont readoutFont;
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Velocity: the fastest move inside each candle against normal, who pushed it (buyers or sellers), fast and quiet candles, and chop zones. Drawing only.";
				Name = "PropSim Velocity";
				Calculate = Calculate.OnEachTick;
				IsOverlay = false;
				DrawOnPricePanel = false;
				DisplayInDataBox = true;
				PaintPriceMarkers = true;
				IsAutoScale = true;
				IsSuspendedWhileInactive = false;   // it must see every trade, even while the chart is hidden
				BarsRequiredToPlot = 0;

				BurstSeconds = 5;
				NormalCandles = 20;
				MediumLevel = 1.4;
				FastLevel = 2.0;
				QuietLevel = 0.7;
				Aggressor = PsvAggressor.Auto;
				OneSidedPercent = 60;

				ColourFastCandles = true;
				DimQuietCandles = true;
				GreyNormalCandles = true;
				MediumStrength = 55;

				ShowChop = true;
				ChopCandles = 15;
				ChopPercent = 30;
				ChopOnPriceChart = false;
				ChopOpacity = 25;

				ShowReadout = true;
				AlertOnFast = true;
				AlertLevel = 3.0;
				AlertSound = "Alert2.wav";

				BuyBrush = Brushes.LimeGreen;
				SellBrush = Brushes.OrangeRed;
				MixedBrush = Brushes.Gold;
				NormalBrush = Brushes.Gray;
				QuietBrush = Brushes.DimGray;
				ChopBrush = Brushes.SlateGray;

				AddPlot(new Stroke(Brushes.Gray, 3), PlotStyle.Bar, "Velocity");
				AddPlot(new Stroke(Brushes.DeepSkyBlue, 2), PlotStyle.Line, "Pace");
				AddLine(new Stroke(Brushes.Orange, DashStyleHelper.Dash, 1), 2.0, "Fast");
				AddLine(new Stroke(Brushes.DimGray, DashStyleHelper.Dot, 1), 1.0, "Normal");
				AddLine(new Stroke(Brushes.DimGray, DashStyleHelper.Dot, 1), 0.7, "Quiet");
			}
			else if (State == State.Configure)
			{
				Calculate = Calculate.OnEachTick;   // the per-candle bookkeeping relies on tick-by-tick updates
			}
			else if (State == State.DataLoaded)
			{
				Lines[0].Value = FastLevel;
				Lines[2].Value = QuietLevel;
				chopFill = MakeFill(ChopBrush, ChopOpacity);
				midBuy = Muted(BuyBrush, MediumStrength);
				midSell = Muted(SellBrush, MediumStrength);
				midMixed = Muted(MixedBrush, MediumStrength);
				readoutFont = new SimpleFont("Arial", 11);
			}
		}

		private static Brush MakeFill(Brush brush, int opacityPercent)
		{
			if (brush == null) return null;
			Brush b = brush.Clone();
			b.Opacity = Math.Max(0, Math.Min(100, opacityPercent)) / 100.0;
			b.Freeze();
			return b;
		}

		// A muted version of a colour for medium candles: the colour mixed with mid grey, so it reads on
		// dark and white charts alike. strengthPercent 100 = the full colour.
		private static Brush Muted(Brush brush, int strengthPercent)
		{
			SolidColorBrush sc = brush as SolidColorBrush;
			if (sc == null) return brush;
			double k = Math.Max(0, Math.Min(100, strengthPercent)) / 100.0;
			Color c = sc.Color;
			Brush b = new SolidColorBrush(Color.FromArgb(c.A, Mix(c.R, k), Mix(c.G, k), Mix(c.B, k)));
			b.Freeze();
			return b;
		}

		private static byte Mix(byte v, double k)
		{
			return (byte)Math.Round(128 + (v - 128) * k);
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

			int tickDir;
			if (lastTradePrice <= 0 || e.Price == lastTradePrice) tickDir = lastDir;
			else tickDir = e.Price > lastTradePrice ? 1 : -1;
			lastDir = tickDir;
			lastTradePrice = e.Price;

			int quoteDir;
			if (e.Ask > 0 && e.Price >= e.Ask) quoteDir = 1;
			else if (e.Bid > 0 && e.Price <= e.Bid) quoteDir = -1;
			else quoteDir = tickDir;

			bool fakeLooking = e.Bid > 0 && Math.Abs(e.Bid - e.Price) < TickSize / 4 && Math.Abs(e.Ask - (e.Price + TickSize)) < TickSize / 4;
			bool hist = State == State.Historical;
			if (hist) { histTrades++; if (fakeLooking) histFakeQuoteTrades++; }

			Cand c;
			if (!cands.TryGetValue(idx, out c)) { c = new Cand(); cands[idx] = c; }
			c.Trades++;
			if (hist) c.HistTrades++;
			if (fakeLooking) c.FakeQuoteTrades++;

			// A burst only counts inside one candle: a new candle starts an empty window.
			if (idx != winCandle) { ClearWindow(); winCandle = idx; }
			TradeRec t = new TradeRec();
			t.Time = e.Time; t.Price = e.Price; t.Volume = e.Volume; t.Quote = quoteDir; t.Tick = tickDir;
			AddToWindow(t);

			int hiIdx = maxQ[maxStart], loIdx = minQ[minStart];
			double move = win[hiIdx].Price - win[loIdx].Price;
			if (move > c.Burst)
			{
				c.Burst = move;
				c.BurstDir = move <= 0 ? 0 : (hiIdx > loIdx ? 1 : -1);   // the high came after the low: price went up
				c.BurstBuyQ = winBuyQ; c.BurstSellQ = winSellQ;
				c.BurstBuyT = winBuyT; c.BurstSellT = winSellT;
			}
			double pace = winVol / (double)BurstSeconds;
			if (pace > c.Pace) c.Pace = pace;
		}

		private void ClearWindow()
		{
			win.Clear(); maxQ.Clear(); minQ.Clear();
			winStart = 0; maxStart = 0; minStart = 0;
			winVol = 0; winBuyQ = 0; winSellQ = 0; winBuyT = 0; winSellT = 0;
		}

		private void AddToWindow(TradeRec t)
		{
			win.Add(t);
			int i = win.Count - 1;
			while (maxQ.Count > maxStart && win[maxQ[maxQ.Count - 1]].Price <= t.Price) maxQ.RemoveAt(maxQ.Count - 1);
			maxQ.Add(i);
			while (minQ.Count > minStart && win[minQ[minQ.Count - 1]].Price >= t.Price) minQ.RemoveAt(minQ.Count - 1);
			minQ.Add(i);
			Tally(t, 1);

			DateTime cutoff = t.Time.AddSeconds(-BurstSeconds);
			while (winStart < i && win[winStart].Time < cutoff) { Tally(win[winStart], -1); winStart++; }
			while (maxQ[maxStart] < winStart) maxStart++;
			while (minQ[minStart] < winStart) minStart++;
			if (winStart > 4096 && winStart * 2 > win.Count) Compact();
		}

		private void Tally(TradeRec t, int sign)
		{
			long v = sign * t.Volume;
			winVol += v;
			if (t.Quote > 0) winBuyQ += v; else winSellQ += v;
			if (t.Tick > 0) winBuyT += v; else winSellT += v;
		}

		// Drop the expired trades from the front of the lists (keeps memory flat on very busy candles).
		private void Compact()
		{
			int s = winStart;
			win.RemoveRange(0, s);
			winStart = 0;
			ShiftQueue(maxQ, ref maxStart, s);
			ShiftQueue(minQ, ref minStart, s);
		}

		private static void ShiftQueue(List<int> q, ref int start, int s)
		{
			q.RemoveRange(0, start);
			start = 0;
			for (int k = 0; k < q.Count; k++) q[k] -= s;
		}

		// Historical data without real bid/ask: NinjaTrader substitutes Bid = trade price, Ask = Bid + 1 tick,
		// so every trade would sit "at the bid". Real data has plenty of trades at the ask.
		private bool HistoryQuotesFake()
		{
			if (histTrades >= 300) return histFakeQuoteTrades >= histTrades * 0.98;
			return histTrades >= 100 && histFakeQuoteTrades == histTrades;
		}

		private bool UseTickRule(Cand c)
		{
			if (Aggressor == PsvAggressor.TickRule) return true;
			if (Aggressor == PsvAggressor.BidAsk) return false;
			if (c.HistTrades > 0 && HistoryQuotesFake()) return true;
			return c.Trades >= 50 && c.FakeQuoteTrades >= c.Trades * 0.98;   // the same check on the candle itself
		}

		// Share of the aggressive volume that was buyers, in the candle's fastest window.
		private double BuyShare(Cand c)
		{
			bool tick = UseTickRule(c);
			long b = tick ? c.BurstBuyT : c.BurstBuyQ, s = tick ? c.BurstSellT : c.BurstSellQ;
			return b + s > 0 ? (double)b / (b + s) : 0.5;
		}

		// +1 buyers pushed, -1 sellers pushed, 0 about even.
		private int Side(Cand c)
		{
			double share = BuyShare(c), need = OneSidedPercent / 100.0;
			if (share >= need) return 1;
			if (share <= 1 - need) return -1;
			return 0;
		}
		#endregion

		#region Candles
		protected override void OnBarUpdate()
		{
			if (CurrentBar < 0) return;
			if (IsFirstTickOfBar)
			{
				if (CurrentBar > 0) CloseCandle();
				cands.Remove(CurrentBar - 2);
			}
			ShowForming();
			if (ShowReadout && (State == State.Realtime || (IsFirstTickOfBar && CurrentBar >= Count - 2))) UpdateReadout();
		}

		// The candle that just closed (barsAgo 1): final reading against the normal it formed under,
		// then it joins the normal for the next candles.
		private void CloseCandle()
		{
			Cand c;
			bool has = cands.TryGetValue(CurrentBar - 1, out c) && c.Trades > 0;
			if (has && haveNormal)
			{
				double v = c.Burst / normBurst;
				int side = Side(c);
				Values[0][1] = v;
				Values[1][1] = c.Pace / normPace;
				PlotBrushes[0][1] = VelocityBrush(v, side);
				PaintCandle(1, v, side, true);
			}
			if (has)
			{
				Remember(pastBursts, c.Burst);
				Remember(pastPaces, c.Pace);
			}
			haveNormal = pastBursts.Count >= Math.Min(NormalCandles, 10);
			if (haveNormal)
			{
				normBurst = Math.Max(Median(pastBursts), TickSize);
				normPace = Math.Max(Median(pastPaces), 1.0 / BurstSeconds);
			}
			MarkChop();
		}

		// The forming candle (barsAgo 0). Its velocity can only grow while it forms, so a candle that
		// turns fast stays fast.
		private void ShowForming()
		{
			Cand c;
			if (!haveNormal || !cands.TryGetValue(CurrentBar, out c) || c.Trades == 0) return;
			double v = c.Burst / normBurst;
			int side = Side(c);
			Values[0][0] = v;
			Values[1][0] = c.Pace / normPace;
			PlotBrushes[0][0] = VelocityBrush(v, side);
			PaintCandle(0, v, side, false);

			if (AlertOnFast && State == State.Realtime && v >= AlertLevel && alertedBar != CurrentBar)
			{
				alertedBar = CurrentBar;
				string who = side > 0 ? "buyers pushing" : side < 0 ? "sellers pushing" : "both sides";
				string msg = string.Format(CultureInfo.InvariantCulture, "{0} fast candle: {1:0.0}x normal speed, {2} {3} pts in {4} s, {5}",
					Instrument.MasterInstrument.Name, v, c.BurstDir > 0 ? "up" : c.BurstDir < 0 ? "down" : "moved", Pts(c.Burst), BurstSeconds, who);
				string sound = Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", AlertSound ?? "Alert2.wav");
				Alert("PSV_FAST", Priority.Medium, msg, sound, 30, Brushes.Black, Brushes.Gold);
			}
		}

		private void PaintCandle(int barsAgo, double v, int side, bool closed)
		{
			Brush b = null;
			if (ColourFastCandles && v >= FastLevel) b = SideBrush(side);
			else if (ColourFastCandles && v >= MediumLevel) b = MutedSideBrush(side);
			else if (closed && DimQuietCandles && v < QuietLevel) b = QuietBrush;
			else if (GreyNormalCandles) b = NormalBrush;
			if (b == null) return;
			BarBrushes[barsAgo] = b;
			CandleOutlineBrushes[barsAgo] = b;
		}

		private Brush VelocityBrush(double v, int side)
		{
			if (v >= FastLevel) return SideBrush(side);
			if (v >= MediumLevel) return MutedSideBrush(side);
			if (v < QuietLevel) return QuietBrush;
			return NormalBrush;
		}

		private Brush SideBrush(int side)
		{
			return side > 0 ? BuyBrush : side < 0 ? SellBrush : MixedBrush;
		}

		private Brush MutedSideBrush(int side)
		{
			return side > 0 ? midBuy : side < 0 ? midSell : midMixed;
		}

		private void Remember(List<double> list, double value)
		{
			list.Add(value);
			while (list.Count > NormalCandles) list.RemoveAt(0);
		}

		private static double Median(List<double> list)
		{
			if (list.Count == 0) return 0;
			List<double> s = new List<double>(list);
			s.Sort();
			int n = s.Count;
			return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2.0;
		}

		// Chop on the candle that just closed: over the last ChopCandles candles, price travelled a lot
		// close to close but ended up close to where it started.
		private void MarkChop()
		{
			chopText = null;
			int n = ChopCandles;
			if (!ShowChop || CurrentBar < n + 1) return;
			double path = 0;
			for (int k = 1; k <= n; k++) path += Math.Abs(Close[k] - Close[k + 1]);
			double net = Math.Abs(Close[1] - Close[n + 1]);
			if (path <= 0 || net / path * 100.0 >= ChopPercent) return;
			if (chopFill != null)
			{
				if (ChopOnPriceChart) BackBrushesAll[1] = chopFill;
				else BackBrushes[1] = chopFill;
			}
			chopText = string.Format(CultureInfo.InvariantCulture, "Chop: the last {0} candles moved {1} pts but ended {2} pts away", n, Pts(path), Pts(net));
		}

		private static string Pts(double v)
		{
			return v.ToString("0.##", CultureInfo.InvariantCulture);
		}

		private void UpdateReadout()
		{
			StringBuilder sb = new StringBuilder();
			Cand c;
			if (haveNormal && cands.TryGetValue(CurrentBar, out c) && c.Trades > 0)
			{
				double v = c.Burst / normBurst, share = BuyShare(c);
				string dir = c.BurstDir > 0 ? "up " : c.BurstDir < 0 ? "down " : "";
				sb.AppendFormat(CultureInfo.InvariantCulture, "This candle: {0:0.0}x normal speed, {1}{2} pts in {3} s, buyers {4:0}% / sellers {5:0}%",
					v, dir, Pts(c.Burst), BurstSeconds, share * 100.0, (1 - share) * 100.0);
			}
			else if (!haveNormal) sb.Append(histTrades == 0 && cands.Count == 0 ? "Waiting for trades" : "Learning normal speed: needs " + Math.Min(NormalCandles, 10) + " candles with trades");
			else sb.Append("This candle: waiting for trades");

			if (chopText != null) sb.AppendLine().Append(chopText);
			if (Bars != null && !Bars.IsTickReplay) sb.AppendLine().Append("Tick Replay is off: only candles since the chart loaded have a reading");
			if (Aggressor == PsvAggressor.TickRule) sb.AppendLine().Append("Buyers/sellers: tick rule (chosen in settings)");
			else if (Aggressor == PsvAggressor.Auto && HistoryQuotesFake()) sb.AppendLine().Append("Buyers/sellers: tick rule on older candles (history has no real bid/ask)");

			string text = sb.ToString();
			if (text == lastReadout) return;
			lastReadout = text;
			Draw.TextFixed(this, "PSV_READOUT", text, TextPosition.TopRight, Brushes.White, readoutFont, Brushes.Transparent, Brushes.Black, 60);
		}
		#endregion

		#region Properties
		[Range(1, 60)]
		[Display(Name = "Burst window (seconds)", Description = "Velocity is the biggest price move inside any stretch of this many seconds within the candle.", Order = 1, GroupName = "1. Velocity")]
		public int BurstSeconds { get; set; }

		[Range(5, 200)]
		[Display(Name = "Normal = median of last N candles", Description = "Normal speed is the median of this many recent candles (only candles with trades count). 1 on the panel = normal.", Order = 2, GroupName = "1. Velocity")]
		public int NormalCandles { get; set; }

		[Range(1.0, 50.0)]
		[Display(Name = "Medium at (x normal)", Description = "A candle at or above this many times normal speed (but under Fast) counts as a bit fast: muted green / red bar and candle. Lower it to see more coloured candles; set it at or above Fast to switch the medium colours off.", Order = 3, GroupName = "1. Velocity")]
		public double MediumLevel { get; set; }

		[Range(1.0, 50.0)]
		[Display(Name = "Fast at (x normal)", Description = "A candle at or above this many times normal speed counts as fast: full-colour bar and candle.", Order = 4, GroupName = "1. Velocity")]
		public double FastLevel { get; set; }

		[Range(0.0, 1.0)]
		[Display(Name = "Quiet below (x normal)", Description = "A closed candle below this many times normal speed counts as quiet: dark bar, dimmed candle.", Order = 5, GroupName = "1. Velocity")]
		public double QuietLevel { get; set; }

		[Display(Name = "Buyers / sellers by", Description = "Auto: bid/ask at each trade, or the tick rule where the data has no real bid/ask. BidAsk / TickRule force one method.", Order = 6, GroupName = "1. Velocity")]
		public PsvAggressor Aggressor { get; set; }

		[Range(51, 100)]
		[Display(Name = "One side needs (% of aggressive volume)", Description = "In the fastest stretch, buyers (or sellers) need at least this share of the aggressive volume to count as the side that pushed. Otherwise: about even (gold).", Order = 7, GroupName = "1. Velocity")]
		public int OneSidedPercent { get; set; }

		[Display(Name = "Colour fast candles", Description = "Colour fast and medium candles on the price chart: buyers green, sellers red, about even gold (muted for medium). Turn off on a chart where another indicator colours the candles (e.g. PropSim Footprint's thin candles).", Order = 1, GroupName = "2. Candles")]
		public bool ColourFastCandles { get; set; }

		[Display(Name = "Dim quiet candles", Description = "Dim closed candles that were quieter than normal.", Order = 2, GroupName = "2. Candles")]
		public bool DimQuietCandles { get; set; }

		[Display(Name = "Grey normal candles", Description = "Paint normal-speed candles grey, so only the fast and medium ones are coloured. Off: normal candles keep your chart's own colours. Candles without a reading (before Tick Replay data or the first 10 candles) always keep the chart's colours.", Order = 3, GroupName = "2. Candles")]
		public bool GreyNormalCandles { get; set; }

		[Range(10, 100)]
		[Display(Name = "Medium: colour strength (%)", Description = "How strong the muted colour of medium candles is: 100 = the full colour, lower = closer to grey.", Order = 4, GroupName = "2. Candles")]
		public int MediumStrength { get; set; }

		[Display(Name = "Show chop", Description = "Shade candles where price went back and forth and ended up close to where it started.", Order = 1, GroupName = "3. Chop")]
		public bool ShowChop { get; set; }

		[Range(5, 100)]
		[Display(Name = "Chop: candles to look back", Description = "How many candles the chop check looks back over.", Order = 2, GroupName = "3. Chop")]
		public int ChopCandles { get; set; }

		[Range(1, 99)]
		[Display(Name = "Chop: net move under (%)", Description = "Chop when the net move over those candles is under this % of the distance travelled close to close.", Order = 3, GroupName = "3. Chop")]
		public int ChopPercent { get; set; }

		[Display(Name = "Chop shading on the price chart too", Description = "Off: shading only in this panel. On: shading across the whole chart.", Order = 4, GroupName = "3. Chop")]
		public bool ChopOnPriceChart { get; set; }

		[Range(0, 100)]
		[Display(Name = "Chop shading opacity (%)", Order = 5, GroupName = "3. Chop")]
		public int ChopOpacity { get; set; }

		[Display(Name = "Show readout", Description = "Text in the panel: this candle's speed, the move, buyers/sellers, chop and data notes.", Order = 1, GroupName = "4. Readout and alerts")]
		public bool ShowReadout { get; set; }

		[Display(Name = "Alert when a candle turns fast", Description = "Live only. One alert per candle (Alerts window and sound).", Order = 2, GroupName = "4. Readout and alerts")]
		public bool AlertOnFast { get; set; }

		[Range(1.0, 50.0)]
		[Display(Name = "Alert at (x normal)", Order = 3, GroupName = "4. Readout and alerts")]
		public double AlertLevel { get; set; }

		[Display(Name = "Alert sound file", Description = "A file in NinjaTrader's sounds folder.", Order = 4, GroupName = "4. Readout and alerts")]
		public string AlertSound { get; set; }

		[XmlIgnore][Display(Name = "Buyers", Order = 1, GroupName = "5. Colours")] public Brush BuyBrush { get; set; }
		[Browsable(false)] public string BuyBrushSerialize { get { return Serialize.BrushToString(BuyBrush); } set { BuyBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Sellers", Order = 2, GroupName = "5. Colours")] public Brush SellBrush { get; set; }
		[Browsable(false)] public string SellBrushSerialize { get { return Serialize.BrushToString(SellBrush); } set { SellBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "About even", Order = 3, GroupName = "5. Colours")] public Brush MixedBrush { get; set; }
		[Browsable(false)] public string MixedBrushSerialize { get { return Serialize.BrushToString(MixedBrush); } set { MixedBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Normal speed (bar and grey candle)", Order = 4, GroupName = "5. Colours")] public Brush NormalBrush { get; set; }
		[Browsable(false)] public string NormalBrushSerialize { get { return Serialize.BrushToString(NormalBrush); } set { NormalBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Quiet (bar and dimmed candle)", Order = 5, GroupName = "5. Colours")] public Brush QuietBrush { get; set; }
		[Browsable(false)] public string QuietBrushSerialize { get { return Serialize.BrushToString(QuietBrush); } set { QuietBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Chop shading", Order = 6, GroupName = "5. Colours")] public Brush ChopBrush { get; set; }
		[Browsable(false)] public string ChopBrushSerialize { get { return Serialize.BrushToString(ChopBrush); } set { ChopBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

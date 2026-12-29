// PropSim Bubbles for NinjaTrader 8
// Circles on the price chart where a lot of volume came in at once: the bigger the circle, the bigger the
// surge. A companion to PropSim Velocity: its blue Pace line is the same reading. NinjaTrader cuts off an
// indicator's own shapes at the edge of its panel, so circles on the price chart need their own indicator.
// The size can show one of three things (setting):
//   * VolumeSurge (default): contracts traded in the busiest 5 seconds of the candle, compared with
//     normal (the median of the last 20 candles). Drawn at the price where that stretch ended, coloured
//     by who was more aggressive in it: green = buyers, red = sellers, gold = about even.
//   * CandleVolume: the whole candle's volume compared with normal. Drawn at the candle's close, green
//     for an up candle, red for a down candle.
//   * Speed: the biggest price move in any 5 seconds, compared with normal (the bars in PropSim
//     Velocity). Drawn where that move ended, coloured by who pushed.
// A big circle says "a lot is happening here", not which way price goes next.
// Drawing only: it never places, changes or cancels orders.
//
// Setup (see README.md in this folder): tick Tick Replay in the chart's Data Series window so past
// candles get circles. Without it, only candles since the chart loaded have them (CandleVolume does not
// need it).
//
// How a trade is classified: a trade at or above the ask is an aggressive buyer, at or below the bid
// an aggressive seller. Between them, the tick rule (up-tick = buyer). If the historical data has no
// real bid/ask (NinjaTrader then fills in Bid = trade price, Ask = Bid + 1 tick), the indicator
// detects it and uses the tick rule for those candles.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.Indicators
{
	public enum PsbAggressor { Auto, BidAsk, TickRule }
	public enum PsbSize { VolumeSurge, CandleVolume, Speed }

	public class PropSimBubbles : Indicator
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
			public double BurstEnd;                                    // price where that move ended
			public long BurstBuyQ, BurstSellQ, BurstBuyT, BurstSellT;  // aggressive volume in that window
			public double Pace;                                        // most contracts per second in any window
			public double PaceEnd;                                     // price where that busiest window ended
			public long PaceBuyQ, PaceSellQ, PaceBuyT, PaceSellT;      // aggressive volume in that window
			public long Trades, HistTrades, FakeQuoteTrades;           // FakeQuoteTrades: Bid == price and Ask == price + 1 tick
		}

		// What OnRender draws (it runs on another thread, so it works from this copy, under the lock).
		private struct Bubble
		{
			public int Bar, Side;       // Side: +1 buyers, -1 sellers, 0 about even
			public double Price, Times; // Times: how many times normal
		}

		private readonly Dictionary<int, Bubble> bubbles = new Dictionary<int, Bubble>();
		private readonly object sync = new object();

		// Rolling window of the trades in the last BurstSeconds, inside the current candle only.
		private readonly List<TradeRec> win = new List<TradeRec>();
		private int winStart;
		private readonly List<int> maxQ = new List<int>(), minQ = new List<int>();   // indexes into win: falling highs, rising lows
		private int maxStart, minStart;
		private long winVol, winBuyQ, winSellQ, winBuyT, winSellT;
		private int winCandle = int.MinValue;

		private readonly Dictionary<int, Cand> cands = new Dictionary<int, Cand>();
		private readonly List<double> pastBursts = new List<double>(), pastPaces = new List<double>(), pastVolumes = new List<double>();
		private double normBurst, normPace, normVolume;   // normal for the forming candle, from closed candles only
		private bool haveNormal, haveNormalVolume;
		private int alertedBar = -1;

		private double lastTradePrice;
		private int lastDir = 1;                      // tick rule memory: +1 buy, -1 sell
		private long histTrades, histFakeQuoteTrades; // whole-chart check of the historical bid/ask

		private readonly HashSet<string> problemsLogged = new HashSet<string>();
		private SharpDX.Direct2D1.Brush dxBuy, dxSell, dxMixed, dxOutline;
		private SharpDX.DirectWrite.TextFormat noteFormat;
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Circles on the price chart where a lot of volume came in at once: size = how much compared with normal, colour = who was more aggressive (buyers or sellers). Companion to PropSim Velocity. Drawing only.";
				Name = "PropSim Bubbles";
				Calculate = Calculate.OnEachTick;
				IsOverlay = true;
				DisplayInDataBox = false;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = false;   // it must see every trade, even while the chart is hidden

				SizeBy = PsbSize.VolumeSurge;
				ShowFrom = 2.0;
				BiggestAt = 6.0;
				SmallestPixels = 6;
				LargestPixels = 20;
				BubbleOpacity = 75;
				ShowOutline = true;

				BurstSeconds = 5;
				NormalCandles = 20;
				Aggressor = PsbAggressor.Auto;
				OneSidedPercent = 60;

				AlertOnBig = true;
				AlertLevel = 5.0;
				AlertSound = "Alert2.wav";

				BuyBrush = Brushes.LimeGreen;
				SellBrush = Brushes.OrangeRed;
				MixedBrush = Brushes.Gold;
			}
			else if (State == State.Configure)
			{
				Calculate = Calculate.OnEachTick;   // the per-candle bookkeeping relies on tick-by-tick updates
				IsSuspendedWhileInactive = false;
			}
			else if (State == State.Terminated)
			{
				DisposeDx();
				if (noteFormat != null) { noteFormat.Dispose(); noteFormat = null; }
			}
		}

		// NinjaTrader switches an indicator off (and clears its drawings) when an error escapes it, so
		// errors stop here: each different one goes to the Log tab once and the indicator carries on.
		private void Problem(string where, Exception ex)
		{
			string text = "PropSim Bubbles (" + where + "): " + ex.GetType().Name + ": " + ex.Message;
			lock (problemsLogged) { if (problemsLogged.Count >= 20 || !problemsLogged.Add(text)) return; }
			try { Log(text + " The indicator carried on.", LogLevel.Warning); } catch { }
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
			try { AddTrade(e); }
			catch (Exception ex) { ClearWindow(); Problem("reading a trade", ex); }
		}

		private void AddTrade(MarketDataEventArgs e)
		{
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

			// The window's range only grows when the newest trade makes its high or low, so the newest
			// trade is where the biggest move ended.
			double move = win[maxQ[maxStart]].Price - win[minQ[minStart]].Price;
			if (move > c.Burst)
			{
				c.Burst = move;
				c.BurstEnd = e.Price;
				c.BurstBuyQ = winBuyQ; c.BurstSellQ = winSellQ;
				c.BurstBuyT = winBuyT; c.BurstSellT = winSellT;
			}
			double pace = winVol / (double)BurstSeconds;
			if (pace > c.Pace)
			{
				c.Pace = pace;
				c.PaceEnd = e.Price;
				c.PaceBuyQ = winBuyQ; c.PaceSellQ = winSellQ;
				c.PaceBuyT = winBuyT; c.PaceSellT = winSellT;
			}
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
			if (Aggressor == PsbAggressor.TickRule) return true;
			if (Aggressor == PsbAggressor.BidAsk) return false;
			if (c.HistTrades > 0 && HistoryQuotesFake()) return true;
			return c.Trades >= 50 && c.FakeQuoteTrades >= c.Trades * 0.98;   // the same check on the candle itself
		}

		// +1 buyers, -1 sellers, 0 about even, by their share of the aggressive volume.
		private int Side(long buy, long sell)
		{
			double share = buy + sell > 0 ? (double)buy / (buy + sell) : 0.5, need = OneSidedPercent / 100.0;
			if (share >= need) return 1;
			if (share <= 1 - need) return -1;
			return 0;
		}
		#endregion

		#region Candles
		protected override void OnBarUpdate()
		{
			if (CurrentBar < 0) return;
			try
			{
				if (IsFirstTickOfBar)
				{
					if (CurrentBar > 0) CloseCandle();
					cands.Remove(CurrentBar - 2);
				}
				SetBubble(0);   // the forming candle: its reading can only grow, so its circle can too
			}
			catch (Exception ex) { Problem("candle update", ex); }
		}

		// The candle that just closed: its final circle against the normal it formed under, then it joins
		// the normal for the next candles.
		private void CloseCandle()
		{
			SetBubble(1);
			Cand c;
			if (cands.TryGetValue(CurrentBar - 1, out c) && c.Trades > 0)
			{
				Remember(pastBursts, c.Burst);
				Remember(pastPaces, c.Pace);
			}
			if (Volume[1] > 0) Remember(pastVolumes, Volume[1]);

			int need = Math.Min(NormalCandles, 10);
			haveNormal = pastBursts.Count >= need;
			if (haveNormal)
			{
				normBurst = Math.Max(Median(pastBursts), TickSize);
				normPace = Math.Max(Median(pastPaces), 1.0 / BurstSeconds);
			}
			haveNormalVolume = pastVolumes.Count >= need;
			if (haveNormalVolume) normVolume = Math.Max(Median(pastVolumes), 1);
		}

		private void SetBubble(int barsAgo)
		{
			Bubble b = new Bubble();
			b.Bar = CurrentBar - barsAgo;
			if (SizeBy == PsbSize.CandleVolume)
			{
				if (!haveNormalVolume) return;
				b.Times = Volume[barsAgo] / normVolume;
				b.Price = Close[barsAgo];
				b.Side = Close[barsAgo] > Open[barsAgo] ? 1 : Close[barsAgo] < Open[barsAgo] ? -1 : 0;
			}
			else
			{
				Cand c;
				if (!haveNormal || !cands.TryGetValue(b.Bar, out c) || c.Trades == 0) return;
				bool tick = UseTickRule(c);
				if (SizeBy == PsbSize.Speed)
				{
					b.Times = c.Burst / normBurst;
					b.Price = c.BurstEnd;
					b.Side = tick ? Side(c.BurstBuyT, c.BurstSellT) : Side(c.BurstBuyQ, c.BurstSellQ);
				}
				else
				{
					b.Times = c.Pace / normPace;
					b.Price = c.PaceEnd;
					b.Side = tick ? Side(c.PaceBuyT, c.PaceSellT) : Side(c.PaceBuyQ, c.PaceSellQ);
				}
			}
			if (b.Times < ShowFrom) return;
			lock (sync) bubbles[b.Bar] = b;
			if (barsAgo == 0) AlertIfBig(b);
		}

		// Live only, once per candle.
		private void AlertIfBig(Bubble b)
		{
			if (!AlertOnBig || State != State.Realtime || b.Times < AlertLevel || alertedBar == b.Bar) return;
			alertedBar = b.Bar;
			string what = SizeBy == PsbSize.Speed ? "fast move" : SizeBy == PsbSize.CandleVolume ? "big-volume candle" : "volume surge";
			string who = SizeBy == PsbSize.CandleVolume ? (b.Side > 0 ? "up candle" : b.Side < 0 ? "down candle" : "flat candle")
				: b.Side > 0 ? "buyers more aggressive" : b.Side < 0 ? "sellers more aggressive" : "both sides about even";
			string msg = string.Format(CultureInfo.InvariantCulture, "{0} {1}: {2:0.0}x normal at {3}, {4}",
				Instrument.MasterInstrument.Name, what, b.Times, Instrument.MasterInstrument.FormatPrice(b.Price), who);
			string sound = Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", string.IsNullOrEmpty(AlertSound) ? "Alert2.wav" : AlertSound);
			Alert("PSB_BIG", Priority.Medium, msg, sound, 30, Brushes.Black, Brushes.Gold);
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
		#endregion

		#region Rendering
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		private void CreateDx()
		{
			DisposeDx();
			float opacity = Math.Max(0, Math.Min(100, BubbleOpacity)) / 100f;
			dxBuy = (BuyBrush ?? Brushes.LimeGreen).ToDxBrush(RenderTarget);
			dxSell = (SellBrush ?? Brushes.OrangeRed).ToDxBrush(RenderTarget);
			dxMixed = (MixedBrush ?? Brushes.Gold).ToDxBrush(RenderTarget);
			dxBuy.Opacity = opacity;
			dxSell.Opacity = opacity;
			dxMixed.Opacity = opacity;
			// The chart's own text colour stands out on dark and white charts alike.
			dxOutline = (ChartControl != null && ChartControl.Properties.ChartText != null ? ChartControl.Properties.ChartText : Brushes.White).ToDxBrush(RenderTarget);
		}

		private void DisposeDx()
		{
			SharpDX.Direct2D1.Brush[] all = new SharpDX.Direct2D1.Brush[] { dxBuy, dxSell, dxMixed, dxOutline };
			foreach (SharpDX.Direct2D1.Brush b in all) if (b != null && !b.IsDisposed) b.Dispose();
			dxBuy = null; dxSell = null; dxMixed = null; dxOutline = null;
		}

		// Pixels from the centre to the edge: smallest at ShowFrom, largest at BiggestAt and above.
		private float Radius(double times)
		{
			double share = BiggestAt > ShowFrom ? (times - ShowFrom) / (BiggestAt - ShowFrom) : 1;
			share = Math.Max(0, Math.Min(1, share));
			double small = Math.Min(SmallestPixels, LargestPixels), large = Math.Max(SmallestPixels, LargestPixels);
			return (float)((small + (large - small) * share) / 2.0);
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartBars == null || ChartPanel == null || chartControl == null) return;
			SharpDX.Direct2D1.AntialiasMode before = RenderTarget.AntialiasMode;
			try
			{
				if (dxOutline == null) CreateDx();
				RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;   // round edges

				List<Bubble> show = new List<Bubble>();
				lock (sync)
				{
					for (int i = Math.Max(0, ChartBars.FromIndex); i <= ChartBars.ToIndex; i++)
					{
						Bubble b;
						if (bubbles.TryGetValue(i, out b)) show.Add(b);
					}
				}
				foreach (Bubble b in show)
				{
					float r = Radius(b.Times);
					float x = chartControl.GetXByBarIndex(ChartBars, b.Bar), y = chartScale.GetYByValue(b.Price);
					SharpDX.Direct2D1.Ellipse circle = new SharpDX.Direct2D1.Ellipse(new SharpDX.Vector2(x, y), r, r);
					RenderTarget.FillEllipse(circle, b.Side > 0 ? dxBuy : b.Side < 0 ? dxSell : dxMixed);
					if (ShowOutline) RenderTarget.DrawEllipse(circle, dxOutline, 1f);
				}

				if (SizeBy != PsbSize.CandleVolume && Bars != null && !Bars.IsTickReplay)
				{
					if (noteFormat == null)
					{
						noteFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, 11);
						noteFormat.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
					}
					RenderTarget.DrawText("Bubbles: Tick Replay is off, so only candles since the chart loaded have them", noteFormat,
						new SharpDX.RectangleF(ChartPanel.X + 6, ChartPanel.Y + ChartPanel.H - 40, 2000, 18), dxOutline);
				}
			}
			catch (Exception ex) { DisposeDx(); Problem("drawing", ex); }
			finally { RenderTarget.AntialiasMode = before; }
		}
		#endregion

		#region Properties
		[Display(Name = "Size shows", Description = "VolumeSurge: contracts traded in the candle's busiest few seconds, compared with normal (the blue Pace line in PropSim Velocity). It shows while the surge is happening. CandleVolume: the whole candle's volume compared with normal; it builds up over the candle. Speed: how far price moved in the fastest few seconds, compared with normal (the bars in PropSim Velocity).", Order = 1, GroupName = "1. Bubbles")]
		public PsbSize SizeBy { get; set; }

		[Range(1.0, 50.0)]
		[Display(Name = "Show from (x normal)", Description = "A candle gets a bubble at or above this many times normal. Raise it for fewer bubbles, lower it for more. With Size shows = Speed, 1.4 gives the same candles PropSim Velocity colours.", Order = 2, GroupName = "1. Bubbles")]
		public double ShowFrom { get; set; }

		[Range(1.0, 100.0)]
		[Display(Name = "Biggest at (x normal)", Description = "The bubble reaches its largest size at this many times normal.", Order = 3, GroupName = "1. Bubbles")]
		public double BiggestAt { get; set; }

		[Range(2, 200)]
		[Display(Name = "Smallest bubble (pixels across)", Order = 4, GroupName = "1. Bubbles")]
		public int SmallestPixels { get; set; }

		[Range(2, 200)]
		[Display(Name = "Largest bubble (pixels across)", Order = 5, GroupName = "1. Bubbles")]
		public int LargestPixels { get; set; }

		[Range(5, 100)]
		[Display(Name = "Opacity (%)", Description = "100 = solid. Lower lets the candle show through.", Order = 6, GroupName = "1. Bubbles")]
		public int BubbleOpacity { get; set; }

		[Display(Name = "Thin outline", Description = "A 1-pixel ring in the chart's text colour, so a bubble stands out from a candle of the same colour.", Order = 7, GroupName = "1. Bubbles")]
		public bool ShowOutline { get; set; }

		[Range(1, 60)]
		[Display(Name = "Burst window (seconds)", Description = "Keep this the same as in PropSim Velocity, so both show the same candles.", Order = 1, GroupName = "2. Calculation (match PropSim Velocity)")]
		public int BurstSeconds { get; set; }

		[Range(5, 200)]
		[Display(Name = "Normal = median of last N candles", Description = "Keep this the same as in PropSim Velocity, so both show the same candles.", Order = 2, GroupName = "2. Calculation (match PropSim Velocity)")]
		public int NormalCandles { get; set; }

		[Display(Name = "Buyers / sellers by", Description = "Auto: bid/ask at each trade, or the tick rule where the data has no real bid/ask. BidAsk / TickRule force one method.", Order = 3, GroupName = "2. Calculation (match PropSim Velocity)")]
		public PsbAggressor Aggressor { get; set; }

		[Range(51, 100)]
		[Display(Name = "One side needs (% of aggressive volume)", Description = "In the busiest (or fastest) stretch, buyers (or sellers) need at least this share of the aggressive volume for their colour. Otherwise: about even (gold). Not used by CandleVolume.", Order = 4, GroupName = "2. Calculation (match PropSim Velocity)")]
		public int OneSidedPercent { get; set; }

		[Display(Name = "Alert on a big bubble", Description = "Live only. One alert per candle (Alerts window and sound) when its bubble reaches the size below.", Order = 1, GroupName = "3. Alert")]
		public bool AlertOnBig { get; set; }

		[Range(1.0, 100.0)]
		[Display(Name = "Alert at (x normal)", Description = "It never fires below Show from.", Order = 2, GroupName = "3. Alert")]
		public double AlertLevel { get; set; }

		[Display(Name = "Alert sound file", Description = "A file in NinjaTrader's sounds folder.", Order = 3, GroupName = "3. Alert")]
		public string AlertSound { get; set; }

		[XmlIgnore][Display(Name = "Buyers", Order = 1, GroupName = "4. Colours")] public Brush BuyBrush { get; set; }
		[Browsable(false)] public string BuyBrushSerialize { get { return Serialize.BrushToString(BuyBrush); } set { BuyBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Sellers", Order = 2, GroupName = "4. Colours")] public Brush SellBrush { get; set; }
		[Browsable(false)] public string SellBrushSerialize { get { return Serialize.BrushToString(SellBrush); } set { SellBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "About even", Order = 3, GroupName = "4. Colours")] public Brush MixedBrush { get; set; }
		[Browsable(false)] public string MixedBrushSerialize { get { return Serialize.BrushToString(MixedBrush); } set { MixedBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

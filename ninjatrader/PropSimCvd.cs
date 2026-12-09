// PropSim CVD for NinjaTrader 8
// Cumulative volume delta (CVD) as a line in its own panel under the price chart: a running total of
// aggressive buying (trades at the ask) minus aggressive selling (trades at the bid). It starts again
// from zero at each session start (6 PM or 9:30 AM New York, or never), so its swings stay readable
// and above / below zero shows which side has been more aggressive this session.
//
// Divergences, marked on the price chart and on the CVD line once a swing is confirmed:
//   * bearish: price makes a higher swing high but CVD makes a lower one (the push up is not coming
//     from aggressive buyers);
//   * bullish: price makes a lower swing low but CVD makes a higher one (sellers running out).
// A divergence is a warning, not an entry: price can keep going for a while after one.
// Drawing only: it never places, changes or cancels orders.
//
// Setup (see README.md in this folder):
//   1. Tools > Options > Market data: tick "Show Tick Replay". Then in the chart's Data Series window
//      tick "Tick Replay" so past candles get their CVD. Without it the line starts when the chart loads.
//   2. Add "PropSim CVD" to the chart; it opens in its own panel.
//
// How a trade is classified (the same as PropSim Footprint): at or above the ask an aggressive buyer,
// at or below the bid an aggressive seller, in between the tick rule (up-tick = buyer). If the
// historical data has no real bid/ask (NinjaTrader then fills in Bid = trade price, Ask = Bid + 1 tick),
// the tick rule is used for those candles, and the panel says so.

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
	public enum PscReset { SixPmNewYork, NineThirtyNewYork, Never }
	public enum PscAggressor { Auto, BidAsk, TickRule }

	public class PropSimCvd : Indicator
	{
		#region Data
		// One candle's trades, counted two ways: by the bid/ask at the trade (Q) and by the tick rule (T).
		// RunMax / RunMin: the highest and lowest the candle's running delta reached, for the CVD's
		// high and low inside the candle.
		private class Candle
		{
			public long DeltaQ, DeltaT, RunMaxQ, RunMinQ, RunMaxT, RunMinT;
			public long Trades, HistTrades, FakeQuoteTrades;
		}

		private class Swing { public int Bar; public double Price, Cvd; public DateTime Session; }

		// A divergence between two swings: drawn on the CVD panel by OnRender.
		private class Div { public int Bar1, Bar2; public double Cvd1, Cvd2; public bool Bearish; }

		private readonly Dictionary<int, Candle> candles = new Dictionary<int, Candle>();
		private readonly Dictionary<int, double> cvdClose = new Dictionary<int, double>();
		private readonly Dictionary<int, double> cvdHigh = new Dictionary<int, double>();
		private readonly Dictionary<int, double> cvdLow = new Dictionary<int, double>();
		private readonly List<Div> divs = new List<Div>();
		private readonly object sync = new object();
		private Swing lastHigh, lastLow;
		private double lastTradePrice;
		private int lastDir = 1;                               // tick rule memory: +1 buy, -1 sell
		private long histTrades, histFakeQuoteTrades;          // whole-chart check of the historical bid/ask
		private int finishedUpTo = -1;                         // last candle whose CVD is final
		private bool anyTickRule;                              // a finished candle used the tick rule

		private TimeZoneInfo chartTz, nyTz;
		private SharpDX.DirectWrite.TextFormat noteFormat;
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Cumulative volume delta (aggressive buying minus aggressive selling) as a line in its own panel, reset each session, with divergence marks. Drawing only.";
				Name = "PropSim CVD";
				Calculate = Calculate.OnEachTick;
				IsOverlay = false;
				DrawOnPricePanel = true;             // divergence marks go on the price chart; the CVD panel's are drawn in OnRender
				DisplayInDataBox = true;
				PaintPriceMarkers = true;
				IsAutoScale = true;
				IsSuspendedWhileInactive = false;    // it must see every trade, even while the chart is hidden
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;

				Reset = PscReset.SixPmNewYork;
				Aggressor = PscAggressor.Auto;
				ShowDivergences = true;
				MarkOnPriceChart = true;
				SwingStrength = 3;
				MaxBarsBetween = 60;
				AlertOnDivergence = false;
				BullBrush = Brushes.LimeGreen;
				BearBrush = Brushes.OrangeRed;

				AddPlot(new Stroke(Brushes.DeepSkyBlue, 2), PlotStyle.Line, "CVD");
				AddLine(Brushes.DimGray, 0, "Zero");
			}
			else if (State == State.Configure)
			{
				Calculate = Calculate.OnEachTick;   // the per-candle bookkeeping relies on tick-by-tick updates
			}
			else if (State == State.DataLoaded)
			{
				chartTz = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
				try { nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); } catch { nyTz = null; }
				noteFormat = new SharpDX.DirectWrite.TextFormat(NinjaTrader.Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, 11);
				noteFormat.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
			}
			else if (State == State.Terminated)
			{
				if (noteFormat != null) { noteFormat.Dispose(); noteFormat = null; }
			}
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

			lock (sync)
			{
				if (idx <= finishedUpTo) return;     // a late trade for a candle already finished: leave the CVD as drawn
				if (hist) { histTrades++; if (fakeLooking) histFakeQuoteTrades++; }
				Candle c;
				if (!candles.TryGetValue(idx, out c)) { c = new Candle(); candles[idx] = c; }
				c.DeltaQ += quoteDir * e.Volume;
				c.DeltaT += tickDir * e.Volume;
				c.RunMaxQ = Math.Max(c.RunMaxQ, c.DeltaQ); c.RunMinQ = Math.Min(c.RunMinQ, c.DeltaQ);
				c.RunMaxT = Math.Max(c.RunMaxT, c.DeltaT); c.RunMinT = Math.Min(c.RunMinT, c.DeltaT);
				c.Trades++;
				if (hist) c.HistTrades++;
				if (fakeLooking) c.FakeQuoteTrades++;
			}
		}

		// Historical data without real bid/ask: NinjaTrader substitutes Bid = trade price, Ask = Bid + 1 tick,
		// so every trade would sit "at the bid". Real data has plenty of trades at the ask.
		private bool HistoryQuotesFake()
		{
			if (histTrades >= 300) return histFakeQuoteTrades >= histTrades * 0.98;
			return histTrades >= 100 && histFakeQuoteTrades == histTrades;
		}

		private bool UseTickRule(Candle c)
		{
			if (Aggressor == PscAggressor.TickRule) return true;
			if (Aggressor == PscAggressor.BidAsk) return false;
			if (c.HistTrades > 0 && HistoryQuotesFake()) return true;
			return c.Trades >= 50 && c.FakeQuoteTrades >= c.Trades * 0.98;   // the same check on the candle itself
		}
		#endregion

		#region Sessions
		// The session a candle belongs to, by its end time in New York: from 6 PM (or 9:30 AM) to the next.
		// A candle ending exactly at the start time still belongs to the session before.
		private DateTime SessionOf(int bar)
		{
			DateTime t = Bars.GetTime(bar);
			DateTime ny = t;
			if (nyTz != null && chartTz != null)
				ny = TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), chartTz, nyTz);
			TimeSpan start = Reset == PscReset.NineThirtyNewYork ? new TimeSpan(9, 30, 0) : new TimeSpan(18, 0, 0);
			return (ny - start - TimeSpan.FromSeconds(1)).Date;
		}

		private bool StartsSession(int bar)
		{
			return Reset != PscReset.Never && bar > 0 && SessionOf(bar) != SessionOf(bar - 1);
		}

		private string ResetText()
		{
			if (Reset == PscReset.NineThirtyNewYork) return "since 9:30 AM New York";
			if (Reset == PscReset.Never) return "no reset";
			return "since 6 PM New York";
		}
		#endregion

		#region Candles
		protected override void OnBarUpdate()
		{
			if (CurrentBar < 0) return;
			if (IsFirstTickOfBar && CurrentBar >= 1) Finish(CurrentBar - 1);

			// The candle still forming: the CVD so far (this tick's own trade is added on the next update).
			double start = CurrentBar == 0 || StartsSession(CurrentBar) ? 0 : CvdCloseOf(CurrentBar - 1);
			long now = 0;
			lock (sync)
			{
				Candle c;
				if (candles.TryGetValue(CurrentBar, out c)) now = UseTickRule(c) ? c.DeltaT : c.DeltaQ;
			}
			Value[0] = start + now;
			if (StartsSession(CurrentBar)) PlotBrushes[0][0] = Brushes.Transparent;   // no line across the reset
		}

		private double CvdCloseOf(int bar)
		{
			double v;
			return cvdClose.TryGetValue(bar, out v) ? v : 0;
		}

		// A candle has closed: fix its CVD (close, high, low) and look for a divergence it confirms.
		private void Finish(int bar)
		{
			long delta = 0, hi = 0, lo = 0;
			lock (sync)
			{
				Candle c;
				if (candles.TryGetValue(bar, out c))
				{
					bool tick = UseTickRule(c);
					if (tick && c.Trades > 0) anyTickRule = true;
					delta = tick ? c.DeltaT : c.DeltaQ;
					hi = tick ? c.RunMaxT : c.RunMaxQ;      // both start at 0, the candle's open
					lo = tick ? c.RunMinT : c.RunMinQ;
					candles.Remove(bar);
				}
				finishedUpTo = bar;
			}
			double start = bar == 0 || StartsSession(bar) ? 0 : CvdCloseOf(bar - 1);
			cvdClose[bar] = start + delta;
			cvdHigh[bar] = start + hi;
			cvdLow[bar] = start + lo;
			int ago = CurrentBar - bar;
			Value[ago] = cvdClose[bar];
			if (StartsSession(bar)) PlotBrushes[0][ago] = Brushes.Transparent;

			// Only the recent candles are needed for swings.
			int old = bar - MaxBarsBetween - 2 * SwingStrength - 5;
			if (old >= 0) { cvdHigh.Remove(old); cvdLow.Remove(old); cvdClose.Remove(old); }

			if (ShowDivergences) FindDivergence(bar);
		}
		#endregion

		#region Divergences
		// The candle `SwingStrength` candles before `bar` is a swing high if its high is above the highs
		// of that many candles before it and not below those after it (mirrored for lows). Each swing is
		// compared with the previous swing of its kind in the same session, at most MaxBarsBetween apart.
		private void FindDivergence(int bar)
		{
			int n = SwingStrength, p = bar - n;
			if (p < n || !cvdHigh.ContainsKey(p)) return;
			double hp = Bars.GetHigh(p), lp = Bars.GetLow(p);
			bool isHigh = true, isLow = true;
			for (int k = 1; k <= n; k++)
			{
				if (!(hp > Bars.GetHigh(p - k) && hp >= Bars.GetHigh(p + k))) isHigh = false;
				if (!(lp < Bars.GetLow(p - k) && lp <= Bars.GetLow(p + k))) isLow = false;
			}
			if (isHigh)
			{
				Swing s = new Swing { Bar = p, Price = hp, Cvd = cvdHigh[p], Session = SessionOf(p) };
				Swing q = lastHigh;
				if (Comparable(q, s) && hp > q.Price + TickSize / 2 && s.Cvd < q.Cvd) Mark(q, s, true);
				lastHigh = s;
			}
			if (isLow)
			{
				Swing s = new Swing { Bar = p, Price = lp, Cvd = cvdLow[p], Session = SessionOf(p) };
				Swing q = lastLow;
				if (Comparable(q, s) && lp < q.Price - TickSize / 2 && s.Cvd > q.Cvd) Mark(q, s, false);
				lastLow = s;
			}
		}

		private bool Comparable(Swing q, Swing s)
		{
			if (q == null || s.Bar - q.Bar > MaxBarsBetween) return false;
			return Reset == PscReset.Never || q.Session == s.Session;   // a reset in between: the CVD values are not comparable
		}

		private void Mark(Swing q, Swing s, bool bearish)
		{
			System.Windows.Media.Brush brush = bearish ? BearBrush : BullBrush;
			lock (sync)
			{
				divs.Add(new Div { Bar1 = q.Bar, Bar2 = s.Bar, Cvd1 = q.Cvd, Cvd2 = s.Cvd, Bearish = bearish });
				if (divs.Count > 500) divs.RemoveAt(0);
			}
			if (MarkOnPriceChart)
			{
				string tag = "PSCVD_" + (bearish ? "Bear" : "Bull") + "_" + s.Bar;
				Draw.Line(this, tag, false, CurrentBar - q.Bar, q.Price, CurrentBar - s.Bar, s.Price, brush, DashStyleHelper.Dash, 2);
				double y = bearish ? s.Price + 6 * TickSize : s.Price - 6 * TickSize;
				Draw.Text(this, tag + "_t", false, bearish ? "CVD div (bearish)" : "CVD div (bullish)", CurrentBar - s.Bar, y, 0, brush,
					new SimpleFont("Arial", 9), System.Windows.TextAlignment.Center, Brushes.Transparent, Brushes.Transparent, 0);
			}
			if (AlertOnDivergence && State == State.Realtime)
			{
				string text = bearish
					? ": CVD divergence - price higher high " + Instrument.MasterInstrument.FormatPrice(s.Price) + ", CVD lower high (bearish warning)"
					: ": CVD divergence - price lower low " + Instrument.MasterInstrument.FormatPrice(s.Price) + ", CVD higher low (bullish warning)";
				Alert("PSCVD_" + (bearish ? "Bear" : "Bull"), Priority.Medium, Instrument.MasterInstrument.Name + text,
					System.IO.Path.Combine(NinjaTrader.Core.Globals.InstallDir, "sounds", "Alert2.wav"), 60, Brushes.Black, brush);
			}
		}
		#endregion

		#region Rendering
		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);
			if (RenderTarget == null || ChartBars == null || chartControl == null) return;

			List<Div> show;
			lock (sync) show = divs.Where(d => d.Bar2 >= ChartBars.FromIndex && d.Bar1 <= ChartBars.ToIndex).ToList();
			SharpDX.Direct2D1.Brush bull = null, bear = null, note = null;
			try
			{
				if (show.Count > 0)
				{
					bull = BullBrush.ToDxBrush(RenderTarget);
					bear = BearBrush.ToDxBrush(RenderTarget);
					foreach (Div d in show)
					{
						float x1 = chartControl.GetXByBarIndex(ChartBars, d.Bar1), x2 = chartControl.GetXByBarIndex(ChartBars, d.Bar2);
						float y1 = chartScale.GetYByValue(d.Cvd1), y2 = chartScale.GetYByValue(d.Cvd2);
						RenderTarget.DrawLine(new SharpDX.Vector2(x1, y1), new SharpDX.Vector2(x2, y2), d.Bearish ? bear : bull, 2f);
					}
				}

				// What the line is, and anything that limits it: one line under NinjaTrader's own panel label.
				if (noteFormat != null && ChartPanel != null && ChartControl != null && ChartControl.Properties.ChartText != null)
				{
					List<string> notes = new List<string> { "CVD " + ResetText() };
					if (Bars != null && !Bars.IsTickReplay) notes.Add("Tick Replay is off: the CVD starts when the chart loaded (Data Series > Tick Replay)");
					if (anyTickRule) notes.Add("tick rule used where the data has no real bid/ask");
					note = ChartControl.Properties.ChartText.ToDxBrush(RenderTarget);
					RenderTarget.DrawText(string.Join("  |  ", notes), noteFormat, new SharpDX.RectangleF(ChartPanel.X + 6, ChartPanel.Y + 22, 2000, 18), note);
				}
			}
			finally
			{
				if (bull != null) bull.Dispose();
				if (bear != null) bear.Dispose();
				if (note != null) note.Dispose();
			}
		}
		#endregion

		#region Properties
		[Display(Name = "Reset to zero", Description = "When the CVD starts again from zero: at the 6 PM New York session start (the whole trading day, Asia and London included), at the 9:30 AM New York open (the New York session only), or never.", Order = 1, GroupName = "1. CVD")]
		public PscReset Reset { get; set; }

		[Display(Name = "Aggressor", Description = "Auto: bid/ask at each trade, or the tick rule where the data has no real bid/ask. BidAsk / TickRule force one method.", Order = 2, GroupName = "1. CVD")]
		public PscAggressor Aggressor { get; set; }

		[Display(Name = "Show divergences", Description = "Price makes a higher swing high while the CVD makes a lower one (bearish), or a lower swing low while the CVD makes a higher one (bullish). Marked once the swing is confirmed, SwingStrength candles later.", Order = 1, GroupName = "2. Divergences")]
		public bool ShowDivergences { get; set; }

		[Display(Name = "Mark on the price chart", Description = "A dashed line joining the two swing highs (or lows) on the price chart, with 'CVD div'. The CVD panel always shows its own line.", Order = 2, GroupName = "2. Divergences")]
		public bool MarkOnPriceChart { get; set; }

		[Range(1, 20)]
		[Display(Name = "Swing strength (candles each side)", Description = "A swing high is higher than this many candles before it and not lower than this many after it, so it is confirmed (and marked) this many candles after the high.", Order = 3, GroupName = "2. Divergences")]
		public int SwingStrength { get; set; }

		[Range(2, 500)]
		[Display(Name = "Most candles between the two swings", Order = 4, GroupName = "2. Divergences")]
		public int MaxBarsBetween { get; set; }

		[Display(Name = "Alert on a divergence", Description = "A NinjaTrader alert with sound when a divergence is marked (live data only).", Order = 5, GroupName = "2. Divergences")]
		public bool AlertOnDivergence { get; set; }

		[XmlIgnore]
		[Display(Name = "Bullish divergence", Description = "The CVD line's own colour and width are under Plots.", Order = 1, GroupName = "3. Colours")]
		public System.Windows.Media.Brush BullBrush { get; set; }
		[Browsable(false)]
		public string BullBrushSerialize { get { return Serialize.BrushToString(BullBrush); } set { BullBrush = Serialize.StringToBrush(value); } }

		[XmlIgnore]
		[Display(Name = "Bearish divergence", Order = 2, GroupName = "3. Colours")]
		public System.Windows.Media.Brush BearBrush { get; set; }
		[Browsable(false)]
		public string BearBrushSerialize { get { return Serialize.BrushToString(BearBrush); } set { BearBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

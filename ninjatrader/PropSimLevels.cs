// PropSim Levels for NinjaTrader 8
// Session levels (incl. Asia), session VWAP with VARIS-style bands, pivots,
// swing support / resistance, trendlines, session fib, opening gaps (NWOG / NDOG),
// the daily levels file (levels with reasons, recap box, news times, alerts) and
// pasted levels. Labels sit in a column to the right of the last candle.
// Every feature can be switched on and off (settings or chart buttons).
// Drawing only: this indicator never places, changes or cancels orders.
//
// Install: copy this file to Documents\NinjaTrader 8\bin\Custom\Indicators\,
// open New > NinjaScript Editor, press F5, then add "PropSim Levels" to a chart.
// Source and instructions: https://github.com/webeasy2431-gif/trading-levels

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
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
	public enum PslVwapAnchor { SixPmNewYork, MidnightNewYork, SevenLondon, EightLondon, NineThirtyNewYork }
	public enum PslRiSource { Manual, DailyFileEstimate, ShowBoth }
	public enum PslNyOpen { Auto, EightTwentyNewYork, NineThirtyNewYork }
	public enum PslDdCentre { PreviousClose, Vwap }

	// VWAP sums from the full-size contract's 1-minute bars (GC on an MGC chart, NQ on MNQ, ...), read in time order up to
	// each closed chart candle. Free of NinjaTrader types so it can be tested on its own.
	public class PslFullSizeVwap
	{
		public int Next;                                  // next bar to read
		public double PV, V;                              // price x volume and volume since the VWAP anchor
		public double LastClose = double.NaN;             // close of the last bar read
		public DateTime LastTime = DateTime.MinValue;     // its time (bar end time)

		public void Reset() { PV = 0; V = 0; }
		public double Vwap { get { return V > 0 ? PV / V : double.NaN; } }

		// Read every bar whose time is at or before `upto`; bars after `anchor` go into the sums (typical price x volume).
		public void Advance(int count, Func<int, DateTime> time, Func<int, double> high, Func<int, double> low, Func<int, double> close,
			Func<int, double> volume, DateTime upto, DateTime anchor)
		{
			while (Next < count)
			{
				DateTime t = time(Next);
				if (t > upto) break;
				double c = close(Next);
				if (t > anchor)
				{
					double v = volume(Next);
					if (v > 0) { PV += (high(Next) + low(Next) + c) / 3.0 * v; V += v; }
				}
				LastClose = c; LastTime = t;
				Next++;
			}
		}

		// The full-size contract for a micro, or null (a full-size chart or another market uses its own VWAP).
		public static string RootFor(string root)
		{
			switch ((root ?? "").ToUpperInvariant())
			{
				case "MNQ": return "NQ";
				case "MES": return "ES";
				case "MYM": return "YM";
				case "M2K": return "RTY";
				case "MGC": return "GC";
				case "SIL": return "SI";
				case "MCL": return "CL";
				case "MBT": return "BTC";
				default: return null;
			}
		}
	}

	public class PropSimLevels : Indicator
	{
		#region Private state
		private TimeZoneInfo chartTz, nyTz, londonTz;
		private DateTime curDay = DateTime.MinValue;
		private int sessionStartBar = -1;
		private double dayHigh, dayLow, lastClose;
		private DateTime dayFirstNy;
		private bool prevValid;
		private double prevHigh, prevLow, prevClose;
		private DateTime asiaEndT, londonOpenT, nyEightT, orStartT, orEndT, sessionEndT, vwapAnchorT;
		private double asiaHigh, asiaLow; private bool asiaAny, asiaDone;
		private double londonOpenPrice; private bool londonOpenSet;
		private double lonRangeHigh, lonRangeLow; private bool lonRangeAny;
		private double orHigh, orLow; private bool orAny, orDone;
		private double cumPV, cumV; private bool vwapActive; private int vwapStartBar = -1;
		private DateTime lastNy;
		// DD band centre: the previous session's last price on this chart (5 PM New York close).
		private double ddCentre; private bool ddCentreValid;
		// VWAP +/- RI: the outer edge of the shaded zone (the DD lines themselves can be flat).
		private Series<double> zoneUp, zoneDn;
		// Full-size contract of the same month (GC 02-27 on an MGC 02-27 chart): VWAP and the DD centre come from its
		// 1-minute bars, the way the trader's lines are drawn. fullName null = not used on this chart.
		private string fullName;
		private PslFullSizeVwap full;
		private bool ddFromFull;              // ddCentre is the full-size contract's last price
		private bool vwapFromFull;            // the last closed candle's VWAP came from the full-size contract
		private bool fullEverData;            // the full-size series has sent at least one bar

		// Last closed bar's VWAP sums, so OnRender can extend VWAP and the bands to the forming candle.
		// FlatDd: the DD lines (plots 3 to 6) are flat, so they do not move with the live VWAP.
		// FromFull: the sums are the full-size contract's; FullNext = its first bar not in them yet.
		private class VwapSnap { public int Bar; public double CumPV, CumV, Vwap; public DateTime SessionEnd; public bool FlatDd; public bool FromFull; public int FullNext; }
		private volatile VwapSnap vwapSnap;

		// Opening gaps: last session's close to this session's 6 PM open (NDOG); Friday's close to Sunday's open (NWOG).
		// dayGaps holds every session's gap, oldest first (Sunday's too); dayGap is today's, if today began with one.
		private class Gap { public double Close, Open; public int Bar; public DateTime Day; }
		private readonly List<Gap> weekGaps = new List<Gap>();
		private readonly List<Gap> dayGaps = new List<Gap>();
		private Gap dayGap;
		private double sessionOpen; private bool sessionOpenValid; private int sessionOpenBar = -1;

		private class Swing { public int Bar; public double Price; public bool IsHigh; }
		private readonly List<Swing> swings = new List<Swing>();

		private class Lvl { public string Key; public string Label; public double Price; public string Note; public Brush Brush; public DashStyleHelper Dash; public bool Alert; public bool Estimate; }

		private class FileEvent { public DateTime Time; public string Title; public string Currency; public string Impact; public string Forecast; public bool InSession; }
		private class FileData
		{
			public string TradingDay; public string GeneratedAt;
			public List<Lvl> Levels = new List<Lvl>();
			public List<FileEvent> Events = new List<FileEvent>();
			public double RiEstimate; public double RiManual; public string RiManualDate;
			public string RecapSummary; public string RecapWrittenAt;
			public List<string> Watch = new List<string>();
		}
		private volatile FileData fileData;
		private string fileError;

		// The trader's own HP / MHP and risk intervals for this chart's market, read off his charts and logged
		// (daily/chart-levels.json). Nothing in it is worked out by us.
		private class TraderDay { public DateTime Day; public string Contract; public List<Lvl> Levels = new List<Lvl>(); }
		private class TraderData
		{
			public List<TraderDay> Days = new List<TraderDay>();
			public List<KeyValuePair<DateTime, double>> Ri = new List<KeyValuePair<DateTime, double>>();     // by day, oldest first
		}
		private volatile TraderData traderData;
		private string traderError;
		private TraderData riApplied;     // the file whose risk intervals the bands on the chart have
		private System.Threading.Timer fileTimer;
		private int downloading;

		private HashSet<string> drawnPrev = new HashSet<string>();
		private HashSet<string> drawnNow = new HashSet<string>();
		// One label per price: levels on the same price share it ("PD Low / Prev Week Low") instead of printing on top of each other.
		// Labels are drawn by OnRender in a column right of the last candle, stacked so they never overlap.
		private class LabelSlot
		{
			public string Labels; public double Price; public Brush Brush; public int StartBar;
			public int Plot = -1;               // VARIS band plot: the price follows the forming candle
			public double Slope = double.NaN;   // trendline: price changes per bar from RefBar
			public int RefBar;
			public double PriceAt(int bar) { return double.IsNaN(Slope) ? Price : Price + Slope * (bar - RefBar); }
		}
		private Dictionary<long, LabelSlot> labelsAt = new Dictionary<long, LabelSlot>();
		private List<LabelSlot> labelOrder = new List<LabelSlot>();
		private volatile List<LabelSlot> renderLabels = new List<LabelSlot>();
		private Brush[] origPlotBrushes;
		private SimpleFont recapFont;
		private volatile string recapText;   // recap / news box text; drawn in OnRender under the indicator-name line
		private SharpDX.DirectWrite.TextFormat labelFormat;
		private readonly Dictionary<Brush, SharpDX.Direct2D1.Brush> dxBrushes = new Dictionary<Brush, SharpDX.Direct2D1.Brush>();
		private System.Windows.Media.Color dxMadeFor;
		private bool renderErrorShown;

		// Levels broken: price far past a flat DD band (previous 5 PM close +/- RI). Index 0 = upper band, 1 = lower band.
		// Far: furthest past the band since the session started, or since price last came back to the band after a warning.
		private readonly double[] brkFar = new double[2];
		private readonly int[] brkCrossBar = new int[] { -1, -1 };   // first bar of this move past the band
		private readonly int[] brkWarnBar = new int[] { -1, -1 };    // bar the warning started; -1 = no warning
		private readonly int[] brkAlerted = new int[2];              // alert steps already given for this break (one bit each)
		// What OnRender needs, copied after each closed bar (OnRender runs on another thread).
		private class BreakSnap
		{
			public int Bar; public double Ri; public DateTime SessionEnd;
			public double[] Band = new double[2], Far = new double[2];
			public int[] CrossBar = new int[2], WarnBar = new int[2];
			public DateTime[] CrossTime = new DateTime[2];
		}
		private volatile BreakSnap breakSnap;

		// NinjaTrader switches an indicator off, taking everything it drew with it, when an error gets out of its code.
		// So errors are caught, written to the Log tab once each, and shown in the info box until the next clean pass.
		private readonly object drawSync = new object();             // one pass at a time: candle closes, the file timer, the toolbar list
		private readonly HashSet<string> problemsLogged = new HashSet<string>();
		private string problemNow;

		private NinjaTrader.Gui.Chart.Chart chartWindow;
		private System.Windows.Controls.Button menuButton;   // "PropSim" toolbar button with the show / hide list
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "Session levels, VWAP with VARIS-style bands, support / resistance, trendlines and the daily levels file. Drawing only.";
				Name = "PropSim Levels";
				Calculate = Calculate.OnBarClose;
				IsOverlay = true;
				DisplayInDataBox = true;
				DrawOnPricePanel = true;
				PaintPriceMarkers = true;
				IsSuspendedWhileInactive = false;   // keep working on hidden tabs and minimized charts: alerts need it, and nothing has to catch up later
				MaximumBarsLookBack = MaximumBarsLookBack.Infinite;

				// 1. Features
				ShowSessionLevels = true; ShowLondonRange = false; ShowNyOpeningRange = true;
				ShowVwap = true; ShowVarisBands = true; ShowPivots = false;
				ShowSupportResistance = true; ShowTrendlines = true; ShowFib = false;
				ShowFileLevels = true; ShowRecap = true; ShowNews = true; ShowPasteLevels = true;
				EnableAlerts = true; ShowChartButtons = true; ShowGaps = true;
				ShowTraderLevels = true; UseTraderRi = true;

				// 2. VARIS risk interval by product family (the trader's panels: NQ and gold for trading day 11 Dec 2026,
				// the others for 10 Dec, the last day he updated them)
				RiNq = 287.25; RiEs = 68.75; RiGc = 30.2; RiCl = 1.04; RiSi = 0.495; RiVix = 4.25;
				RiYm = 423; RiRty = 59.6; RiBtc = 1655; RiNg = 0.043; Ri6E = 0; Ri6B = 0; Ri6J = 0;
				RiOther = 5; ForceOther = false; MarginDivisor = 7.276;
				VixSymbol = "VX 12-26";
				VwapAnchor = PslVwapAnchor.SixPmNewYork;
				FullSizeVwap = true;
				ShowInnerBands = true; ShowDdBands = true; ShowThirdBands = true; ShowZoneShading = true; ShowBandLabels = true;
				RiSource = PslRiSource.Manual;
				DdCentre = PslDdCentre.PreviousClose;

				// Levels
				NyOpenTime = PslNyOpen.Auto;
				PasteLevels = "";
				SwingStrength = 5; SrMaxLevels = 6; SrToleranceAtr = 0.25; SrLookbackBars = 600;
				TrendBreakTicks = 2;
				FibLevels = "0, 0.5, 1";
				WeekGapsToShow = 2;
				DayGapsToShow = 3;
				ShowGapMid = true;
				LabelFontSize = 12;
				LiveBands = true;

				// Daily file
				FileUrl = "https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/daily/latest.json";
				TraderFileUrl = "https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/daily/chart-levels.json";
				RefreshMinutes = 10;
				NewsShadeMinutes = 5;
				AlertTicks = 8;
				AlertSound = "Alert2.wav";
				FileCheckTicks = 8;

				// Colours
				SessionBrush = Brushes.Goldenrod;
				FileBrush = Brushes.DeepSkyBlue;
				PasteBrush = Brushes.Orchid;
				SrBrush = Brushes.SlateGray;
				TrendBrush = Brushes.LightSeaGreen;
				FibBrush = Brushes.Silver;
				NewsBrush = Brushes.OrangeRed;
				ZoneBrush = Brushes.SteelBlue;
				RecapBackBrush = Brushes.Black;
				GapBrush = Brushes.MediumPurple;
				MhpBrush = Frozen(255, 167, 38);     // the trader's colours: MHP orange, HP teal
				HpBrush = Frozen(112, 202, 188);

				// Levels broken warning
				WarnLevelsBroken = true; WarnAtRi = 0.5; BrokenAlert = true;
				BrokenBrush = Frozen(220, 38, 38);

				AddPlot(new Stroke(Brushes.HotPink, 2), PlotStyle.Line, "VWAP");
				AddPlot(new Stroke(Brushes.SteelBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "Inner upper");
				AddPlot(new Stroke(Brushes.SteelBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "Inner lower");
				AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Line, "DD Band upper");
				AddPlot(new Stroke(Brushes.DodgerBlue, 2), PlotStyle.Line, "DD Band lower");
				AddPlot(new Stroke(Brushes.Gray, DashStyleHelper.Dash, 1), PlotStyle.Line, "DD Band upper (est.)");
				AddPlot(new Stroke(Brushes.Gray, DashStyleHelper.Dash, 1), PlotStyle.Line, "DD Band lower (est.)");
				AddPlot(new Stroke(Brushes.CadetBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "1/3 upper");
				AddPlot(new Stroke(Brushes.CadetBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "1/3 lower");
				AddPlot(new Stroke(Brushes.CadetBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "2/3 upper");
				AddPlot(new Stroke(Brushes.CadetBlue, DashStyleHelper.Dot, 1), PlotStyle.Line, "2/3 lower");
			}
			else if (State == State.Configure)
			{
				IsSuspendedWhileInactive = false;   // also for charts saved with an older version
				// The full-size contract of this chart's month as 1-minute bars, for VWAP and the DD centre.
				fullName = null;
				string fr = FullSizeVwap && Instrument != null ? PslFullSizeVwap.RootFor(Instrument.MasterInstrument.Name) : null;
				string root = fr != null ? Instrument.MasterInstrument.Name : null;
				if (fr != null && Instrument.FullName != null && Instrument.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase))
				{
					string name = fr + Instrument.FullName.Substring(root.Length);
					try
					{
						if (NinjaTrader.Cbi.Instrument.GetInstrument(name) != null)
						{
							AddDataSeries(name, BarsPeriodType.Minute, 1);
							fullName = name;
						}
					}
					catch (Exception ex)
					{
						fullName = null;
						Print("PropSim Levels: could not load " + name + " (" + ex.Message + "); VWAP is worked out from this chart.");
					}
				}
			}
			else if (State == State.DataLoaded)
			{
				full = fullName != null && BarsArray.Length > 1 ? new PslFullSizeVwap() : null;
				chartTz = Core.Globals.GeneralOptions.TimeZoneInfo;
				nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
				londonTz = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
				recapFont = new SimpleFont("Arial", 11);
				origPlotBrushes = new Brush[Plots.Length];
				for (int i = 0; i < Plots.Length; i++) origPlotBrushes[i] = Plots[i].Brush;
				zoneUp = new Series<double>(this, MaximumBarsLookBack.Infinite);
				zoneDn = new Series<double>(this, MaximumBarsLookBack.Infinite);
				StartFileTimer();
			}
			else if (State == State.Historical)
			{
				if (ChartControl != null && ShowChartButtons) AddButtons();
			}
			else if (State == State.Terminated)
			{
				if (fileTimer != null) { fileTimer.Dispose(); fileTimer = null; }
				RemoveButtons();
				DisposeDx();
				if (labelFormat != null) { labelFormat.Dispose(); labelFormat = null; }
			}
		}

		#region Time helpers
		private DateTime ToZone(DateTime chartTime, TimeZoneInfo zone)
		{
			return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(chartTime, DateTimeKind.Unspecified), chartTz, zone);
		}

		// A clock time on a date in `zone`, as chart time.
		private DateTime At(DateTime date, double hours, TimeZoneInfo zone)
		{
			DateTime local = DateTime.SpecifyKind(date.Date.AddHours(hours), DateTimeKind.Unspecified);
			return TimeZoneInfo.ConvertTime(local, zone, chartTz);
		}

		// CME trading day: 6 PM New York (previous evening) to 5 PM New York. Weekend sessions belong to Monday.
		private DateTime TradingDayOf(DateTime ny)
		{
			DateTime d = ny.Date;
			if (ny.TimeOfDay >= TimeSpan.FromHours(18)) d = d.AddDays(1);
			if (d.DayOfWeek == DayOfWeek.Saturday) d = d.AddDays(2);
			else if (d.DayOfWeek == DayOfWeek.Sunday) d = d.AddDays(1);
			return d;
		}

		private bool IsIndexProduct()
		{
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			return r == "NQ" || r == "MNQ" || r == "ES" || r == "MES" || r == "YM" || r == "MYM" || r == "RTY" || r == "M2K" || r == "EMD" || r == "NKD";
		}
		#endregion

		#region Risk interval
		private double pastedRi;   // "RI 291.75" in the paste box overrides the panel value for this chart
		private double pastedMargin;   // "MARGIN 42557": CME's long maintenance margin in dollars, when no RI is pasted
		private bool riFromMargin;     // pastedRi was worked out from pastedMargin

		// The setting for this chart's market. `family` is its name in the settings, or null for "Other".
		private double SettingRi(out string family)
		{
			family = null;
			if (ForceOther) return RiOther;
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			switch (r)
			{
				case "NQ": case "MNQ": family = "NQ / MNQ (Nasdaq 100)"; return RiNq;
				case "ES": case "MES": family = "ES / MES (S&P 500)"; return RiEs;
				case "GC": case "MGC": family = "GC / MGC (Gold)"; return RiGc;
				case "CL": case "MCL": case "QM": family = "CL / MCL (Crude Oil)"; return RiCl;
				case "SI": case "SIL": family = "SI / SIL (Silver)"; return RiSi;
				case "VX": case "VXM": family = "VIX (Volatility Index)"; return RiVix;
				case "YM": case "MYM": family = "YM / MYM (Dow Jones)"; return RiYm;
				case "RTY": case "M2K": family = "RTY / M2K (Russell 2000)"; return RiRty;
				case "BTC": case "MBT": family = "BTC (Bitcoin)"; return RiBtc;
				case "NG": case "QG": family = "NG (Natural Gas)"; return RiNg;
				case "6E": case "M6E": family = "6E / M6E (Euro)"; return Ri6E;
				case "6B": case "M6B": family = "6B / M6B (Pound)"; return Ri6B;
				case "6J": case "MJY": family = "6J / MJY (Yen)"; return Ri6J;
				default: return RiOther;
			}
		}

		// A pasted RI under half or over twice this market's own setting is not used: it was almost certainly
		// copied from another market's chart (Nasdaq's 295.22 on gold, whose setting is 29.1). "Other" markets
		// have no setting of their own, so a pasted RI is always used there.
		private bool PastedRiUsable()
		{
			if (pastedRi <= 0) return false;
			string family; double set = SettingRi(out family);
			return family == null || set <= 0 || (pastedRi >= set / 2 && pastedRi <= set * 2);
		}

		// Pasted, else the trader's from the levels log, else the setting.
		private double ManualRi(DateTime day, TraderData d)
		{
			if (PastedRiUsable()) return pastedRi;
			DateTime of;
			double t = TraderRi(day, d, out of);
			if (t > 0) return t;
			string family; return SettingRi(out family);
		}

		// The trader's RI for a trading day: that day's, or his last one before it (`of` = its day). 0 = none. One under
		// half or over twice this market's setting is not used, as for a pasted one.
		private double TraderRi(DateTime day, TraderData d, out DateTime of)
		{
			of = DateTime.MinValue;
			if (!UseTraderRi || ForceOther || d == null) return 0;
			double ri = 0;
			foreach (KeyValuePair<DateTime, double> kv in d.Ri)
			{
				if (kv.Key > day) break;
				of = kv.Key; ri = kv.Value;
			}
			string family; double set = SettingRi(out family);
			return set > 0 && (ri < set / 2 || ri > set * 2) ? 0 : ri;
		}

		// Where the RI the bands use comes from, for the info box.
		private string RiSourceText()
		{
			if (RiSource == PslRiSource.DailyFileEstimate && FileRi() > 0) return "daily file estimate";
			if (PastedRiUsable()) return riFromMargin ? MarginText() : "pasted";
			DateTime of;
			if (TraderRi(curDay, traderData, out of) > 0)
				return of == curDay ? "the trader's for " + DayText(of) : "the trader's last, for " + DayText(of) + "; none logged yet for " + DayText(curDay);
			string family; SettingRi(out family);
			return (family ?? "Other instrument") + " setting";
		}

		// The RI the bands use: the daily file's estimate when chosen and available, otherwise the manual / pasted value.
		private double RiInUse() { return RiFor(curDay, traderData); }

		private double RiFor(DateTime day, TraderData d)
		{
			double est = FileRi();
			return RiSource == PslRiSource.DailyFileEstimate && est > 0 ? est : ManualRi(day, d);
		}

		// The levels log arrives after the chart has drawn its history, and a new RI arrives during the session. Give every
		// candle already on the chart the RI of its own trading day, so the bands never step where the file came in.
		private void ApplyTraderRi()
		{
			TraderData d = traderData, was = riApplied;
			if (d == null || d == was) return;
			riApplied = d;
			if (was != null && was.Ri.SequenceEqual(d.Ri)) return;
			bool today = false;
			for (int a = 0; a <= CurrentBar; a++)
			{
				if (!zoneUp.IsValidDataPoint(a) || !zoneDn.IsValidDataPoint(a)) continue;
				double vwap = (zoneUp[a] + zoneDn[a]) / 2.0, had = (zoneUp[a] - zoneDn[a]) / 2.0;
				double ri = RiFor(TradingDayOf(ToZone(Time[a], nyTz)), d);
				if (ri <= 0 || Math.Abs(ri - had) < 1e-9) continue;
				zoneUp[a] = vwap + ri; zoneDn[a] = vwap - ri;
				MoveBands(1, a, vwap, 0.5 * ri);
				if (Values[3].IsValidDataPoint(a) && Values[4].IsValidDataPoint(a)) MoveBands(3, a, (Values[3][a] + Values[4][a]) / 2.0, ri);
				MoveBands(7, a, vwap, ri / 3.0);
				MoveBands(9, a, vwap, 2.0 * ri / 3.0);
				if (CurrentBar - a >= sessionStartBar) today = true;
			}
			if (today) ReplayBreak();
		}

		// An upper / lower pair of band plots, where it is drawn.
		private void MoveBands(int upper, int barsAgo, double mid, double half)
		{
			if (Values[upper].IsValidDataPoint(barsAgo)) Values[upper][barsAgo] = mid + half;
			if (Values[upper + 1].IsValidDataPoint(barsAgo)) Values[upper + 1][barsAgo] = mid - half;
		}

		// The daily file currently estimates NQ / MNQ only.
		private double FileRi()
		{
			FileData f = fileData;
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			if (f == null || (r != "NQ" && r != "MNQ")) return 0;
			return f.RiEstimate;
		}
		#endregion

		private string lastPaste;
		private List<string> pasteSkipped = new List<string>();   // pasted levels not drawn, for the info box

		private void ReadPastedRi()
		{
			if (PasteLevels == lastPaste) return;
			lastPaste = PasteLevels;
			pastedRi = 0; pastedMargin = 0; riFromMargin = false;
			if (string.IsNullOrWhiteSpace(PasteLevels)) return;
			pastedRi = PastedNumber(@"RI");
			pastedMargin = PastedNumber(@"MARGIN");
			// No RI pasted: work it out from CME's long maintenance margin the way the trader's numbers come out
			// (margin / dollars per point / 7.276, rounded to the tick). A pasted RI always wins.
			if (pastedRi <= 0 && pastedMargin > 0 && MarginDivisor > 0)
			{
				double pv = Instrument.MasterInstrument.PointValue;
				if (pv > 0)
				{
					pastedRi = Instrument.MasterInstrument.RoundToTickSize(pastedMargin / pv / MarginDivisor);
					riFromMargin = pastedRi > 0;
				}
			}
		}

		// The number after a label in the paste box ("RI 292.5", "MARGIN 42,557", "MARGIN: $42557"), or 0.
		private double PastedNumber(string label)
		{
			Match m = Regex.Match(PasteLevels, @"(?i)(?:^|[,;\n|])\s*" + label + @"\s*[:=]?\s*\$?\s*([0-9][0-9,]*\.?[0-9]*)");
			double v;
			return m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 ? v : 0;
		}

		private string MarginText()
		{
			return string.Format(CultureInfo.InvariantCulture, "pasted margin ${0:#,0} / ${1:0.##} a point / {2}",
				pastedMargin, Instrument.MasterInstrument.PointValue, MarginDivisor);
		}

		protected override void OnBarUpdate()
		{
			if (BarsInProgress != 0) return;     // the full-size series is read from here, bar by bar (FullAdvance)
			// The waits are limited, so two passes can never hold each other up for good.
			bool mine = false;
			try
			{
				Monitor.TryEnter(drawSync, 2000, ref mine);
				problemNow = null;
				Part("candle update", UpdateBar);
				// Only draw once the chart has caught up; earlier candles only update the numbers.
				if (mine && CurrentBar >= 1 && (State == State.Realtime || CurrentBar >= Count - 2)) DrawPass();
			}
			finally { if (mine) Monitor.Exit(drawSync); }
		}

		// Run one part of the work. An error in it is reported and the rest carries on.
		private bool Part(string what, Action work)
		{
			try { work(); return true; }
			catch (Exception e) { Problem(what, e); return false; }
		}

		private void Problem(string what, Exception e)
		{
			string msg = what + ": " + e.GetType().Name + ": " + e.Message;
			if (problemNow == null) problemNow = msg;
			if (problemsLogged.Count >= 20 || !problemsLogged.Add(msg)) return;
			try { Log("PropSim Levels (" + (Instrument != null ? Instrument.FullName : "?") + ") carried on after an error in " + msg + " " + e.StackTrace, LogLevel.Warning); }
			catch (Exception) { }
		}

		private void DrawPass()
		{
			Part("the trader's risk interval", ApplyTraderRi);
			// Something went wrong part way: also remember what this pass did draw, so the next clean pass can remove it.
			if (!Part("drawing", DrawAll)) drawnPrev.UnionWith(drawnNow);
			if (problemNow != null)
				recapText = Wrap("PropSim Levels hit an error and carried on; some lines may be missing until the next candle. Details: Control Center, Log tab. (" + problemNow + ")", 70)
					+ (string.IsNullOrEmpty(recapText) ? "" : Environment.NewLine + recapText);
		}

		private void UpdateBar()
		{
			ReadPastedRi();
			if (CurrentBar < 1) return;
			DateTime ny = ToZone(Time[0], nyTz);
			DateTime td = TradingDayOf(ny);
			if (td != curDay) RollDay(td, ny);

			// Day high / low / close.
			dayHigh = Math.Max(dayHigh, High[0]); dayLow = Math.Min(dayLow, Low[0]); lastClose = Close[0];

			// Asian range: session start to 07:00 London.
			if (Time[0] <= asiaEndT) { if (!asiaAny) { asiaHigh = High[0]; asiaLow = Low[0]; asiaAny = true; } else { asiaHigh = Math.Max(asiaHigh, High[0]); asiaLow = Math.Min(asiaLow, Low[0]); } }
			else asiaDone = asiaAny;
			// London open price (08:00 London).
			if (!londonOpenSet && Time[0] > londonOpenT) { londonOpenPrice = Open[0]; londonOpenSet = true; }
			// London session range: 07:00 London to 08:00 New York.
			if (Time[0] > asiaEndT && Time[0] <= nyEightT)
			{
				if (!lonRangeAny) { lonRangeHigh = High[0]; lonRangeLow = Low[0]; lonRangeAny = true; }
				else { lonRangeHigh = Math.Max(lonRangeHigh, High[0]); lonRangeLow = Math.Min(lonRangeLow, Low[0]); }
			}
			// New York opening range: 30 minutes from 9:30 (indices) or 8:20 (others).
			if (Time[0] > orStartT && Time[0] <= orEndT)
			{
				if (!orAny) { orHigh = High[0]; orLow = Low[0]; orAny = true; }
				else { orHigh = Math.Max(orHigh, High[0]); orLow = Math.Min(orLow, Low[0]); }
			}
			if (Time[0] >= orEndT && orAny) orDone = true;

			UpdateVwap();
			UpdateBreak();
			UpdateSwings();

			lastNy = ny;
		}

		private void RollDay(DateTime td, DateTime ny)
		{
			// Opening gaps. Only when this session's first bar came in the first hour after the 6 PM open,
			// the chart holds the previous session, trading really stopped in between (30+ minutes, so not a
			// 24-hour market) and no more than a weekend / holiday passed.
			bool atOpen = ny.TimeOfDay >= TimeSpan.FromHours(18) && ny.TimeOfDay <= TimeSpan.FromHours(19);
			sessionOpenValid = atOpen;
			sessionOpen = Open[0]; sessionOpenBar = CurrentBar;
			dayGap = null;
			double breakHours = (ny - lastNy).TotalHours;
			if (atOpen && curDay != DateTime.MinValue && sessionStartBar >= 0 && breakHours >= 0.5 && breakHours <= 80)
			{
				Gap g = new Gap { Close = lastClose, Open = Open[0], Bar = CurrentBar, Day = ny.Date };
				dayGap = g;
				dayGaps.Add(g);
				if (dayGaps.Count > 12) dayGaps.RemoveAt(0);
				if (ny.DayOfWeek == DayOfWeek.Sunday)
				{
					weekGaps.Add(g);
					if (weekGaps.Count > 8) weekGaps.RemoveAt(0);
				}
			}

			if (curDay != DateTime.MinValue && sessionStartBar >= 0)
			{
				// A full day: the first bar came within two hours of the 6 PM open.
				prevValid = dayFirstNy.TimeOfDay >= TimeSpan.FromHours(18) && dayFirstNy.TimeOfDay <= TimeSpan.FromHours(20)
					|| (dayFirstNy.DayOfWeek == DayOfWeek.Sunday && dayFirstNy.TimeOfDay >= TimeSpan.FromHours(18));
				prevHigh = dayHigh; prevLow = dayLow; prevClose = lastClose;
			}
			// DD band centre: the previous session's last price. Only when that session is on the chart and no
			// more than a weekend / holiday passed since its last bar (otherwise a day of data is missing).
			// With the full-size contract: its last price before the 5 PM close, when its bars reach the end of that
			// session (within 30 minutes of this chart's last candle); otherwise this chart's.
			bool fullOk = false;
			if (full != null && curDay != DateTime.MinValue)
			{
				FullAdvance(sessionEndT < Time[0] ? sessionEndT : Time[0]);
				fullOk = full.LastTime != DateTime.MinValue && full.LastTime <= sessionEndT && full.LastTime >= Time[1].AddMinutes(-30) && !double.IsNaN(full.LastClose);
			}
			ddCentreValid = curDay != DateTime.MinValue && sessionStartBar >= 0 && breakHours >= 0 && breakHours <= 80;
			ddFromFull = ddCentreValid && fullOk;
			ddCentre = !ddCentreValid ? 0 : ddFromFull ? full.LastClose : lastClose;
			curDay = td;
			sessionStartBar = CurrentBar;
			dayFirstNy = ny;
			dayHigh = High[0]; dayLow = Low[0];
			DateTime prevDate = td.AddDays(-1);
			asiaEndT = At(td, 7, londonTz);
			londonOpenT = At(td, 8, londonTz);
			nyEightT = At(td, 8, nyTz);
			bool index = NyOpenTime == PslNyOpen.NineThirtyNewYork || (NyOpenTime == PslNyOpen.Auto && IsIndexProduct());
			orStartT = At(td, index ? 9.5 : 8 + 20.0 / 60, nyTz);
			orEndT = orStartT.AddMinutes(30);
			sessionEndT = At(td, 17, nyTz);
			switch (VwapAnchor)
			{
				case PslVwapAnchor.MidnightNewYork: vwapAnchorT = At(td, 0, nyTz); break;
				case PslVwapAnchor.SevenLondon: vwapAnchorT = At(td, 7, londonTz); break;
				case PslVwapAnchor.EightLondon: vwapAnchorT = At(td, 8, londonTz); break;
				case PslVwapAnchor.NineThirtyNewYork: vwapAnchorT = At(td, 9.5, nyTz); break;
				default: vwapAnchorT = At(prevDate, 18, nyTz); break;
			}
			asiaAny = asiaDone = false; londonOpenSet = false; lonRangeAny = false; orAny = orDone = false;
			vwapActive = false; cumPV = 0; cumV = 0;
			for (int i = 0; i < 2; i++) { brkFar[i] = 0; brkCrossBar[i] = -1; brkWarnBar[i] = -1; brkAlerted[i] = 0; }
			breakSnap = null;
		}

		#region Levels broken
		// How often price came back to a DD band the same session once it had been this far past it. Our study on
		// 1-minute data, January 2022 to December 2026: each session's first touch of each band (previous 5 PM close
		// +/- RI, with RI = 1.1% of price for NQ and 1.0% for ES, the trader's ratios in December 2026), then how far
		// price went past the band and whether it traded back to the band before 5 PM. NQ: 1,193 sessions, 848 touches;
		// ES: 1,258 sessions, 615 touches.
		private static readonly double[] BrkSteps = { 0.25, 0.5, 0.75, 1.0, 1.5, 2.0 };
		private static readonly int[] BrkNqPct = { 70, 49, 36, 29, 19, 14 }, BrkNqN = { 640, 475, 352, 261, 141, 83 };
		private static readonly int[] BrkEsPct = { 64, 44, 33, 23, 13, 10 }, BrkEsN = { 452, 313, 223, 145, 78, 51 };

		// The study that fits this chart: "NQ" (NQ / MNQ), "ES" (ES / MES), or null (no study for this market).
		private string BrkMarket(out int[] pct, out int[] n)
		{
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			if (r == "NQ" || r == "MNQ") { pct = BrkNqPct; n = BrkNqN; return "NQ"; }
			if (r == "ES" || r == "MES") { pct = BrkEsPct; n = BrkEsN; return "ES"; }
			pct = null; n = null; return null;
		}

		// The largest study step price has reached (0.5 for 0.62 RI past the band), or -1 below the first step.
		private static int BrkStep(double farRi)
		{
			int k = -1;
			for (int i = 0; i < BrkSteps.Length; i++) if (farRi >= BrkSteps[i] - 1e-9) k = i;
			return k;
		}

		// After each closed bar: how far past each DD band price has gone, when a warning starts and when it ends.
		// Kept up to date even while the warning is switched off, so switching it on shows the session so far.
		private void UpdateBreak() { BreakStep(0, false); }

		// This session again from its first candle, after its RI changed. No alerts for what already happened.
		private void ReplayBreak()
		{
			if (sessionStartBar < 0) return;
			for (int i = 0; i < 2; i++) { brkFar[i] = 0; brkCrossBar[i] = -1; brkWarnBar[i] = -1; brkAlerted[i] = 0; }
			for (int a = CurrentBar - sessionStartBar; a >= 0; a--) BreakStep(a, true);
		}

		private void BreakStep(int ago, bool quiet)
		{
			int bar = CurrentBar - ago;
			double ri = RiInUse();
			if (DdCentre != PslDdCentre.PreviousClose || !ddCentreValid || ri <= 0 || sessionStartBar < 0)
			{
				breakSnap = null;
				return;
			}
			BreakSnap snap = new BreakSnap { Bar = bar, Ri = ri, SessionEnd = sessionEndT };
			for (int s = 0; s < 2; s++)
			{
				int dir = s == 0 ? 1 : -1;
				double band = ddCentre + dir * ri;
				double past = dir > 0 ? High[ago] - band : band - Low[ago];      // > 0: this bar traded past the band
				bool touched = (dir > 0 ? Low[ago] - band : band - High[ago]) <= 0;    // this bar traded at or inside the band
				if (brkWarnBar[s] >= 0 && bar > brkWarnBar[s] && touched)
				{
					// Back at the band: the warning ends. Another one (and its alerts) needs a new move this far past it.
					brkFar[s] = 0; brkCrossBar[s] = -1; brkWarnBar[s] = -1; brkAlerted[s] = 0;
				}
				else
				{
					if (past > 0)
					{
						if (brkCrossBar[s] < 0) brkCrossBar[s] = bar;
						brkFar[s] = Math.Max(brkFar[s], past);
					}
					if (brkWarnBar[s] < 0 && brkFar[s] / ri >= WarnAtRi - 1e-9) brkWarnBar[s] = bar;
					if (brkWarnBar[s] >= 0) BreakAlerts(s, band, brkFar[s], ri, quiet);
				}
				snap.Band[s] = band; snap.Far[s] = brkFar[s]; snap.CrossBar[s] = brkCrossBar[s]; snap.WarnBar[s] = brkWarnBar[s];
				snap.CrossTime[s] = brkCrossBar[s] >= 0 ? Time[CurrentBar - brkCrossBar[s]] : DateTime.MinValue;
			}
			breakSnap = snap;
		}

		// One alert when the warning starts, and one more each time price gets 1 RI and 2 RI past the band; each once per
		// break (a new break after price came back to the band alerts again). Steps passed while the chart was loading
		// history are marked as given without an alert.
		private void BreakAlerts(int s, double band, double far, double ri, bool quiet)
		{
			double[] at = { WarnAtRi, 1.0, 2.0 };
			int top = -1;
			for (int k = 0; k < at.Length; k++) if (far / ri >= at[k] - 1e-9 && (k == 0 || at[k] > WarnAtRi + 1e-9)) top = k;
			if (top < 0) return;
			int mask = (1 << (top + 1)) - 1;
			if ((brkAlerted[s] & (1 << top)) != 0) return;
			brkAlerted[s] |= mask;
			if (quiet || State != State.Realtime || !BrokenAlert || !WarnLevelsBroken) return;
			BreakSnap one = new BreakSnap { Ri = ri };
			one.Band[s] = band;
			string msg = Instrument.MasterInstrument.Name + ": " + BreakHeadline(one, s, far) + BreakStatSentence(far / ri, s);
			string sound = Path.Combine(Core.Globals.InstallDir, "sounds", AlertSound ?? "Alert2.wav");
			Alert("PSL_BRK" + s + "_" + top, Priority.High, msg, sound, 60, BrokenBrush, Brushes.White);
		}

		// "LEVELS BROKEN: 0.62 RI (180.25 pts) below the lower DD Band 25,911.00."
		private string BreakHeadline(BreakSnap b, int s, double far)
		{
			double pts = Instrument.MasterInstrument.RoundToTickSize(far);
			return string.Format(CultureInfo.InvariantCulture, "LEVELS BROKEN: {0:0.00} RI ({1} pts) {2} the {3} DD Band {4}.",
				far / b.Ri, Instrument.MasterInstrument.FormatPrice(pts), s == 0 ? "above" : "below", s == 0 ? "upper" : "lower",
				Instrument.MasterInstrument.FormatPrice(b.Band[s]));
		}

		// " Once 0.5 RI past, NQ came back to the band the same session 49% of the time." (empty with no study)
		private string BreakStatSentence(double farRi, int s)
		{
			int[] pct, n;
			string m = BrkMarket(out pct, out n);
			int k = BrkStep(farRi);
			if (m == null || k < 0) return "";
			return string.Format(CultureInfo.InvariantCulture, " Once {0} RI past, {1} came back to the band the same session {2}% of the time.",
				BrkSteps[k].ToString("0.##", CultureInfo.InvariantCulture), m, pct[k]);
		}

		// The info box line: where, since when, and the study's numbers for this step and the next one.
		private string BreakInfoLine(BreakSnap b, int s)
		{
			double far = b.Far[s], farRi = far / b.Ri;
			StringBuilder sb = new StringBuilder(BreakHeadline(b, s, far).Replace("LEVELS BROKEN: ", "LEVELS BROKEN: furthest "));
			if (b.CrossTime[s] != DateTime.MinValue)
				sb.Append(" Past the band since " + ToZone(b.CrossTime[s], nyTz).ToString("h:mm tt", CultureInfo.InvariantCulture) + " New York.");
			int[] pct, n;
			string m = BrkMarket(out pct, out n);
			int k = BrkStep(farRi);
			if (m != null && k >= 0)
			{
				sb.AppendFormat(CultureInfo.InvariantCulture, " {0} 2022-26: once {1} RI past a DD band ({2} times), back to the band the same session {3}%",
					m, BrkSteps[k].ToString("0.##", CultureInfo.InvariantCulture), n[k], pct[k]);
				if (k + 1 < BrkSteps.Length)
					sb.AppendFormat(CultureInfo.InvariantCulture, "; once {0} RI past ({1}), {2}%", BrkSteps[k + 1].ToString("0.##", CultureInfo.InvariantCulture), n[k + 1], pct[k + 1]);
				sb.Append('.');
			}
			else if (m == null) sb.Append(" (No study for this market; the NQ and ES numbers are in the README.)");
			sb.Append(" Ends when price trades back to the band.");
			return sb.ToString();
		}

		// The side to warn about now, including the candle that is still forming: -1 = none. `far` = furthest past it.
		private int BreakNow(BreakSnap b, out double far)
		{
			far = 0;
			if (b == null || !WarnLevelsBroken) return -1;
			Bars mb = BarsArray[0];     // the chart's bars (with a second series, Bars can be the other one here)
			int f = mb.Count - 1;
			bool forming = State == State.Realtime && f == b.Bar + 1 && mb.GetTime(f) <= b.SessionEnd;
			int side = -1; double best = 0;
			for (int s = 0; s < 2; s++)
			{
				double x = b.Far[s];
				if (forming) x = Math.Max(x, s == 0 ? mb.GetHigh(f) - b.Band[s] : b.Band[s] - mb.GetLow(f));
				bool on = b.WarnBar[s] >= 0 || x / b.Ri >= WarnAtRi - 1e-9;
				if (on && x / b.Ri > best) { best = x / b.Ri; side = s; far = x; }
			}
			return side;
		}
		#endregion

		// Read the full-size contract's bars up to `upto` (bar times are bar end times, as on the chart).
		private void FullAdvance(DateTime upto)
		{
			if (full == null || BarsArray.Length < 2) return;
			Bars fb = BarsArray[1];
			full.Advance(fb.Count, i => fb.GetTime(i), i => fb.GetHigh(i), i => fb.GetLow(i), i => fb.GetClose(i), i => fb.GetVolume(i), upto, vwapAnchorT);
			if (full.LastTime != DateTime.MinValue) fullEverData = true;
		}

		private void UpdateVwap()
		{
			if (!vwapActive && Time[0] > vwapAnchorT)
			{
				vwapActive = true; cumPV = 0; cumV = 0; vwapStartBar = CurrentBar;
				if (full != null) full.Reset();
			}
			FullAdvance(Time[0]);
			if (!vwapActive) { for (int i = 0; i < Values.Length; i++) Values[i].Reset(); zoneUp.Reset(); zoneDn.Reset(); vwapSnap = null; vwapFromFull = false; return; }
			double typical = (High[0] + Low[0] + Close[0]) / 3.0;
			double v = Math.Max(1, Volume[0]);
			cumPV += typical * v; cumV += v;
			// The full-size contract's VWAP once it has traded this session; this chart's until then (or without its data).
			bool fromFull = full != null && full.V > 0;
			vwapFromFull = fromFull;
			double vwap = fromFull ? full.Vwap : cumPV / cumV;
			if (ShowVwap) Values[0][0] = vwap; else Values[0].Reset();
			bool flatDd = DdCentre == PslDdCentre.PreviousClose;
			vwapSnap = new VwapSnap { Bar = CurrentBar, CumPV = fromFull ? full.PV : cumPV, CumV = fromFull ? full.V : cumV, Vwap = vwap, SessionEnd = sessionEndT, FlatDd = flatDd,
				FromFull = fromFull, FullNext = fromFull ? full.Next : 0 };

			double est = FileRi();
			double ri = RiInUse();
			// DD lines: flat at the previous session's last price +/- RI, or VWAP +/- RI (the old way).
			// Flat lines need the previous session on the chart; without it they are not drawn.
			// The bands are worked out even while VARIS is switched off (ApplyPlotVisibility hides them), so
			// ticking VARIS in the PropSim list shows them on the candles already on the chart straight away.
			double ddMid = !flatDd ? vwap : ddCentreValid ? ddCentre : double.NaN;
			if (ri > 0)
			{
				if (ShowInnerBands) { Values[1][0] = vwap + 0.5 * ri; Values[2][0] = vwap - 0.5 * ri; } else { Values[1].Reset(); Values[2].Reset(); }
				if (ShowDdBands && !double.IsNaN(ddMid)) { Values[3][0] = ddMid + ri; Values[4][0] = ddMid - ri; } else { Values[3].Reset(); Values[4].Reset(); }
				zoneUp[0] = vwap + ri; zoneDn[0] = vwap - ri;
			}
			else { Values[1].Reset(); Values[2].Reset(); Values[3].Reset(); Values[4].Reset(); zoneUp.Reset(); zoneDn.Reset(); }
			if (RiSource == PslRiSource.ShowBoth && est > 0 && !double.IsNaN(ddMid)) { Values[5][0] = ddMid + est; Values[6][0] = ddMid - est; }
			else { Values[5].Reset(); Values[6].Reset(); }
			if (ShowThirdBands && ri > 0)
			{
				Values[7][0] = vwap + ri / 3.0; Values[8][0] = vwap - ri / 3.0;
				Values[9][0] = vwap + 2.0 * ri / 3.0; Values[10][0] = vwap - 2.0 * ri / 3.0;
			}
			else { Values[7].Reset(); Values[8].Reset(); Values[9].Reset(); Values[10].Reset(); }
		}

		private void UpdateSwings()
		{
			int n = Math.Max(2, SwingStrength);
			if (CurrentBar < 2 * n) return;
			// Bar n bars ago is a swing high if it is above the n older bars and not below
			// any of the n newer ones (mirror image for a swing low).
			bool hi = true, lo = true;
			double ph = High[n], pl = Low[n];
			for (int i = 0; i <= 2 * n; i++)
			{
				if (i == n) continue;
				if (i > n) { if (High[i] >= ph) hi = false; if (Low[i] <= pl) lo = false; }
				else { if (High[i] > ph) hi = false; if (Low[i] < pl) lo = false; }
			}
			if (hi) swings.Add(new Swing { Bar = CurrentBar - n, Price = High[n], IsHigh = true });
			if (lo) swings.Add(new Swing { Bar = CurrentBar - n, Price = Low[n], IsHigh = false });
			if (swings.Count > 400) swings.RemoveRange(0, swings.Count - 400);
		}

		#region Drawing
		private void Track(string tag) { drawnNow.Add(tag); }

		private void Level(string key, string label, double price, Brush brush, DashStyleHelper dash, int startBar, string note)
		{
			if (price <= 0 || double.IsNaN(price)) return;
			int startAgo = Math.Max(1, Math.Min(CurrentBar, CurrentBar - startBar));
			string tag = "PSL_" + key;
			Draw.Ray(this, tag, false, startAgo, price, 0, price, brush, dash, 1);
			Track(tag);
			AddLabel(label, price, brush, CurrentBar - startAgo);
		}

		// A label for the right-hand column. Flat levels on the same price share one label.
		private LabelSlot AddLabel(string label, double price, Brush brush, int startBar)
		{
			long slot = (long)Math.Round(price / (TickSize > 0 ? TickSize : 0.01));
			LabelSlot same;
			if (labelsAt.TryGetValue(slot, out same))
			{
				// Already a label at this price: add this name to it rather than drawing a second label over it.
				if (Array.IndexOf(same.Labels.Split(new[] { " / " }, StringSplitOptions.None), label) < 0) same.Labels += " / " + label;
				same.StartBar = Math.Min(same.StartBar, startBar);
				return same;
			}
			same = new LabelSlot { Labels = label, Price = price, Brush = brush, StartBar = startBar };
			labelsAt[slot] = same;
			labelOrder.Add(same);
			return same;
		}

		// A label whose price moves (VARIS band, trendline): never merged with others.
		private void AddMovingLabel(LabelSlot l) { labelOrder.Add(l); }

		private void DrawAll()
		{
			drawnNow = new HashSet<string>();
			labelsAt = new Dictionary<long, LabelSlot>();
			labelOrder = new List<LabelSlot>();
			int start = Math.Max(0, sessionStartBar);
			FileData f = fileData;
			List<Lvl> alertables = new List<Lvl>();

			if (ShowSessionLevels)
			{
				if (prevValid)
				{
					Level("PDH", "PD High", prevHigh, SessionBrush, DashStyleHelper.Solid, start, null);
					Level("PDL", "PD Low", prevLow, SessionBrush, DashStyleHelper.Solid, start, null);
					Level("PDC", "PD Close", prevClose, SessionBrush, DashStyleHelper.Dot, start, null);
					alertables.Add(new Lvl { Key = "PDH", Label = "PD High", Price = prevHigh });
					alertables.Add(new Lvl { Key = "PDL", Label = "PD Low", Price = prevLow });
				}
				if (asiaAny)
				{
					string sfx = asiaDone ? "" : " (forming)";
					Level("ASH", "Asia High" + sfx, asiaHigh, SessionBrush, DashStyleHelper.Dash, start, null);
					Level("ASL", "Asia Low" + sfx, asiaLow, SessionBrush, DashStyleHelper.Dash, start, null);
					if (asiaDone) { alertables.Add(new Lvl { Key = "ASH", Label = "Asia High", Price = asiaHigh }); alertables.Add(new Lvl { Key = "ASL", Label = "Asia Low", Price = asiaLow }); }
				}
				if (londonOpenSet) Level("LO", "London open", londonOpenPrice, SessionBrush, DashStyleHelper.Dot, start, null);
			}
			if (ShowLondonRange && lonRangeAny)
			{
				Level("LRH", "London High", lonRangeHigh, SessionBrush, DashStyleHelper.DashDot, start, null);
				Level("LRL", "London Low", lonRangeLow, SessionBrush, DashStyleHelper.DashDot, start, null);
			}
			if (ShowNyOpeningRange && orAny)
			{
				string sfx = orDone ? "" : " (forming)";
				Level("ORH", "NY OR High" + sfx, orHigh, SessionBrush, DashStyleHelper.Solid, start, null);
				Level("ORL", "NY OR Low" + sfx, orLow, SessionBrush, DashStyleHelper.Solid, start, null);
				if (orDone) { alertables.Add(new Lvl { Key = "ORH", Label = "NY OR High", Price = orHigh }); alertables.Add(new Lvl { Key = "ORL", Label = "NY OR Low", Price = orLow }); }
			}
			if (ShowPivots && prevValid)
			{
				double p = (prevHigh + prevLow + prevClose) / 3.0;
				Level("PP", "Pivot", p, FibBrush, DashStyleHelper.Dot, start, null);
				Level("R1", "R1", 2 * p - prevLow, FibBrush, DashStyleHelper.Dot, start, null);
				Level("S1", "S1", 2 * p - prevHigh, FibBrush, DashStyleHelper.Dot, start, null);
				Level("R2", "R2", p + (prevHigh - prevLow), FibBrush, DashStyleHelper.Dot, start, null);
				Level("S2", "S2", p - (prevHigh - prevLow), FibBrush, DashStyleHelper.Dot, start, null);
			}
			if (ShowGaps) Part("gaps", DrawGaps);

			Part("VARIS", () => DrawVaris(alertables));
			Part("plot colours", ApplyPlotVisibility);

			if (ShowSupportResistance) Part("support / resistance", DrawSupportResistance);
			if (ShowTrendlines) Part("trendlines", DrawTrendlines);
			if (ShowFib && dayHigh > dayLow) Part("fib", () => DrawFib(start));

			// Daily file levels (NQ / MNQ prices; skip the ones the chart computes itself).
			if (ShowFileLevels && f != null && FileFitsInstrument() && f.TradingDay == curDay.ToString("yyyy-MM-dd"))
			{
				int k = 0;
				foreach (Lvl l in f.Levels)
				{
					if (prevValid && ShowSessionLevels && (l.Label == "PD High" || l.Label == "PD Low" || l.Label == "PD Close")) continue;
					Level("F" + (k++), l.Label, l.Price, FileBrush, DashStyleHelper.Dash, start, l.Note);
					alertables.Add(l);
				}
			}

			// The trader's HP / MHP for this session.
			TraderDay trader = ShowTraderLevels ? TraderToday() : null;
			if (trader != null)
			{
				int k = 0;
				foreach (Lvl l in trader.Levels)
				{
					Level("T" + (k++), l.Label, l.Price, PasteBrushFor(l.Label), l.Estimate ? DashStyleHelper.Dash : DashStyleHelper.Solid, start, null);
					alertables.Add(l);
				}
			}

			// Pasted levels. One under half or over twice the price belongs to another market (Nasdaq levels
			// pasted on a gold chart), so it is listed in the info box instead of drawn.
			pasteSkipped = new List<string>();
			if (ShowPasteLevels && !string.IsNullOrWhiteSpace(PasteLevels))
			{
				int k = 0;
				double px = Close[0];
				foreach (Lvl l in ParsePaste(PasteLevels))
				{
					if (px > 0 && (l.Price < px / 2 || l.Price > px * 2))
					{
						pasteSkipped.Add(l.Label + " " + l.Price.ToString("0.##", CultureInfo.InvariantCulture));
						continue;
					}
					if (trader != null && trader.Levels.Any(t => HpKind(t.Label) != null && HpKind(t.Label) == HpKind(l.Label) && Math.Abs(t.Price - l.Price) <= TickSize)) continue;     // already drawn from the log
					Level("P" + (k++), l.Label, l.Price, PasteBrushFor(l.Label), DashStyleHelper.Solid, start, null);
					alertables.Add(l);
				}
			}

			if (ShowNews && f != null) Part("news", () => DrawNews(f));
			if (!ShowRecap) recapText = null;
			else if (!Part("info box", () => DrawRecap(f))) recapText = null;
			if (EnableAlerts && State == State.Realtime) Part("alerts", () => CheckAlerts(alertables));

			// Remove whatever was drawn last time but not now (features switched off, levels gone).
			foreach (string tag in drawnPrev) if (!drawnNow.Contains(tag)) RemoveDrawObject(tag);
			drawnPrev = drawnNow;
			renderLabels = labelOrder;
		}

		private void DrawVaris(List<Lvl> alertables)
		{
			// VARIS zones and labels. The shaded zone is VWAP +/- 0.5 to 1 RI; the DD lines can be flat.
			if (ShowVarisBands && vwapActive && vwapStartBar >= 0 && zoneUp.IsValidDataPoint(0))
			{
				int ago = Math.Max(1, CurrentBar - vwapStartBar);
				if (ShowZoneShading && ShowInnerBands && ShowDdBands && CurrentBar - vwapStartBar >= 1)
				{
					Draw.Region(this, "PSL_ZU", ago, 0, Values[1], zoneUp, Brushes.Transparent, ZoneBrush, 15);
					Draw.Region(this, "PSL_ZL", ago, 0, Values[2], zoneDn, Brushes.Transparent, ZoneBrush, 15);
					Track("PSL_ZU"); Track("PSL_ZL");
				}
			}
			if (ShowVarisBands && vwapActive && vwapStartBar >= 0 && Values[3].IsValidDataPoint(0))
			{
				if (ShowBandLabels && ShowDdBands)
				{
					BreakSnap bs = WarnLevelsBroken ? breakSnap : null;
					bool upBroken = bs != null && bs.WarnBar[0] >= 0, dnBroken = bs != null && bs.WarnBar[1] >= 0;
					AddMovingLabel(new LabelSlot { Labels = upBroken ? "DD Band BROKEN" : "DD Band", Price = Values[3][0], Brush = upBroken ? BrokenBrush : origPlotBrushes != null ? origPlotBrushes[3] : Plots[3].Brush, StartBar = vwapStartBar, Plot = 3 });
					AddMovingLabel(new LabelSlot { Labels = dnBroken ? "DD Band BROKEN" : "DD Band", Price = Values[4][0], Brush = dnBroken ? BrokenBrush : origPlotBrushes != null ? origPlotBrushes[4] : Plots[4].Brush, StartBar = vwapStartBar, Plot = 4 });
				}
				if (ShowDdBands)
				{
					alertables.Add(new Lvl { Key = "DDU", Label = "DD Band upper", Price = Values[3][0] });
					alertables.Add(new Lvl { Key = "DDL", Label = "DD Band lower", Price = Values[4][0] });
				}
			}
		}

		// 6 PM open, this week's and earlier weeks' opening gaps (NWOG), and today's and earlier days' (NDOG).
		private void DrawGaps()
		{
			if (sessionOpenValid) Level("SO", "6 PM open", sessionOpen, GapBrush, DashStyleHelper.Dot, sessionOpenBar, null);
			int shown = 0;
			HashSet<int> weekBars = new HashSet<int>();
			for (int i = weekGaps.Count - 1; i >= 0 && shown < WeekGapsToShow; i--, shown++)
			{
				DrawGap("NWOG" + shown, "NWOG " + weekGaps[i].Day.ToString("d MMM", CultureInfo.InvariantCulture), weekGaps[i]);
				weekBars.Add(weekGaps[i].Bar);
			}
			// Daily gaps, newest first: today's is "NDOG", earlier ones carry the day the gap opened (the
			// evening after that day's 5 PM close), e.g. "NDOG Mon 7 Dec". A Sunday gap drawn as an NWOG is
			// not drawn again or counted; a day that opened at its close counts but has nothing to draw.
			int days = 0;
			for (int i = dayGaps.Count - 1; i >= 0 && days < DayGapsToShow; i--)
			{
				Gap g = dayGaps[i];
				if (weekBars.Contains(g.Bar)) continue;
				if (g == dayGap) DrawGap("NDOG", "NDOG", g);
				else DrawGap("NDOG" + days, "NDOG " + g.Day.ToString("ddd d MMM", CultureInfo.InvariantCulture), g);
				days++;
			}
		}

		private void DrawGap(string key, string name, Gap g)
		{
			double hi = Math.Max(g.Close, g.Open), lo = Math.Min(g.Close, g.Open);
			if (hi - lo < TickSize / 2) return;     // opened at the close: no gap
			int startAgo = Math.Max(1, Math.Min(CurrentBar, CurrentBar - g.Bar));
			string tag = "PSL_" + key + "_box";
			Draw.Rectangle(this, tag, false, startAgo, hi, 0, lo, Brushes.Transparent, GapBrush, 12);
			Track(tag);
			Level(key + "H", name + " top", hi, GapBrush, DashStyleHelper.Dash, g.Bar, null);
			if (ShowGapMid && hi - lo > 8 * TickSize) Level(key + "M", name + " mid", (hi + lo) / 2, GapBrush, DashStyleHelper.Dot, g.Bar, null);     // not on a sliver of a gap
			Level(key + "L", name + " bottom", lo, GapBrush, DashStyleHelper.Dash, g.Bar, null);
		}

		private bool FileFitsInstrument()
		{
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			return r == "NQ" || r == "MNQ";
		}

		private void ApplyPlotVisibility()
		{
			if (origPlotBrushes == null) return;
			bool third = ShowVarisBands && ShowThirdBands;
			bool[] on = new bool[] { ShowVwap, ShowVarisBands && ShowInnerBands, ShowVarisBands && ShowInnerBands, ShowVarisBands && ShowDdBands, ShowVarisBands && ShowDdBands, ShowVarisBands && RiSource == PslRiSource.ShowBoth, ShowVarisBands && RiSource == PslRiSource.ShowBoth, third, third, third, third };
			for (int i = 0; i < Plots.Length && i < on.Length; i++)
			{
				Brush want = on[i] ? origPlotBrushes[i] : Brushes.Transparent;
				if (Plots[i].Brush != want) Plots[i].Brush = want;
			}
		}

		private void DrawSupportResistance()
		{
			double atr = ATR(14)[0];
			if (atr <= 0) return;
			double tol = Math.Max(TickSize, SrToleranceAtr * atr);
			int firstBar = CurrentBar - SrLookbackBars;
			List<Swing> pts = swings.Where(x => x.Bar >= firstBar).OrderBy(x => x.Price).ToList();
			// Merge swing points within the tolerance into levels.
			List<List<Swing>> clusters = new List<List<Swing>>();
			foreach (Swing sw in pts)
			{
				if (clusters.Count > 0 && sw.Price - clusters[clusters.Count - 1].Average(x => x.Price) <= tol) clusters[clusters.Count - 1].Add(sw);
				else clusters.Add(new List<Swing> { sw });
			}
			var ranked = clusters
				.Select(c => new { Price = c.Average(x => x.Price), Touches = c.Count, First = c.Min(x => x.Bar), Last = c.Max(x => x.Bar) })
				.OrderByDescending(c => c.Touches * 2 + (double)(c.Last - firstBar) / Math.Max(1, SrLookbackBars))
				.Take(Math.Max(0, SrMaxLevels)).ToList();
			int k = 0;
			foreach (var c in ranked)
			{
				double price = Instrument.MasterInstrument.RoundToTickSize(c.Price);
				string tag = "PSL_SR" + (k++);
				int startAgo = Math.Max(1, CurrentBar - c.First);
				Draw.Ray(this, tag, false, startAgo, price, 0, price, SrBrush, DashStyleHelper.Solid, c.Touches >= 3 ? 2 : 1);
				AddLabel("S/R x" + c.Touches, price, SrBrush, c.First);
				Track(tag);
			}
		}

		private void DrawTrendlines()
		{
			DrawTrend(false, "PSL_TU");   // through the last two higher lows
			DrawTrend(true, "PSL_TD");    // through the last two lower highs
		}

		private void DrawTrend(bool highs, string tag)
		{
			List<Swing> s = swings.Where(x => x.IsHigh == highs).ToList();
			if (s.Count < 2) return;
			Swing a = s[s.Count - 2], b = s[s.Count - 1];
			if (b.Bar <= a.Bar) return;
			bool valid = highs ? b.Price < a.Price : b.Price > a.Price;
			if (!valid) return;
			double slope = (b.Price - a.Price) / (b.Bar - a.Bar);
			double brk = TrendBreakTicks * TickSize;
			// Broken: a close beyond the line by more than the allowance after the second point.
			for (int bar = b.Bar + 1; bar <= CurrentBar; bar++)
			{
				int ago = CurrentBar - bar;
				double line = b.Price + slope * (bar - b.Bar);
				if (highs ? Close[ago] > line + brk : Close[ago] < line - brk) return;
			}
			Draw.Ray(this, tag, false, CurrentBar - a.Bar, a.Price, CurrentBar - b.Bar, b.Price, TrendBrush, DashStyleHelper.Solid, 2);
			Track(tag);
			AddMovingLabel(new LabelSlot { Labels = highs ? "Trend (lower highs)" : "Trend (higher lows)", Price = b.Price, Slope = slope, RefBar = b.Bar, Brush = TrendBrush, StartBar = a.Bar });
		}

		private void DrawFib(int start)
		{
			foreach (string part in (FibLevels ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
			{
				double r;
				if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) continue;
				double price = Instrument.MasterInstrument.RoundToTickSize(dayLow + (dayHigh - dayLow) * r);
				Level("FIB" + part, "Fib " + part, price, FibBrush, DashStyleHelper.Dot, start, null);
			}
		}

		private void DrawNews(FileData f)
		{
			int k = 0;
			foreach (FileEvent e in f.Events)
			{
				if (!e.InSession) continue;
				string tag = "PSL_N" + (k++);
				DateTime t = e.Time;
				Draw.RegionHighlightX(this, tag, t.AddMinutes(-NewsShadeMinutes), t.AddMinutes(NewsShadeMinutes), Brushes.Transparent, NewsBrush, e.Impact == "High" ? 25 : 12);
				Track(tag);
			}
		}

		private void DrawRecap(FileData f)
		{
			StringBuilder sb = new StringBuilder();
			DateTime nowChart = State == State.Realtime ? TimeZoneInfo.ConvertTime(DateTime.UtcNow, TimeZoneInfo.Utc, chartTz) : Time[0];
			if (f == null)
			{
				sb.Append(fileError != null ? "Daily file: " + fileError : "Daily file: loading...");
			}
			else
			{
				sb.AppendFormat("Trading day {0}", f.TradingDay);
				string made = FileMadeText(f);
				if (made != null) sb.Append("  (file made " + made + ")");
				if (f.TradingDay != curDay.ToString("yyyy-MM-dd")) sb.Append("  FILE IS FOR ANOTHER DAY");
				sb.AppendLine();
				if (!FileFitsInstrument()) sb.AppendLine("File levels are NQ / MNQ prices, so they are not drawn on " + Instrument.MasterInstrument.Name + ".");
				else foreach (string w in FileChecks(f)) sb.AppendLine(w);
				if (!string.IsNullOrWhiteSpace(f.RecapSummary)) sb.AppendLine(Wrap(f.RecapSummary, 70));
				else sb.AppendLine("Recap not written yet (the daily research runs about 6:45 PM New York).");
				foreach (string w in f.Watch.Take(3)) sb.AppendLine("- " + Wrap(w, 68));
				// Next releases in this session, with a countdown.
				var next = f.Events.Where(e => e.InSession && e.Time > nowChart.AddMinutes(-NewsShadeMinutes)).Take(3).ToList();
				if (next.Count > 0)
				{
					sb.AppendLine("News:");
					foreach (FileEvent e in next)
					{
						TimeSpan left = e.Time - nowChart;
						string when = left.TotalMinutes < 0 ? "now" : left.TotalHours >= 1 ? string.Format("in {0}h {1:00}m", (int)left.TotalHours, left.Minutes) : string.Format("in {0}m", (int)left.TotalMinutes);
						sb.AppendFormat("  {0} {1} {2} ({3}, {4})", ToZone(e.Time, nyTz).ToString("h:mm tt", CultureInfo.InvariantCulture), e.Currency, e.Title, e.Impact, when);
						sb.AppendLine();
					}
				}
				var notes = f.Levels.Where(l => !string.IsNullOrWhiteSpace(l.Note)).Take(4).ToList();
				foreach (Lvl l in notes) sb.AppendLine(string.Format("{0} {1}: {2}", l.Label, Instrument.MasterInstrument.FormatPrice(l.Price), Wrap(l.Note, 60)));
				double est = FileRi();
				if (est > 0) sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "RI: in use {0} ({1}) / file: trader's last {2} ({3}), est. {4}", RiInUse(), RiSourceText(), f.RiManual, f.RiManualDate ?? "?", est));
			}
			if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
			foreach (string line in TraderLines()) sb.AppendLine(Wrap(line, 70));
			if (ShowVarisBands)
			{
				if (FileRi() <= 0) sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "RI: in use {0} ({1})", RiInUse(), RiSourceText()));
				string vsrc = VwapSourceText();
				if (vsrc != null) sb.AppendLine(Wrap(vsrc, 70));
				if (pastedRi > 0 && !PastedRiUsable())
				{
					string fam; double set = SettingRi(out fam);
					sb.AppendLine(Wrap(riFromMargin
						? string.Format(CultureInfo.InvariantCulture,
							"Pasted margin {0:#,0} not used: it gives an RI of {1}, far from this chart's {2} setting of {3}, so it looks like another market's margin. Delete it from this chart's paste box.", pastedMargin, pastedRi, fam, set)
						: string.Format(CultureInfo.InvariantCulture,
							"Pasted RI {0} not used: it is far from this chart's {1} setting of {2}, so it looks like another market's. Delete it from this chart's paste box.", pastedRi, fam, set), 70));
				}
			}
			if (pasteSkipped.Count > 0)
				sb.AppendLine(Wrap(string.Format(CultureInfo.InvariantCulture, "Pasted levels not drawn, too far from {0}'s price to be its levels: {1}{2}.", Instrument.MasterInstrument.Name,
					string.Join(", ", pasteSkipped.Take(4)), pasteSkipped.Count > 4 ? " and " + (pasteSkipped.Count - 4) + " more" : ""), 70));
			if (ShowVarisBands && ShowDdBands && DdCentre == PslDdCentre.PreviousClose)
			{
				double ri = RiInUse();
				if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
				if (!ddCentreValid) sb.AppendLine("DD Band: not drawn; the previous session's close is not on this chart (load more days).");
				else if (ri > 0)
					sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "DD Band: {0:0.00} / {1:0.00} = previous close {2:0.00}{4} +/- RI {3}", ddCentre + ri, ddCentre - ri, ddCentre, ri,
						ddFromFull ? " (" + fullName + ")" : ""));
			}
			BreakSnap bk = WarnLevelsBroken ? breakSnap : null;
			if (bk != null)
				for (int s = 0; s < 2; s++)
					if (bk.WarnBar[s] >= 0) sb.Insert(0, Wrap(BreakInfoLine(bk, s), 70) + Environment.NewLine);
			recapText = sb.ToString().TrimEnd();
		}

		// Where VWAP comes from, for the info box; null when the full-size setting does not apply to this chart.
		private string VwapSourceText()
		{
			string root = Instrument.MasterInstrument.Name;
			string fr = PslFullSizeVwap.RootFor(root);
			if (!FullSizeVwap || fr == null) return null;
			if (fullName == null) return "VWAP: from this " + root + " chart (" + fr + " for this month is not in NinjaTrader's instrument list).";
			if (vwapFromFull) return "VWAP: from " + fullName + " (full-size), as the trader draws it.";
			if (!fullEverData) return "VWAP: from this " + root + " chart; no " + fullName + " data yet (is " + fr + " in your data feed?).";
			return "VWAP: from this " + root + " chart until " + fullName + " trades this session.";
		}

		// When the daily file was made, in New York time.
		private string FileMadeText(FileData f)
		{
			DateTimeOffset dto;
			if (string.IsNullOrEmpty(f.GeneratedAt) || !DateTimeOffset.TryParse(f.GeneratedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto)) return null;
			DateTime ny = TimeZoneInfo.ConvertTime(dto.UtcDateTime, TimeZoneInfo.Utc, nyTz);
			return ny.ToString("ddd d MMM h:mm tt", CultureInfo.InvariantCulture) + " New York";
		}

		// The file's previous-day high / low against the chart's own. A few ticks apart is normal (the file
		// uses MNQ and NQ can differ slightly); more than the allowance means one of them is wrong or old.
		private List<string> FileChecks(FileData f)
		{
			List<string> warn = new List<string>();
			if (!prevValid || f.TradingDay != curDay.ToString("yyyy-MM-dd") || TickSize <= 0) return warn;
			foreach (Lvl l in f.Levels)
			{
				double chart = l.Label == "PD High" ? prevHigh : l.Label == "PD Low" ? prevLow : 0;
				if (chart <= 0) continue;
				double ticks = Math.Abs(l.Price - chart) / TickSize;
				if (ticks > FileCheckTicks)
					warn.Add(string.Format("CHECK: file {0} {1}, chart {2} ({3:0} ticks apart). One of them is off: look at yesterday's candles before using the file's levels.",
						l.Label, Instrument.MasterInstrument.FormatPrice(l.Price), Instrument.MasterInstrument.FormatPrice(chart), ticks));
			}
			return warn;
		}

		private static string Wrap(string s, int width)
		{
			if (string.IsNullOrEmpty(s) || s.Length <= width) return s;
			StringBuilder sb = new StringBuilder(); int line = 0;
			foreach (string w in s.Split(' '))
			{
				if (line + w.Length > width && line > 0) { sb.AppendLine(); line = 0; }
				else if (line > 0) { sb.Append(' '); line++; }
				sb.Append(w); line += w.Length;
			}
			return sb.ToString();
		}

		private void CheckAlerts(List<Lvl> levels)
		{
			double near = AlertTicks * TickSize;
			string sound = Path.Combine(Core.Globals.InstallDir, "sounds", AlertSound ?? "Alert2.wav");
			foreach (Lvl l in levels)
			{
				if (l.Price <= 0 || Math.Abs(Close[0] - l.Price) > near) continue;
				string msg = string.Format("{0} near {1} {2}{3}", Instrument.MasterInstrument.Name, l.Label, Instrument.MasterInstrument.FormatPrice(l.Price), string.IsNullOrWhiteSpace(l.Note) ? "" : ": " + l.Note);
				Alert("PSL_" + (l.Key ?? l.Label), Priority.Medium, msg, sound, 300, Brushes.Black, Brushes.Gold);
			}
		}

		// Pasted MHP lines (MHP, Dyn MHP, Dynamic MHP) in orange and HP lines (HP, Dyn HP, Dynamic HP) in teal,
		// as on the trader's chart. Other pasted levels (WHP, DD, ...) keep the pasted-levels colour.
		private Brush PasteBrushFor(string label)
		{
			string kind = HpKind(label);
			if (kind == "MHP" && MhpBrush != null) return MhpBrush;
			if (kind == "HP" && HpBrush != null) return HpBrush;
			return PasteBrush;
		}

		// "MHP" for an MHP line, "HP" for an HP line (evening or 9:30), null for anything else.
		private static string HpKind(string label)
		{
			string[] words = label.ToUpperInvariant().Split(new[] { ' ', '-', '_', '.', '/' }, StringSplitOptions.RemoveEmptyEntries);
			return words.Contains("MHP") ? "MHP" : words.Contains("HP") ? "HP" : null;
		}

		private static Brush Frozen(byte r, byte g, byte b)
		{
			System.Windows.Media.SolidColorBrush brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(255, r, g, b));
			brush.Freeze();
			return brush;
		}

		private List<Lvl> ParsePaste(string text)
		{
			List<Lvl> list = new List<Lvl>();
			text = Regex.Replace(text, @"(?<=\d),(?=\d{3}(\D|$))", "");     // 26,807.91 -> 26807.91
			foreach (string raw in text.Split(new[] { ',', ';', '\n', '\r', '|' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string item = raw.Trim();
				if (item.Length == 0) continue;
				string[] parts = item.Split(new[] { ' ', '\t', ':', '=' }, StringSplitOptions.RemoveEmptyEntries);
				double price;
				if (parts.Length == 0 || !double.TryParse(parts[parts.Length - 1].Replace("$", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out price))
				{
					Print("PropSim Levels: could not read pasted level '" + item + "' (use 'Label 26807.25').");
					continue;
				}
				string label = parts.Length > 1 ? string.Join(" ", parts.Take(parts.Length - 1)) : "Level";
				if (label.Equals("RI", StringComparison.OrdinalIgnoreCase) || label.Equals("MARGIN", StringComparison.OrdinalIgnoreCase)) continue;     // risk interval / CME margin, not levels
				list.Add(new Lvl { Key = "P_" + label, Label = label, Price = price });
			}
			return list;
		}
		#endregion

		#region Daily file
		private void StartFileTimer()
		{
			if ((!(ShowFileLevels || ShowRecap || ShowNews) || string.IsNullOrWhiteSpace(FileUrl))
				&& (!(ShowTraderLevels || UseTraderRi) || string.IsNullOrWhiteSpace(TraderFileUrl))) return;
			int ms = Math.Max(1, RefreshMinutes) * 60000;
			fileTimer = new System.Threading.Timer(o => LoadFile(), null, 0, ms);
		}

		private void LoadFile()
		{
			if (Interlocked.Exchange(ref downloading, 1) == 1) return;
			try
			{
				if (!string.IsNullOrWhiteSpace(FileUrl))
				{
					try { fileData = ParseFile(ReadText(FileUrl)); fileError = null; }
					catch (Exception e)
					{
						fileError = e.Message;
						Print("PropSim Levels: could not load the daily file: " + e.Message);
					}
				}
				if (!string.IsNullOrWhiteSpace(TraderFileUrl))
				{
					try { traderData = ParseTrader(ReadText(TraderFileUrl)); traderError = null; }
					catch (Exception e)
					{
						traderError = e.Message;     // the levels already loaded stay
						Print("PropSim Levels: could not load the trader's levels: " + e.Message);
					}
				}
			}
			finally { Interlocked.Exchange(ref downloading, 0); }
			Redraw();
		}

		private static string ReadText(string from)
		{
			if (!from.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return File.ReadAllText(from);
			ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
			using (WebClient wc = new WebClient())
			{
				wc.Encoding = Encoding.UTF8;
				wc.Headers.Add("User-Agent", "PropSimLevels/1.0");
				return wc.DownloadString(from + (from.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks);
			}
		}

		private FileData ParseFile(string json)
		{
			Dictionary<string, object> root = MiniJson.Parse(json) as Dictionary<string, object>;
			if (root == null) throw new Exception("not a JSON object");
			FileData f = new FileData();
			Dictionary<string, object> session = Get(root, "session") as Dictionary<string, object>;
			f.TradingDay = session != null ? Get(session, "tradingDay") as string : null;
			f.GeneratedAt = Get(root, "generatedAt") as string;
			List<object> levels = Get(root, "levels") as List<object>;
			if (levels != null)
				foreach (object o in levels)
				{
					Dictionary<string, object> l = o as Dictionary<string, object>;
					if (l == null) continue;
					double p = ToD(Get(l, "price"));
					if (p <= 0) continue;
					string label = Get(l, "label") as string ?? "Level";
					f.Levels.Add(new Lvl { Key = "F_" + label, Label = label, Price = p, Note = Get(l, "note") as string });
				}
			List<object> events = Get(root, "events") as List<object>;
			if (events != null)
				foreach (object o in events)
				{
					Dictionary<string, object> e = o as Dictionary<string, object>;
					if (e == null) continue;
					DateTimeOffset dto;
					if (!DateTimeOffset.TryParse(Get(e, "time") as string, CultureInfo.InvariantCulture, DateTimeStyles.None, out dto)) continue;
					DateTime chartTime = TimeZoneInfo.ConvertTime(dto.UtcDateTime, TimeZoneInfo.Utc, chartTz);
					f.Events.Add(new FileEvent
					{
						Time = chartTime, Title = Get(e, "title") as string, Currency = Get(e, "currency") as string,
						Impact = Get(e, "impact") as string, Forecast = Get(e, "forecast") as string,
						InSession = Get(e, "inSession") is bool && (bool)Get(e, "inSession"),
					});
				}
			Dictionary<string, object> ri = Get(root, "riskInterval") as Dictionary<string, object>;
			if (ri != null) { f.RiEstimate = ToD(Get(ri, "estimate")); f.RiManual = ToD(Get(ri, "manual")); f.RiManualDate = Get(ri, "manualDate") as string; }
			Dictionary<string, object> recap = Get(root, "recap") as Dictionary<string, object>;
			if (recap != null)
			{
				f.RecapSummary = Get(recap, "summary") as string;
				f.RecapWrittenAt = Get(recap, "writtenAt") as string;
				List<object> watch = Get(recap, "watch") as List<object>;
				if (watch != null) foreach (object w in watch) if (w is string) f.Watch.Add((string)w);
			}
			return f;
		}

		// The market the trader's levels are logged under: the full-size name ("NQ" for MNQ).
		private string TraderMarket()
		{
			string r = Instrument.MasterInstrument.Name.ToUpperInvariant();
			return PslFullSizeVwap.RootFor(r) ?? (r == "QM" ? "CL" : r == "QG" ? "NG" : r == "VX" || r == "VXM" ? "VIX" : r);
		}

		private TraderData ParseTrader(string json)
		{
			Dictionary<string, object> root = MiniJson.Parse(json) as Dictionary<string, object>;
			List<object> days = root != null ? Get(root, "days") as List<object> : null;
			Dictionary<string, object> ri = root != null ? Get(root, "ri") as Dictionary<string, object> : null;
			if (days == null || ri == null) throw new Exception("not the levels file");
			TraderData d = new TraderData();
			string market = TraderMarket();
			DateTime day;
			foreach (object o in days)
			{
				Dictionary<string, object> x = o as Dictionary<string, object>;
				if (x == null || (Get(x, "market") as string) != market || !FileDay(Get(x, "tradingDay") as string, out day)) continue;
				TraderDay t = new TraderDay { Day = day, Contract = Get(x, "contract") as string };
				List<object> levels = Get(x, "levels") as List<object>;
				if (levels != null)
					foreach (object lo in levels)
					{
						Dictionary<string, object> l = lo as Dictionary<string, object>;
						double p = l != null ? ToD(Get(l, "price")) : 0;
						string label = l != null ? Get(l, "label") as string : null;
						if (p <= 0 || string.IsNullOrEmpty(label)) continue;
						bool est = Get(l, "estimate") is bool && (bool)Get(l, "estimate");
						t.Levels.Add(new Lvl { Key = "T_" + label, Label = est ? label + " (est.)" : label, Price = p, Estimate = est });
					}
				if (t.Levels.Count > 0) d.Days.Add(t);
			}
			List<object> list = Get(ri, market) as List<object>;
			if (list != null)
				foreach (object o in list)
				{
					Dictionary<string, object> x = o as Dictionary<string, object>;
					double v = x != null ? ToD(Get(x, "ri")) : 0;
					if (v > 0 && FileDay(Get(x, "date") as string, out day)) d.Ri.Add(new KeyValuePair<DateTime, double>(day, v));
				}
			d.Ri.Sort((x, y) => x.Key.CompareTo(y.Key));
			return d;
		}

		private static bool FileDay(string text, out DateTime day)
		{
			return DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
		}

		private static string DayText(DateTime day) { return day.ToString("ddd d MMM", CultureInfo.InvariantCulture); }

		// "03-27" of "MNQ 03-27"; null for a name without a contract month (a continuous chart), which fits any.
		private string ChartContract()
		{
			Match m = Regex.Match(Instrument.FullName ?? "", @"\d\d-\d\d$");
			return m.Success ? m.Value : null;
		}

		// The levels logged for this session and this chart's contract month, or null.
		private TraderDay TraderToday()
		{
			TraderData d = traderData;
			string c = ChartContract();
			return d == null ? null : d.Days.LastOrDefault(t => t.Day == curDay && (c == null || t.Contract == c));
		}

		// What the info box says about the trader's levels and about pasted numbers that differ from them.
		private List<string> TraderLines()
		{
			List<string> lines = new List<string>();
			TraderData d = traderData;
			string market = TraderMarket();
			if (string.IsNullOrWhiteSpace(TraderFileUrl)) return lines;
			if (d == null)
			{
				if (traderError != null && (ShowTraderLevels || UseTraderRi)) lines.Add("HP / MHP: could not load the trader's levels (" + traderError + ").");
				return lines;
			}
			TraderDay today = TraderToday();
			if (ShowTraderLevels && today != null)
			{
				lines.Add("HP / MHP: " + string.Join(", ", today.Levels.Select(l => l.Label + " " + Instrument.MasterInstrument.FormatPrice(l.Price)))
					+ " (" + (today.Levels.Any(l => l.Estimate) ? "est. = our own estimate, not the trader's" : "read off the trader's " + market + " chart") + ", " + DayText(curDay) + ").");
				if (ShowPasteLevels && !string.IsNullOrWhiteSpace(PasteLevels))
					foreach (Lvl p in ParsePaste(PasteLevels))
					{
						Lvl t = today.Levels.FirstOrDefault(l => HpKind(l.Label) != null && HpKind(l.Label) == HpKind(p.Label));
						if (t != null && Math.Abs(t.Price - p.Price) > TickSize)
							lines.Add(string.Format("CHECK: pasted {0} {1} and the logged {2} {3} are both drawn. If the pasted one is from another day, delete it from the paste box.",
								p.Label, Instrument.MasterInstrument.FormatPrice(p.Price), t.Label, Instrument.MasterInstrument.FormatPrice(t.Price)));
					}
			}
			else if (ShowTraderLevels && d.Days.Count > 0)
			{
				TraderDay other = d.Days.LastOrDefault(t => t.Day == curDay);
				lines.Add(other != null
					? "HP / MHP: logged for " + market + " " + other.Contract + ", so not drawn on this " + Instrument.FullName + " chart."
					: "HP / MHP: none logged yet for " + DayText(curDay) + ".");
			}
			DateTime of;
			double ri = TraderRi(curDay, d, out of);
			if (ShowVarisBands && ri > 0 && of == curDay && PastedRiUsable() && RiSource != PslRiSource.DailyFileEstimate && Math.Abs(ri - pastedRi) > 1e-9)
				lines.Add(string.Format(CultureInfo.InvariantCulture, "CHECK: the bands use the pasted RI {0}; the trader's for {1} is {2}. Delete the pasted one to follow the trader's.", pastedRi, DayText(of), ri));
			return lines;
		}

		private static object Get(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v : null; }
		private static double ToD(object o) { return o is double ? (double)o : 0; }

		// Redraw from a timer or a button click, on the indicator's own thread.
		private void Redraw()
		{
			try
			{
				if (State == State.Realtime)
					TriggerCustomEvent(o =>
					{
						bool mine = false;
						try
						{
							Monitor.TryEnter(drawSync, 500, ref mine);
							if (mine) { problemNow = null; if (State == State.Realtime && CurrentBar >= 1) DrawPass(); }
						}
						finally { if (mine) Monitor.Exit(drawSync); }
						ForceRefresh();
					}, 0, null);     // 0: lined up with the chart's own candles, not the full-size contract's 1-minute bars
			}
			catch (Exception e) { Print("PropSim Levels: redraw failed: " + e.Message); }
		}

		// Minimal JSON reader (objects, arrays, strings, numbers, true / false / null).
		private static class MiniJson
		{
			public static object Parse(string s) { int i = 0; object v = Value(s, ref i); return v; }
			private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
			private static object Value(string s, ref int i)
			{
				Ws(s, ref i);
				if (i >= s.Length) throw new FormatException("unexpected end");
				char c = s[i];
				if (c == '{') return Obj(s, ref i);
				if (c == '[') return Arr(s, ref i);
				if (c == '"') return Str(s, ref i);
				if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
				if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
				if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
				int st = i;
				while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
				return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
			}
			private static Dictionary<string, object> Obj(string s, ref int i)
			{
				Dictionary<string, object> d = new Dictionary<string, object>(); i++;
				Ws(s, ref i);
				if (s[i] == '}') { i++; return d; }
				while (true)
				{
					Ws(s, ref i); string k = Str(s, ref i); Ws(s, ref i);
					if (s[i] != ':') throw new FormatException("expected :"); i++;
					d[k] = Value(s, ref i); Ws(s, ref i);
					if (s[i] == ',') { i++; continue; }
					if (s[i] == '}') { i++; return d; }
					throw new FormatException("expected , or }");
				}
			}
			private static List<object> Arr(string s, ref int i)
			{
				List<object> a = new List<object>(); i++;
				Ws(s, ref i);
				if (s[i] == ']') { i++; return a; }
				while (true)
				{
					a.Add(Value(s, ref i)); Ws(s, ref i);
					if (s[i] == ',') { i++; continue; }
					if (s[i] == ']') { i++; return a; }
					throw new FormatException("expected , or ]");
				}
			}
			private static string Str(string s, ref int i)
			{
				if (s[i] != '"') throw new FormatException("expected string");
				i++; StringBuilder sb = new StringBuilder();
				while (i < s.Length && s[i] != '"')
				{
					if (s[i] == '\\')
					{
						i++; char e = s[i];
						if (e == 'n') sb.Append('\n'); else if (e == 't') sb.Append('\t'); else if (e == 'r') sb.Append('\r');
						else if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
						else sb.Append(e);
					}
					else sb.Append(s[i]);
					i++;
				}
				i++;
				return sb.ToString();
			}
		}
		#endregion

		#region Rendering: label column and live VWAP
		private class Row { public LabelSlot Slot; public string Text; public double Price; public float Want, Y, W, H; public SharpDX.DirectWrite.TextLayout Layout; }
		private SharpDX.Direct2D1.Brush dxBack;
		private readonly Dictionary<Brush, SharpDX.Direct2D1.Brush> dxLines = new Dictionary<Brush, SharpDX.Direct2D1.Brush>();

		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			base.OnRender(chartControl, chartScale);      // VWAP and band plots
			if (RenderTarget == null || ChartBars == null || ChartPanel == null || Bars == null) return;
			try
			{
				System.Windows.Media.Color bg = ChartBackgroundColor();
				if (bg != dxMadeFor) { DisposeDx(); dxMadeFor = bg; }
				int forming;
				double[] live = LiveValues(out forming);
				if (live != null) DrawLiveSegments(chartControl, chartScale, live, forming);
				DrawLabelColumn(chartControl, chartScale, live);
				float top = ContentTop(chartControl);
				top = DrawBreak(chartControl, chartScale, top);
				DrawRecapBox(chartControl, top);
			}
			catch (Exception e)
			{
				if (!renderErrorShown) { renderErrorShown = true; Print("PropSim Levels: could not draw labels: " + e.Message); }
			}
		}

		// Just below the line where NinjaTrader prints the indicator names, so nothing is drawn over them.
		private float ContentTop(ChartControl cc)
		{
			float top = ChartPanel.Y + 24;
			SimpleFont nameFont = cc.Properties.LabelFont;
			if (nameFont != null)
			{
				using (SharpDX.DirectWrite.TextFormat nf = nameFont.ToDirectWriteTextFormat())
				using (SharpDX.DirectWrite.TextLayout nl = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, "Ag", nf, 1000, 200))
					top = ChartPanel.Y + nl.Metrics.Height + 10;
			}
			return top;
		}

		// Levels broken: the broken DD line drawn thick in red from where price went through it, and a red banner across
		// the top of the chart. Uses the candle that is still forming too. Returns where the recap box should start.
		private float DrawBreak(ChartControl cc, ChartScale cs, float top)
		{
			BreakSnap b = breakSnap;
			double far;
			int s = BreakNow(b, out far);
			if (s < 0) return top;
			SharpDX.Direct2D1.Brush red = LineDx(BrokenBrush);
			if (ShowVarisBands && ShowDdBands)
			{
				int last = State == State.Realtime ? BarsArray[0].Count - 1 : b.Bar;
				int from = Math.Max(b.CrossBar[s] >= 0 ? b.CrossBar[s] : last, ChartBars.FromIndex), to = Math.Min(last, ChartBars.ToIndex);
				if (from <= to)
				{
					float y = cs.GetYByValue(b.Band[s]);
					float x0 = cc.GetXByBarIndex(ChartBars, from), x1 = cc.GetXByBarIndex(ChartBars, to);
					if (x1 - x0 < 6) x1 = x0 + 6;
					RenderTarget.DrawLine(new SharpDX.Vector2(x0, y), new SharpDX.Vector2(x1, y), red, 4f);
				}
			}
			string text = (s == 0 ? "\u25B2 " : "\u25BC ") + BreakHeadline(b, s, far) + BreakStatSentence(far / b.Ri, s);
			using (SharpDX.DirectWrite.TextFormat tf = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Bold, SharpDX.DirectWrite.FontStyle.Normal, 13))
			using (SharpDX.DirectWrite.TextLayout layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, text, tf, Math.Max(80f, ChartPanel.W - 40f), 200))
			{
				float w = layout.Metrics.Width, h = layout.Metrics.Height;
				float x = ChartPanel.X + Math.Max(6f, (ChartPanel.W - w) / 2f);
				red.Opacity = 0.9f;
				RenderTarget.FillRectangle(new SharpDX.RectangleF(x - 8, top - 3, w + 16, h + 6), red);
				red.Opacity = 1f;
				RenderTarget.DrawTextLayout(new SharpDX.Vector2(x, top), layout, LineDx(Brushes.White), SharpDX.Direct2D1.DrawTextOptions.NoSnap);
				return top + h + 10;
			}
		}

		// The recap / news box, top left, starting at `top` (below the indicator-name line and any warning banner).
		// The text wraps to the chart's width.
		private void DrawRecapBox(ChartControl cc, float top)
		{
			string text = recapText;
			if (!ShowRecap || string.IsNullOrEmpty(text) || recapFont == null) return;
			float x = ChartPanel.X + 6;
			using (SharpDX.DirectWrite.TextFormat tf = recapFont.ToDirectWriteTextFormat())
			using (SharpDX.DirectWrite.TextLayout layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, text, tf,
				Math.Max(60f, ChartPanel.W - 24f), Math.Max(20f, ChartPanel.Y + ChartPanel.H - top)))
			{
				if (!IsHidden(RecapBackBrush))
				{
					SharpDX.Direct2D1.Brush back = LineDx(RecapBackBrush);
					back.Opacity = 0.7f;
					RenderTarget.FillRectangle(new SharpDX.RectangleF(x - 4, top - 3, layout.Metrics.Width + 8, layout.Metrics.Height + 6), back);
					back.Opacity = 1f;
				}
				RenderTarget.DrawTextLayout(new SharpDX.Vector2(x, top), layout, LineDx(Brushes.White), SharpDX.Direct2D1.DrawTextOptions.NoSnap);
			}
		}

		// VWAP and bands including the candle that is still forming. Closed candles keep the values they
		// were given when they closed; only the piece from the last closed candle to the forming one moves.
		private double[] LiveValues(out int f)
		{
			VwapSnap s = vwapSnap;
			Bars mb = BarsArray[0];     // the chart's bars (with a second series, Bars can be the other one here)
			f = mb.Count - 1;
			if (!LiveBands || s == null || State != State.Realtime) return null;
			if (f != s.Bar + 1 || mb.GetTime(f) > s.SessionEnd) return null;     // nothing forming, or it is in the next session
			double pv = s.CumPV, vv = s.CumV;
			if (s.FromFull)
			{
				// The full-size bars after the last closed candle, the forming one included.
				if (BarsArray.Length < 2) return null;
				Bars fb = BarsArray[1];
				try
				{
					for (int i = s.FullNext; i < fb.Count; i++)
					{
						if (fb.GetTime(i) > s.SessionEnd) break;
						double fv = fb.GetVolume(i);
						if (fv > 0) { pv += (fb.GetHigh(i) + fb.GetLow(i) + fb.GetClose(i)) / 3.0 * fv; vv += fv; }
					}
				}
				catch (Exception) { return null; }
			}
			else
			{
				double typical = (mb.GetHigh(f) + mb.GetLow(f) + mb.GetClose(f)) / 3.0;
				double v = Math.Max(1, mb.GetVolume(f));
				pv += typical * v; vv += v;
			}
			double vwap = vv > 0 ? pv / vv : s.Vwap;
			double[] live = new double[Values.Length];
			for (int i = 0; i < live.Length; i++)
			{
				if (!Values[i].IsValidDataPointAt(s.Bar)) live[i] = double.NaN;
				else if (s.FlatDd && i >= 3 && i <= 6) live[i] = Values[i].GetValueAt(s.Bar);     // flat DD lines do not follow VWAP
				else live[i] = vwap + (Values[i].GetValueAt(s.Bar) - s.Vwap);
			}
			return live;
		}

		private void DrawLiveSegments(ChartControl cc, ChartScale cs, double[] live, int f)
		{
			if (f > ChartBars.ToIndex || f - 1 < ChartBars.FromIndex) return;
			float x0 = cc.GetXByBarIndex(ChartBars, f - 1), x1 = cc.GetXByBarIndex(ChartBars, f);
			for (int i = 0; i < live.Length && i < Plots.Length; i++)
			{
				if (double.IsNaN(live[i]) || IsHidden(Plots[i].Brush)) continue;
				float y0 = cs.GetYByValue(Values[i].GetValueAt(f - 1)), y1 = cs.GetYByValue(live[i]);
				SharpDX.Direct2D1.Brush b = LineDx(Plots[i].Brush);
				b.Opacity = 0.75f;      // slightly faded: provisional until the candle closes
				RenderTarget.DrawLine(new SharpDX.Vector2(x0, y0), new SharpDX.Vector2(x1, y1), b, Math.Max(1f, Plots[i].Width));
				b.Opacity = 1f;
			}
		}

		// Level names and prices in a column just right of the last candle, pushed apart so none overlap.
		// A short line joins a label to its level when the label had to move.
		private void DrawLabelColumn(ChartControl cc, ChartScale cs, double[] live)
		{
			List<LabelSlot> labels = renderLabels;
			if (labels == null || labels.Count == 0) return;
			if (labelFormat == null)
			{
				labelFormat = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, Math.Max(6, LabelFontSize));
				labelFormat.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
			}
			int lastIdx = ChartBars.ToIndex;
			float top = ChartPanel.Y, bottom = ChartPanel.Y + ChartPanel.H, right = ChartPanel.X + ChartPanel.W;
			List<Row> rows = new List<Row>();
			try
			{
				foreach (LabelSlot l in labels)
				{
					if (l.StartBar > lastIdx) continue;      // its line starts right of what is on screen
					double price = l.Plot >= 0 && live != null && l.Plot < live.Length && !double.IsNaN(live[l.Plot]) ? live[l.Plot] : l.PriceAt(lastIdx);
					float y = cs.GetYByValue(price);
					if (y < top || y > bottom) continue;
					Row r = new Row { Slot = l, Price = price, Want = y, Text = l.Labels + "  " + Instrument.MasterInstrument.FormatPrice(price) };
					r.Layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, r.Text, labelFormat, 2000, 200);
					r.W = r.Layout.Metrics.Width; r.H = r.Layout.Metrics.Height;
					rows.Add(r);
				}
				if (rows.Count == 0) return;
				rows = rows.OrderBy(r => r.Want).ToList();
				float h = rows.Max(r => r.H) + 2, maxW = rows.Max(r => r.W);
				// Push down from the top, then back up from the bottom edge.
				for (int i = 0; i < rows.Count; i++)
					rows[i].Y = Math.Max(rows[i].Want, i == 0 ? top + h / 2 : rows[i - 1].Y + h);
				if (rows[rows.Count - 1].Y > bottom - h / 2)
				{
					rows[rows.Count - 1].Y = bottom - h / 2;
					for (int i = rows.Count - 2; i >= 0; i--) rows[i].Y = Math.Min(rows[i].Y, rows[i + 1].Y - h);
				}
				float lastX = lastIdx >= 0 ? cc.GetXByBarIndex(ChartBars, lastIdx) : right;
				float colX = Math.Min(lastX + cc.Properties.BarDistance / 2 + 14, right - maxW - 6);
				colX = Math.Max(colX, ChartPanel.X + 4);
				if (dxBack == null)
				{
					Brush back = cc.Properties.ChartBackground ?? Brushes.Black;
					dxBack = back.ToDxBrush(RenderTarget);
				}
				foreach (Row r in rows)
				{
					SharpDX.Direct2D1.Brush tb = TextDx(r.Slot.Brush);
					if (Math.Abs(r.Y - r.Want) > 1.5f)
					{
						tb.Opacity = 0.6f;
						RenderTarget.DrawLine(new SharpDX.Vector2(colX - 12, r.Want), new SharpDX.Vector2(colX - 3, r.Y), tb, 1f);
						tb.Opacity = 1f;
					}
					dxBack.Opacity = 0.8f;
					RenderTarget.FillRectangle(new SharpDX.RectangleF(colX - 3, r.Y - h / 2, r.W + 6, h), dxBack);
					dxBack.Opacity = 1f;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(colX, r.Y - r.H / 2), r.Layout, tb, SharpDX.Direct2D1.DrawTextOptions.NoSnap);
				}
			}
			finally
			{
				foreach (Row r in rows) if (r.Layout != null) r.Layout.Dispose();
			}
		}

		private static bool IsHidden(Brush b)
		{
			System.Windows.Media.SolidColorBrush s = b as System.Windows.Media.SolidColorBrush;
			return b == null || (s != null && s.Color.A == 0);
		}

		// Text colour: light colours are darkened on a light chart background so labels stay readable.
		private SharpDX.Direct2D1.Brush TextDx(Brush wpf)
		{
			SharpDX.Direct2D1.Brush b;
			if (dxBrushes.TryGetValue(wpf, out b) && b != null && !b.IsDisposed) return b;
			b = (Luma(dxMadeFor) > 0.5 ? Darken(wpf) : wpf).ToDxBrush(RenderTarget);
			dxBrushes[wpf] = b;
			return b;
		}

		// Line colour: exactly the plot's colour.
		private SharpDX.Direct2D1.Brush LineDx(Brush wpf)
		{
			SharpDX.Direct2D1.Brush b;
			if (dxLines.TryGetValue(wpf, out b) && b != null && !b.IsDisposed) return b;
			b = wpf.ToDxBrush(RenderTarget);
			dxLines[wpf] = b;
			return b;
		}

		private void DisposeDx()
		{
			foreach (SharpDX.Direct2D1.Brush b in dxBrushes.Values) if (b != null && !b.IsDisposed) b.Dispose();
			foreach (SharpDX.Direct2D1.Brush b in dxLines.Values) if (b != null && !b.IsDisposed) b.Dispose();
			dxBrushes.Clear(); dxLines.Clear();
			if (dxBack != null && !dxBack.IsDisposed) dxBack.Dispose();
			dxBack = null;
		}

		private System.Windows.Media.Color ChartBackgroundColor()
		{
			if (ChartControl == null) return System.Windows.Media.Colors.Black;
			System.Windows.Media.SolidColorBrush b = ChartControl.Properties.ChartBackground as System.Windows.Media.SolidColorBrush;
			return b != null ? b.Color : System.Windows.Media.Colors.Black;
		}

		private static double Luma(System.Windows.Media.Color c)
		{
			return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
		}

		private static Brush Darken(Brush brush)
		{
			System.Windows.Media.SolidColorBrush s = brush as System.Windows.Media.SolidColorBrush;
			if (s == null || Luma(s.Color) < 0.45) return brush;
			System.Windows.Media.Color c = s.Color;
			System.Windows.Media.SolidColorBrush d = new System.Windows.Media.SolidColorBrush(
				System.Windows.Media.Color.FromArgb(c.A, (byte)(c.R * 0.62), (byte)(c.G * 0.62), (byte)(c.B * 0.62)));
			d.Freeze();
			return d;
		}
		#endregion

		#region Chart buttons
		// One small toolbar button ("PropSim") that opens a tick list of the parts to show, so it fits on
		// the toolbar even on a half-width chart (a row of buttons was moved into the toolbar's overflow menu).
		private void AddButtons()
		{
			ChartControl.Dispatcher.InvokeAsync(() =>
			{
				try
				{
					chartWindow = Window.GetWindow(ChartControl.Parent) as NinjaTrader.Gui.Chart.Chart;
					if (chartWindow == null || menuButton != null) return;
					System.Windows.Controls.ContextMenu menu = new System.Windows.Controls.ContextMenu();
					List<Action> refresh = new List<Action>();
					AddToggle(menu, refresh, "Levels", () => ShowSessionLevels, v => ShowSessionLevels = v);
					AddToggle(menu, refresh, "VARIS", () => ShowVarisBands, v => ShowVarisBands = v);
					AddToggle(menu, refresh, "HP / MHP", () => ShowTraderLevels, v => ShowTraderLevels = v);
					AddToggle(menu, refresh, "S/R", () => ShowSupportResistance, v => ShowSupportResistance = v);
					AddToggle(menu, refresh, "Trend", () => ShowTrendlines, v => ShowTrendlines = v);
					AddToggle(menu, refresh, "Fib", () => ShowFib, v => ShowFib = v);
					AddToggle(menu, refresh, "Gaps", () => ShowGaps, v => ShowGaps = v);
					AddToggle(menu, refresh, "File", () => ShowFileLevels, v => ShowFileLevels = v);
					AddToggle(menu, refresh, "Recap", () => ShowRecap, v => ShowRecap = v);
					AddToggle(menu, refresh, "News", () => ShowNews, v => ShowNews = v);
					AddToggle(menu, refresh, "Paste", () => ShowPasteLevels, v => ShowPasteLevels = v);
					AddToggle(menu, refresh, "Broken warning", () => WarnLevelsBroken, v => WarnLevelsBroken = v);
					menu.Opened += (s, e) => { foreach (Action a in refresh) a(); };

					System.Windows.Controls.Button b = new System.Windows.Controls.Button
					{
						Content = "PropSim \u25BE", Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(6, 1, 6, 1), FontSize = 11,
						ToolTip = "Show / hide parts of PropSim Levels", ContextMenu = menu,
					};
					b.Click += (s, e) =>
					{
						menu.PlacementTarget = b;
						menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
						menu.IsOpen = true;
					};
					// Never moved into the toolbar's overflow (the small arrow at its right end): if space is short,
					// NinjaTrader's own icons move there instead, so this button always stays in view.
					System.Windows.Controls.ToolBar.SetOverflowMode(b, System.Windows.Controls.OverflowMode.Never);
					menuButton = b;
					chartWindow.MainMenu.Add(b);
				}
				catch (Exception e) { Print("PropSim Levels: chart button unavailable: " + e.Message); }
			});
		}

		// A ticked line in the list. The list stays open, so several parts can be switched in one go;
		// a part that is off is also shown faded, in case the chart's style draws no tick.
		private void AddToggle(System.Windows.Controls.ContextMenu menu, List<Action> refresh, string label, Func<bool> get, Action<bool> set)
		{
			System.Windows.Controls.MenuItem item = new System.Windows.Controls.MenuItem { Header = label, IsCheckable = true, StaysOpenOnClick = true };
			Action look = () => { item.IsChecked = get(); item.Opacity = get() ? 1.0 : 0.5; };
			look();
			refresh.Add(look);
			item.Click += (s, e) =>
			{
				set(item.IsChecked);   // a checkable item has already flipped its tick when Click arrives
				look();
				Redraw();
				if (State != State.Realtime && ChartControl != null) ChartControl.InvalidateVisual();
			};
			menu.Items.Add(item);
		}

		private void RemoveButtons()
		{
			if (ChartControl == null || menuButton == null || chartWindow == null) return;
			System.Windows.Controls.Button b = menuButton;
			NinjaTrader.Gui.Chart.Chart win = chartWindow;
			menuButton = null;
			ChartControl.Dispatcher.InvokeAsync(() => { try { win.MainMenu.Remove(b); } catch { } });
		}
		#endregion

		#region Properties
		// 1. Features
		[Display(Name = "Session levels (PD H/L/C, Asia, London open)", Order = 1, GroupName = "1. Features")] public bool ShowSessionLevels { get; set; }
		[Display(Name = "London session range", Order = 2, GroupName = "1. Features")] public bool ShowLondonRange { get; set; }
		[Display(Name = "New York opening range", Order = 3, GroupName = "1. Features")] public bool ShowNyOpeningRange { get; set; }
		[Display(Name = "Session VWAP", Order = 4, GroupName = "1. Features")] public bool ShowVwap { get; set; }
		[Display(Name = "VARIS bands", Order = 5, GroupName = "1. Features")] public bool ShowVarisBands { get; set; }
		[Display(Name = "Daily pivots", Order = 6, GroupName = "1. Features")] public bool ShowPivots { get; set; }
		[Display(Name = "Support / resistance", Order = 7, GroupName = "1. Features")] public bool ShowSupportResistance { get; set; }
		[Display(Name = "Trendlines", Order = 8, GroupName = "1. Features")] public bool ShowTrendlines { get; set; }
		[Display(Name = "Session fib", Order = 9, GroupName = "1. Features")] public bool ShowFib { get; set; }
		[Display(Name = "Daily file levels", Order = 10, GroupName = "1. Features")] public bool ShowFileLevels { get; set; }
		[Display(Name = "Recap box", Order = 11, GroupName = "1. Features")] public bool ShowRecap { get; set; }
		[Display(Name = "News shading", Order = 12, GroupName = "1. Features")] public bool ShowNews { get; set; }
		[Display(Name = "Pasted levels", Order = 13, GroupName = "1. Features")] public bool ShowPasteLevels { get; set; }
		[Display(Name = "Alerts near levels", Order = 14, GroupName = "1. Features")] public bool EnableAlerts { get; set; }
		[Display(Name = "Chart toggle buttons", Description = "A \"PropSim\" button on the chart toolbar with a tick list to show / hide each part.", Order = 15, GroupName = "1. Features")] public bool ShowChartButtons { get; set; }
		[Display(Name = "Opening gaps (NWOG / NDOG) and 6 PM open", Description = "NWOG: Friday's last price to Sunday's 6 PM open. NDOG: the previous session's last price to today's 6 PM open. Drawn from this chart's own candles.", Order = 16, GroupName = "1. Features")] public bool ShowGaps { get; set; }
		[Display(Name = "HP / MHP (automatic)", Description = "The trader's HP / MHP for this session, read off the trader's charts and logged. Nothing to paste. Nothing is drawn until they are logged.", Order = 17, GroupName = "1. Features")] public bool ShowTraderLevels { get; set; }

		// 2. VARIS: risk interval by product family
		[Display(Name = "NQ / MNQ (Nasdaq 100)", Order = 1, GroupName = "2. VARIS - Risk interval by product family")] public double RiNq { get; set; }
		[Display(Name = "ES / MES (S&P 500)", Order = 2, GroupName = "2. VARIS - Risk interval by product family")] public double RiEs { get; set; }
		[Display(Name = "GC / MGC (Gold)", Order = 3, GroupName = "2. VARIS - Risk interval by product family")] public double RiGc { get; set; }
		[Display(Name = "CL / MCL (Crude Oil)", Order = 4, GroupName = "2. VARIS - Risk interval by product family")] public double RiCl { get; set; }
		[Display(Name = "SI / SIL (Silver)", Order = 5, GroupName = "2. VARIS - Risk interval by product family")] public double RiSi { get; set; }
		[Display(Name = "VIX (Volatility Index)", Order = 6, GroupName = "2. VARIS - Risk interval by product family")] public double RiVix { get; set; }
		[Display(Name = "YM / MYM (Dow Jones)", Order = 7, GroupName = "2. VARIS - Risk interval by product family")] public double RiYm { get; set; }
		[Display(Name = "RTY / M2K (Russell 2000)", Order = 8, GroupName = "2. VARIS - Risk interval by product family")] public double RiRty { get; set; }
		[Display(Name = "BTC (Bitcoin)", Order = 9, GroupName = "2. VARIS - Risk interval by product family")] public double RiBtc { get; set; }
		[Display(Name = "NG (Natural Gas)", Order = 10, GroupName = "2. VARIS - Risk interval by product family")] public double RiNg { get; set; }
		[Display(Name = "6E / M6E (Euro)", Order = 11, GroupName = "2. VARIS - Risk interval by product family")] public double Ri6E { get; set; }
		[Display(Name = "6B / M6B (Pound)", Order = 12, GroupName = "2. VARIS - Risk interval by product family")] public double Ri6B { get; set; }
		[Display(Name = "6J / MJY (Yen)", Order = 13, GroupName = "2. VARIS - Risk interval by product family")] public double Ri6J { get; set; }
		[Display(Name = "Other instrument - risk interval (points)", Order = 14, GroupName = "2. VARIS - Risk interval by product family")] public double RiOther { get; set; }
		[Display(Name = "Force use of 'Other' RI regardless of detected symbol", Order = 15, GroupName = "2. VARIS - Risk interval by product family")] public bool ForceOther { get; set; }
		[Range(1, 100)][Display(Name = "Margin divisor (for a pasted MARGIN)", Description = "A pasted 'MARGIN 42557' (CME's maintenance margin, long, for the contract month the trader uses) sets this chart's RI to margin / dollars per point / this number, rounded to the tick. 7.276 reproduces the trader's NQ, ES, gold and crude numbers for 10 Dec and his NQ number for 11 Dec. A pasted RI wins over a pasted margin.", Order = 16, GroupName = "2. VARIS - Risk interval by product family")] public double MarginDivisor { get; set; }
		[Display(Name = "Use the trader's logged RI (automatic)", Description = "The bands use the trader's risk interval for each trading day from the levels log (his last one until a new one is logged). A pasted RI wins over it; the numbers above are used when there is none.", Order = 17, GroupName = "2. VARIS - Risk interval by product family")] public bool UseTraderRi { get; set; }

		[Display(Name = "VIX futures symbol (front month)", Description = "Stored only; not used in any calculation yet.", Order = 1, GroupName = "3. VARIS - Volatility reference")] public string VixSymbol { get; set; }
		[Display(Name = "VWAP anchor", Order = 1, GroupName = "4. VARIS - Session anchor")] public PslVwapAnchor VwapAnchor { get; set; }
		[Display(Name = "VWAP and DD from the full-size contract", Description = "On a micro chart (MGC, MNQ, MES, MYM, M2K, MCL, SIL, MBT), VWAP, the VARIS bands and the DD band centre are worked out from the full-size contract of the same month (GC, NQ, ES, YM, RTY, CL, SI, BTC), the way the trader's lines are drawn. Needs that contract in your data feed; until it has traded this session, or without its data, this chart's own VWAP and close are used. The info box says which. Changing it reloads the indicator.", Order = 2, GroupName = "4. VARIS - Session anchor")] public bool FullSizeVwap { get; set; }

		[Display(Name = "Half bands (0.5 RI)", Order = 1, GroupName = "5. VARIS - Band visibility")] public bool ShowInnerBands { get; set; }
		[Display(Name = "DD bands (1.0 RI)", Order = 2, GroupName = "5. VARIS - Band visibility")] public bool ShowDdBands { get; set; }
		[Display(Name = "Shaded zone (0.5 to 1.0 RI)", Order = 3, GroupName = "5. VARIS - Band visibility")] public bool ShowZoneShading { get; set; }
		[Display(Name = "1/3 and 2/3 bands", Order = 6, GroupName = "5. VARIS - Band visibility")] public bool ShowThirdBands { get; set; }
		[Display(Name = "Band price labels", Order = 4, GroupName = "5. VARIS - Band visibility")] public bool ShowBandLabels { get; set; }
		[Display(Name = "Live VWAP and bands on the forming candle", Description = "Extends VWAP and the bands to the candle that is still forming (drawn slightly faded). Closed candles are not changed.", Order = 7, GroupName = "5. VARIS - Band visibility")] public bool LiveBands { get; set; }
		[Display(Name = "RI source", Description = "Manual = your numbers. Daily file estimate = calibrated estimate from the daily file (NQ / MNQ). Show both = estimate drawn dashed beside yours.", Order = 5, GroupName = "5. VARIS - Band visibility")] public PslRiSource RiSource { get; set; }
		[Display(Name = "DD bands centre", Description = "Previous close = flat lines at the previous session's last price (5 PM New York) plus and minus the RI, the way the trader's published DD lines are drawn. Vwap = the lines follow VWAP plus and minus the RI (the old way). The shaded zone and the other bands always follow VWAP.", Order = 8, GroupName = "5. VARIS - Band visibility")] public PslDdCentre DdCentre { get; set; }

		[Display(Name = "New York opening range start", Order = 1, GroupName = "6. Levels")] public PslNyOpen NyOpenTime { get; set; }
		[Display(Name = "Paste levels", Description = "e.g. RI 291.75, MHP 26684.28, WHP 26807.91 (label then price; separate with commas, semicolons or new lines). 'RI' sets the VARIS risk interval for this chart instead of drawing a line. 'MARGIN 42557' (CME's long maintenance margin) sets the RI from the margin when no RI is pasted.", Order = 2, GroupName = "6. Levels")] public string PasteLevels { get; set; }
		[Range(0, 8)][Display(Name = "Weekly opening gaps to show (NWOG)", Description = "This week's and earlier weeks'. Needs that many weeks of data on the chart.", Order = 3, GroupName = "6. Levels")] public int WeekGapsToShow { get; set; }
		[Range(0, 10)][Display(Name = "Daily opening gaps to show (NDOG)", Description = "Today's and earlier days' gaps from the 5 PM close to the 6 PM open, newest first (3 = today's and the two before). Sunday's gap is the NWOG. Needs those days on the chart.", Order = 4, GroupName = "6. Levels")] public int DayGapsToShow { get; set; }
		[Display(Name = "Gap middle line (50%)", Description = "Dotted line halfway between a gap's top and bottom (gaps wider than 8 ticks).", Order = 5, GroupName = "6. Levels")] public bool ShowGapMid { get; set; }
		[Range(8, 24)][Display(Name = "Label font size", Order = 6, GroupName = "6. Levels")] public int LabelFontSize { get; set; }

		[Range(2, 50)][Display(Name = "Swing strength (bars each side)", Order = 1, GroupName = "7. Support / resistance and trendlines")] public int SwingStrength { get; set; }
		[Range(0, 30)][Display(Name = "Max S/R levels", Order = 2, GroupName = "7. Support / resistance and trendlines")] public int SrMaxLevels { get; set; }
		[Range(0.01, 5)][Display(Name = "Merge tolerance (x ATR)", Order = 3, GroupName = "7. Support / resistance and trendlines")] public double SrToleranceAtr { get; set; }
		[Range(50, 100000)][Display(Name = "Lookback (bars)", Order = 4, GroupName = "7. Support / resistance and trendlines")] public int SrLookbackBars { get; set; }
		[Range(0, 1000)][Display(Name = "Trendline break allowance (ticks)", Order = 5, GroupName = "7. Support / resistance and trendlines")] public int TrendBreakTicks { get; set; }
		[Display(Name = "Fib levels", Description = "Comma-separated ratios of today's session range, e.g. 0, 0.5, 1", Order = 6, GroupName = "7. Support / resistance and trendlines")] public string FibLevels { get; set; }

		[Display(Name = "Daily file URL or path", Order = 1, GroupName = "8. Daily file")] public string FileUrl { get; set; }
		[Range(1, 240)][Display(Name = "Refresh every (minutes)", Order = 2, GroupName = "8. Daily file")] public int RefreshMinutes { get; set; }
		[Range(0, 120)][Display(Name = "News shading (minutes each side)", Order = 3, GroupName = "8. Daily file")] public int NewsShadeMinutes { get; set; }
		[Range(1, 1000)][Display(Name = "Alert distance (ticks)", Order = 4, GroupName = "8. Daily file")] public int AlertTicks { get; set; }
		[Display(Name = "Alert sound file", Order = 5, GroupName = "8. Daily file")] public string AlertSound { get; set; }
		[Range(1, 1000)][Display(Name = "Warn when file and chart PD High / Low differ by more than (ticks)", Order = 6, GroupName = "8. Daily file")] public int FileCheckTicks { get; set; }
		[Display(Name = "HP / MHP and RI file URL or path", Order = 7, GroupName = "8. Daily file")] public string TraderFileUrl { get; set; }

		[XmlIgnore][Display(Name = "Session levels", Order = 1, GroupName = "9. Colours")] public Brush SessionBrush { get; set; }
		[Browsable(false)] public string SessionBrushSerialize { get { return Serialize.BrushToString(SessionBrush); } set { SessionBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Daily file levels", Order = 2, GroupName = "9. Colours")] public Brush FileBrush { get; set; }
		[Browsable(false)] public string FileBrushSerialize { get { return Serialize.BrushToString(FileBrush); } set { FileBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Pasted levels", Order = 3, GroupName = "9. Colours")] public Brush PasteBrush { get; set; }
		[Browsable(false)] public string PasteBrushSerialize { get { return Serialize.BrushToString(PasteBrush); } set { PasteBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Support / resistance", Order = 4, GroupName = "9. Colours")] public Brush SrBrush { get; set; }
		[Browsable(false)] public string SrBrushSerialize { get { return Serialize.BrushToString(SrBrush); } set { SrBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Trendlines", Order = 5, GroupName = "9. Colours")] public Brush TrendBrush { get; set; }
		[Browsable(false)] public string TrendBrushSerialize { get { return Serialize.BrushToString(TrendBrush); } set { TrendBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Fib and pivots", Order = 6, GroupName = "9. Colours")] public Brush FibBrush { get; set; }
		[Browsable(false)] public string FibBrushSerialize { get { return Serialize.BrushToString(FibBrush); } set { FibBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "News shading", Order = 7, GroupName = "9. Colours")] public Brush NewsBrush { get; set; }
		[Browsable(false)] public string NewsBrushSerialize { get { return Serialize.BrushToString(NewsBrush); } set { NewsBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "VARIS zone shading", Order = 8, GroupName = "9. Colours")] public Brush ZoneBrush { get; set; }
		[Browsable(false)] public string ZoneBrushSerialize { get { return Serialize.BrushToString(ZoneBrush); } set { ZoneBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Recap box background", Order = 9, GroupName = "9. Colours")] public Brush RecapBackBrush { get; set; }
		[Browsable(false)] public string RecapBackBrushSerialize { get { return Serialize.BrushToString(RecapBackBrush); } set { RecapBackBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Opening gaps and 6 PM open", Order = 10, GroupName = "9. Colours")] public Brush GapBrush { get; set; }
		[Browsable(false)] public string GapBrushSerialize { get { return Serialize.BrushToString(GapBrush); } set { GapBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Pasted MHP (MHP, Dyn MHP)", Description = "Pasted levels named MHP, Dyn MHP or Dynamic MHP. Orange as on the trader's chart.", Order = 11, GroupName = "9. Colours")] public Brush MhpBrush { get; set; }
		[Browsable(false)] public string MhpBrushSerialize { get { return Serialize.BrushToString(MhpBrush); } set { MhpBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Pasted HP (HP, Dyn HP)", Description = "Pasted levels named HP, Dyn HP or Dynamic HP. Teal as on the trader's chart.", Order = 12, GroupName = "9. Colours")] public Brush HpBrush { get; set; }
		[Browsable(false)] public string HpBrushSerialize { get { return Serialize.BrushToString(HpBrush); } set { HpBrush = Serialize.StringToBrush(value); } }

		// 10. Levels broken warning
		[Display(Name = "Levels broken warning", Description = "A red banner, a thick red DD line and a line at the top of the info box once price has gone far past a DD band (previous 5 PM close +/- RI), with how often price came back to the band the same session from that far (NQ / MNQ and ES / MES). Ends when price trades back to the band, or at the 6 PM reset.", Order = 1, GroupName = "10. Levels broken warning")] public bool WarnLevelsBroken { get; set; }
		[Range(0.25, 2)][Display(Name = "Warn once price is this far past a DD band (RI)", Description = "0.5 = half the RI (145 points at RI 290). The study's numbers are for 0.25, 0.5, 0.75, 1, 1.5 and 2 RI.", Order = 2, GroupName = "10. Levels broken warning")] public double WarnAtRi { get; set; }
		[Display(Name = "Alert (sound and Alerts window)", Description = "When the warning starts, and again at 1 RI and 2 RI past the band; each once per break (price coming back to the band and breaking again alerts again). The sound is the one under 8. Daily file.", Order = 3, GroupName = "10. Levels broken warning")] public bool BrokenAlert { get; set; }
		[XmlIgnore][Display(Name = "Warning colour", Order = 4, GroupName = "10. Levels broken warning")] public Brush BrokenBrush { get; set; }
		[Browsable(false)] public string BrokenBrushSerialize { get { return Serialize.BrushToString(BrokenBrush); } set { BrokenBrush = Serialize.StringToBrush(value); } }

		[Browsable(false)][XmlIgnore] public Series<double> VwapSeries { get { return Values[0]; } }
		#endregion
	}
}

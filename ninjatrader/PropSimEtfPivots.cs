// PropSim ETF Pivots for NinjaTrader 8
// QQQ volume levels (point of control and high-volume nodes) of the last session, the earlier sessions
// of the week and today so far, and the QQQ open / close, in NQ / MNQ prices for the contract month on the chart. QQQ is the biggest Nasdaq-100 ETF (about 75% of their
// dollar volume). A futures data feed has no QQQ data, so the levels come from a file the
// trading-levels repository makes from Yahoo Finance data every half hour in New York hours
// (etf/latest.json). The file shows how each level was worked out.
// Drawing only: this indicator never places, changes or cancels orders.
//
// Install: copy this file to Documents\NinjaTrader 8\bin\Custom\Indicators\,
// open New > NinjaScript Editor, press F5, then add "PropSim ETF Pivots" to an NQ or MNQ chart.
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
	public enum PseLabelSide { RightEdge, LeftEdge }

	public class PropSimEtfPivots : Indicator
	{
		#region Private state
		private class EtfLevel
		{
			public string Label; public string Kind; public string Group; public int Rank; public double Qqq;
			public bool Untested;   // QQQ has not traded at it in regular hours since (previous and earlier sessions)
			public Dictionary<string, double> Prices = new Dictionary<string, double>();   // contract month "2026-12" -> price
		}
		private class EtfContract
		{
			public string Month; public string Name; public string Error; public bool NtFront;
			public double Ratio; public string RatioSession; public int RatioMinutes;
			public bool HasCheck; public DateTime CheckUtc; public double CheckPrice;
		}
		private class EtfFile
		{
			public bool HasGenerated; public DateTime GeneratedUtc;
			public List<EtfContract> Contracts = new List<EtfContract>();
			public List<EtfLevel> Levels = new List<EtfLevel>();
		}
		private class DrawLevel { public string Text; public double Price; public Brush Brush; public float Width; public bool Dashed; }
		private class Row { public DrawLevel Level; public float Want, X, Y, W, H; public SharpDX.DirectWrite.TextLayout Layout; }

		private TimeZoneInfo chartTz, nyTz;
		private volatile EtfFile fileData;
		private volatile string fileError;
		private System.Threading.Timer fileTimer;
		private int downloading;
		private volatile bool pendingBuild;
		private volatile List<DrawLevel> drawLevels = new List<DrawLevel>();
		private volatile string infoText;

		private SharpDX.DirectWrite.TextFormat labelFormat, infoFormat;
		private SharpDX.Direct2D1.StrokeStyle dashStyle;
		private bool dashFailed;
		private readonly Dictionary<Brush, SharpDX.Direct2D1.Brush> dxText = new Dictionary<Brush, SharpDX.Direct2D1.Brush>();
		private readonly Dictionary<Brush, SharpDX.Direct2D1.Brush> dxLine = new Dictionary<Brush, SharpDX.Direct2D1.Brush>();
		private SharpDX.Direct2D1.Brush dxBack;
		private System.Windows.Media.Color dxMadeFor;
		private bool renderErrorShown;
		#endregion

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "QQQ volume levels (POC, high-volume nodes) and the QQQ open / close in NQ / MNQ prices, from the trading-levels file. Drawing only.";
				Name = "PropSim ETF Pivots";
				Calculate = Calculate.OnBarClose;
				IsOverlay = true;
				DisplayInDataBox = false;
				DrawOnPricePanel = true;
				PaintPriceMarkers = false;
				IsSuspendedWhileInactive = true;
				IsAutoScale = true;    // the levels count only when "Fit the levels on the chart" is on

				ShowOpenClose = true;
				PreviousCount = 4;
				EarlierCount = 3;
				EarlierUntestedOnly = true;
				TodayCount = 3;
				CompositeCount = 0;

				LabelSide = PseLabelSide.RightEdge;
				LabelFontSize = 11;
				ShowOffChart = true;
				FitLevels = false;
				ShowInfo = true;
				InfoFontSize = 11;
				CheckPoints = 25;
				HideOnCheckFail = true;

				FileUrl = "https://raw.githubusercontent.com/webeasy2431-gif/trading-levels/main/etf/latest.json";
				RefreshMinutes = 15;

				OpenCloseBrush = Brushes.Gold;
				PreviousBrush = Brushes.DeepSkyBlue;
				EarlierBrush = Brushes.LightSteelBlue;
				TodayBrush = Brushes.LimeGreen;
				CompositeBrush = Brushes.Orchid;
				InfoBackBrush = Brushes.Black;
			}
			else if (State == State.DataLoaded)
			{
				chartTz = Core.Globals.GeneralOptions.TimeZoneInfo;
				nyTz = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
				if (!string.IsNullOrWhiteSpace(FileUrl))
					fileTimer = new System.Threading.Timer(o => LoadFile(), null, 0, Math.Max(1, RefreshMinutes) * 60000);
			}
			else if (State == State.Terminated)
			{
				if (fileTimer != null) { fileTimer.Dispose(); fileTimer = null; }
				DisposeDx();
				if (labelFormat != null) { labelFormat.Dispose(); labelFormat = null; }
				if (infoFormat != null) { infoFormat.Dispose(); infoFormat = null; }
				if (dashStyle != null) { dashStyle.Dispose(); dashStyle = null; }
			}
		}

		protected override void OnBarUpdate()
		{
			if (State == State.Historical && CurrentBar < Count - 2) return;   // only the last bars of the history
			Build();
		}

		#region Levels for this chart
		// Works out what to draw, on the indicator's own thread (it reads this chart's bars).
		private void Build()
		{
			List<DrawLevel> levels = new List<DrawLevel>();
			List<string> info = new List<string>();
			EtfFile f = fileData;
			string root = Instrument.MasterInstrument.Name.ToUpperInvariant();
			if (f == null)
				info.Add(fileError != null ? "ETF Pivots: could not load the file (" + fileError + ")." : "ETF Pivots: loading the file...");
			else if (root != "NQ" && root != "MNQ")
				info.Add("ETF Pivots: the QQQ levels are Nasdaq-100 futures prices, so they are drawn only on NQ or MNQ charts (this chart is " + Instrument.MasterInstrument.Name + ").");
			else
			{
				string note;
				EtfContract c = PickContract(f, out note);
				if (c == null)
					info.Add("ETF Pivots: no levels for this chart: " + note);
				else
				{
					info.Add(string.Format(CultureInfo.InvariantCulture, "ETF Pivots: QQQ levels in NQ / MNQ {0} prices (QQQ x {1:0.0000}, the median over {2} matched minutes on {3}).",
						c.Name, c.Ratio, c.RatioMinutes, DayText(c.RatioSession)));
					if (note != null) info.Add("Note: " + note);
					bool failed;
					string check = CheckContract(c, out failed);
					if (check != null) info.Add(check);
					if (!(failed && HideOnCheckFail)) levels = Pick(f, c);
					else info.Add("Levels not drawn (setting: hide levels when the contract check fails).");
				}
				if (f.HasGenerated) info.Add("File made " + MadeText(f.GeneratedUtc) + ".");
				if (fileError != null) info.Add("Last refresh failed (" + fileError + "); showing the file loaded before.");
			}
			drawLevels = levels;
			infoText = ShowInfo ? string.Join("\n", info.ToArray()) : null;
		}

		// The file's contract for this chart: the month in the chart's name ("MNQ 03-27"), or the
		// contract NinjaTrader treats as the front month when the name has none.
		private EtfContract PickContract(EtfFile f, out string note)
		{
			note = null;
			string have = string.Join(", ", f.Contracts.Select(x => x.Name).ToArray());
			Match m = Regex.Match(Instrument.FullName ?? "", @"(\d{2})-(\d{2})\s*$");
			if (m.Success)
			{
				string month = "20" + m.Groups[2].Value + "-" + m.Groups[1].Value;
				EtfContract c = f.Contracts.FirstOrDefault(x => x.Month == month);
				if (c == null) { note = "this chart is the " + m.Groups[1].Value + "-" + m.Groups[2].Value + " contract and the file has " + (have.Length > 0 ? have : "none") + "."; return null; }
				if (c.Ratio <= 0) { note = "the file has no prices for " + c.Name + (c.Error != null ? " (" + c.Error + ")" : "") + "."; return null; }
				return c;
			}
			EtfContract front = f.Contracts.FirstOrDefault(x => x.NtFront && x.Ratio > 0);
			if (front == null) { note = "this chart's name has no contract month, and the file has no prices for the front contract."; return null; }
			note = "this chart's name has no contract month, so the front contract " + front.Name + " is used.";
			return front;
		}

		// The file's price for the contract at its check time (the end of the last minute of the previous
		// regular session) against this chart's last price at that time. Another contract month is
		// hundreds of points away; the same contract is within a point or two.
		private string CheckContract(EtfContract c, out bool failed)
		{
			failed = false;
			if (!c.HasCheck || CurrentBar < 0) return null;
			DateTime t = TimeZoneInfo.ConvertTime(c.CheckUtc, TimeZoneInfo.Utc, chartTz);
			int lo = 0, hi = Math.Min(CurrentBar, Bars.Count - 1), found = -1;
			while (lo <= hi)
			{
				int mid = (lo + hi) / 2;
				if (Bars.GetTime(mid) <= t) { found = mid; lo = mid + 1; } else hi = mid - 1;
			}
			if (found < 0 || (t - Bars.GetTime(found)).TotalMinutes > 15) return null;     // that time is not on this chart
			double chart = Bars.GetClose(found);
			double apart = Math.Abs(chart - c.CheckPrice);
			if (apart <= CheckPoints) return null;
			failed = true;
			DateTime ny = TimeZoneInfo.ConvertTime(c.CheckUtc, TimeZoneInfo.Utc, nyTz);
			return string.Format(CultureInfo.InvariantCulture,
				"CHECK: the file's NQ {0} was {1} at {2} New York, this chart was {3} ({4:0.##} points apart). This chart may be another contract month; the levels would be off by about that much.",
				c.Name, Instrument.MasterInstrument.FormatPrice(c.CheckPrice), ny.ToString("ddd h:mm tt", CultureInfo.InvariantCulture),
				Instrument.MasterInstrument.FormatPrice(chart), apart);
		}

		// The levels the settings ask for, in this contract's prices. Levels on the same price share one label.
		private List<DrawLevel> Pick(EtfFile f, EtfContract c)
		{
			List<DrawLevel> outList = new List<DrawLevel>();
			Dictionary<long, DrawLevel> byPrice = new Dictionary<long, DrawLevel>();
			foreach (EtfLevel l in f.Levels)
			{
				Brush brush; int count;
				if (l.Group == "openclose") { if (!ShowOpenClose) continue; brush = OpenCloseBrush; count = int.MaxValue; }
				else if (l.Group == "previous") { brush = PreviousBrush; count = PreviousCount; }
				else if (l.Group == "earlier") { if (EarlierUntestedOnly && !l.Untested) continue; brush = EarlierBrush; count = EarlierCount; }
				else if (l.Group == "today") { brush = TodayBrush; count = TodayCount; }
				else if (l.Group == "composite") { brush = CompositeBrush; count = CompositeCount; }
				else continue;
				if (l.Group != "openclose" && (l.Rank < 1 || l.Rank > count)) continue;
				double p;
				if (!l.Prices.TryGetValue(c.Month, out p) || p <= 0) continue;
				p = Instrument.MasterInstrument.RoundToTickSize(p);
				long key = (long)Math.Round(p / Math.Max(TickSize, 1e-9));
				DrawLevel d;
				if (byPrice.TryGetValue(key, out d)) { d.Text = d.Text.Substring(0, d.Text.LastIndexOf("  ", StringComparison.Ordinal)) + " / " + l.Label + "  " + Instrument.MasterInstrument.FormatPrice(p); continue; }
				d = new DrawLevel
				{
					Text = l.Label + "  " + Instrument.MasterInstrument.FormatPrice(p), Price = p, Brush = brush,
					Width = l.Kind == "hvn" ? 1f : 2f, Dashed = l.Kind == "hvn",
				};
				byPrice[key] = d;
				outList.Add(d);
			}
			return outList;
		}

		private string DayText(string isoDate)
		{
			DateTime d;
			return DateTime.TryParseExact(isoDate ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)
				? d.ToString("ddd d MMM", CultureInfo.InvariantCulture) : (isoDate ?? "?");
		}

		private string MadeText(DateTime utc)
		{
			DateTime ny = TimeZoneInfo.ConvertTime(utc, TimeZoneInfo.Utc, nyTz);
			string s = ny.ToString("ddd d MMM h:mm tt", CultureInfo.InvariantCulture) + " New York";
			TimeSpan age = DateTime.UtcNow - utc;
			if (age.TotalHours >= 48) s += string.Format(CultureInfo.InvariantCulture, " ({0:0} days ago)", Math.Floor(age.TotalDays));
			else if (age.TotalHours >= 1) s += string.Format(CultureInfo.InvariantCulture, " ({0:0} h ago)", Math.Floor(age.TotalHours));
			return s;
		}
		#endregion

		#region File
		private void LoadFile()
		{
			if (Interlocked.Exchange(ref downloading, 1) == 1) return;
			try
			{
				string json;
				if (FileUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
				{
					ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
					using (WebClient wc = new WebClient())
					{
						wc.Encoding = Encoding.UTF8;
						wc.Headers.Add("User-Agent", "PropSimEtfPivots/1.0");
						json = wc.DownloadString(FileUrl + (FileUrl.Contains("?") ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks);
					}
				}
				else json = File.ReadAllText(FileUrl);
				fileData = ParseFile(json);
				fileError = null;
			}
			catch (Exception e)
			{
				fileError = e.Message;
				Print("PropSim ETF Pivots: could not load the file: " + e.Message);
			}
			finally { Interlocked.Exchange(ref downloading, 0); }
			Redraw();
		}

		private static EtfFile ParseFile(string json)
		{
			Dictionary<string, object> root = MiniJson.Parse(json) as Dictionary<string, object>;
			if (root == null) throw new FormatException("not a JSON object");
			EtfFile f = new EtfFile();
			DateTimeOffset dto;
			if (DateTimeOffset.TryParse(Get(root, "generatedAt") as string, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
			{ f.GeneratedUtc = dto.UtcDateTime; f.HasGenerated = true; }
			List<object> contracts = Get(root, "contracts") as List<object>;
			if (contracts != null)
				foreach (object o in contracts)
				{
					Dictionary<string, object> c = o as Dictionary<string, object>;
					if (c == null) continue;
					EtfContract k = new EtfContract
					{
						Month = Get(c, "month") as string, Name = Get(c, "name") as string, Error = Get(c, "error") as string,
						NtFront = Get(c, "ntFront") is bool && (bool)Get(c, "ntFront"),
						Ratio = ToD(Get(c, "ratio")), RatioSession = Get(c, "ratioSession") as string, RatioMinutes = (int)ToD(Get(c, "ratioMinutes")),
					};
					if (k.Month == null || k.Name == null) continue;
					Dictionary<string, object> chk = Get(c, "check") as Dictionary<string, object>;
					if (chk != null && ToD(Get(chk, "price")) > 0 &&
						DateTimeOffset.TryParse(Get(chk, "time") as string, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out dto))
					{ k.HasCheck = true; k.CheckUtc = dto.UtcDateTime; k.CheckPrice = ToD(Get(chk, "price")); }
					f.Contracts.Add(k);
				}
			List<object> levels = Get(root, "levels") as List<object>;
			if (levels != null)
				foreach (object o in levels)
				{
					Dictionary<string, object> l = o as Dictionary<string, object>;
					if (l == null) continue;
					EtfLevel e = new EtfLevel
					{
						Label = Get(l, "label") as string ?? "QQQ level", Kind = Get(l, "kind") as string, Group = Get(l, "group") as string,
						Rank = (int)ToD(Get(l, "rank")), Qqq = ToD(Get(l, "qqq")),
						Untested = Get(l, "untested") is bool && (bool)Get(l, "untested"),
					};
					Dictionary<string, object> prices = Get(l, "prices") as Dictionary<string, object>;
					if (prices != null)
						foreach (KeyValuePair<string, object> kv in prices)
							if (ToD(kv.Value) > 0) e.Prices[kv.Key] = ToD(kv.Value);
					f.Levels.Add(e);
				}
			return f;
		}

		private static object Get(Dictionary<string, object> d, string key) { object v; return d != null && d.TryGetValue(key, out v) ? v : null; }
		private static double ToD(object o) { return o is double ? (double)o : 0; }

		// Rebuild after a download, on the indicator's own thread. Before the chart is live, OnRender asks again.
		private void Redraw()
		{
			try
			{
				if (State == State.Realtime)
					TriggerCustomEvent(o => { if (CurrentBar >= 0) Build(); ForceRefresh(); }, null);
				else pendingBuild = true;
			}
			catch (Exception e) { Print("PropSim ETF Pivots: redraw failed: " + e.Message); }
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

		#region Rendering
		public override void OnRenderTargetChanged()
		{
			DisposeDx();
		}

		protected override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			if (RenderTarget == null || ChartBars == null || ChartPanel == null) return;
			if (pendingBuild && State == State.Realtime) { pendingBuild = false; Redraw(); }
			SharpDX.DirectWrite.TextLayout infoLayout = null;
			try
			{
				System.Windows.Media.Color bg = ChartBackgroundColor();
				if (bg != dxMadeFor) { DisposeDx(); dxMadeFor = bg; }
				// The info box is measured first so the labels keep clear of it, and drawn last so it sits on top.
				string info = infoText;
				float infoX = 0, infoY = ChartPanel.Y + ChartPanel.H, infoW = 0;
				if (!string.IsNullOrEmpty(info)) infoLayout = InfoLayout(info, out infoX, out infoY, out infoW);
				List<DrawLevel> levels = drawLevels;
				if (levels != null && levels.Count > 0) DrawLevels(chartControl, chartScale, levels, infoX - 4, infoX + infoW + 4, infoY - 3);
				if (infoLayout != null) DrawInfo(infoLayout, infoX, infoY);
			}
			catch (Exception e)
			{
				if (!renderErrorShown) { renderErrorShown = true; Print("PropSim ETF Pivots: could not draw: " + e.Message); }
			}
			finally
			{
				if (infoLayout != null) infoLayout.Dispose();
			}
		}

		// With "Fit the levels on the chart" on, the chart's automatic price scale takes in the levels as well
		// as the bars (NinjaTrader combines this with the bars' own range). Off: the default (nothing added).
		public override void OnCalculateMinMax()
		{
			List<DrawLevel> levels = drawLevels;
			if (!FitLevels || levels == null || levels.Count == 0) { base.OnCalculateMinMax(); return; }
			double lo = double.MaxValue, hi = double.MinValue;
			foreach (DrawLevel l in levels) { lo = Math.Min(lo, l.Price); hi = Math.Max(hi, l.Price); }
			MinValue = lo;
			MaxValue = hi;
		}

		// Each level as a line across the chart, with its name and price in a column at one edge,
		// pushed apart so no two labels overlap. A short line joins a label to its level when it had to move.
		// Levels above or below what the chart shows get a tag at the top or bottom of the column instead:
		// the nearest one, how far it is from the last price, and how many more there are.
		// The column stops above the info box when the two would overlap (infoLeft..infoRight, from infoTop down).
		private void DrawLevels(ChartControl cc, ChartScale cs, List<DrawLevel> levels, float infoLeft, float infoRight, float infoTop)
		{
			if (labelFormat == null)
			{
				labelFormat = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, Math.Max(6, LabelFontSize));
				labelFormat.WordWrapping = SharpDX.DirectWrite.WordWrapping.NoWrap;
			}
			if (dashStyle == null && !dashFailed)
			{
				try
				{
					SharpDX.Direct2D1.StrokeStyleProperties props = new SharpDX.Direct2D1.StrokeStyleProperties();
					props.DashStyle = SharpDX.Direct2D1.DashStyle.Dash;
					props.MiterLimit = 10f;
					dashStyle = new SharpDX.Direct2D1.StrokeStyle(Core.Globals.D2DFactory, props);
				}
				catch (Exception e) { dashFailed = true; Print("PropSim ETF Pivots: dashed lines not available, nodes drawn solid: " + e.Message); }
			}
			float top = ChartPanel.Y, bottom = ChartPanel.Y + ChartPanel.H, left = ChartPanel.X, right = ChartPanel.X + ChartPanel.W;
			List<Row> rows = new List<Row>();
			List<DrawLevel> above = new List<DrawLevel>(), below = new List<DrawLevel>();
			Row upTag = null, downTag = null;
			try
			{
				foreach (DrawLevel l in levels)
				{
					float y = cs.GetYByValue(l.Price);
					if (y < top) { above.Add(l); continue; }
					if (y > bottom) { below.Add(l); continue; }
					SharpDX.Direct2D1.Brush lb = LineDx(l.Brush);
					if (l.Dashed && dashStyle != null) RenderTarget.DrawLine(new SharpDX.Vector2(left, y), new SharpDX.Vector2(right, y), lb, l.Width, dashStyle);
					else RenderTarget.DrawLine(new SharpDX.Vector2(left, y), new SharpDX.Vector2(right, y), lb, l.Width);
					Row r = new Row { Level = l, Want = y };
					r.Layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, l.Text, labelFormat, 2000, 200);
					r.W = r.Layout.Metrics.Width; r.H = r.Layout.Metrics.Height;
					rows.Add(r);
				}
				if (ShowOffChart)
				{
					double last = LastPrice();
					if (above.Count > 0) upTag = OffChartTag(above.OrderBy(l => l.Price).First(), above.Count, true, last);
					if (below.Count > 0) downTag = OffChartTag(below.OrderByDescending(l => l.Price).First(), below.Count, false, last);
				}
				List<Row> all = new List<Row>(rows);
				if (upTag != null) all.Add(upTag);
				if (downTag != null) all.Add(downTag);
				if (all.Count == 0) return;
				rows = rows.OrderBy(r => r.Want).ToList();
				// The labels share one column as wide as the widest label; each tag sits against the edge on its own,
				// so a long tag does not push the labels away from the edge.
				bool rightSide = LabelSide == PseLabelSide.RightEdge;
				float h = all.Max(r => r.H) + 2, maxW = rows.Count > 0 ? rows.Max(r => r.W) : 0;
				float colX = rightSide ? Math.Max(left + 16, right - maxW - 8) : left + 16;
				float spanL = float.MaxValue, spanR = float.MinValue;
				foreach (Row r in all)
				{
					r.X = r == upTag || r == downTag ? (rightSide ? Math.Max(left + 16, right - r.W - 8) : left + 16) : colX;
					spanL = Math.Min(spanL, r.X - 3); spanR = Math.Max(spanR, r.X + r.W + 3);
				}
				float colBottom = bottom;
				if (infoTop < bottom && spanL < infoRight && spanR > infoLeft) colBottom = Math.Max(top + h, infoTop - 2);
				float rowTop = top + (upTag != null ? h : 0), rowBottom = colBottom - (downTag != null ? h : 0);
				if (upTag != null) upTag.Y = top + h / 2;
				if (downTag != null) downTag.Y = colBottom - h / 2;
				for (int i = 0; i < rows.Count; i++)
					rows[i].Y = Math.Max(rows[i].Want, i == 0 ? rowTop + h / 2 : rows[i - 1].Y + h);
				if (rows.Count > 0 && rows[rows.Count - 1].Y > rowBottom - h / 2)
				{
					rows[rows.Count - 1].Y = rowBottom - h / 2;
					for (int i = rows.Count - 2; i >= 0; i--) rows[i].Y = Math.Min(rows[i].Y, rows[i + 1].Y - h);
				}
				if (dxBack == null)
				{
					Brush back = cc.Properties.ChartBackground ?? Brushes.Black;
					dxBack = back.ToDxBrush(RenderTarget);
				}
				foreach (Row r in all)
				{
					SharpDX.Direct2D1.Brush tb = TextDx(r.Level.Brush);
					if (r != upTag && r != downTag && Math.Abs(r.Y - r.Want) > 1.5f)
					{
						tb.Opacity = 0.6f;
						RenderTarget.DrawLine(new SharpDX.Vector2(r.X - 12, r.Want), new SharpDX.Vector2(r.X - 3, r.Y), tb, 1f);
						tb.Opacity = 1f;
					}
					dxBack.Opacity = 0.8f;
					RenderTarget.FillRectangle(new SharpDX.RectangleF(r.X - 3, r.Y - h / 2, r.W + 6, h), dxBack);
					dxBack.Opacity = 1f;
					RenderTarget.DrawTextLayout(new SharpDX.Vector2(r.X, r.Y - r.H / 2), r.Layout, tb, SharpDX.Direct2D1.DrawTextOptions.NoSnap);
				}
			}
			finally
			{
				foreach (Row r in rows) if (r.Layout != null) r.Layout.Dispose();
				if (upTag != null && upTag.Layout != null) upTag.Layout.Dispose();
				if (downTag != null && downTag.Layout != null) downTag.Layout.Dispose();
			}
		}

		// "(up arrow) 6 levels above the chart, nearest: QQQ Open Tue  26575.25 (+162.75)", in the nearest level's colour.
		private Row OffChartTag(DrawLevel nearest, int count, bool up, double last)
		{
			string where = up ? "above" : "below";
			string text = (up ? "\u25B2 " : "\u25BC ")
				+ (count == 1 ? "Off the chart " + where + ": " : count + " levels " + where + " the chart, nearest: ")
				+ nearest.Text;
			if (!double.IsNaN(last))
			{
				double d = nearest.Price - last;
				text += " (" + (d >= 0 ? "+" : "-") + Instrument.MasterInstrument.FormatPrice(Math.Abs(d)) + ")";
			}
			Row r = new Row { Level = nearest };
			r.Layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, text, labelFormat, 2000, 200);
			r.W = r.Layout.Metrics.Width; r.H = r.Layout.Metrics.Height;
			return r;
		}

		// The chart's last price, for the distance to a level off the chart.
		private double LastPrice()
		{
			try { if (Bars != null && Bars.Count > 0) return Bars.GetClose(Bars.Count - 1); }
			catch (Exception) { }
			return double.NaN;
		}

		// Where the levels come from, bottom left (PropSim Levels uses the top left), above NinjaTrader's
		// copyright line. Returns the laid-out text and where it goes; the caller disposes it.
		private SharpDX.DirectWrite.TextLayout InfoLayout(string info, out float x, out float y, out float w)
		{
			if (infoFormat == null)
			{
				infoFormat = new SharpDX.DirectWrite.TextFormat(Core.Globals.DirectWriteFactory, "Arial", SharpDX.DirectWrite.FontWeight.Normal, SharpDX.DirectWrite.FontStyle.Normal, Math.Max(6, InfoFontSize));
				infoFormat.WordWrapping = SharpDX.DirectWrite.WordWrapping.Wrap;
			}
			float maxW = Math.Max(80f, Math.Min(620f, ChartPanel.W - 24f));
			SharpDX.DirectWrite.TextLayout layout = new SharpDX.DirectWrite.TextLayout(Core.Globals.DirectWriteFactory, info, infoFormat, maxW, Math.Max(20f, ChartPanel.H - 10f));
			x = ChartPanel.X + 8;
			y = Math.Max(ChartPanel.Y + 4, ChartPanel.Y + ChartPanel.H - layout.Metrics.Height - 30);
			w = layout.Metrics.Width;
			return layout;
		}

		private void DrawInfo(SharpDX.DirectWrite.TextLayout layout, float x, float y)
		{
			if (!IsHidden(InfoBackBrush))
			{
				SharpDX.Direct2D1.Brush back = LineDx(InfoBackBrush);
				back.Opacity = 0.7f;
				RenderTarget.FillRectangle(new SharpDX.RectangleF(x - 4, y - 3, layout.Metrics.Width + 8, layout.Metrics.Height + 6), back);
				back.Opacity = 1f;
			}
			RenderTarget.DrawTextLayout(new SharpDX.Vector2(x, y), layout, LineDx(IsHidden(InfoBackBrush) ? TextBrushForBackground() : Brushes.White), SharpDX.Direct2D1.DrawTextOptions.NoSnap);
		}

		private Brush TextBrushForBackground() { return Luma(dxMadeFor) > 0.5 ? Brushes.Black : Brushes.White; }

		private static bool IsHidden(Brush b)
		{
			System.Windows.Media.SolidColorBrush s = b as System.Windows.Media.SolidColorBrush;
			return b == null || (s != null && s.Color.A == 0);
		}

		// Text colour: light colours are darkened on a light chart background so labels stay readable.
		private SharpDX.Direct2D1.Brush TextDx(Brush wpf)
		{
			SharpDX.Direct2D1.Brush b;
			if (dxText.TryGetValue(wpf, out b) && b != null && !b.IsDisposed) return b;
			b = (Luma(dxMadeFor) > 0.5 ? Darken(wpf) : wpf).ToDxBrush(RenderTarget);
			dxText[wpf] = b;
			return b;
		}

		private SharpDX.Direct2D1.Brush LineDx(Brush wpf)
		{
			SharpDX.Direct2D1.Brush b;
			if (dxLine.TryGetValue(wpf, out b) && b != null && !b.IsDisposed) return b;
			b = wpf.ToDxBrush(RenderTarget);
			dxLine[wpf] = b;
			return b;
		}

		private void DisposeDx()
		{
			foreach (SharpDX.Direct2D1.Brush b in dxText.Values) if (b != null && !b.IsDisposed) b.Dispose();
			foreach (SharpDX.Direct2D1.Brush b in dxLine.Values) if (b != null && !b.IsDisposed) b.Dispose();
			dxText.Clear(); dxLine.Clear();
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

		#region Properties
		// 1. Levels
		[Display(Name = "QQQ open and close", Description = "The QQQ official close of the last session and the open of today's (or the last) session, in futures prices.", Order = 1, GroupName = "1. Levels")]
		public bool ShowOpenClose { get; set; }
		[Range(0, 6)][Display(Name = "Previous session: POC + nodes", Description = "How many of the last full session's volume levels to draw: 1 = the POC only, 4 = the POC and the next 3 nodes. 0 = none.", Order = 2, GroupName = "1. Levels")]
		public int PreviousCount { get; set; }
		[Range(0, 6)][Display(Name = "Earlier sessions: POC + nodes", Description = "The same for each session before the last one in the file (up to four, the last week): 1 = each one's POC, 3 = its POC and next 2 nodes. Useful when price is back in an area an earlier session traded. 0 = none.", Order = 3, GroupName = "1. Levels")]
		public int EarlierCount { get; set; }
		[Display(Name = "Earlier sessions: only levels not traded at since", Description = "Draw an earlier session's level only if QQQ has not traded at that price in regular hours since (today so far included), so price has not been back to it. Off: draw them all.", Order = 4, GroupName = "1. Levels")]
		public bool EarlierUntestedOnly { get; set; }
		[Range(0, 6)][Display(Name = "Today so far: POC + nodes", Description = "Volume levels of today's session so far (from 30 minutes after the 9:30 open, updated every half hour). 0 = none.", Order = 5, GroupName = "1. Levels")]
		public int TodayCount { get; set; }
		[Range(0, 6)][Display(Name = "Last 5 sessions together: POC + nodes", Description = "Volume levels of up to the last five full sessions added together. 0 = none.", Order = 6, GroupName = "1. Levels")]
		public int CompositeCount { get; set; }

		// 2. Display
		[Display(Name = "Labels", Description = "Right edge, or left edge if they sit on top of another indicator's labels.", Order = 1, GroupName = "2. Display")]
		public PseLabelSide LabelSide { get; set; }
		[Range(6, 30)][Display(Name = "Label font size", Order = 2, GroupName = "2. Display")]
		public int LabelFontSize { get; set; }
		[Display(Name = "Tag levels that are off the chart", Description = "When levels are above or below the prices the chart shows, a tag at the top or bottom edge names the nearest one, its distance from the last price, and how many more there are.", Order = 3, GroupName = "2. Display")]
		public bool ShowOffChart { get; set; }
		[Display(Name = "Fit the levels on the chart", Description = "The chart's automatic price scale takes in the levels as well as the bars, so every level is on screen. Far-away levels squeeze the bars. Needs Auto scale (Visual section) ticked, as it is by default.", Order = 4, GroupName = "2. Display")]
		public bool FitLevels { get; set; }
		[Display(Name = "Info box (bottom left)", Order = 5, GroupName = "2. Display")]
		public bool ShowInfo { get; set; }
		[Range(6, 30)][Display(Name = "Info box font size", Order = 6, GroupName = "2. Display")]
		public int InfoFontSize { get; set; }
		[Range(1.0, 1000.0)][Display(Name = "Contract check: allowed difference (points)", Description = "The file's price for the contract at the last session's close against this chart's. Another contract month is hundreds of points away.", Order = 7, GroupName = "2. Display")]
		public double CheckPoints { get; set; }
		[Display(Name = "Hide levels when the contract check fails", Order = 8, GroupName = "2. Display")]
		public bool HideOnCheckFail { get; set; }

		// 3. File
		[Display(Name = "File (web address or path)", Order = 1, GroupName = "3. File")]
		public string FileUrl { get; set; }
		[Range(1, 1440)][Display(Name = "Reload every (minutes)", Order = 2, GroupName = "3. File")]
		public int RefreshMinutes { get; set; }

		// 4. Colours
		[XmlIgnore][Display(Name = "QQQ open / close", Order = 1, GroupName = "4. Colours")] public Brush OpenCloseBrush { get; set; }
		[Browsable(false)] public string OpenCloseBrushSerialize { get { return Serialize.BrushToString(OpenCloseBrush); } set { OpenCloseBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Previous session", Order = 2, GroupName = "4. Colours")] public Brush PreviousBrush { get; set; }
		[Browsable(false)] public string PreviousBrushSerialize { get { return Serialize.BrushToString(PreviousBrush); } set { PreviousBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Earlier sessions", Order = 3, GroupName = "4. Colours")] public Brush EarlierBrush { get; set; }
		[Browsable(false)] public string EarlierBrushSerialize { get { return Serialize.BrushToString(EarlierBrush); } set { EarlierBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Today so far", Order = 4, GroupName = "4. Colours")] public Brush TodayBrush { get; set; }
		[Browsable(false)] public string TodayBrushSerialize { get { return Serialize.BrushToString(TodayBrush); } set { TodayBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Last 5 sessions", Order = 5, GroupName = "4. Colours")] public Brush CompositeBrush { get; set; }
		[Browsable(false)] public string CompositeBrushSerialize { get { return Serialize.BrushToString(CompositeBrush); } set { CompositeBrush = Serialize.StringToBrush(value); } }
		[XmlIgnore][Display(Name = "Info box background", Order = 6, GroupName = "4. Colours")] public Brush InfoBackBrush { get; set; }
		[Browsable(false)] public string InfoBackBrushSerialize { get { return Serialize.BrushToString(InfoBackBrush); } set { InfoBackBrush = Serialize.StringToBrush(value); } }
		#endregion
	}
}

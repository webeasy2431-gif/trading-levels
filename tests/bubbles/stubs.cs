// Minimal stand-ins for the NinjaTrader 8, WPF and SharpDX types PropSimBubbles.cs and PropSimVelocity.cs
// use, so they compile and run under Mono for testing. Behaviour is only what the tests need.
using System;
using System.Collections.Generic;

namespace System.Windows.Media
{
	public struct Color { public byte A, R, G, B; public static Color FromArgb(byte a, byte r, byte g, byte b) { Color c; c.A = a; c.R = r; c.G = g; c.B = b; return c; } }
	public abstract class Brush { public double Opacity = 1; public string Name; public void Freeze() { } public Brush Clone() { return (Brush)MemberwiseClone(); } public override string ToString() { return Name; } }
	public class SolidColorBrush : Brush { public Color Color; public SolidColorBrush(Color c) { Color = c; } }
	public static class Brushes
	{
		private static Brush B(string n) { SolidColorBrush b = new SolidColorBrush(new Color()); b.Name = n; return b; }
		public static readonly Brush LimeGreen = B("LimeGreen"), OrangeRed = B("OrangeRed"), Gold = B("Gold"), Gray = B("Gray"), DimGray = B("DimGray"), SlateGray = B("SlateGray"),
			DeepSkyBlue = B("DeepSkyBlue"), Orange = B("Orange"), White = B("White"), Black = B("Black"), Transparent = B("Transparent");
	}
}

namespace SharpDX
{
	public struct Vector2 { public float X, Y; public Vector2(float x, float y) { X = x; Y = y; } }
	public struct RectangleF { public float X, Y, Width, Height; public RectangleF(float x, float y, float w, float h) { X = x; Y = y; Width = w; Height = h; } }
}

namespace SharpDX.DirectWrite
{
	public class Factory { }
	public enum FontWeight { Normal }
	public enum FontStyle { Normal }
	public enum WordWrapping { Wrap, NoWrap }
	public class TextFormat : IDisposable { public WordWrapping WordWrapping; public TextFormat(Factory f, string family, FontWeight w, FontStyle s, float size) { } public void Dispose() { } }
}

namespace SharpDX.Direct2D1
{
	public enum AntialiasMode { PerPrimitive, Aliased }
	public class Brush : IDisposable { public string Name; public float Opacity = 1; public bool IsDisposed; public RenderTarget Owner; public static int Alive; public Brush() { Alive++; } public void Dispose() { if (!IsDisposed) Alive--; IsDisposed = true; } }
	public struct Ellipse { public SharpDX.Vector2 Point; public float RadiusX, RadiusY; public Ellipse(SharpDX.Vector2 p, float rx, float ry) { Point = p; RadiusX = rx; RadiusY = ry; } }
	public class Circle { public float X, Y, R, Opacity; public string Colour; public AntialiasMode Mode; }
	public class RenderTarget
	{
		public AntialiasMode AntialiasMode = AntialiasMode.Aliased;
		public List<Circle> Filled = new List<Circle>(), Outlined = new List<Circle>();
		public List<string> Texts = new List<string>();
		public bool Fail;
		private Circle Make(Ellipse e, Brush b)
		{
			if (Fail) throw new InvalidOperationException("test drawing error");
			if (b.IsDisposed || b.Owner != this) throw new InvalidOperationException("wrong or disposed brush");
			return new Circle { X = e.Point.X, Y = e.Point.Y, R = e.RadiusX, Colour = b.Name, Opacity = b.Opacity, Mode = AntialiasMode };
		}
		public void FillEllipse(Ellipse e, Brush b) { Filled.Add(Make(e, b)); }
		public void DrawEllipse(Ellipse e, Brush b, float w) { Outlined.Add(Make(e, b)); }
		public void DrawText(string text, SharpDX.DirectWrite.TextFormat f, SharpDX.RectangleF r, Brush b) { Texts.Add(text); }
	}
}

namespace NinjaTrader.Core
{
	public static class Globals { public static string InstallDir = "NT"; public static SharpDX.DirectWrite.Factory DirectWriteFactory = new SharpDX.DirectWrite.Factory(); }
}

namespace NinjaTrader.Cbi
{
	public enum Priority { Low, Medium, High }
	public enum LogLevel { Information, Warning, Error, Alert }
	public class MasterInstrument { public string Name = "MNQ"; public double TickSize = 0.25; public string FormatPrice(double p) { return p.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture); } }
	public class Instrument { public string FullName = "MNQ 03-27"; public MasterInstrument MasterInstrument = new MasterInstrument(); }
}

namespace NinjaTrader.Gui
{
	public enum DashStyleHelper { Solid, Dash, Dot }
	public enum PlotStyle { Line, Bar }
	public class Stroke { public Stroke(System.Windows.Media.Brush b, int w) { } public Stroke(System.Windows.Media.Brush b, DashStyleHelper d, int w) { } }
	public static class Serialize
	{
		public static string BrushToString(System.Windows.Media.Brush b) { return b == null ? "" : b.Name; }
		public static System.Windows.Media.Brush StringToBrush(string s) { return System.Windows.Media.Brushes.Gray; }
	}
	public static class DxExtensions
	{
		public static SharpDX.Direct2D1.Brush ToDxBrush(this System.Windows.Media.Brush b, SharpDX.Direct2D1.RenderTarget rt) { return new SharpDX.Direct2D1.Brush { Name = b.Name, Owner = rt }; }
	}
}

namespace NinjaTrader.Gui.Tools { public class SimpleFont { public SimpleFont(string family, double size) { } } }

namespace NinjaTrader.Gui.Chart
{
	public class ChartControlProperties { public System.Windows.Media.Brush ChartText = System.Windows.Media.Brushes.White; }
	public class ChartControl { public ChartControlProperties Properties = new ChartControlProperties(); public int GetXByBarIndex(ChartBars cb, int i) { return i * 5; } }
	public class ChartScale { public double Top = 1100, PixelsPerPoint = 2; public int GetYByValue(double v) { return (int)Math.Round((Top - v) * PixelsPerPoint); } }
	public class ChartPanel { public int X, Y, W = 800, H = 600; }
	public class ChartBars { public int FromIndex, ToIndex; }
}

namespace NinjaTrader.Data
{
	public enum BarsPeriodType { Tick, Volume, Range, Second, Minute }
	public class BarsPeriod { public BarsPeriodType BarsPeriodType = BarsPeriodType.Minute; public int Value = 1; }
	public enum MarketDataType { Ask, Bid, Last }
	public class MarketDataEventArgs { public MarketDataType MarketDataType; public double Price, Bid, Ask; public long Volume; public DateTime Time; }
	public class Bars
	{
		public bool IsTickReplay = true;
		public List<DateTime> T = new List<DateTime>(); public List<double> O = new List<double>(), H = new List<double>(), L = new List<double>(), C = new List<double>(), V = new List<double>();
		public int Count { get { return T.Count; } }
	}
}

namespace NinjaTrader.NinjaScript
{
	public enum State { SetDefaults, Configure, DataLoaded, Historical, Transition, Realtime, Terminated }
	public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
	public class BarsAgo<TV>
	{
		private readonly Func<List<TV>> list; private readonly Func<int> cur; public bool Fail;
		public BarsAgo(Func<List<TV>> l, Func<int> c) { list = l; cur = c; }
		public TV this[int ago] { get { if (Fail) throw new InvalidOperationException("test data error"); if (ago < 0) throw new ArgumentOutOfRangeException("ago"); return list()[cur() - ago]; } }
	}
	public class Slot<TV>
	{
		public Dictionary<int, TV> At = new Dictionary<int, TV>(); private readonly Func<int> cur;
		public Slot(Func<int> c) { cur = c; }
		public TV this[int ago] { get { TV v; return At.TryGetValue(cur() - ago, out v) ? v : default(TV); } set { At[cur() - ago] = value; } }
	}
	public class Line { public double Value; }
}

namespace NinjaTrader.NinjaScript.DrawingTools
{
	public enum TextPosition { TopRight }
	public static class Draw { public static void TextFixed(object o, string tag, string text, TextPosition p, System.Windows.Media.Brush b, NinjaTrader.Gui.Tools.SimpleFont f, System.Windows.Media.Brush a, System.Windows.Media.Brush c, int op) { } }
}

namespace NinjaTrader.NinjaScript.Indicators
{
	public abstract class Indicator
	{
		public string Description, Name;
		public NinjaTrader.NinjaScript.Calculate Calculate;
		public bool IsOverlay, DisplayInDataBox, DrawOnPricePanel, PaintPriceMarkers, IsSuspendedWhileInactive, IsAutoScale, IsFirstTickOfBar;
		public int BarsRequiredToPlot;
		public NinjaTrader.NinjaScript.State State;
		public double TickSize { get { return Instrument.MasterInstrument.TickSize; } }
		public NinjaTrader.Cbi.Instrument Instrument = new NinjaTrader.Cbi.Instrument();
		public NinjaTrader.Data.Bars Bars = new NinjaTrader.Data.Bars();
		public NinjaTrader.Data.BarsPeriod BarsPeriod = new NinjaTrader.Data.BarsPeriod();
		public NinjaTrader.Gui.Chart.ChartControl ChartControl = new NinjaTrader.Gui.Chart.ChartControl();
		public NinjaTrader.Gui.Chart.ChartBars ChartBars = new NinjaTrader.Gui.Chart.ChartBars();
		public NinjaTrader.Gui.Chart.ChartPanel ChartPanel = new NinjaTrader.Gui.Chart.ChartPanel();
		public SharpDX.Direct2D1.RenderTarget RenderTarget = new SharpDX.Direct2D1.RenderTarget();
		public int CurrentBar = -1;
		public int Count { get { return Bars.Count; } }
		public NinjaTrader.NinjaScript.BarsAgo<DateTime> Time; public NinjaTrader.NinjaScript.BarsAgo<double> Open, High, Low, Close, Volume;
		public NinjaTrader.NinjaScript.Slot<double>[] Values; public NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>[] PlotBrushes;
		public NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush> BarBrushes, CandleOutlineBrushes, BackBrushes, BackBrushesAll;
		public List<NinjaTrader.NinjaScript.Line> Lines = new List<NinjaTrader.NinjaScript.Line>();
		public List<string> Alerts = new List<string>(), Logged = new List<string>();

		protected Indicator()
		{
			Func<int> cur = () => CurrentBar;
			Time = new NinjaTrader.NinjaScript.BarsAgo<DateTime>(() => Bars.T, cur);
			Open = new NinjaTrader.NinjaScript.BarsAgo<double>(() => Bars.O, cur); High = new NinjaTrader.NinjaScript.BarsAgo<double>(() => Bars.H, cur);
			Low = new NinjaTrader.NinjaScript.BarsAgo<double>(() => Bars.L, cur); Close = new NinjaTrader.NinjaScript.BarsAgo<double>(() => Bars.C, cur);
			Volume = new NinjaTrader.NinjaScript.BarsAgo<double>(() => Bars.V, cur);
			Values = new[] { new NinjaTrader.NinjaScript.Slot<double>(cur), new NinjaTrader.NinjaScript.Slot<double>(cur) };
			PlotBrushes = new[] { new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur), new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur) };
			BarBrushes = new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur); CandleOutlineBrushes = new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur);
			BackBrushes = new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur); BackBrushesAll = new NinjaTrader.NinjaScript.Slot<System.Windows.Media.Brush>(cur);
		}

		protected virtual void OnStateChange() { }
		protected virtual void OnBarUpdate() { }
		protected virtual void OnMarketData(NinjaTrader.Data.MarketDataEventArgs e) { }
		protected virtual void OnRender(NinjaTrader.Gui.Chart.ChartControl cc, NinjaTrader.Gui.Chart.ChartScale cs) { }
		public virtual void OnRenderTargetChanged() { }
		protected void AddPlot(NinjaTrader.Gui.Stroke s, NinjaTrader.Gui.PlotStyle p, string name) { }
		protected void AddLine(NinjaTrader.Gui.Stroke s, double v, string name) { Lines.Add(new NinjaTrader.NinjaScript.Line { Value = v }); }
		public void Alert(string id, NinjaTrader.Cbi.Priority p, string message, string sound, int rearm, System.Windows.Media.Brush back, System.Windows.Media.Brush fore) { Alerts.Add(message + " | " + sound); }
		public void Log(string message, NinjaTrader.Cbi.LogLevel level) { Logged.Add(level + " " + message); }

		// Test hooks. Tick() does what NinjaTrader does for each trade: build the bar, OnBarUpdate, then OnMarketData.
		public void SetState(NinjaTrader.NinjaScript.State s) { State = s; OnStateChange(); }
		public void Tick(DateTime t, double price, long vol, double bid, double ask)
		{
			DateTime end = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0).AddMinutes(1);
			if (Bars.Count == 0 || Bars.T[Bars.Count - 1] != end)
			{
				Bars.T.Add(end); Bars.O.Add(price); Bars.H.Add(price); Bars.L.Add(price); Bars.C.Add(price); Bars.V.Add(vol);
				CurrentBar++; IsFirstTickOfBar = true;
			}
			else
			{
				int i = Bars.Count - 1; Bars.H[i] = Math.Max(Bars.H[i], price); Bars.L[i] = Math.Min(Bars.L[i], price); Bars.C[i] = price; Bars.V[i] += vol;
				IsFirstTickOfBar = false;
			}
			OnBarUpdate();
			OnMarketData(new NinjaTrader.Data.MarketDataEventArgs { MarketDataType = NinjaTrader.Data.MarketDataType.Last, Time = t, Price = price, Volume = vol, Bid = bid, Ask = ask });
		}
		public void Render(int from, int to) { ChartBars.FromIndex = from; ChartBars.ToIndex = to; OnRender(ChartControl, new NinjaTrader.Gui.Chart.ChartScale()); }
	}
}

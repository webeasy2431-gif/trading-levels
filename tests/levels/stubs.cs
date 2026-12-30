// Minimal stand-ins for the NinjaTrader 8, WPF and SharpDX types PropSimLevels.cs uses, so it compiles
// and its bar logic runs under Mono for testing. Behaviour is only what the tests need; drawing is a no-op.
using System;
using System.Collections.Generic;

namespace System.Windows
{
	public struct Thickness { public Thickness(double l, double t, double r, double b) { } }
	public class DependencyObject { }
	public class Window : DependencyObject { public static Window GetWindow(DependencyObject o) { return null; } }
	public class RoutedEventArgs : EventArgs { }
	public delegate void RoutedEventHandler(object sender, RoutedEventArgs e);
}

namespace System.Windows.Controls.Primitives { public enum PlacementMode { Bottom } }

namespace System.Windows.Controls
{
	public enum OverflowMode { Never }
	public class ItemCollection : List<object> { }
	public class ContextMenu : System.Windows.DependencyObject
	{
		public ItemCollection Items = new ItemCollection();
		public event System.Windows.RoutedEventHandler Opened;
		public object PlacementTarget; public System.Windows.Controls.Primitives.PlacementMode Placement; public bool IsOpen;
		public void Fire() { if (Opened != null) Opened(this, null); }
	}
	public class MenuItem : System.Windows.DependencyObject
	{
		public object Header; public bool IsCheckable, StaysOpenOnClick, IsChecked; public double Opacity;
		public event System.Windows.RoutedEventHandler Click;
		public void Fire() { if (Click != null) Click(this, null); }
	}
	public class Button : System.Windows.DependencyObject
	{
		public object Content, ToolTip; public System.Windows.Thickness Margin, Padding; public double FontSize; public ContextMenu ContextMenu;
		public event System.Windows.RoutedEventHandler Click;
		public void Fire() { if (Click != null) Click(this, null); }
	}
	public static class ToolBar { public static void SetOverflowMode(object o, OverflowMode m) { } }
}

namespace System.Windows.Threading
{
	public class Dispatcher
	{
		public void InvokeAsync(Action a) { }
	}
}

namespace System.Windows.Media
{
	public struct Color
	{
		public byte A, R, G, B;
		public static Color FromArgb(byte a, byte r, byte g, byte b) { Color c; c.A = a; c.R = r; c.G = g; c.B = b; return c; }
		public static Color FromRgb(byte r, byte g, byte b) { return FromArgb(255, r, g, b); }
		public static bool operator ==(Color x, Color y) { return x.A == y.A && x.R == y.R && x.G == y.G && x.B == y.B; }
		public static bool operator !=(Color x, Color y) { return !(x == y); }
		public override bool Equals(object o) { return o is Color && (Color)o == this; }
		public override int GetHashCode() { return (A << 24) | (R << 16) | (G << 8) | B; }
	}
	public static class Colors { public static readonly Color Black = Color.FromArgb(255, 0, 0, 0), White = Color.FromArgb(255, 255, 255, 255), Transparent = Color.FromArgb(0, 255, 255, 255); }
	public abstract class Brush
	{
		public double Opacity = 1; public string Name; public bool IsFrozen;
		public override string ToString() { return Name; }
		public void Freeze() { IsFrozen = true; }
		public bool CanFreeze { get { return true; } }
		public Brush Clone() { return (Brush)MemberwiseClone(); }
		public Brush CloneCurrentValue() { return (Brush)MemberwiseClone(); }
	}
	public class SolidColorBrush : Brush { public Color Color; public SolidColorBrush(Color c) { Color = c; } public new SolidColorBrush Clone() { return (SolidColorBrush)MemberwiseClone(); } }
	public static class Brushes
	{
		private static Brush B(string n, byte r, byte g, byte b) { SolidColorBrush x = new SolidColorBrush(Color.FromArgb(255, r, g, b)); x.Name = n; return x; }
		public static readonly Brush Goldenrod = B("Goldenrod", 218, 165, 32), DeepSkyBlue = B("DeepSkyBlue", 0, 191, 255), Orchid = B("Orchid", 218, 112, 214),
			SlateGray = B("SlateGray", 112, 128, 144), LightSeaGreen = B("LightSeaGreen", 32, 178, 170), Silver = B("Silver", 192, 192, 192),
			OrangeRed = B("OrangeRed", 255, 69, 0), SteelBlue = B("SteelBlue", 70, 130, 180), Black = B("Black", 0, 0, 0), MediumPurple = B("MediumPurple", 147, 112, 219),
			HotPink = B("HotPink", 255, 105, 180), DodgerBlue = B("DodgerBlue", 30, 144, 255), Gray = B("Gray", 128, 128, 128), CadetBlue = B("CadetBlue", 95, 158, 160),
			White = B("White", 255, 255, 255), Gold = B("Gold", 255, 215, 0), LimeGreen = B("LimeGreen", 50, 205, 50);
		public static readonly Brush Transparent = MakeTransparent();
		private static Brush MakeTransparent() { SolidColorBrush x = new SolidColorBrush(Colors.Transparent); x.Name = "Transparent"; return x; }
	}
}

namespace SharpDX
{
	public struct Vector2 { public float X, Y; public Vector2(float x, float y) { X = x; Y = y; } }
	public struct RectangleF { public float X, Y, Width, Height; public RectangleF(float x, float y, float w, float h) { X = x; Y = y; Width = w; Height = h; } }
	public struct Size2F { public float Width, Height; }
}

namespace SharpDX.DirectWrite
{
	public class Factory { }
	public enum FontWeight { Normal, Bold }
	public enum FontStyle { Normal }
	public enum WordWrapping { Wrap, NoWrap }
	public class TextFormat : IDisposable
	{
		public float Size; public WordWrapping WordWrapping;
		public TextFormat(Factory f, string family, FontWeight w, FontStyle s, float size) { Size = size; }
		public TextFormat(Factory f, string family, float size) { Size = size; }
		public void Dispose() { }
	}
	public struct TextMetrics { public float Width, Height, WidthIncludingTrailingWhitespace, Left, Top; }
	public class TextLayout : IDisposable
	{
		public TextLayout(Factory f, string text, TextFormat fmt, float w, float h) { Metrics = new TextMetrics { Width = text.Length * 6, Height = 14 }; }
		public TextMetrics Metrics;
		public float MaxWidth, MaxHeight;
		public void Dispose() { }
	}
}

namespace SharpDX.Direct2D1
{
	public enum DrawTextOptions { None, NoSnap, Clip }
	public enum AntialiasMode { PerPrimitive, Aliased }
	public class Brush : IDisposable
	{
		public string Name; public float Opacity = 1; public bool IsDisposed;
		public void Dispose() { IsDisposed = true; }
	}
	public class StrokeStyle : IDisposable { public void Dispose() { } }
	public class RenderTarget
	{
		public AntialiasMode AntialiasMode;
		public List<string> Calls = new List<string>();
		public void DrawLine(SharpDX.Vector2 a, SharpDX.Vector2 b, Brush br, float w) { Calls.Add("line"); }
		public void DrawLine(SharpDX.Vector2 a, SharpDX.Vector2 b, Brush br, float w, StrokeStyle s) { Calls.Add("line"); }
		public void DrawText(string text, SharpDX.DirectWrite.TextFormat f, SharpDX.RectangleF r, Brush br) { Calls.Add("text " + text); }
		public void DrawTextLayout(SharpDX.Vector2 p, SharpDX.DirectWrite.TextLayout l, Brush br, DrawTextOptions o) { Calls.Add("layout"); }
		public void DrawTextLayout(SharpDX.Vector2 p, SharpDX.DirectWrite.TextLayout l, Brush br) { Calls.Add("layout"); }
		public void FillRectangle(SharpDX.RectangleF r, Brush br) { Calls.Add("fill"); }
		public void DrawRectangle(SharpDX.RectangleF r, Brush br, float w) { Calls.Add("rect"); }
	}
}

namespace NinjaTrader.Core
{
	public class GeneralOptionsStub { public TimeZoneInfo TimeZoneInfo; }
	public static class Globals
	{
		public static string UserDataDir = "", InstallDir = "";
		public static GeneralOptionsStub GeneralOptions = new GeneralOptionsStub();
		public static SharpDX.DirectWrite.Factory DirectWriteFactory = new SharpDX.DirectWrite.Factory();
	}
}

namespace NinjaTrader.Cbi
{
	public enum Priority { Low, Medium, High }
	public enum LogLevel { Information, Warning, Error, Alert }
	public class MasterInstrument
	{
		public string Name; public double TickSize = 0.25, PointValue = 2;
		public string FormatPrice(double p) { return p.ToString(TickSize < 0.25 ? "0.0" : "0.00", System.Globalization.CultureInfo.InvariantCulture); }
		public double RoundToTickSize(double p) { return Math.Round(p / TickSize) * TickSize; }
	}
	public class Instrument
	{
		public string FullName; public MasterInstrument MasterInstrument;
		// Test hook: names GetInstrument knows ("NQ 03-27", ...). Empty = every name exists.
		public static HashSet<string> Known = new HashSet<string>();
		public static Instrument GetInstrument(string name)
		{
			if (Known.Count > 0 && !Known.Contains(name)) return null;
			return new Instrument { FullName = name, MasterInstrument = new MasterInstrument { Name = name.Split(' ')[0] } };
		}
	}
}

namespace NinjaTrader.Gui
{
	public enum DashStyleHelper { Solid, Dash, DashDot, DashDotDot, Dot }
	public enum PlotStyle { Line, Hash, Bar, Dot }
	public class Stroke
	{
		public System.Windows.Media.Brush Brush; public float Width = 1; public DashStyleHelper DashStyleHelper;
		public Stroke(System.Windows.Media.Brush b, int w) { Brush = b; Width = w; }
		public Stroke(System.Windows.Media.Brush b, DashStyleHelper d, int w) { Brush = b; DashStyleHelper = d; Width = w; }
		public Stroke(System.Windows.Media.Brush b) { Brush = b; }
	}
	public static class Serialize
	{
		public static string BrushToString(System.Windows.Media.Brush b) { return b == null ? "" : b.Name; }
		public static System.Windows.Media.Brush StringToBrush(string s) { return System.Windows.Media.Brushes.Gray; }
	}
	public static class DxExtensions
	{
		public static SharpDX.Direct2D1.Brush ToDxBrush(this System.Windows.Media.Brush b, SharpDX.Direct2D1.RenderTarget rt)
		{
			SharpDX.Direct2D1.Brush d = new SharpDX.Direct2D1.Brush(); d.Name = b == null ? "" : b.Name; return d;
		}
	}
}

namespace NinjaTrader.Gui.Tools { public class SimpleFont { public SimpleFont(string family, double size) { } public SimpleFont() { } public SharpDX.DirectWrite.TextFormat ToDirectWriteTextFormat() { return new SharpDX.DirectWrite.TextFormat(null, "Arial", 11); } } }

namespace NinjaTrader.Gui.Chart
{
	public class MainMenuItems : List<object> { }
	public class Chart : System.Windows.Window { public MainMenuItems MainMenu = new MainMenuItems(); }
	public class ChartControlProperties { public System.Windows.Media.Brush ChartBackground = System.Windows.Media.Brushes.Black, ChartText = System.Windows.Media.Brushes.White; public NinjaTrader.Gui.Tools.SimpleFont LabelFont = new NinjaTrader.Gui.Tools.SimpleFont(); public float BarDistance = 6; }
	public class ChartControl
	{
		public System.Windows.Threading.Dispatcher Dispatcher = new System.Windows.Threading.Dispatcher();
		public System.Windows.DependencyObject Parent;
		public ChartControlProperties Properties = new ChartControlProperties();
		public float CanvasRight = 800, CanvasLeft = 0;
		public double BarWidth = 4;
		public int GetXByBarIndex(ChartBars cb, int i) { return i * 5; }
		public int GetXByTime(DateTime t) { return 0; }
		public void InvalidateVisual() { }
	}
	public class ChartScale
	{
		public double Top = 110, PixelsPerPoint = 10; public int Height = 600, Width = 80;
		public int GetYByValue(double v) { return (int)Math.Round((Top - v) * PixelsPerPoint); }
		public double GetValueByY(float y) { return Top - y / PixelsPerPoint; }
		public double MaxValue { get { return Top; } } public double MinValue { get { return Top - Height / PixelsPerPoint; } }
	}
	public class ChartPanel { public int X, Y, W = 800, H = 600; }
	public class ChartBars { public int FromIndex, ToIndex; public NinjaTrader.Data.Bars Bars; }
}

namespace NinjaTrader.Data
{
	public enum BarsPeriodType { Tick, Volume, Range, Second, Minute, Day, Week, Month, Year }
	public class Bars
	{
		public List<DateTime> Times = new List<DateTime>();
		public List<double> Opens = new List<double>(), Highs = new List<double>(), Lows = new List<double>(), Closes = new List<double>();
		public List<long> Volumes = new List<long>();
		public int Count { get { return Times.Count; } }
		public DateTime GetTime(int i) { return Times[i]; }
		public double GetOpen(int i) { return Opens[i]; }
		public Func<int, bool> Fail;     // test hook: an error when this bar's high is read
		public double GetHigh(int i) { if (Fail != null && Fail(i)) throw new InvalidOperationException("test error reading bar " + i); return Highs[i]; }
		public double GetLow(int i) { return Lows[i]; }
		public double GetClose(int i) { return Closes[i]; }
		public long GetVolume(int i) { return Volumes[i]; }
		public void Add(DateTime t, double o, double h, double l, double c, long v) { Times.Add(t); Opens.Add(o); Highs.Add(h); Lows.Add(l); Closes.Add(c); Volumes.Add(v); }
	}
}

namespace NinjaTrader.NinjaScript
{
	public enum State { SetDefaults, Configure, Active, DataLoaded, Historical, Transition, Realtime, Terminated, Finalized }
	public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
	public enum MaximumBarsLookBack { TwoHundredFiftySix, Infinite }

	// "bars ago" series over the chart's bars, as NinjaTrader's: [0] = the bar being processed.
	public interface ISeries<T> { T this[int barsAgo] { get; } int Count { get; } }
	public class BarsAgo<T> : ISeries<T>
	{
		private readonly Func<int, T> at; private readonly Func<int> cur;
		public BarsAgo(Func<int, T> at, Func<int> cur) { this.at = at; this.cur = cur; }
		public T this[int barsAgo] { get { return at(cur() - barsAgo); } }
		public int Count { get { return cur() + 1; } }
	}

	public class Series<T>
	{
		private readonly Dictionary<int, T> vals = new Dictionary<int, T>();
		private readonly Func<int> cur;
		public Series(NinjaTrader.NinjaScript.Indicators.Indicator owner, MaximumBarsLookBack m) { cur = () => owner.CurrentBar; }
		public Series(Func<int> cur) { this.cur = cur; }
		public T this[int barsAgo]
		{
			get { T v; return vals.TryGetValue(cur() - barsAgo, out v) ? v : default(T); }
			set { vals[cur() - barsAgo] = value; }
		}
		public void Reset() { vals.Remove(cur()); }
		public void Reset(int barsAgo) { vals.Remove(cur() - barsAgo); }
		public bool IsValidDataPoint(int barsAgo) { return vals.ContainsKey(cur() - barsAgo); }
		public bool IsValidDataPointAt(int index) { return vals.ContainsKey(index); }
		public T GetValueAt(int index) { T v; return vals.TryGetValue(index, out v) ? v : default(T); }
		public int Count { get { return cur() + 1; } }
	}

	public class Plot
	{
		public System.Windows.Media.Brush Brush; public float Width; public string Name; public NinjaTrader.Gui.DashStyleHelper DashStyleHelper;
	}
}

namespace NinjaTrader.NinjaScript.DrawingTools
{
	public class DrawingTool { public string Tag; }
	public class Ray : DrawingTool { }
	public class Region : DrawingTool { }
	public class RegionHighlightX : DrawingTool { }
	public class Rectangle : DrawingTool { }
	public class Text : DrawingTool { }
	public class Line : DrawingTool { }
	public static class Draw
	{
		public static List<string> Calls = new List<string>();
		// Test hooks: an error for the tags Fail picks; every start position, by tag. A start outside the chart's candles is an error.
		public static Func<string, bool> Fail;
		public static Dictionary<string, int> Start = new Dictionary<string, int>();
		// Every level line drawn from the chart's candles, by tag: price, colour, dash style.
		public static Dictionary<string, Tuple<double, System.Windows.Media.Brush, NinjaTrader.Gui.DashStyleHelper>> Rays = new Dictionary<string, Tuple<double, System.Windows.Media.Brush, NinjaTrader.Gui.DashStyleHelper>>();
		private static void Check(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, int startBarsAgo)
		{
			if (Fail != null && Fail(tag)) throw new InvalidOperationException("test error in " + tag);
			if (startBarsAgo < 0 || startBarsAgo > o.CurrentBars[0]) throw new ArgumentOutOfRangeException("startBarsAgo", startBarsAgo + " outside 0 to " + o.CurrentBars[0]);
			lock (Start) Start[tag] = startBarsAgo;
		}
		public static Ray Ray(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, bool autoScale, int startBarsAgo, double startY, int endBarsAgo, double endY, System.Windows.Media.Brush b, NinjaTrader.Gui.DashStyleHelper d, int w)
		{ Check(o, tag, startBarsAgo); lock (Calls) { Calls.Add("ray " + tag); Rays[tag] = Tuple.Create(startY, b, d); } return new Ray { Tag = tag }; }
		public static Ray Ray(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, bool autoScale, DateTime startTime, double startY, DateTime endTime, double endY, System.Windows.Media.Brush b, NinjaTrader.Gui.DashStyleHelper d, int w)
		{ Calls.Add("ray " + tag); return new Ray { Tag = tag }; }
		public static Region Region(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, int startBarsAgo, int endBarsAgo, NinjaTrader.NinjaScript.ISeries<double> s, double price, System.Windows.Media.Brush area, int opacity)
		{ Calls.Add("region " + tag); return new Region { Tag = tag }; }
		public static Region Region(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, int startBarsAgo, int endBarsAgo, NinjaTrader.NinjaScript.Series<double> s1, NinjaTrader.NinjaScript.Series<double> s2, System.Windows.Media.Brush outline, System.Windows.Media.Brush area, int opacity)
		{ Check(o, tag, startBarsAgo); lock (Calls) Calls.Add("region " + tag); return new Region { Tag = tag }; }
		public static Region Region(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, int startBarsAgo, int endBarsAgo, NinjaTrader.NinjaScript.Series<double> s1, NinjaTrader.NinjaScript.Series<double> s2, System.Windows.Media.Brush outline, System.Windows.Media.Brush area, int opacity, int displacement)
		{ Calls.Add("region " + tag); return new Region { Tag = tag }; }
		public static RegionHighlightX RegionHighlightX(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, DateTime start, DateTime end, System.Windows.Media.Brush outline, System.Windows.Media.Brush area, int opacity)
		{ Calls.Add("rhx " + tag); return new RegionHighlightX { Tag = tag }; }
		public static Rectangle Rectangle(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, bool autoScale, int startBarsAgo, double startY, int endBarsAgo, double endY, System.Windows.Media.Brush outline, System.Windows.Media.Brush area, int opacity)
		{ Check(o, tag, startBarsAgo); lock (Calls) Calls.Add("rect " + tag); return new Rectangle { Tag = tag }; }
		public static Rectangle Rectangle(NinjaTrader.NinjaScript.Indicators.Indicator o, string tag, bool autoScale, DateTime start, double startY, DateTime end, double endY, System.Windows.Media.Brush outline, System.Windows.Media.Brush area, int opacity)
		{ Calls.Add("rect " + tag); return new Rectangle { Tag = tag }; }
	}
}

namespace NinjaTrader.NinjaScript.Indicators
{
	public abstract class Indicator
	{
		public string Description, Name;
		public NinjaTrader.NinjaScript.Calculate Calculate;
		public bool IsOverlay, DisplayInDataBox, DrawOnPricePanel, PaintPriceMarkers, IsSuspendedWhileInactive;
		public NinjaTrader.NinjaScript.MaximumBarsLookBack MaximumBarsLookBack;
		public NinjaTrader.NinjaScript.State State;
		public double TickSize { get { return Instrument.MasterInstrument.TickSize; } }
		public NinjaTrader.Cbi.Instrument Instrument;
		public NinjaTrader.Gui.Chart.ChartControl ChartControl;
		public NinjaTrader.Gui.Chart.ChartBars ChartBars = new NinjaTrader.Gui.Chart.ChartBars();
		public NinjaTrader.Gui.Chart.ChartPanel ChartPanel = new NinjaTrader.Gui.Chart.ChartPanel();
		public SharpDX.Direct2D1.RenderTarget RenderTarget = new SharpDX.Direct2D1.RenderTarget();
		public List<string> Alerts = new List<string>(), Printed = new List<string>();
		public int Refreshes;

		// Bars: [0] = the chart's series, [1..] = added series (AddDataSeries).
		public List<NinjaTrader.Data.Bars> BarList = new List<NinjaTrader.Data.Bars> { new NinjaTrader.Data.Bars() };
		public NinjaTrader.Data.Bars[] BarsArray { get { return BarList.ToArray(); } }
		private readonly System.Threading.ThreadLocal<int> bip = new System.Threading.ThreadLocal<int>(() => 0);
		public int BarsInProgress { get { return bip.Value; } set { bip.Value = value; } }
		public int[] CurrentBars = new int[] { -1, -1, -1 };
		public int CurrentBar { get { return CurrentBars[BarsInProgress]; } }
		public NinjaTrader.Data.Bars Bars { get { return BarList[BarsInProgress]; } }
		public int Count { get { return Bars.Count; } }
		public List<string> Added = new List<string>();

		public NinjaTrader.NinjaScript.ISeries<DateTime> Time { get { return new NinjaTrader.NinjaScript.BarsAgo<DateTime>(i => Bars.GetTime(i), () => CurrentBar); } }
		public NinjaTrader.NinjaScript.ISeries<double> Open { get { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => Bars.GetOpen(i), () => CurrentBar); } }
		public NinjaTrader.NinjaScript.ISeries<double> High { get { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => Bars.GetHigh(i), () => CurrentBar); } }
		public NinjaTrader.NinjaScript.ISeries<double> Low { get { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => Bars.GetLow(i), () => CurrentBar); } }
		public NinjaTrader.NinjaScript.ISeries<double> Close { get { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => Bars.GetClose(i), () => CurrentBar); } }
		public NinjaTrader.NinjaScript.ISeries<double> Volume { get { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => Bars.GetVolume(i), () => CurrentBar); } }

		public List<NinjaTrader.NinjaScript.Series<double>> ValueList = new List<NinjaTrader.NinjaScript.Series<double>>();
		public NinjaTrader.NinjaScript.Series<double>[] Values { get { return ValueList.ToArray(); } }
		public List<NinjaTrader.NinjaScript.Plot> PlotList = new List<NinjaTrader.NinjaScript.Plot>();
		public NinjaTrader.NinjaScript.Plot[] Plots { get { return PlotList.ToArray(); } }

		protected virtual void OnStateChange() { }
		protected virtual void OnBarUpdate() { }
		protected virtual void OnRender(NinjaTrader.Gui.Chart.ChartControl cc, NinjaTrader.Gui.Chart.ChartScale cs) { }
		public virtual void OnRenderTargetChanged() { }

		protected void AddPlot(NinjaTrader.Gui.Stroke s, NinjaTrader.Gui.PlotStyle ps, string name)
		{
			PlotList.Add(new NinjaTrader.NinjaScript.Plot { Brush = s.Brush, Width = s.Width, Name = name });
			ValueList.Add(new NinjaTrader.NinjaScript.Series<double>(() => CurrentBars[0]));
		}
		protected void AddDataSeries(string instrument, NinjaTrader.Data.BarsPeriodType t, int period)
		{
			Added.Add(instrument + " " + t + " " + period);
			BarList.Add(new NinjaTrader.Data.Bars());
		}
		public void Alert(string id, NinjaTrader.Cbi.Priority p, string message, string sound, int rearm, System.Windows.Media.Brush back, System.Windows.Media.Brush fore) { Alerts.Add(message); }
		public void Print(string s) { Printed.Add(s); }
		public void Print(object s) { Printed.Add(s == null ? "" : s.ToString()); }
		public void ForceRefresh() { Refreshes++; }
		// Without an index, NinjaTrader's documentation does not say which series the code is lined up with: DefaultEventSeries.
		public static int DefaultEventSeries = 0;
		public void TriggerCustomEvent(Action<object> a, object state) { TriggerCustomEvent(a, DefaultEventSeries < BarList.Count ? DefaultEventSeries : 0, state); }
		public void TriggerCustomEvent(Action<object> a, int series, object state) { int b = BarsInProgress; BarsInProgress = series; try { a(state); } finally { BarsInProgress = b; } }
		public List<string> Logged = new List<string>();
		public void Log(string message, NinjaTrader.Cbi.LogLevel level) { Logged.Add(level + " " + message); }
		public List<string> Removed = new List<string>();
		public void RemoveDrawObject(string tag) { Removed.Add(tag); }
		public double AtrValue = 1;
		public NinjaTrader.NinjaScript.ISeries<double> ATR(int period) { return new NinjaTrader.NinjaScript.BarsAgo<double>(i => AtrValue, () => CurrentBar); }

		// Test hooks.
		public void SetState(NinjaTrader.NinjaScript.State s) { State = s; OnStateChange(); }
		// Process bar `i` of series `bip` (its bars must already be in BarList[bip]).
		public void Step(int bip, int i) { BarsInProgress = bip; CurrentBars[bip] = i; OnBarUpdate(); BarsInProgress = 0; }
		public void Render(NinjaTrader.Gui.Chart.ChartControl cc, NinjaTrader.Gui.Chart.ChartScale cs) { OnRender(cc, cs); }
	}
}

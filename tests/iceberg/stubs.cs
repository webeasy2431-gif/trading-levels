// Minimal stand-ins for the NinjaTrader 8, WPF and SharpDX types PropSimIceberg.cs uses, so it compiles
// and runs under Mono for testing. Behaviour is only what the tests need.
using System;
using System.Collections.Generic;

namespace System.Windows.Media
{
	public struct Color { public byte A, R, G, B; public static Color FromArgb(byte a, byte r, byte g, byte b) { Color c; c.A = a; c.R = r; c.G = g; c.B = b; return c; } }
	public abstract class Brush { public double Opacity = 1; public string Name; public override string ToString() { return Name; } }
	public class SolidColorBrush : Brush { public Color Color; public SolidColorBrush(Color c) { Color = c; } }
	public static class Brushes
	{
		private static Brush B(string n) { SolidColorBrush b = new SolidColorBrush(new Color()); b.Name = n; return b; }
		public static readonly Brush LimeGreen = B("LimeGreen"), HotPink = B("HotPink"), Gray = B("Gray"), White = B("White"), Black = B("Black");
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
	public enum FontWeight { Normal, Bold }
	public enum FontStyle { Normal }
	public enum WordWrapping { Wrap, NoWrap }
	public class TextFormat : IDisposable
	{
		public float Size; public WordWrapping WordWrapping;
		public TextFormat(Factory f, string family, FontWeight w, FontStyle s, float size) { Size = size; }
		public void Dispose() { }
	}
}

namespace SharpDX.Direct2D1
{
	public class Brush : IDisposable
	{
		public string Name; public float Opacity = 1; public bool IsDisposed;
		public void Dispose() { IsDisposed = true; }
	}
	public class RenderTarget
	{
		public List<string> Calls = new List<string>();
		public void DrawLine(SharpDX.Vector2 a, SharpDX.Vector2 b, Brush br, float w) { Calls.Add(string.Format("line {0} {1} {2} {3} {4} {5}", a.X, a.Y, b.X, b.Y, br.Name, w)); }
		public void DrawText(string text, SharpDX.DirectWrite.TextFormat f, SharpDX.RectangleF r, Brush br) { Calls.Add("text " + br.Name + " " + r.X + " " + r.Y + " " + text); }
		public void FillRectangle(SharpDX.RectangleF r, Brush br) { Calls.Add("fill " + br.Name); }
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
	public class MasterInstrument
	{
		public string Name; public double TickSize;
		public string FormatPrice(double p) { return p.ToString(TickSize < 0.25 ? "0.0" : "0.00", System.Globalization.CultureInfo.InvariantCulture); }
	}
	public class Instrument { public string FullName; public MasterInstrument MasterInstrument; }
}

namespace NinjaTrader.Gui
{
	public static class Serialize
	{
		public static string BrushToString(System.Windows.Media.Brush b) { return b == null ? "" : b.Name; }
		public static System.Windows.Media.Brush StringToBrush(string s) { return System.Windows.Media.Brushes.Gray; }
	}
	public static class DxExtensions
	{
		public static SharpDX.Direct2D1.Brush ToDxBrush(this System.Windows.Media.Brush b, SharpDX.Direct2D1.RenderTarget rt)
		{
			SharpDX.Direct2D1.Brush d = new SharpDX.Direct2D1.Brush(); d.Name = b.Name; return d;
		}
	}
}

namespace NinjaTrader.Gui.Tools { public class SimpleFont { } }

namespace NinjaTrader.Gui.Chart
{
	public class ChartControl
	{
		public DateTime Origin; public double PixelsPerMinute = 1;   // x = (time - Origin) minutes * PixelsPerMinute
		public int GetXByTime(DateTime t) { return (int)Math.Round((t - Origin).TotalMinutes * PixelsPerMinute); }
	}
	public class ChartScale
	{
		public double Top = 110, PixelsPerPoint = 10;   // y = (Top - price) * PixelsPerPoint
		public int GetYByValue(double v) { return (int)Math.Round((Top - v) * PixelsPerPoint); }
	}
	public class ChartPanel { public int X, Y, W, H; }
	public class ChartBars { }
}

namespace NinjaTrader.Data
{
	public enum MarketDataType { Ask, Bid, Last, DailyHigh, DailyLow, DailyVolume, LastClose, Opening, OpenInterest, Settlement, Unknown }
	public class MarketDataEventArgs
	{
		public MarketDataType MarketDataType; public double Price; public long Volume; public DateTime Time;
		public double Bid, Ask;
	}
	public class Bars
	{
		public List<DateTime> Times = new List<DateTime>(); public List<double> Lows = new List<double>(), Highs = new List<double>();
		public int Count { get { return Times.Count; } }
		public DateTime GetTime(int i) { return Times[i]; }
		public double GetLow(int i) { return Lows[i]; }
		public double GetHigh(int i) { return Highs[i]; }
	}
}

namespace NinjaTrader.NinjaScript
{
	public enum State { SetDefaults, Configure, DataLoaded, Historical, Transition, Realtime, Terminated }
	public enum Calculate { OnBarClose, OnEachTick, OnPriceChange }
}

namespace NinjaTrader.NinjaScript.DrawingTools { public class Dummy { } }

namespace NinjaTrader.NinjaScript.Indicators
{
	public abstract class Indicator
	{
		public string Description, Name;
		public NinjaTrader.NinjaScript.Calculate Calculate;
		public bool IsOverlay, DisplayInDataBox, PaintPriceMarkers, IsSuspendedWhileInactive;
		public NinjaTrader.NinjaScript.State State;
		public double TickSize;
		public NinjaTrader.Cbi.Instrument Instrument;
		public NinjaTrader.Data.Bars Bars;
		public NinjaTrader.Gui.Chart.ChartBars ChartBars;
		public NinjaTrader.Gui.Chart.ChartPanel ChartPanel;
		public SharpDX.Direct2D1.RenderTarget RenderTarget;
		public List<string> Alerts = new List<string>(), Printed = new List<string>();
		public int Refreshes;

		protected virtual void OnStateChange() { }
		protected virtual void OnBarUpdate() { }
		protected virtual void OnMarketData(NinjaTrader.Data.MarketDataEventArgs e) { }
		protected virtual void OnRender(NinjaTrader.Gui.Chart.ChartControl cc, NinjaTrader.Gui.Chart.ChartScale cs) { }
		public virtual void OnRenderTargetChanged() { }

		public void Alert(string id, NinjaTrader.Cbi.Priority p, string message, string sound, int rearm, System.Windows.Media.Brush back, System.Windows.Media.Brush fore) { Alerts.Add(message + " | " + sound); }
		public void Print(string s) { Printed.Add(s); }
		public void ForceRefresh() { Refreshes++; }

		// Test hooks.
		public void SetState(NinjaTrader.NinjaScript.State s) { State = s; OnStateChange(); }
		public void Feed(NinjaTrader.Data.MarketDataEventArgs e) { OnMarketData(e); }
		public void Render(NinjaTrader.Gui.Chart.ChartControl cc, NinjaTrader.Gui.Chart.ChartScale cs) { OnRender(cc, cs); }
	}
}

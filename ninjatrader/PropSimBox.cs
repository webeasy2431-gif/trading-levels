// PropSim Box for NinjaTrader 8 - a drawing tool: a shaded box with a dashed line at its 50% level.
//
// Draw it like NinjaTrader's Rectangle: pick "PropSim Box" from the chart's drawing tools menu, then
// either click one corner and click the opposite corner, or click and drag. The dashed line sits
// exactly halfway between the box's top and bottom price.
//
// Once drawn: click it to select, drag a corner to resize, drag the inside to move it, and
// double-click (or right-click > Properties) to change the colours, opacity and line styles. Like
// any drawing you can save your favourite look as the default template from that window.
//
// Install: put this file in Documents\NinjaTrader 8\bin\Custom\DrawingTools\ and press F5 in the
// NinjaScript Editor.

#region Using declarations
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Xml.Serialization;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Chart;
using NinjaTrader.Gui.Tools;
using NinjaTrader.Data;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.DrawingTools
{
	public class PropSimBox : DrawingTool
	{
		private const double CornerPixels = 10;
		private const double EdgePixels = 5;
		private const double DragPixels = 4;

		private ChartAnchor editingAnchor;
		// Where the box and the mouse were when a move started. Each mouse move places the box at
		// that start position plus how far the mouse has gone since, so the result never depends on
		// how many mouse events arrive in between.
		private double dragMouseX, dragMousePrice, dragStartX, dragEndX, dragStartPrice, dragEndPrice;
		private SharpDX.Direct2D1.StrokeStyle midStyle;
		private DashStyleHelper midStyleFor = DashStyleHelper.Solid;
		private bool midStyleMade;
		private Brush areaWpf;
		private Brush areaWpfFrom;
		private int areaWpfOpacity = -1;

		public override IEnumerable<ChartAnchor> Anchors
		{
			get { return new[] { StartAnchor, EndAnchor }; }
		}

		public override object Icon
		{
			get { return "\u25AD"; }
		}

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name = "PropSim Box";
				Description = "A shaded box with a dashed line at its 50% level.";
				DrawingState = DrawingState.Building;
				StartAnchor = new ChartAnchor { DisplayName = "Start", IsEditing = true, DrawingTool = this, IsBrowsable = true };
				EndAnchor = new ChartAnchor { DisplayName = "End", IsEditing = true, DrawingTool = this, IsBrowsable = true };
				AreaBrush = Brushes.Gray;
				AreaOpacity = 25;
				OutlineBrush = Brushes.MediumSeaGreen;
				OutlineWidth = 1;
				MidlineBrush = Brushes.White;
				MidlineWidth = 2;
				MidlineStyle = DashStyleHelper.Dash;
			}
			else if (State == State.Terminated)
			{
				if (midStyle != null)
				{
					midStyle.Dispose();
					midStyle = null;
				}
				Dispose();
			}
		}

		// ---------------------------------------------------------------- geometry

		private struct PixelRect
		{
			public double Left, Right, Top, Bottom;
		}

		private PixelRect PixelBox(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale)
		{
			System.Windows.Point a = StartAnchor.GetPoint(chartControl, chartPanel, chartScale);
			System.Windows.Point b = EndAnchor.GetPoint(chartControl, chartPanel, chartScale);
			return new PixelRect { Left = Math.Min(a.X, b.X), Right = Math.Max(a.X, b.X), Top = Math.Min(a.Y, b.Y), Bottom = Math.Max(a.Y, b.Y) };
		}

		private static bool Near(System.Windows.Point p, double x, double y, double within)
		{
			return Math.Abs(p.X - x) <= within && Math.Abs(p.Y - y) <= within;
		}

		// Which corner the point is on: 0 = none, 1 = Start, 2 = End, 3 = Start's time with End's price,
		// 4 = End's time with Start's price.
		private int CornerAt(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, System.Windows.Point p)
		{
			System.Windows.Point a = StartAnchor.GetPoint(chartControl, chartPanel, chartScale);
			System.Windows.Point b = EndAnchor.GetPoint(chartControl, chartPanel, chartScale);
			if (Near(p, a.X, a.Y, CornerPixels)) return 1;
			if (Near(p, b.X, b.Y, CornerPixels)) return 2;
			if (Near(p, a.X, b.Y, CornerPixels)) return 3;
			if (Near(p, b.X, a.Y, CornerPixels)) return 4;
			return 0;
		}

		private bool Inside(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, System.Windows.Point p)
		{
			PixelRect r = PixelBox(chartControl, chartPanel, chartScale);
			return p.X >= r.Left - EdgePixels && p.X <= r.Right + EdgePixels && p.Y >= r.Top - EdgePixels && p.Y <= r.Bottom + EdgePixels;
		}

		// Corners 1 and 2 run top-left to bottom-right (or the reverse) when Start is left of End and
		// above it, or right of it and below it.
		private Cursor CornerCursor(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, int corner)
		{
			System.Windows.Point a = StartAnchor.GetPoint(chartControl, chartPanel, chartScale);
			System.Windows.Point b = EndAnchor.GetPoint(chartControl, chartPanel, chartScale);
			bool startTopLeft = (a.X <= b.X) == (a.Y <= b.Y);
			bool diagonal = corner == 1 || corner == 2;
			return diagonal == startTopLeft ? Cursors.SizeNWSE : Cursors.SizeNESW;
		}

		[Browsable(false)]
		[XmlIgnore]
		public double MidPrice
		{
			get { return (StartAnchor.Price + EndAnchor.Price) / 2; }
		}

		// ---------------------------------------------------------------- mouse

		public override Cursor GetCursor(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, System.Windows.Point point)
		{
			switch (DrawingState)
			{
				case DrawingState.Building:
					return Cursors.Pen;
				case DrawingState.Moving:
					return IsLocked ? Cursors.No : Cursors.SizeAll;
				case DrawingState.Editing:
					if (IsLocked)
						return Cursors.No;
					return editingAnchor == null ? Cursors.SizeAll : CornerCursor(chartControl, chartPanel, chartScale, editingAnchor == StartAnchor ? 1 : 2);
				default:
					int corner = CornerAt(chartControl, chartPanel, chartScale, point);
					if (corner != 0)
						return IsLocked ? Cursors.Arrow : CornerCursor(chartControl, chartPanel, chartScale, corner);
					if (Inside(chartControl, chartPanel, chartScale, point))
						return IsLocked ? Cursors.Arrow : Cursors.SizeAll;
					return null;
			}
		}

		// Skip drawing when the box is entirely off the visible part of the chart.
		public override bool IsVisibleOnChart(ChartControl chartControl, ChartScale chartScale, DateTime firstTimeOnChart, DateTime lastTimeOnChart)
		{
			if (StartAnchor == null || EndAnchor == null)
				return false;
			DateTime first = StartAnchor.Time <= EndAnchor.Time ? StartAnchor.Time : EndAnchor.Time;
			DateTime last = StartAnchor.Time <= EndAnchor.Time ? EndAnchor.Time : StartAnchor.Time;
			return !(last < firstTimeOnChart || first > lastTimeOnChart);
		}

		public override System.Windows.Point[] GetSelectionPoints(ChartControl chartControl, ChartScale chartScale)
		{
			ChartPanel chartPanel = chartControl.ChartPanels[chartScale.PanelIndex];
			System.Windows.Point a = StartAnchor.GetPoint(chartControl, chartPanel, chartScale);
			System.Windows.Point b = EndAnchor.GetPoint(chartControl, chartPanel, chartScale);
			return new[] { a, b, new System.Windows.Point(a.X, b.Y), new System.Windows.Point(b.X, a.Y) };
		}

		public override void OnMouseDown(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, ChartAnchor dataPoint)
		{
			switch (DrawingState)
			{
				case DrawingState.Building:
					if (StartAnchor.IsEditing)
					{
						dataPoint.CopyDataValues(StartAnchor);
						dataPoint.CopyDataValues(EndAnchor);
						StartAnchor.IsEditing = false;
					}
					else if (EndAnchor.IsEditing)
					{
						dataPoint.CopyDataValues(EndAnchor);
						EndAnchor.IsEditing = false;
					}
					if (!StartAnchor.IsEditing && !EndAnchor.IsEditing)
					{
						DrawingState = DrawingState.Normal;
						IsSelected = false;
					}
					break;
				case DrawingState.Normal:
					System.Windows.Point point = dataPoint.GetPoint(chartControl, chartPanel, chartScale);
					int corner = CornerAt(chartControl, chartPanel, chartScale, point);
					if (corner != 0 && !IsLocked)
					{
						// The two corners that aren't anchors: swap the anchors' prices so the grabbed corner
						// becomes one (the box stays exactly where it is).
						if (corner == 3 || corner == 4)
						{
							double p = StartAnchor.Price;
							StartAnchor.Price = EndAnchor.Price;
							EndAnchor.Price = p;
						}
						editingAnchor = corner == 1 || corner == 3 ? StartAnchor : EndAnchor;
						editingAnchor.IsEditing = true;
						DrawingState = DrawingState.Editing;
					}
					else if (corner == 0 && Inside(chartControl, chartPanel, chartScale, point) && !IsLocked)
					{
						dragMouseX = point.X;
						dragMousePrice = dataPoint.Price;
						dragStartX = StartAnchor.GetPoint(chartControl, chartPanel, chartScale).X;
						dragEndX = EndAnchor.GetPoint(chartControl, chartPanel, chartScale).X;
						dragStartPrice = StartAnchor.Price;
						dragEndPrice = EndAnchor.Price;
						DrawingState = DrawingState.Moving;
					}
					else if (corner == 0 && !Inside(chartControl, chartPanel, chartScale, point))
						IsSelected = false;
					break;
			}
		}

		public override void OnMouseMove(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, ChartAnchor dataPoint)
		{
			if (IsLocked && DrawingState != DrawingState.Building)
				return;
			if (DrawingState == DrawingState.Building)
			{
				if (!StartAnchor.IsEditing && EndAnchor.IsEditing)
					dataPoint.CopyDataValues(EndAnchor);
			}
			else if (DrawingState == DrawingState.Editing && editingAnchor != null)
				dataPoint.CopyDataValues(editingAnchor);
			else if (DrawingState == DrawingState.Moving)
			{
				double dx = dataPoint.GetPoint(chartControl, chartPanel, chartScale).X - dragMouseX;
				double dp = dataPoint.Price - dragMousePrice;
				StartAnchor.UpdateXFromPoint(new System.Windows.Point(dragStartX + dx, 0), chartControl, chartScale);
				EndAnchor.UpdateXFromPoint(new System.Windows.Point(dragEndX + dx, 0), chartControl, chartScale);
				StartAnchor.Price = dragStartPrice + dp;
				EndAnchor.Price = dragEndPrice + dp;
			}
		}

		public override void OnMouseUp(ChartControl chartControl, ChartPanel chartPanel, ChartScale chartScale, ChartAnchor dataPoint)
		{
			if (DrawingState == DrawingState.Building)
			{
				// Click and drag: finish on release once the mouse has moved. A plain click waits for the
				// second click instead.
				if (!StartAnchor.IsEditing && EndAnchor.IsEditing)
				{
					System.Windows.Point a = StartAnchor.GetPoint(chartControl, chartPanel, chartScale);
					System.Windows.Point b = EndAnchor.GetPoint(chartControl, chartPanel, chartScale);
					if (Math.Abs(a.X - b.X) > DragPixels || Math.Abs(a.Y - b.Y) > DragPixels)
					{
						EndAnchor.IsEditing = false;
						DrawingState = DrawingState.Normal;
						IsSelected = false;
					}
				}
				return;
			}
			if (DrawingState == DrawingState.Editing || DrawingState == DrawingState.Moving)
				DrawingState = DrawingState.Normal;
			if (editingAnchor != null)
				editingAnchor.IsEditing = false;
			editingAnchor = null;
		}

		// ---------------------------------------------------------------- drawing

		public override void OnRender(ChartControl chartControl, ChartScale chartScale)
		{
			if (StartAnchor == null || EndAnchor == null)
				return;
			ChartPanel chartPanel = chartControl.ChartPanels[chartScale.PanelIndex];
			PixelRect r = PixelBox(chartControl, chartPanel, chartScale);
			SharpDX.RectangleF rect = new SharpDX.RectangleF((float)r.Left, (float)r.Top, (float)(r.Right - r.Left), (float)(r.Bottom - r.Top));
			float midY = chartScale.GetYByValue(MidPrice);

			SharpDX.Direct2D1.AntialiasMode oldMode = RenderTarget.AntialiasMode;
			RenderTarget.AntialiasMode = SharpDX.Direct2D1.AntialiasMode.PerPrimitive;
			SharpDX.Direct2D1.Brush area = null, outline = null, mid = null;
			try
			{
				Brush areaBrush = AreaWithOpacity();
				if (areaBrush != null)
				{
					area = areaBrush.ToDxBrush(RenderTarget);
					RenderTarget.FillRectangle(rect, area);
				}
				if (OutlineBrush != null && OutlineWidth > 0)
				{
					outline = OutlineBrush.ToDxBrush(RenderTarget);
					RenderTarget.DrawRectangle(rect, outline, OutlineWidth);
				}
				if (MidlineBrush != null && MidlineWidth > 0)
				{
					mid = MidlineBrush.ToDxBrush(RenderTarget);
					SharpDX.Direct2D1.StrokeStyle style = MidStyle();
					SharpDX.Vector2 from = new SharpDX.Vector2((float)r.Left, midY), to = new SharpDX.Vector2((float)r.Right, midY);
					if (style != null)
						RenderTarget.DrawLine(from, to, mid, MidlineWidth, style);
					else
						RenderTarget.DrawLine(from, to, mid, MidlineWidth);
				}
			}
			finally
			{
				if (area != null) area.Dispose();
				if (outline != null) outline.Dispose();
				if (mid != null) mid.Dispose();
				RenderTarget.AntialiasMode = oldMode;
			}
		}

		private Brush AreaWithOpacity()
		{
			if (AreaBrush == null || AreaOpacity <= 0)
				return null;
			if (areaWpf == null || !ReferenceEquals(areaWpfFrom, AreaBrush) || areaWpfOpacity != AreaOpacity)
			{
				Brush b = AreaBrush.Clone();
				b.Opacity = Math.Max(0, Math.Min(100, AreaOpacity)) / 100.0;
				b.Freeze();
				areaWpf = b;
				areaWpfFrom = AreaBrush;
				areaWpfOpacity = AreaOpacity;
			}
			return areaWpf;
		}

		// The 50% line's dash pattern; null draws it solid.
		private SharpDX.Direct2D1.StrokeStyle MidStyle()
		{
			if (MidlineStyle == DashStyleHelper.Solid)
				return null;
			if (midStyleMade && midStyleFor == MidlineStyle)
				return midStyle;
			if (midStyle != null)
			{
				midStyle.Dispose();
				midStyle = null;
			}
			midStyleMade = true;
			midStyleFor = MidlineStyle;
			try
			{
				SharpDX.Direct2D1.StrokeStyleProperties props = new SharpDX.Direct2D1.StrokeStyleProperties();
				props.DashStyle = MidlineStyle == DashStyleHelper.Dot ? SharpDX.Direct2D1.DashStyle.Dot
					: MidlineStyle == DashStyleHelper.DashDot ? SharpDX.Direct2D1.DashStyle.DashDot
					: MidlineStyle == DashStyleHelper.DashDotDot ? SharpDX.Direct2D1.DashStyle.DashDotDot
					: SharpDX.Direct2D1.DashStyle.Dash;
				props.MiterLimit = 10f;
				midStyle = new SharpDX.Direct2D1.StrokeStyle(Core.Globals.D2DFactory, props);
			}
			catch (Exception e)
			{
				midStyle = null;
				Print("PropSim Box: dashed line not available, drawn solid: " + e.Message);
			}
			return midStyle;
		}

		// ---------------------------------------------------------------- properties

		[Display(Name = "Start", Order = 1)]
		public ChartAnchor StartAnchor { get; set; }

		[Display(Name = "End", Order = 2)]
		public ChartAnchor EndAnchor { get; set; }

		[XmlIgnore]
		[Display(Name = "Box colour", GroupName = "Box", Order = 10)]
		public Brush AreaBrush { get; set; }

		[Browsable(false)]
		public string AreaBrushSerialize
		{
			get { return Serialize.BrushToString(AreaBrush); }
			set { AreaBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 100)]
		[Display(Name = "Box opacity (%)", Description = "0 = no fill, 100 = solid.", GroupName = "Box", Order = 11)]
		public int AreaOpacity { get; set; }

		[XmlIgnore]
		[Display(Name = "Outline colour", GroupName = "Box", Order = 12)]
		public Brush OutlineBrush { get; set; }

		[Browsable(false)]
		public string OutlineBrushSerialize
		{
			get { return Serialize.BrushToString(OutlineBrush); }
			set { OutlineBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 10)]
		[Display(Name = "Outline width", Description = "0 = no outline.", GroupName = "Box", Order = 13)]
		public int OutlineWidth { get; set; }

		[XmlIgnore]
		[Display(Name = "50% line colour", GroupName = "50% line", Order = 20)]
		public Brush MidlineBrush { get; set; }

		[Browsable(false)]
		public string MidlineBrushSerialize
		{
			get { return Serialize.BrushToString(MidlineBrush); }
			set { MidlineBrush = Serialize.StringToBrush(value); }
		}

		[Range(0, 10)]
		[Display(Name = "50% line width", Description = "0 = no 50% line.", GroupName = "50% line", Order = 21)]
		public int MidlineWidth { get; set; }

		[Display(Name = "50% line style", GroupName = "50% line", Order = 22)]
		public DashStyleHelper MidlineStyle { get; set; }
	}
}

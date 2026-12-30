using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Input;
using PowerDesk.Core;

namespace PowerDesk.UI
{
    internal sealed class CapacityChart : FrameworkElement
    {
        private static readonly Brush Ink = new SolidColorBrush(Color.FromRgb(8, 120, 109));
        private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(85, 110, 126));
        private static readonly Pen Rule = new Pen(new SolidColorBrush(Color.FromRgb(224, 232, 236)), 1);
        private static readonly Typeface Face = new Typeface("Segoe UI, Microsoft YaHei UI");
        private CapacityPoint[] points = new CapacityPoint[0];
        private IEnumerable<CapacityPoint> source;
        private string empty = Strings.Get("Overview.ChartEmptyDefault");
        private Point[] positions = new Point[0];

        internal void Display(IEnumerable<CapacityPoint> samples, string emptyText)
        {
            // A completed report is published as a whole. Battery telemetry
            // updates never mutate that report or invalidate a hovered point.
            if (object.ReferenceEquals(source, samples) && (points.Length != 0 || empty == emptyText)) return;
            source = samples;
            points = samples == null ? new CapacityPoint[0] : samples.ToArray();
            empty = emptyText;
            positions = new Point[0];
            ToolTip = null;
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (positions.Length == 0) return;
            double x = e.GetPosition(this).X;
            int index = 0;
            for (int i = 1; i < positions.Length; ++i)
                if (Math.Abs(positions[i].X - x) < Math.Abs(positions[index].X - x)) index = i;
            CapacityPoint sample = points[index];
            string period = sample.Date.ToString("yyyy-MM-dd");
            if (sample.EndDate.HasValue && sample.EndDate.Value.Date != sample.Date)
                period += Strings.Get("Chart.To") + sample.EndDate.Value.ToString("yyyy-MM-dd");
            ToolTip = period + "  ·  " + sample.FullChargeCapacityMWh.ToString("N0") + " mWh";
        }

        private FormattedText Label(string text)
        {
            return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face,
                12, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth, height = ActualHeight;
            if (width < 200 || height < 60) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (points.Length == 0)
            {
                FormattedText text = Label(empty);
                dc.DrawText(text, new Point((width - text.Width) / 2, (height - text.Height) / 2));
                return;
            }
            double min = points.Min(p => p.FullChargeCapacityMWh);
            double max = points.Max(p => p.FullChargeCapacityMWh);
            double pad = Math.Max(1, Math.Max((max - min) * .1, max * .01));
            double low = Math.Max(0, Math.Floor(min - pad)), high = Math.Ceiling(max + pad);
            double left = Label(high.ToString("N0", CultureInfo.InvariantCulture)).Width + 13;
            double right = width - 20, top = 10, bottom = height - 23;
            int intervals = bottom - top < 50 ? 1 : 2;
            for (int i = 0; i <= intervals; ++i)
            {
                double f = (double)i / intervals;
                FormattedText label = Label((high - f * (high - low)).ToString("N0", CultureInfo.InvariantCulture));
                double y = top + f * (bottom - top);
                dc.DrawText(label, new Point(left - 12 - label.Width, y - label.Height / 2));
                dc.DrawLine(Rule, new Point(left, y), new Point(right, y));
            }

            double days = (points[points.Length - 1].Date - points[0].Date).TotalDays;
            Point[] plot = points.Select(p => new Point(
                days <= 0 ? (left + right) / 2 : left + (right - left) * (p.Date - points[0].Date).TotalDays / days,
                bottom - (p.FullChargeCapacityMWh - low) * (bottom - top) / (high - low))).ToArray();
            positions = plot;
            if (plot.Length > 1)
            {
                StreamGeometry fill = new StreamGeometry();
                using (StreamGeometryContext path = fill.Open())
                {
                    path.BeginFigure(new Point(left, bottom), true, true);
                    path.PolyLineTo(plot, false, false);
                    path.LineTo(new Point(right, bottom), false, false);
                }
                dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(50, 19, 163, 138),
                    Color.FromArgb(4, 19, 163, 138), 90), null, fill);
            }
            Pen stroke = new Pen(Ink, 2);
            for (int i = 1; i < plot.Length; ++i) dc.DrawLine(stroke, plot[i - 1], plot[i]);
            double lastLabel = double.NegativeInfinity;
            for (int i = 0; i < plot.Length; ++i)
            {
                bool end = i == plot.Length - 1;
                dc.DrawEllipse(end ? Ink : Brushes.White, stroke, plot[i], end ? 4 : 2.5, end ? 4 : 2.5);
                FormattedText date = Label(points[i].Date.ToString("MM/dd", CultureInfo.InvariantCulture));
                double x = plot[i].X - date.Width / 2;
                if (!end && (x < lastLabel + 18 || plot[plot.Length - 1].X - plot[i].X < date.Width + 18)) continue;
                dc.DrawText(date, new Point(x, bottom + 6));
                lastLabel = x + date.Width;
            }
        }
    }
}

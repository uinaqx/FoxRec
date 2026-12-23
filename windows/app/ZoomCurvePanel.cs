using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using static DogSC.L;

namespace DogSC;

internal sealed partial class Editor
{
    void CurveControls(Scene scene)
    {
        var original = scene.ZoomEasing ?? ZoomCurve.Legacy;
        var current = original;
        bool custom = current.Preset == "custom";
        void Save(ZoomCurve curve) => CommitScene(() => scene.ZoomEasing = curve.Normalize(), true);
        void Choose(string name) => Save(original with { Preset = name });
        var graph = new Canvas
        {
            Background = DS.CardFill, Height = 110, ClipToBounds = true,
            Cursor = custom ? Cursors.Hand : Cursors.Arrow, Focusable = custom
        };
        AutomationProperties.SetAutomationId(graph, "zoom.curve");
        AutomationProperties.SetName(graph, Text("运镜缓动曲线", "Zoom easing curve"));
        double W() => Math.Max(1, graph.ActualWidth - 24);
        double H() => graph.Height - 24;
        Point At(double x, double y) => new(12 + x * W(), 12 + (1 - y) * H());
        int selected = 1;
        void Paint()
        {
            if (graph.ActualWidth < 25) return;
            graph.Children.Clear();
            void LineTo(Point a, Point b, Brush brush, double thickness = 1)
            {
                graph.Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = brush,
                    StrokeThickness = thickness, IsHitTestVisible = false });
            }
            for (int i = 0; i <= 4; ++i)
            {
                double at = i * .25;
                LineTo(At(at, 0), At(at, 1), DS.Hairline);
                LineTo(At(0, at), At(1, at), DS.Hairline);
            }
            var curve = new Polyline { Stroke = DS.TealInk, StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false };
            for (int i = 0; i <= 100; ++i) curve.Points.Add(At(i / 100d, current.At(i / 100d)));
            graph.Children.Add(curve);
            if (!custom) return;
            void Handle(int index, double x, double y)
            {
                var p = At(x, y);
                LineTo(index == 1 ? At(0, 0) : At(1, 1), p, DS.SecondaryText, 1.5);
                var dot = new Ellipse { Width = 13, Height = 13, Fill = selected == index ? DS.Accent : DS.PanelRaised,
                    StrokeThickness = 2, Stroke = DS.Accent, IsHitTestVisible = false };
                Canvas.SetLeft(dot, p.X - 6.5); Canvas.SetTop(dot, p.Y - 6.5);
                graph.Children.Add(dot);
            }
            Handle(1, current.X1, current.Y1); Handle(2, current.X2, current.Y2);
        }
        graph.SizeChanged += (_, _) => Paint();
        void Live(ZoomCurve curve)
        {
            current = curve.Normalize();
            PreviewScene(() => scene.ZoomEasing = current);
            Paint();
        }
        if (custom)
        {
            graph.ToolTip = Text("拖动控制点，按空格切换，方向键微调", "Drag a handle. Space switches handles, arrows nudge.");
            ZoomCurve WithPoint(double x, double y) => selected == 1 ? current with { X1 = x, Y1 = y } : current with { X2 = x, Y2 = y };
            void Drag(Point point) => Live(WithPoint(Math.Round((point.X - 12) / W(), 3), Math.Round(1 - (point.Y - 12) / H(), 3)));
            graph.MouseLeftButtonDown += (_, e) =>
            {
                var pos = e.GetPosition(graph);
                selected = (At(current.X1, current.Y1) - pos).Length < (At(current.X2, current.Y2) - pos).Length ? 1 : 2;
                graph.Focus(); graph.CaptureMouse(); Drag(pos); e.Handled = true;
            };
            graph.MouseMove += (_, e) => { if (graph.IsMouseCaptured) Drag(e.GetPosition(graph)); };
            graph.MouseLeftButtonUp += (_, _) => { if (graph.IsMouseCaptured) graph.ReleaseMouseCapture(); };
            graph.LostMouseCapture += (_, _) => { if (pendingUndo != null) Save(current); };
            graph.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Space) { selected = 3 - selected; Paint(); e.Handled = true; return; }
                if (e.Key is not (Key.Left or Key.Right or Key.Down or Key.Up)) return;
                double x = selected == 1 ? current.X1 : current.X2, y = selected == 1 ? current.Y1 : current.Y2;
                x += e.Key == Key.Right ? .01 : e.Key == Key.Left ? -.01 : 0;
                y += e.Key == Key.Up ? .01 : e.Key == Key.Down ? -.01 : 0;
                current = WithPoint(x, y).Normalize();
                CommitScene(() => scene.ZoomEasing = current);
                Paint(); e.Handled = true;
            };
        }
        var items = new List<UIElement>
        {
            DS.Segmented([("linear",Text("线性","Linear"),(string?)null),("quadratic",Text("二次","Quad"),null),
                ("cubic",Text("三次","Cubic"),null)], current.Preset, Choose, true),
            DS.Segmented([("quintic",Text("五次","Quintic"),(string?)null),("spring",Text("弹簧","Spring"),null),
                ("custom",Text("自定义曲线","Custom"),null)], current.Preset, Choose, true),
            graph
        };
        if (current.Preset == "spring")
        {
            items.Add(DS.KnobRow(
                DS.DialKnob(Text("质量","Mass"), current.Mass, .1, 10, .1, n => $"{n:0.0}",
                    n => Save(original with { Mass = n }), onPreview: n => Live(original with { Mass = n })),
                DS.DialKnob(Text("刚度","Stiffness"), current.Stiffness, 10, 1000, 5, n => $"{n:0}",
                    n => Save(original with { Stiffness = n }), onPreview: n => Live(original with { Stiffness = n })),
                DS.DialKnob(Text("阻尼","Damping"), current.Damping, 1, 150, 1, n => $"{n:0}",
                    n => Save(original with { Damping = n }), onPreview: n => Live(original with { Damping = n }))));
        }
        if (custom || current.Preset == "spring")
            items.Add(DS.PillButton(Text("重置曲线", "Reset curve"), () => Save(new ZoomCurve { Preset = current.Preset }),
                icon: "refresh", id: "zoom.reset"));
        inspector.Children.Add(DS.Section(Text("缓动", "Easing"), [..items], false));
    }
}

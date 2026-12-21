using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Pin = G7Pro.RoutingDraft.Pin;

namespace G7Pro;

internal sealed partial class MainWindow
{
    private Action cancelPointer;
    private void CancelPointer() => cancelPointer?.Invoke();

    // Capture a stable canvas before ButtonBase sees the press. No page redraw,
    // source selection or confirmation is allowed between press and release.
    private void WirePointer(Canvas board, Canvas ghost, Button source, FrameworkElement port, Pin pin,
        List<(Button Button, Role Role, int Slot)> targets, Action click, TextBlock hint)
    {
        Point origin = default;
        // OS drag distances are DIPs in the window, not zoomed design coordinates.
        bool Dragged(MouseEventArgs e)
        {
            var now = e.GetPosition(this);
            return PitMetrics.Drag(origin.X, origin.Y, now.X, now.Y, SystemParameters.MinimumHorizontalDragDistance, SystemParameters.MinimumVerticalDragDistance);
        }
        bool dragging = false, edit = false;
        var cursor = new System.Windows.Shapes.Path { Stroke = colors.Accent, StrokeThickness = 3, IsHitTestVisible = false };
        var path = new PathGeometry();
        var segment = new BezierSegment();
        var figure = new PathFigure { IsFilled = false };
        figure.Segments.Add(segment);
        path.Figures.Add(figure);
        // Tip follows the mouse exactly. Only a compatible drop snaps to a port.
        var ring = new EllipseGeometry();
        var slash = new LineGeometry();
        var guide = new GeometryGroup { Children = { path, ring } };
        cursor.Data = guide;
        var normalBrush = hint.Foreground;
        var normal = hint.Text;
        (Button Button, Role Role, int Slot) Hit(Point pos)
        {
            foreach (var t in targets)
            {
                // GetPosition, TranslatePoint and RenderSize use the same transformed
                // DIP coordinates (including the Viewbox and any source scrolling).
                var at = board.TranslatePoint(pos, t.Button);
                if (PitMetrics.Target(at.X, at.Y, t.Button.ActualWidth, t.Button.ActualHeight))
                    return t;
            }
            return default;
        }
        void End()
        {
            cancelPointer = null;
            board.PreviewMouseMove -= Move;
            board.PreviewMouseLeftButtonUp -= Up;
            board.LostMouseCapture -= Lost;
            if (board.IsMouseCaptured) board.ReleaseMouseCapture();
            ghost.Children.Clear();
            board.Cursor = null;
            hint.Text = normal;
            hint.Foreground = normalBrush;
            foreach (var t in targets)
            {
                t.Button.Background = Work[t.Role] == Source.None ? colors.Panel : colors.Recess;
                t.Button.BorderBrush = (wire != null ? wire.Available(Work, t.Role, t.Slot) : focusRole == t.Role) ? colors.Accent : colors.Edge;
                t.Button.IsEnabled = wire == null || wire.Available(Work, t.Role, t.Slot);
                t.Button.ClearValue(OpacityProperty);
            }
        }
        void Lost(object sender, MouseEventArgs e) { if (!board.IsMouseCaptured) End(); }
        void Move(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { End(); return; }
            var point = e.GetPosition(board);
            if (!dragging)
            {
                if (!Dragged(e)) return;
                dragging = true;
                ghost.Children.Add(cursor);
                foreach (var t in targets)
                {
                    bool eligible = pin.Available(Work, t.Role, t.Slot);
                    t.Button.IsEnabled = eligible;
                    t.Button.BorderBrush = eligible ? colors.Accent : colors.Edge;
                    t.Button.Opacity = eligible ? 1 : .38;
                }
            }
            figure.StartPoint = port.TranslatePoint(new Point(port.ActualWidth * .5, port.ActualHeight * .5), board);
            var hit = Hit(point);
            bool ok = hit.Button != null && pin.Available(Work, hit.Role, hit.Slot);
            var finish = ok ? hit.Button.TranslatePoint(new Point(0, hit.Button.ActualHeight / 2), board) : point;
            double mid = (finish.X + figure.StartPoint.X) * .5;
            segment.Point1 = new Point(mid, figure.StartPoint.Y);
            segment.Point2 = new Point(mid, finish.Y);
            segment.Point3 = finish;
            bool blocked = hit.Button != null && !ok;
            ring.Center = finish;
            ring.RadiusX = ring.RadiusY = ok ? 12 : blocked ? 9 : 5;
            if (blocked)
            {
                slash.StartPoint = finish + new Vector(-6, 6);
                slash.EndPoint = finish + new Vector(6, -6);
                if (guide.Children.Count == 2) guide.Children.Add(slash);
            }
            else if (guide.Children.Count > 2) guide.Children.RemoveAt(2);
            // The slash and copy distinguish a blocked drop even in monochrome.
            cursor.Tag = blocked ? "blocked" : ok ? "snap" : "travel";
            cursor.Stroke = blocked ? colors.Warm : colors.Accent;
            hint.Foreground = blocked ? colors.Warm : colors.Ink;
            foreach (var t in targets)
                t.Button.Background = ok && t.Button == hit.Button ? colors.Edge : Work[t.Role] == Source.None ? colors.Panel : colors.Recess;
            board.Cursor = hit.Button == null ? Cursors.Cross : ok ? Cursors.Hand : Cursors.No;
            hint.Text = hit.Button == null ? "拖到亮起的通道松开  ·  Esc 取消" :
                !ok ? pin.Supports(Work, hit.Role) ? "输入已有分配，请先断开旧线" : "此输入与通道不兼容，松开不会修改草稿" :
                pin.Kind == Source.External && hit.Role is Role.Auxiliary or Role.Buttons ? "松开后选择目标键号" :
                Work[hit.Role] != Source.None ? "松开查看分配；替换现有来源前需确认" : "松开连线至 " + RoleName(hit.Role);
            e.Handled = true;
        }
        void Up(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var pos = e.GetPosition(board);
            var hit = Hit(pos);
            bool isDrag = dragging || Dragged(e);
            bool inside = new Rect(source.RenderSize).Contains(e.GetPosition(source));
            End();
            try
            {
                if (!isDrag) { if (inside) { if (edit) ShowSource(pin); else click(); } return; }
                if (hit.Button != null && pin.Available(Work, hit.Role, hit.Slot)) SelectTarget(pin, hit.Role, hit.Slot);
            }
            catch (Exception error) { if (verifying) throw; Banner(error.Message); }
        }
        source.PreviewMouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            // A second quick drag on the same device is not a double-click
            // until it is released without moving past the drag threshold.
            edit = e.ClickCount == 2;
            CancelPointer();
            source.Focus();
            origin = e.GetPosition(this);
            if (!board.CaptureMouse()) return;
            dragging = false;
            board.PreviewMouseMove += Move;
            board.PreviewMouseLeftButtonUp += Up;
            board.LostMouseCapture += Lost;
            cancelPointer = End;
        };
    }

    private void RemoveCable(Role role, int slot)
    {
        if (Work[role] == Source.None) return;
        if (Work[role] == Source.External && role is Role.Auxiliary or Role.Buttons)
        {
            var bindings = Work.Hardware.Routes.Where(r => r.Role == role).ToArray();
            if (bindings.Length != 1) { PickRole(role); return; }
            slot = bindings[0].Output;
        }
        bool pair = role == Role.Pedals && Work.Pedals is (Source.Pad or Source.Direwolf4);
        var next = Work[role] == Source.External ? draft.Unwire(role, slot) : Work.Assign(role, Source.None);
        // Do not silently discard LT/RT auxiliary handles when both pedal axes are removed.
        bool dropsAux = Work.Hardware.Triggers && !next.Hardware.Triggers;
        if (pair || dropsAux)
        {
            string warning = pair ? "手柄油门与刹车使用一对扳机，将同时断开。" : "";
            if (dropsAux) warning += "这也会断开手柄 LT / RT 的辅助绑定。";
            if (MessageBox.Show(this, warning + "仅修改草稿，继续？", "断开连线", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        if (focusRole != role) slotsOffset = 0;
        focusRole = role;
        if (editingSource != null) inspectorOpen = true;
        pendingFocus = "target-" + role + "-" + (role == Role.Pedals ? slot : 0);
        Stage(next);
    }
}

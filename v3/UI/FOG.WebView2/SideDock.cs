#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace FOG.WebView2;

internal sealed class SideDock
{
    internal readonly record struct Layout(double MainX, Rect First, Rect Second);
    internal static readonly Size PanelSize = new(520,604);
    private const double Gap = 12, MinSide = 342;
    private readonly Window _main;
    private Window? _left, _right;
    private AddressWindow? _editor;
    private UIElement? _returnFocus;
    private bool _editingLeft, _preferLeft, _arranging, _closing, _queued;
    private double? _originalWidth;
    private double _fittedWidth;

    internal SideDock(Window main)
    {
        _main = main;
        main.LocationChanged += (_,_) => Schedule();
        main.SizeChanged += (_,_) => Schedule();
        main.StateChanged += (_,_) => Schedule();
        main.DpiChanged += (_,_) => Schedule();
        main.Closed += (_,_) => Shutdown();
    }

    private void Schedule()
    {
        if (_closing || _arranging || _queued || (_left == null && _right == null && _originalWidth == null)) return;
        _queued = true;
        _main.Dispatcher.BeginInvoke(DispatcherPriority.Render, () => {
            _queued = false;
            Arrange();
        });
    }

    internal void Shutdown()
    {
        if (_closing) return;
        _closing = true;
        _editor?.Close();
    }

    private void PanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_arranging || _closing || _main.WindowState != WindowState.Normal ||
            sender is not Window panel || panel.IsVisible) return;
        // A user's close is permanent; temporary hides during a layout keep their slot.
        panel.IsVisibleChanged -= PanelVisibilityChanged;
        panel.StateChanged -= PanelStateChanged;
        if (_left == panel) _left = null;
        if (_right == panel) _right = null;
        Schedule();
    }

    private void PanelStateChanged(object? sender, EventArgs e)
    {
        if (sender is Window panel && panel.WindowState == WindowState.Normal)
            _preferLeft = panel == _left;
        Schedule();
    }

    internal void Open(Window panel, bool left)
    {
        if (_closing) return;
        if (_main.WindowState == WindowState.Maximized) _main.WindowState = WindowState.Normal;
        if (_editor != null && left == _editingLeft)
        {
            _editor.Close();
            return;
        }
        if (panel != _left && panel != _right)
        {
            panel.WindowStartupLocation = WindowStartupLocation.Manual;
            panel.IsVisibleChanged += PanelVisibilityChanged;
            panel.StateChanged += PanelStateChanged;
            if (left) _left = panel; else _right = panel;
        }
        _preferLeft = left;
        if (panel.WindowState == WindowState.Minimized) panel.WindowState = WindowState.Normal;
        Arrange(panel);
    }

    internal void Addresses(Window source, AddressWindow? editor = null, UIElement? returnFocus = null)
    {
        if (_closing || (source != _left && source != _right)) return;
        var previous = _editingLeft ? _left : _right;
        _preferLeft = _editingLeft = source == _left;
        _returnFocus = returnFocus;
        if (_editor != null)
        {
            // Moving the existing editor preserves an unsaved domain and its current page.
            if (previous != null && previous != source)
            {
                if (_editor.IsVisible) Replace(_editor,previous,false);
                Replace(source,_editor);
            }
            _editor.Activate();
            _editor.Host.Focus();
            return;
        }
        _editor = editor ?? new AddressWindow { Owner = _main };
        _editor.Closing += (_,_) => {
            var current = _editor!;
            _editor = null;
            var target = _editingLeft ? _left : _right;
            if (_closing || target == null) return;
            _preferLeft = _editingLeft;
            if (current.IsVisible && _main.WindowState == WindowState.Normal)
                Replace(current,target);
            else Schedule();
        };
        _editor.Closed += (_,_) => {
            if (!_closing && _returnFocus is { IsVisible:true } opener) opener.Focus();
            _returnFocus = null;
        };
        Replace(source,_editor);
    }

    // Swap using the current HWND, not the default position. This also preserves a manually moved panel.
    private void Replace(Window from, Window to, bool activate = true)
    {
        if (!GetWindowRect(new WindowInteropHelper(from).Handle, out var box)) { Schedule(); return; }
        _arranging = true;
        try
        {
            Place(to,box,VisualTreeHelper.GetDpi(from).DpiScaleX,activate);
            if (from is not AddressWindow) from.Hide();
        }
        finally { _arranging = false; }
    }

    // Monitor-local DIPs. A shared panel size keeps both columns level, including the editor.
    internal static Layout Plan(Rect main, Size work, Size first, Size second, bool preferLeft)
    {
        work = new Size(Math.Floor(work.Width),Math.Floor(work.Height));
        double available = work.Width-main.Width;
        bool pair = !second.IsEmpty && available >= 2*(MinSide+Gap);
        double need = Math.Min(MinSide,Math.Max(1,available-Gap));
        double x = main.X;
        double left = x-Gap, right = available-x-Gap;
        if (!pair && (preferLeft ? left:right) < need && (preferLeft ? right:left) >= need)
            preferLeft = !preferLeft;
        double lo = preferLeft || pair ? need+Gap : 0;
        double hi = available-(!preferLeft || pair ? need+Gap : 0);
        if (hi>=lo) x = Math.Clamp(x,lo,hi);
        Rect Side(bool onLeft,Size size)
        {
            double room = onLeft ? x-Gap : available-x-Gap;
            double width = Math.Min(size.Width,Math.Min(work.Width,Math.Max(1,room)));
            double height = Math.Min(work.Height,size.Height);
            double y = Math.Clamp(main.Y+(main.Height-height)/2,0,work.Height-height);
            double start = onLeft ? x-Gap-width : x+main.Width+Gap;
            return new Rect(Math.Clamp(start,0,work.Width-width),y,width,height);
        }
        return new Layout(x,Side(preferLeft,first),pair ? Side(!preferLeft,second) : Rect.Empty);
    }

    internal static void FitBody(Window panel, Size size)
    {
        // At normal sizes reflow at the native font size. Scale only below the compact minimum.
        double ratio = Math.Min(1, Math.Min(size.Width / MinSide, size.Height / 500));
        if (panel.Content is FrameworkElement body)
        {
            if (Math.Abs(body.LayoutTransform.Value.M11-ratio) < .0001) return;
            body.LayoutTransform = ratio == 1 ? Transform.Identity : new ScaleTransform(ratio,ratio);
        }
    }

    private const uint PlaceFlags = 0x0010 | 0x0004 | 0x0200; // keep focus and z-order
    private static void Place(Window w, Box box, double scale, bool activate)
    {
        int width = box.Right-box.Left, height = box.Bottom-box.Top;
        var size = new Size(width/scale,height/scale);
        FitBody(w,size);
        if (!w.IsVisible)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = box.Left/scale;
            w.Top = box.Top/scale;
            w.Width = size.Width;
            w.Height = size.Height;
            var showActivated = w.ShowActivated;
            w.ShowActivated = activate && showActivated;
            try { w.Show(); }
            finally { w.ShowActivated = showActivated; }
        }
        var handle = new WindowInteropHelper(w).Handle;
        if (GetWindowRect(handle,out var current) && current.Equals(box)) return;
        SetWindowPos(handle,0,box.Left,box.Top,width,height,PlaceFlags);
    }

    internal static double FitWidth(double desired, double minimum, double workWidth, int count)
    {
        if (count == 0) return desired;
        var space = Math.Floor(workWidth);
        int columns = count == 2 && space >= minimum+2*(MinSide+Gap) ? 2 : 1;
        return Math.Max(minimum,Math.Min(desired,space-columns*(MinSide+Gap)));
    }

    private void Arrange(Window? opening = null)
    {
        if (_closing || _arranging || _main.WindowState == WindowState.Minimized) return;
        _arranging = true;
        try
        {
            Window? left = _editor != null && _editingLeft ? _editor : _left;
            Window? right = _editor != null && !_editingLeft ? _editor : _right;
            if (left?.WindowState == WindowState.Minimized) left = null;
            if (right?.WindowState == WindowState.Minimized) right = null;
            if (_main.WindowState == WindowState.Maximized)
            {
                left?.Hide();
                right?.Hide();
                return;
            }

            var handle = new WindowInteropHelper(_main).Handle;
            var info = new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if (!GetWindowRect(handle,out var box) || !GetMonitorInfo(MonitorFromWindow(handle,2),ref info))
            {
                opening?.Show();
                return;
            }
            var work = info.Work;
            double scale = VisualTreeHelper.GetDpi(_main).DpiScaleX;
            var main = new Rect((box.Left-work.Left)/scale,(box.Top-work.Top)/scale,
                (box.Right-box.Left)/scale,(box.Bottom-box.Top)/scale);
            var area = new Size((work.Right-work.Left)/scale,(work.Bottom-work.Top)/scale);
            int X(double v) => work.Left+(int)Math.Round(v*scale);
            int Y(double v) => work.Top+(int)Math.Round(v*scale);
            int count = (left == null ? 0 : 1)+(right == null ? 0 : 1);
            // Restore the user's width when space becomes available, unless they resized it themselves.
            double oldWidth = main.Width;
            if (_main.ResizeMode == ResizeMode.CanResize)
            {
                if (Math.Abs(oldWidth-_fittedWidth)>1) _originalWidth = null;
                double desired = _originalWidth ?? oldWidth;
                double width = FitWidth(desired,_main.MinWidth,area.Width,count);
                _originalWidth = width < desired ? desired : null;
                _fittedWidth = width;
                main.X = Math.Clamp(main.X+(oldWidth-width)/2,0,Math.Max(0,area.Width-width));
                main.Width = width;
            }
            if (count == 0 && main.Width == oldWidth) return;
            bool firstLeft = left != null && (right == null || _preferLeft);
            var first = firstLeft ? left : right;
            var second = firstLeft ? right : left;
            var plan = Plan(main,area,PanelSize,second == null ? Size.Empty : PanelSize,firstLeft);
            int mainX = X(count == 0 ? main.X : plan.MainX);
            int mainWidth = (int)Math.Round(main.Width*scale);
            if (box.Left != mainX || box.Right-box.Left != mainWidth)
                SetWindowPos(handle,0,mainX,box.Top,mainWidth,box.Bottom-box.Top,PlaceFlags);

            void Position(Window w, Rect r)
            {
                var bounds = new Box { Left=X(r.Left), Top=Y(r.Top), Right=X(r.Right), Bottom=Y(r.Bottom) };
                Place(w,bounds,scale,w==opening);
            }
            if (second != null)
            {
                if (plan.Second.IsEmpty) second.Hide();
                else Position(second,plan.Second);
            }
            if (first != null) Position(first,plan.First);
        }
        finally { _arranging=false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public Box Bounds,Work; public int Flags; }
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd,out Box rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int width,int height,uint flags);
}

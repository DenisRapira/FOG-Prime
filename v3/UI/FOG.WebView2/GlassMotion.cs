using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace FOG.WebView2;

internal static class GlassMotion
{
    internal static void Attach(Window window, params Button[] actions)
    {
        foreach (var button in actions)
        {
            button.MouseEnter += (_,_) => Highlight(button);
            button.GotKeyboardFocus += (_,_) => Highlight(button);
        }
        window.IsVisibleChanged += (_,e) =>
        {
            if (e.NewValue is true && window.Content is UIElement body) Pulse(body);
        };
        window.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((_,e) =>
        {
            if (e.OriginalSource is ButtonBase button) Pulse(button);
        }),true);
        window.AddHandler(Selector.SelectionChangedEvent,new SelectionChangedEventHandler((_,e) =>
        {
            if (e.OriginalSource is ListBox list && list.SelectedIndex>=0 &&
                list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is ListBoxItem item) Pulse(item);
        }));
    }

    private static void Highlight(Button button)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast ||
            button.Template?.FindName("Sheen",button) is not Border overlay) return;
        var brush = new LinearGradientBrush {StartPoint=new Point(0,0), EndPoint=new Point(1,0.28)};
        overlay.Background=brush;
        foreach (double offset in new[]{-0.28,0,0.28})
        {
            var stop=new GradientStop(Color.FromArgb((byte)(offset==0 ? 49 : 0),233,255,248),2);
            brush.GradientStops.Add(stop);
            stop.BeginAnimation(GradientStop.OffsetProperty,new DoubleAnimation(offset-0.32,offset+1.32,
                TimeSpan.FromMilliseconds(380)){FillBehavior=FillBehavior.Stop});
        }
    }

    internal static void Pulse(UIElement element)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        element.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.68,1,TimeSpan.FromMilliseconds(185))
        {
            EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut },
            FillBehavior=FillBehavior.Stop
        });
    }
}

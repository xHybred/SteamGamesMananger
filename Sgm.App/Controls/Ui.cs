using System.Windows;
using System.Windows.Media;

namespace Sgm.App.Controls;

public static class Ui
{
    public static readonly DependencyProperty HoverFillProperty = DependencyProperty.RegisterAttached(
        "HoverFill", typeof(Brush), typeof(Ui), new FrameworkPropertyMetadata(Brushes.Transparent));

    public static Brush GetHoverFill(DependencyObject target) => (Brush)target.GetValue(HoverFillProperty);

    public static void SetHoverFill(DependencyObject target, Brush value) => target.SetValue(HoverFillProperty, value);

    /// <summary>A Border's CornerRadius doesn't clip its child.</summary>
    public static readonly DependencyProperty ClipRadiusProperty = DependencyProperty.RegisterAttached(
        "ClipRadius", typeof(double), typeof(Ui), new PropertyMetadata(0.0, OnClipRadiusChanged));

    public static double GetClipRadius(DependencyObject target) => (double)target.GetValue(ClipRadiusProperty);

    public static void SetClipRadius(DependencyObject target, double value) => target.SetValue(ClipRadiusProperty, value);

    private static void OnClipRadiusChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not FrameworkElement element)
            return;
        element.SizeChanged -= OnClippedSizeChanged;
        element.SizeChanged += OnClippedSizeChanged;
    }

    private static void OnClippedSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        var radius = GetClipRadius(element);
        var clip = new RectangleGeometry(new Rect(e.NewSize), radius, radius);
        clip.Freeze();
        element.Clip = clip;
    }
}

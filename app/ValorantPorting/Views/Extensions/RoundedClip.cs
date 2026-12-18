using System.Windows;
using System.Windows.Media;

namespace ValorantPorting.Views.Extensions;

/// <summary>Clips children as well as their panel background, including during resize.</summary>
public static class RoundedClip
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached("Radius", typeof(double), typeof(RoundedClip), new PropertyMetadata(0d, OnRadiusChanged));
    public static double GetRadius(DependencyObject target) => (double)target.GetValue(RadiusProperty);
    public static void SetRadius(DependencyObject target, double value) => target.SetValue(RadiusProperty, value);
    private static void OnRadiusChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        element.SizeChanged -= OnSizeChanged;
        element.SizeChanged += OnSizeChanged;
        Update(element);
    }
    private static void OnSizeChanged(object sender, SizeChangedEventArgs args) => Update((FrameworkElement)sender);
    private static void Update(FrameworkElement element) => element.Clip = Controls.TacticalFrame.Outline(element.ActualWidth, element.ActualHeight, System.Math.Min(12, GetRadius(element)));
}

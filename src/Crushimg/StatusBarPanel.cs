using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ImageOptimizer;

public sealed class StatusBarPanel : Panel
{
    private bool showStatistics;
    private double activityNaturalWidth;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2)
        {
            return base.MeasureOverride(availableSize);
        }

        UIElement activity = Children[0];
        UIElement statistics = Children[1];
        Size unconstrained = new(double.PositiveInfinity, availableSize.Height);
        activity.Measure(unconstrained);
        statistics.Measure(unconstrained);
        activityNaturalWidth = activity.DesiredSize.Width;
        showStatistics = activityNaturalWidth + statistics.DesiredSize.Width <= availableSize.Width;
        double activityWidth = showStatistics ? availableSize.Width - statistics.DesiredSize.Width : availableSize.Width;
        activity.Measure(new Size(activityWidth, availableSize.Height));
        return new Size(
            Math.Min(availableSize.Width, activity.DesiredSize.Width + (showStatistics ? statistics.DesiredSize.Width : 0)),
            Math.Max(activity.DesiredSize.Height, showStatistics ? statistics.DesiredSize.Height : 0));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2)
        {
            return base.ArrangeOverride(finalSize);
        }

        UIElement activity = Children[0];
        UIElement statistics = Children[1];
        showStatistics = showStatistics && activityNaturalWidth + statistics.DesiredSize.Width <= finalSize.Width;
        double statisticsWidth = showStatistics ? statistics.DesiredSize.Width : 0;
        activity.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - statisticsWidth), finalSize.Height));
        statistics.Arrange(new Rect(finalSize.Width - statisticsWidth, 0, statisticsWidth, finalSize.Height));
        // Keep the text measurable while hidden, but exclude it from the normal UI Automation views.
        statistics.Opacity = showStatistics ? 1 : 0;
        AutomationProperties.SetAccessibilityView(statistics, showStatistics ? AccessibilityView.Content : AccessibilityView.Raw);
        return finalSize;
    }
}

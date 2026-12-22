using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace Kopiloom.App.Controls;

/// <summary>A line of speed samples, one a second, newest on the right, scaled to the highest sample.</summary>
public sealed partial class SpeedGraph : Grid
{
    readonly Canvas canvas = new();
    readonly Polyline line = new() { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
    readonly TextBlock peak = new() { FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
    IReadOnlyCollection<double> samples = [];

    public SpeedGraph()
    {
        line.Stroke = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        peak.Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        Children.Add(new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1),
        });
        canvas.Children.Add(line);
        Children.Add(canvas);
        Children.Add(peak);
        SizeChanged += (_, _) => Draw();
    }

    /// <summary>The number of samples across the full width.</summary>
    public int Capacity { get; set; } = 60;

    public void Show(IReadOnlyCollection<double> values)
    {
        samples = values;
        Draw();
    }

    void Draw()
    {
        double width = canvas.ActualWidth, height = canvas.ActualHeight;
        line.Points.Clear();
        peak.Text = "";
        if (width <= 0 || height <= 0 || samples.Count < 2) return;
        double top = Math.Max(samples.Max(), 1);
        double step = width / (Capacity - 1);
        double x = width - step * (Math.Min(samples.Count, Capacity) - 1);
        foreach (double v in samples.Skip(Math.Max(0, samples.Count - Capacity)))
        {
            line.Points.Add(new Windows.Foundation.Point(x, height - 2 - v / top * (height - 8)));
            x += step;
        }
        peak.Text = $"{Format.Size(top)}/s";
    }
}

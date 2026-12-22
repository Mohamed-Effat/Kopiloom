using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kopiloom.App.Controls;

/// <summary>"Resuming 2 jobs in 10 s" after a restart, with Resume now and Not now.</summary>
/// <remarks>The agent resumes the jobs at the same time on its own, so this card only lets the user act sooner
/// or say no.</remarks>
public sealed partial class CountdownCard : UserControl
{
    readonly DateTime resumeAtUtc;
    readonly TimeSpan length;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    int jobs;

    public CountdownCard(DateTime resumeAtUtc)
    {
        this.resumeAtUtc = resumeAtUtc;
        length = resumeAtUtc - DateTime.UtcNow is var l && l > TimeSpan.Zero ? l : TimeSpan.FromSeconds(1);
        InitializeComponent();
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
    }

    public event Action<CountdownCard>? ResumeNow, NotNow, Expired;

    public void SetJobCount(int count)
    {
        jobs = count;
        Refresh();
    }

    void Refresh()
    {
        var left = resumeAtUtc - DateTime.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            Stop();
            Expired?.Invoke(this);
            return;
        }
        TitleText.Text = jobs == 1 ? "Resuming 1 interrupted job" : jobs > 1 ? $"Resuming {jobs} interrupted jobs" : "Resuming interrupted jobs";
        DetailText.Text = $"They stopped when Windows shut down or Kopiloom closed. Resuming in {Math.Ceiling(left.TotalSeconds):0} s.";
        Bar.Value = 1 - left / length;
    }

    public void Stop() => timer.Stop();

    void OnResumeNowClick(object sender, RoutedEventArgs e)
    {
        Stop();
        ResumeNow?.Invoke(this);
    }

    void OnNotNowClick(object sender, RoutedEventArgs e)
    {
        Stop();
        NotNow?.Invoke(this);
    }
}

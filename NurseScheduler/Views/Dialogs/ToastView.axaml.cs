using System;
using Avalonia.Controls;
using Avalonia.Threading;
using NurseScheduler.ViewModels;

namespace NurseScheduler.Views;

public partial class ToastView : UserControl
{
    private readonly DispatcherTimer _timer = new();

    public ToastView()
    {
        InitializeComponent();
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            (DataContext as ToastViewModel)?.Dismiss();
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ToastViewModel toast)
            {
                toast.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ToastViewModel.Version))
                    {
                        Restart(toast);
                    }
                    else if (e.PropertyName == nameof(ToastViewModel.IsOpen) && !toast.IsOpen)
                    {
                        _timer.Stop();
                    }
                };
            }
        };
    }

    // 새 알림이 뜰 때마다 사라질 시간을 처음부터 잰다.
    private void Restart(ToastViewModel toast)
    {
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(toast.Seconds);
        _timer.Start();
    }
}

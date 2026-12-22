using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NurseScheduler.ViewModels;
using NurseScheduler.Views;

namespace NurseScheduler;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var viewModel = new MainViewModel(exitApp: () => desktop.Shutdown());
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };

            // 새 버전 확인은 화면을 띄운 뒤 백그라운드로 한다. 실패해도 앱 사용에는 영향이 없다.
            // 설치 파일로 설치하지 않은 실행(dotnet run)에서는 UpdateViewModel이 확인을 건너뛴다.
            _ = viewModel.UpdateVm.CheckAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
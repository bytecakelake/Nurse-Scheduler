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
            // 배포용 NativeAOT 빌드에서만 확인한다(dotnet run으로 빌드 폴더를 덮어쓰지 않도록).
            if (Services.Update.UpdateService.IsSupportedBuild)
            {
                _ = viewModel.UpdateVm.CheckAsync();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
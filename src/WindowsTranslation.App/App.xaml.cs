using System.Windows;
using System.Windows.Threading;
using WindowsTranslation.App.Services;

namespace WindowsTranslation.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private AppCoordinator? _coordinator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;

        _singleInstanceMutex = new Mutex(true, @"GlobalWindowsTranslation.App.SingleInstance", out var isNewInstance);
        if (!isNewInstance)
        {
            System.Windows.MessageBox.Show(
                "Windows 窗口实时翻译已在后台运行，请查看系统托盘图标或使用全局快捷键。",
                "Windows 窗口实时翻译",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            _coordinator = new AppCoordinator();
            _coordinator.Start();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"应用启动失败：{ex.Message}",
                "Windows 窗口实时翻译",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _coordinator?.Dispose();
        _coordinator = null;

        if (_singleInstanceMutex is not null)
        {
            try
            {
                _singleInstanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if mutex was not owned.
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        System.Windows.MessageBox.Show(
            $"发生未处理界面异常：{e.Exception.Message}",
            "Windows 窗口实时翻译",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Unhandled domain exception: {ex}");
        }
    }
}

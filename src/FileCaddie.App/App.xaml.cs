using System.IO;
using System.Windows;
using FileCaddie.App.Resources;
using FileCaddie.Core;
using FileCaddie.Core.Storage;
using FileCaddie.Core.Transfer;

namespace FileCaddie.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private BasketStore? _store;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private bool _isExiting;

    private TransferWindow? RunningTransfer => Windows.OfType<TransferWindow>().SingleOrDefault(w => w.ViewModel.IsRunning);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            await StartAsync(LaunchOptions.Parse(e.Args));
        }
        catch (Exception ex) when (_tray is null)
        {
            // Without a window or tray icon the process would stay behind unseen and block later launches.
            ShowError(string.Format(Strings.UnexpectedError, ex.Message));
            Shutdown();
        }
    }

    private async Task StartAsync(LaunchOptions options)
    {
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            ShowError(string.Format(Strings.UnexpectedError, args.Exception.Message));
        };

        _instance = SingleInstance.TryAcquire(options.Scope);
        if (_instance is null)
        {
            var delivered = SingleInstance.Send(options.Scope, new(options.Paths, options.Exit));
            if (options.Exit)
            {
                // The installer reports a problem itself, so no message here.
                Shutdown(delivered && SingleInstance.WaitForExit(options.Scope) ? 0 : 1);
                return;
            }

            if (!delivered)
            {
                ShowError(Strings.NotResponding);
            }

            Shutdown();
            return;
        }

        if (options.Exit)
        {
            Shutdown();
            return;
        }

        if (options.Theme is { } theme)
        {
            ThemeMode = theme;
        }

        var databasePath = Path.Combine(options.DataFolder, "filecaddie.db");
        try
        {
            _store = new BasketStore(databasePath);
        }
        catch (Exception ex)
        {
            ShowError(ex is DatabaseTooNewException
                ? Strings.DatabaseTooNew
                : string.Format(Strings.DatabaseFailed, databasePath, ex.Message));
            Shutdown();
            return;
        }

        // Before the window opens, so that nobody can start a transfer that would be mistaken for an old one.
        var runner = new BasketRunner(_store);
        var interrupted = await Task.Run(runner.RecoverInterrupted);

        _window = new MainWindow(new MainViewModel(_store, runner));
        _window.Closing += (_, args) =>
        {
            if (!_isExiting)
            {
                args.Cancel = true;
                _window.Hide();
                _tray?.Notify(Strings.TrayStillRunning);
            }
        };
        _tray = new TrayIcon(OpenWindow, Exit);
        _window.Show();
        _instance.Listen(message => Dispatcher.InvokeAsync(() => ReceiveAsync(message)));
        if (options.Paths.Length > 0)
        {
            await _window.ViewModel.AddPathsAsync(options.Paths);
        }

        foreach (var action in interrupted)
        {
            var files = _store.GetActionFiles(action.Id);
            var finished = files.Count(f => f.Status is FileStatus.Copied or FileStatus.Moved or FileStatus.Zipped or FileStatus.OriginalKept);
            var unfinished = files.Count(f => f.Reason == Reason.Interrupted);
            MessageBox.Show(
                _window,
                string.Format(Strings.InterruptedNotice, action.StartedAtUtc.ToLocalTime(), finished, unfinished),
                Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows then shows that FileCaddie is still busy and lets the user decide.
        e.Cancel = RunningTransfer is not null;
        _isExiting = !e.Cancel;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _instance?.Dispose();
        _store?.Dispose();
        base.OnExit(e);
    }

    private async Task ReceiveAsync(LaunchMessage message)
    {
        if (message.Exit)
        {
            Exit();
            return;
        }

        if (message.Paths.Length == 0)
        {
            OpenWindow();
            return;
        }

        var status = await _window!.ViewModel.AddPathsAsync(message.Paths);
        if (!_window.IsActive)
        {
            // Do not pull the user out of Explorer; they may have more to send.
            _tray!.Notify(string.Format(Strings.AddedToBasketNotice, _window.ViewModel.SelectedBasket?.Name, status));
        }
    }

    private void OpenWindow()
    {
        _window!.Show();
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
        // A transfer window in front of the main window is the one to return to.
        _window.OwnedWindows.OfType<Window>().LastOrDefault()?.Activate();
    }

    private new async void Exit()
    {
        if (RunningTransfer is { } transfer)
        {
            OpenWindow();
            var answer = MessageBox.Show(
                transfer, Strings.ExitDuringTransfer, Strings.AppName, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            transfer.ViewModel.Cancel();
            await transfer.ViewModel.Completion;
        }

        _isExiting = true;
        Shutdown();
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, Strings.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
}

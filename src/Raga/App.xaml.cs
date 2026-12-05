using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Raga.Services;
using Raga.ViewModels;

namespace Raga;

public partial class App : Application
{
    private SingleInstanceManager? _singleInstanceManager;
    private MainViewModel? _mainViewModel;
    private bool _startupCompleted;

    protected override async void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();
        base.OnStartup(e);

        _singleInstanceManager = new SingleInstanceManager();
        if (!_singleInstanceManager.TryAcquireOrActivateExisting(OnSecondInstanceActivated))
        {
            _singleInstanceManager.Dispose();
            _singleInstanceManager = null;
            Shutdown(0);
            return;
        }

        try
        {
            AppPaths.EnsureDirectoriesExist();

            var settingsService = new AppSettingsService();
            RagaSettings savedSettings = settingsService.Load();

            var themeManager = new ThemeManagerService(settingsService);
            themeManager.StartSchedulerAndApply();

            var database = new LibraryDatabase();
            await database.InitializeAsync();

            var folderManager = new FolderManagerService(database);
            await folderManager.EnsureDefaultFolderSeededAsync();

            var artworkCache = new ArtworkCacheService();
            var indexer = new LibraryIndexerService(database, artworkCache);
            var equalizer = new EqualizerService(settingsService);
            var queue = new PlaybackQueueService();
            var playback = new AudioPlaybackService(equalizer, savedSettings.Volume);
            var smtc = new SmtcService();
            var trayIcon = new TrayIconService();

            _mainViewModel = new MainViewModel(
                database,
                folderManager,
                indexer,
                artworkCache,
                playback,
                equalizer,
                queue,
                settingsService,
                themeManager,
                smtc,
                trayIcon);

            var mainWindow = new MainWindow(_mainViewModel);
            MainWindow = mainWindow;

            trayIcon.OpenRequested += (_, _) => Dispatcher.BeginInvoke(() => mainWindow.RestoreFromTray());
            trayIcon.ExitRequested += (_, _) => Dispatcher.BeginInvoke(() => mainWindow.RequestApplicationExit());

            mainWindow.Show();

            _startupCompleted = true;
            await _mainViewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            CrashLogger.LogException("App.OnStartup", ex);
            MessageBox.Show(
                $"Raga encountered a fatal startup error and logged details to:\n{AppPaths.CrashLogPath}\n\n{ex.Message}",
                "Raga — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mainViewModel?.Dispose();
        _mainViewModel = null;

        try
        {
            SqliteConnection.ClearAllPools();
        }
        catch
        {
            // Ignore cleanup errors on exit.
        }

        _singleInstanceManager?.Dispose();
        _singleInstanceManager = null;

        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception
                ?? new Exception(args.ExceptionObject?.ToString() ?? "Unknown unhandled AppDomain exception.");
            CrashLogger.LogException("AppDomain.CurrentDomain.UnhandledException", ex);
        };

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogger.LogException("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLogger.LogException("Application.DispatcherUnhandledException", e.Exception);

        if (!_startupCompleted)
        {
            e.Handled = true;
            MessageBox.Show(
                $"Raga could not start cleanly. Details were written to:\n{AppPaths.CrashLogPath}\n\n{e.Exception.Message}",
                "Raga — Fatal Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        e.Handled = true;
        MessageBox.Show(
            $"An unexpected error occurred and was logged to:\n{AppPaths.CrashLogPath}\n\n{e.Exception.Message}",
            "Raga — Unexpected Error",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void OnSecondInstanceActivated()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (MainWindow is MainWindow mainWindow)
            {
                mainWindow.RestoreFromTray();
            }
        });
    }
}

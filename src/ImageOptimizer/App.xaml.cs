using System.Diagnostics;
using ImageOptimizer.Core;
using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace ImageOptimizer;

public partial class App : Application
{
    private AppInstance? instance;
    private DispatcherQueue? dispatcher;
    private readonly List<AppActivationArguments> earlyActivations = [];
    private bool ready;

    public static MainWindow MainWindow { get; private set; } = null!;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        try
        {
            dispatcher = DispatcherQueue.GetForCurrentThread();
            AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            instance = AppInstance.FindOrRegisterForKey("ImageOptimizer.Main");
            if (!instance.IsCurrent)
            {
                await instance.RedirectActivationToAsync(activation);
                Exit();
                return;
            }

            instance.Activated += OnActivated;
            ServiceProvider services = new ServiceCollection()
                .AddSingleton<FolderWatchService>()
                .AddSingleton<IImagePublicationObserver>(provider => provider.GetRequiredService<FolderWatchService>())
                .AddSingleton<IImageOptimizationService, ImageOptimizationService>()
                .AddSingleton<IProcessPriorityService, ProcessPriorityService>()
#if UNPACKAGED
                .AddSingleton<ISettingsStore>(_ => new FileSettingsStore(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Image Trim", "settings.json"), Strings.Get))
#else
                .AddSingleton<ISettingsStore, SettingsStore>()
#endif
                .AddSingleton(provider => new MainPageViewModel(
                    provider.GetRequiredService<IImageOptimizationService>(),
                    provider.GetRequiredService<ISettingsStore>(), Strings.Get,
                    priorityService: provider.GetRequiredService<IProcessPriorityService>(),
                    folderWatchService: provider.GetRequiredService<FolderWatchService>()))
                .AddSingleton<MainPage>()
                .AddSingleton<MainWindow>()
                .BuildServiceProvider();
            MainWindow = services.GetRequiredService<MainWindow>();
            MainWindow.Closed += (_, _) =>
            {
                instance.Activated -= OnActivated;
                instance.UnregisterKey();
                services.Dispose();
            };
            MainWindow.Activate();
            ready = true;
            HandleActivation(activation);
            foreach (AppActivationArguments pending in earlyActivations)
            {
                HandleActivation(pending);
            }
            earlyActivations.Clear();
        }
        catch (Exception exception)
        {
            Trace.TraceError(exception.ToString());
            // Startup cannot safely continue without a registered instance and working services.
            throw;
        }
    }

    private void OnActivated(object? sender, AppActivationArguments args)
    {
        if (dispatcher is null || !dispatcher.TryEnqueue(() =>
        {
            try
            {
                if (ready)
                {
                    HandleActivation(args);
                }
                else
                {
                    earlyActivations.Add(args);
                }
            }
            catch (Exception exception)
            {
                Trace.TraceError(exception.ToString());
                if (ready)
                {
                    MainWindow.Page.ViewModel.ReportError(exception);
                }
            }
        }))
        {
            Trace.TraceError("Activation could not be dispatched because the application is shutting down.");
        }
    }

    private static void HandleActivation(AppActivationArguments args)
    {
        if (args.Kind == ExtendedActivationKind.File && args.Data is IFileActivatedEventArgs files)
        {
            MainWindow.Page.Submit(files.Files.Select(file => file.Path));
        }
        else if (args.Kind == ExtendedActivationKind.Launch && args.Data is ILaunchActivatedEventArgs launch)
        {
            MainWindow.Page.Submit(ActivationFiles.FromLaunchArguments(launch.Arguments));
        }
        else if (args.Kind != ExtendedActivationKind.Launch)
        {
            MainWindow.Page.ViewModel.Error = Strings.Get("FilesOnly");
        }

        if (MainWindow.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter &&
            presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }
        MainWindow.Activate();
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        // Do not continue after an unknown invariant failure or abandon an active native write.
        Trace.TraceError(args.Exception.ToString());
    }
}

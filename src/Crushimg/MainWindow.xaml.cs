using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using ImageOptimizer.Services;
using Windows.Graphics;

namespace ImageOptimizer;

public sealed partial class MainWindow : Window
{
    private const double MinimumWindowWidth = 640;
    private readonly ThemeSettings accessibility;
    private readonly ISettingsStore settings;
    private WindowPlacement placement = null!;
    private bool closing;
    private bool safeToClose;
    private bool closeButtonPressed;
    private readonly WindowSubclassProc windowSubclass;
    private readonly nint windowHandle;
    private bool subclassInstalled;

    private const uint NonClientLeftButtonDown = 0x00A1;
    private const uint NonClientLeftButtonUp = 0x00A2;
    private const uint LeftButtonDown = 0x0201;
    private const uint LeftButtonUp = 0x0202;
    private const uint CancelMode = 0x001F;
    private const uint CaptureChanged = 0x0215;
    private const nuint CloseButtonHit = 20;

    public MainPage Page { get; }

    public MainWindow(MainPage page, ISettingsStore settings)
    {
        Page = page;
        this.settings = settings;
        InitializeComponent();
        windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        windowSubclass = OnWindowMessage;
        if (Page.ViewModel.MinimizeOnClose)
        {
            try
            {
                EnsureMinimizeOnCloseAvailable();
            }
            catch (InvalidOperationException exception)
            {
                Page.ViewModel.ReportError(exception);
            }
        }
        accessibility = ThemeSettings.CreateForWindowId(AppWindow.Id);
        Title = Strings.Get("AppTitle");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        PageHost.Children.Add(page);
        ApplyTheme(Page.ViewModel.AppTheme);
        UpdateMinimumWidth();
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(920 * scale), (int)(720 * scale)));
        RestorePlacement();
        AppWindow.Changed += OnWindowChanged;
        SetBackdrop();
        accessibility.Changed += OnHighContrastChanged;
        Root.ActualThemeChanged += OnActualThemeChanged;
        Root.Loaded += OnRootLoaded;
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    private void RestorePlacement()
    {
        try
        {
            WindowPlacement? saved = settings.LoadWindowPlacement();
            if (saved is not null)
            {
                RectInt32 bounds = new(saved.X, saved.Y, saved.Width, saved.Height);
                DisplayArea display = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.Nearest);
                AppWindow.MoveAndResize(saved.FitToWorkArea(display.WorkArea));
            }

            placement = CurrentPlacement(saved?.Maximized ?? false);
            if (placement.Maximized && AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }
        catch (Exception exception)
        {
            placement = CurrentPlacement(false);
            Page.ViewModel.ReportError(exception);
        }
    }

    private WindowPlacement CurrentPlacement(bool maximized) => new(
        AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height, maximized);

    private void OnWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange)
        {
            UpdateMinimumWidth();
        }

        if (sender.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        if (presenter.State == OverlappedPresenterState.Restored)
        {
            placement = CurrentPlacement(false);
        }
        else if (presenter.State == OverlappedPresenterState.Maximized)
        {
            placement = placement with { Maximized = true };
        }
    }

    private void UpdateMinimumWidth()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
            presenter.PreferredMinimumWidth = (int)Math.Ceiling(MinimumWindowWidth * scale);
        }
    }

    public void ApplyTheme(AppTheme theme)
    {
        Root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            AppTheme.System => ElementTheme.Default,
            _ => throw new ArgumentOutOfRangeException(nameof(theme))
        };
        SetCaptionColors();
    }

    private void SetBackdrop()
    {
        SystemBackdrop = null;
        Root.Background = null;
        if (!accessibility.HighContrast && MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
            return;
        }

        Root.Background = (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
    }

    private void SetCaptionColors()
    {
        AppWindowTitleBar titleBar = AppWindow.TitleBar;
        titleBar.PreferredTheme = accessibility.HighContrast
            ? TitleBarTheme.UseDefaultAppMode
            : Root.ActualTheme == ElementTheme.Dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        Windows.UI.Color? foreground = accessibility.HighContrast
            ? null
            : ((SolidColorBrush)AppTitleBar.Foreground).Color;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    private void OnRootLoaded(object sender, RoutedEventArgs args) => SetCaptionColors();

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        // Descendant theme-resource brushes update after the root's theme event.
        if (!DispatcherQueue.TryEnqueue(SetCaptionColors))
        {
            System.Diagnostics.Trace.TraceError("Could not dispatch a caption theme change during shutdown.");
        }
    }

    private void OnHighContrastChanged(ThemeSettings sender, object args)
    {
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            SetBackdrop();
            SetCaptionColors();
        }))
        {
            System.Diagnostics.Trace.TraceError("Could not dispatch a contrast theme change during shutdown.");
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (safeToClose)
        {
            return;
        }

        args.Cancel = true;
        if (closing)
        {
            return;
        }

        closing = true;
        try
        {
            settings.SaveWindowPlacement(placement);
            await Page.ViewModel.StopAsync();
            safeToClose = true;
            Close();
        }
        catch (Exception exception)
        {
            Page.ViewModel.ReportError(exception);
            closing = false;
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        if (subclassInstalled)
        {
            if (!RemoveWindowSubclass(windowHandle, windowSubclass, 1))
            {
                System.Diagnostics.Trace.TraceError("Could not remove the window close-button handler.");
            }
            subclassInstalled = false;
        }
        accessibility.Changed -= OnHighContrastChanged;
        AppWindow.Changed -= OnWindowChanged;
        Root.ActualThemeChanged -= OnActualThemeChanged;
        Root.Loaded -= OnRootLoaded;
    }

    public void EnsureMinimizeOnCloseAvailable()
    {
        if (subclassInstalled)
        {
            return;
        }

        subclassInstalled = SetWindowSubclass(windowHandle, windowSubclass, 1, 0);
        if (!subclassInstalled)
        {
            Page.ViewModel.IsMinimizeOnCloseAvailable = false;
            throw new InvalidOperationException(Strings.Get("MinimizeOnCloseUnavailable"));
        }
    }

    private nint OnWindowMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint subclassId, nuint data)
    {
        // The general close message cannot distinguish the caption button from taskbar Close.
        if (message == NonClientLeftButtonDown)
        {
            closeButtonPressed = wParam == CloseButtonHit;
        }
        else if (message == NonClientLeftButtonUp)
        {
            bool clickedClose = closeButtonPressed && wParam == CloseButtonHit;
            closeButtonPressed = false;
            if (clickedClose && !closing && Page.ViewModel.ShouldMinimizeOnClose)
            {
                try
                {
                    if (AppWindow.Presenter is not OverlappedPresenter presenter)
                    {
                        throw new InvalidOperationException(Strings.Get("MinimizeOnCloseUnavailable"));
                    }
                    presenter.Minimize();
                    return 0;
                }
                catch (Exception exception)
                {
                    Page.ViewModel.ReportError(exception);
                }
            }
        }
        else if (message is LeftButtonDown or LeftButtonUp or CancelMode or CaptureChanged)
        {
            closeButtonPressed = false;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint WindowSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam, nuint subclassId, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, WindowSubclassProc callback, nuint subclassId, nuint data);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, WindowSubclassProc callback, nuint subclassId);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
}

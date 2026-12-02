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
    private readonly ThemeSettings accessibility;
    private bool closing;
    private bool safeToClose;

    public MainPage Page { get; }

    public MainWindow(MainPage page)
    {
        Page = page;
        InitializeComponent();
        accessibility = ThemeSettings.CreateForWindowId(AppWindow.Id);
        Title = Strings.Get("AppTitle");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        PageHost.Children.Add(page);
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(920 * scale), (int)(720 * scale)));
        SetBackdrop();
        accessibility.Changed += OnHighContrastChanged;
        Root.ActualThemeChanged += OnActualThemeChanged;
        Root.Loaded += OnRootLoaded;
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    private void SetBackdrop()
    {
        SystemBackdrop = null;
        Root.Background = null;
        if (!accessibility.HighContrast)
        {
            if (DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                return;
            }

            if (MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
                return;
            }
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
        accessibility.Changed -= OnHighContrastChanged;
        Root.ActualThemeChanged -= OnActualThemeChanged;
        Root.Loaded -= OnRootLoaded;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);
}

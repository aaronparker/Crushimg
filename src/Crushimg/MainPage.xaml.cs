using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;
using ImageOptimizer.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Microsoft.Windows.Storage.Pickers;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ImageOptimizer;

public sealed partial class MainPage : Page
{
    private bool updatingToggle;
    private bool pickerOpen;
    private bool confirmationOpen;
    private bool updatingWatchToggle;

    public MainPageViewModel ViewModel { get; }

    public MainPage(MainPageViewModel viewModel)
    {
        ViewModel = viewModel;
        ViewModel.SetQuickWatchFolders(
            GetKnownFolderPath(new("374DE290-123F-4565-9164-39C4925E467B")),
            GetKnownFolderPath(new("B7BEDE81-DF94-4682-A7D8-57A52620B86F")));
        InitializeComponent();
        Navigation.SelectedItem = FilesNavigation;
        Loaded += OnLoaded;
    }

    public static bool HasText(string value) => !string.IsNullOrEmpty(value);
    public static Visibility TextVisibility(string value) => HasText(value) ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility BooleanVisibility(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static int PresetIndex(OptimizationPreset preset) => (int)preset;
    public static int ProcessPriorityIndex(ProcessPriority priority) => (int)priority;
    public static bool Not(bool value) => !value;
    public static int AppThemeIndex(AppTheme theme) => theme switch
    {
        AppTheme.Light => 0,
        AppTheme.Dark => 1,
        AppTheme.System => 2,
        _ => 2
    };
    public static Visibility EmptyVisibility(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private string? GetKnownFolderPath(Guid folderId)
    {
        IntPtr path = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(in folderId, 0x4000, IntPtr.Zero, out path));
            return Marshal.PtrToStringUni(path) ?? throw new InvalidOperationException("Windows returned an empty known folder path.");
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            return null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);

    public void Submit(IEnumerable<string> paths)
    {
        Navigation.SelectedItem = FilesNavigation;
        ViewModel.Submit(paths);
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (FilesPanel is null || SettingsPanel is null || WatchPanel is null)
        {
            return;
        }

        bool watching = ReferenceEquals(args.SelectedItem, WatchNavigation);
        FilesPanel.Visibility = args.IsSettingsSelected || watching ? Visibility.Collapsed : Visibility.Visible;
        WatchPanel.Visibility = watching ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = args.IsSettingsSelected ? Visibility.Visible : Visibility.Collapsed;
        if (args.IsSettingsSelected)
        {
            ViewModel.RefreshPriority();
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        try
        {
            await ViewModel.StartWatchingAsync(action => DispatcherQueue.TryEnqueue(() => action()));
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private async void OnAddWatchFolder(object sender, RoutedEventArgs args)
    {
        if (pickerOpen || !ViewModel.IsAccepting)
        {
            return;
        }
        pickerOpen = true;
        try
        {
            FolderPicker picker = new(App.MainWindow.AppWindow.Id);
            PickFolderResult? selected = await picker.PickSingleFolderAsync();
            if (selected is not null)
            {
                await AddWatchFolderAsync(selected.Path);
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            pickerOpen = false;
        }
    }

    private async void OnAddDownloadsFolder(object sender, RoutedEventArgs args) =>
        await AddQuickWatchFolderAsync(ViewModel.DownloadsFolderPath);

    private async void OnAddScreenshotsFolder(object sender, RoutedEventArgs args) =>
        await AddQuickWatchFolderAsync(ViewModel.ScreenshotsFolderPath);

    private async Task AddQuickWatchFolderAsync(string? path)
    {
        try
        {
            if (path is not null && ViewModel.IsAccepting)
            {
                await AddWatchFolderAsync(path);
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private async Task AddWatchFolderAsync(string path)
    {
        WatchedFolder? folder = await ViewModel.AddWatchedFolderAsync(path);
        if (folder is not null && ViewModel.IsAccepting)
        {
            WatchFolders.SelectedItem = folder;
            WatchFolders.ScrollIntoView(folder);
        }
    }

    private async void OnWatchFolderToggled(object sender, RoutedEventArgs args)
    {
        if (updatingWatchToggle || sender is not ToggleSwitch toggle || toggle.Tag is not WatchedFolder folder ||
            toggle.IsOn == folder.IsEnabled)
        {
            return;
        }
        try
        {
            await ViewModel.SetWatchedFolderEnabledAsync(folder, toggle.IsOn);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            updatingWatchToggle = true;
            toggle.IsOn = folder.IsEnabled;
            updatingWatchToggle = false;
        }
    }

    private void OnRemoveWatchFolder(object sender, RoutedEventArgs args)
    {
        try
        {
            if (sender is Button { Tag: WatchedFolder folder })
            {
                ViewModel.RemoveWatchedFolder(folder);
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private async void OnOpenFiles(object sender, RoutedEventArgs args)
    {
        if (pickerOpen || !ViewModel.IsAccepting)
        {
            return;
        }

        pickerOpen = true;
        try
        {
            FileOpenPicker picker = new(App.MainWindow.AppWindow.Id);
            foreach (string extension in new[] { ".png", ".apng", ".jpg", ".jpeg", ".mpo", ".webp" })
            {
                picker.FileTypeFilter.Add(extension);
            }

            IReadOnlyList<PickFileResult> files = await picker.PickMultipleFilesAsync();
            Submit(files.Select(file => file.Path));
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            pickerOpen = false;
        }
    }

    private void OnClearCompleted(object sender, RoutedEventArgs args) => ViewModel.ClearCompleted();

    private void OnRetry(object sender, RoutedEventArgs args) => ViewModel.Retry();

    private async void OnDeleteOriginals(object sender, RoutedEventArgs args)
    {
        try
        {
            if (!ViewModel.CanDeleteOriginals)
            {
                return;
            }

            List<Submission> originals = ViewModel.GetDeletableOriginals();
            StackPanel content = new() { Spacing = 12 };
            content.Children.Add(new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, Strings.Get("RecycleConfirmation"), originals.Count),
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new ScrollViewer
            {
                MaxHeight = 200,
                Content = new TextBlock
                {
                    Text = string.Join(Environment.NewLine, originals.Select(item => item.Path)),
                    TextWrapping = TextWrapping.Wrap
                }
            });
            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot,
                Title = Strings.Get("RecycleTitle"),
                Content = content,
                PrimaryButtonText = Strings.Get("RecycleButton"),
                CloseButtonText = Strings.Get("CancelButton"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            {
                await ViewModel.DeleteOriginalsAsync(originals);
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private void OnWatchContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        SelectorItem container = args.ItemContainer;
        if (args.Phase == 0)
        {
            container.PointerEntered -= OnWatchRowPointerEntered;
            container.PointerExited -= OnWatchRowPointerExited;
            container.Tag = false;
            if (!args.InRecycleQueue)
            {
                container.PointerEntered += OnWatchRowPointerEntered;
                container.PointerExited += OnWatchRowPointerExited;
                args.RegisterUpdateCallback(OnWatchContainerContentChanging);
            }
        }
        UpdateWatchRemoveVisibility(container);
    }

    private void OnWatchRowPointerEntered(object sender, PointerRoutedEventArgs args)
    {
        SelectorItem container = (SelectorItem)sender;
        container.Tag = true;
        UpdateWatchRemoveVisibility(container);
    }

    private void OnWatchRowPointerExited(object sender, PointerRoutedEventArgs args)
    {
        SelectorItem container = (SelectorItem)sender;
        container.Tag = false;
        UpdateWatchRemoveVisibility(container);
    }

    private void OnWatchSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        foreach (object item in args.AddedItems.Concat(args.RemovedItems))
        {
            if (WatchFolders.ContainerFromItem(item) is ListViewItem container)
            {
                UpdateWatchRemoveVisibility(container);
            }
        }
    }

    private static void UpdateWatchRemoveVisibility(SelectorItem container)
    {
        if (container.ContentTemplateRoot is Grid row)
        {
            foreach (Button button in row.Children.OfType<Button>())
            {
                button.Visibility = BooleanVisibility(container.IsSelected || container.Tag is true);
            }
        }
    }

    private void OnWatchOutputNoticeClosing(InfoBar sender, InfoBarClosingEventArgs args)
    {
        if (args.Reason != InfoBarCloseReason.CloseButton)
        {
            return;
        }
        try
        {
            ViewModel.DismissWatchOutputNotice();
        }
        catch (Exception exception)
        {
            args.Cancel = true;
            ViewModel.ReportError(exception);
        }
    }

    private void OnErrorClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton)
        {
            ViewModel.Error = "";
        }
    }

    private void OnFileContextRequested(UIElement sender, ContextRequestedEventArgs args) =>
        ShowItemContextMenu<Submission>(FileResults, args, "FileContextMenu");

    private void OnWatchContextRequested(UIElement sender, ContextRequestedEventArgs args) =>
        ShowItemContextMenu<WatchedFolder>(WatchFolders, args, "WatchContextMenu");

    private static void ShowItemContextMenu<T>(ListView list, ContextRequestedEventArgs args, string menuKey)
        where T : class
    {
        args.Handled = true;
        bool pointerRequest = args.TryGetPosition(list, out Windows.Foundation.Point position);
        T? item = list.SelectedItem as T;
        if (pointerRequest)
        {
            Windows.Foundation.Point hostPosition = list.TransformToVisual(null).TransformPoint(position);
            item = VisualTreeHelper.FindElementsInHostCoordinates(hostPosition, list)
                .OfType<FrameworkElement>()
                .Select(element => element.DataContext)
                .OfType<T>()
                .FirstOrDefault();
        }

        if (item is null)
        {
            return;
        }

        list.SelectedItem = item;
        MenuFlyout menu = (MenuFlyout)list.Resources[menuKey];
        if (pointerRequest)
        {
            menu.ShowAt(list, new FlyoutShowOptions { Position = position });
        }
        else
        {
            menu.ShowAt(list.ContainerFromItem(item) as FrameworkElement ?? list);
        }
    }

    private async void OnShowWatchFolderInExplorer(object sender, RoutedEventArgs args)
    {
        try
        {
            if (WatchFolders.SelectedItem is not WatchedFolder watchedFolder)
            {
                throw new InvalidOperationException(Strings.Get("SelectWatchFolder"));
            }

            StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(watchedFolder.Path);
            if (!await Windows.System.Launcher.LaunchFolderAsync(folder))
            {
                throw new InvalidOperationException(Strings.Get("WatchFolderLaunchFailed"));
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private async void OnOpenInViewer(object sender, RoutedEventArgs args)
    {
        try
        {
            if (FileResults.SelectedItem is not Submission submission)
            {
                throw new InvalidOperationException(Strings.Get("SelectFile"));
            }

            StorageFile file = await StorageFile.GetFileFromPathAsync(submission.ResultPath);
            if (!await Windows.System.Launcher.LaunchFileAsync(file))
            {
                throw new InvalidOperationException(Strings.Get("FileLaunchFailed"));
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private async void OnShowInExplorer(object sender, RoutedEventArgs args)
    {
        try
        {
            if (FileResults.SelectedItem is not Submission submission)
            {
                throw new InvalidOperationException(Strings.Get("SelectFile"));
            }

            StorageFile file = await StorageFile.GetFileFromPathAsync(submission.ResultPath);
            StorageFolder folder = await file.GetParentAsync();
            Windows.System.FolderLauncherOptions options = new();
            options.ItemsToSelect.Add(file);
            if (!await Windows.System.Launcher.LaunchFolderAsync(folder, options))
            {
                throw new InvalidOperationException(Strings.Get("FolderLaunchFailed"));
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        args.AcceptedOperation = ViewModel.IsAccepting && args.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
        args.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            if (args.DataView.Contains(StandardDataFormats.StorageItems))
            {
                IReadOnlyList<IStorageItem> items = await args.DataView.GetStorageItemsAsync();
                Submit(items.Select(item => item.Path));
            }
            else
            {
                ViewModel.Error = Strings.Get("FilesOnly");
            }
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            args.Handled = true;
            deferral.Complete();
        }
    }

    private void OnProcessPriorityChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsLoaded || updatingToggle || ProcessPriorityOptions.SelectedIndex is < 0 or > 1)
        {
            return;
        }

        ProcessPriority requested = (ProcessPriority)ProcessPriorityOptions.SelectedIndex;
        if (requested == ViewModel.SelectedPriority)
        {
            return;
        }

        try
        {
            ViewModel.SaveProcessPriority(requested);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            updatingToggle = true;
            ProcessPriorityOptions.SelectedIndex = (int)ViewModel.SelectedPriority;
            updatingToggle = false;
        }
    }

    private void OnMetadataToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle)
        {
            return;
        }

        try
        {
            ViewModel.SaveMetadataOptions(PngMetadataToggle.IsOn, JpegMetadataToggle.IsOn);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            updatingToggle = true;
            PngMetadataToggle.IsOn = ViewModel.RemovePngMetadata;
            JpegMetadataToggle.IsOn = ViewModel.RemoveJpegMetadata;
            updatingToggle = false;
        }
    }

    private async void OnAuxiliaryRemovalToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle || confirmationOpen)
        {
            return;
        }

        bool requested = AuxiliaryRemovalToggle.IsOn;
        if (requested == ViewModel.RemoveAuxiliaryImages)
        {
            return;
        }

        updatingToggle = true;
        AuxiliaryRemovalToggle.IsOn = ViewModel.RemoveAuxiliaryImages;
        updatingToggle = false;
        try
        {
            if (requested && !await ConfirmAuxiliaryRemovalAsync())
            {
                return;
            }

            ViewModel.SaveRemoveAuxiliaryImages(requested, requested);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            updatingToggle = true;
            AuxiliaryRemovalToggle.IsOn = ViewModel.RemoveAuxiliaryImages;
            updatingToggle = false;
        }
    }

    private async Task<bool> ConfirmAuxiliaryRemovalAsync()
    {
        confirmationOpen = true;
        AuxiliaryRemovalToggle.IsEnabled = false;
        SaveAsNewToggle.IsEnabled = false;
        PresetOptions.IsEnabled = false;
        try
        {
            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot,
                Title = Strings.Get("AuxiliaryConfirmTitle"),
                Content = Strings.Get("AuxiliaryConfirmMessage"),
                PrimaryButtonText = Strings.Get("AuxiliaryConfirmButton"),
                CloseButtonText = Strings.Get("CancelButton"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            AuxiliaryRemovalToggle.IsEnabled = true;
            SaveAsNewToggle.IsEnabled = true;
            PresetOptions.IsEnabled = true;
            confirmationOpen = false;
        }
    }

    private void OnAppThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsLoaded || updatingToggle || AppThemeOptions.SelectedIndex is < 0 or > 2)
        {
            return;
        }

        AppTheme requested = AppThemeOptions.SelectedIndex switch
        {
            0 => AppTheme.Light,
            1 => AppTheme.Dark,
            _ => AppTheme.System
        };
        if (requested == ViewModel.AppTheme)
        {
            return;
        }

        try
        {
            ViewModel.SaveAppTheme(requested);
            App.MainWindow.ApplyTheme(requested);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            updatingToggle = true;
            AppThemeOptions.SelectedIndex = AppThemeIndex(ViewModel.AppTheme);
            updatingToggle = false;
        }
    }

    private async void OnPresetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!IsLoaded || updatingToggle || confirmationOpen || PresetOptions.SelectedIndex is < 0 or > 2)
        {
            return;
        }

        OptimizationPreset requested = (OptimizationPreset)PresetOptions.SelectedIndex;
        if (requested == ViewModel.Preset)
        {
            return;
        }

        updatingToggle = true;
        PresetOptions.SelectedIndex = (int)ViewModel.Preset;
        updatingToggle = false;
        try
        {
            bool requiresConfirmation = ViewModel.RequiresLossyConfirmation(requested, ViewModel.SaveAsNewFile);
            if (requiresConfirmation && !await ConfirmLossyReplacementAsync())
            {
                return;
            }

            ViewModel.SavePreset(requested, requiresConfirmation);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            updatingToggle = true;
            PresetOptions.SelectedIndex = -1;
            PresetOptions.SelectedIndex = (int)ViewModel.Preset;
            updatingToggle = false;
        }
    }

    private async Task<bool> ConfirmLossyReplacementAsync()
    {
        confirmationOpen = true;
        PresetOptions.IsEnabled = false;
        SaveAsNewToggle.IsEnabled = false;
        try
        {
            ContentDialog dialog = new()
            {
                XamlRoot = XamlRoot,
                Title = Strings.Get("LossyConfirmTitle"),
                Content = Strings.Get("LossyConfirmMessage"),
                PrimaryButtonText = Strings.Get("LossyConfirmButton"),
                CloseButtonText = Strings.Get("CancelButton"),
                DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            PresetOptions.IsEnabled = true;
            SaveAsNewToggle.IsEnabled = true;
            confirmationOpen = false;
        }
    }

    private async void OnSaveAsNewToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle || confirmationOpen)
        {
            return;
        }

        bool requested = SaveAsNewToggle.IsOn;
        if (requested == ViewModel.SaveAsNewFile)
        {
            return;
        }

        try
        {
            updatingToggle = true;
            SaveAsNewToggle.IsOn = ViewModel.SaveAsNewFile;
            updatingToggle = false;
            bool requiresConfirmation = ViewModel.RequiresLossyConfirmation(ViewModel.Preset, requested);
            if (requiresConfirmation && !await ConfirmLossyReplacementAsync())
            {
                return;
            }

            ViewModel.SaveOutputOptions(requested, ViewModel.FilenameTemplate, requiresConfirmation);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
        }
        finally
        {
            updatingToggle = true;
            SaveAsNewToggle.IsOn = !ViewModel.SaveAsNewFile;
            SaveAsNewToggle.IsOn = ViewModel.SaveAsNewFile;
            updatingToggle = false;
        }
    }

    private void OnFilenameTemplateLostFocus(object sender, RoutedEventArgs args)
    {
        try
        {
            ViewModel.SaveOutputOptions(ViewModel.SaveAsNewFile, FilenameTemplateBox.Text);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            FilenameTemplateBox.Text = ViewModel.FilenameTemplate;
        }
    }

    private void OnMinimizeOnCloseToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle)
        {
            return;
        }

        try
        {
            if (MinimizeOnCloseToggle.IsOn)
            {
                App.MainWindow.EnsureMinimizeOnCloseAvailable();
            }
            ViewModel.SaveMinimizeOnClose(MinimizeOnCloseToggle.IsOn);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            updatingToggle = true;
            MinimizeOnCloseToggle.IsOn = ViewModel.MinimizeOnClose;
            updatingToggle = false;
        }
    }

    private void OnAutoRecycleToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle)
        {
            return;
        }

        try
        {
            ViewModel.SaveAutomaticallyRecycleOriginals(AutoRecycleToggle.IsOn);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            updatingToggle = true;
            AutoRecycleToggle.IsOn = ViewModel.AutomaticallyRecycleOriginals;
            updatingToggle = false;
        }
    }
}

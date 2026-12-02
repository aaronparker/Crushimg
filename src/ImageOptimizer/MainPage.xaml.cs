using ImageOptimizer.Services;
using ImageOptimizer.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Microsoft.Windows.Storage.Pickers;

namespace ImageOptimizer;

public sealed partial class MainPage : Page
{
    private bool updatingToggle;
    private bool pickerOpen;

    public MainPageViewModel ViewModel { get; }

    public MainPage(MainPageViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Navigation.SelectedItem = FilesNavigation;
    }

    public static bool HasText(string value) => !string.IsNullOrEmpty(value);
    public static Visibility EmptyVisibility(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public void Submit(IEnumerable<string> paths)
    {
        Navigation.SelectedItem = FilesNavigation;
        ViewModel.Submit(paths);
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (FilesPanel is null || SettingsPanel is null || AboutPanel is null)
        {
            return;
        }

        bool isAboutSelected = ReferenceEquals(args.SelectedItem, AboutNavigation);
        FilesPanel.Visibility = args.IsSettingsSelected || isAboutSelected ? Visibility.Collapsed : Visibility.Visible;
        SettingsPanel.Visibility = args.IsSettingsSelected ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = isAboutSelected ? Visibility.Visible : Visibility.Collapsed;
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
            foreach (string extension in new[] { ".png", ".jpg", ".jpeg", ".webp" })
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

    private void OnMetadataToggled(object sender, RoutedEventArgs args)
    {
        if (!IsLoaded || updatingToggle)
        {
            return;
        }

        try
        {
            ViewModel.SaveMetadataPolicy(MetadataToggle.IsOn);
        }
        catch (Exception exception)
        {
            ViewModel.ReportError(exception);
            updatingToggle = true;
            MetadataToggle.IsOn = ViewModel.RemoveMetadata;
            updatingToggle = false;
        }
    }
}

using System.ComponentModel;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Input;
using KanoAyuApfsMount.App.Models;
using KanoAyuApfsMount.App.ViewModels;

namespace KanoAyuApfsMount.App;

[SupportedOSPlatform("windows")]
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void BrowserListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (BrowserListView.SelectedItem is BrowserEntryItem entry)
        {
            vm.OpenBrowserItemCommand.Execute(entry);
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.Shutdown();
        }
    }
}

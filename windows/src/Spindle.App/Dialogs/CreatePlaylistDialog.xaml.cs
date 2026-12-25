using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Spindle.App.Dialogs;

public sealed partial class CreatePlaylistDialog : ContentDialog
{
    private bool _busy;

    public CreatePlaylistDialog()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NameBox.Focus(FocusState.Programmatic);
    }

    private void OnNameTextChanged(object sender, TextChangedEventArgs e)
    {
        IsPrimaryButtonEnabled = !_busy && !string.IsNullOrWhiteSpace(NameBox.Text);
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var app = AppModel.Current;
        var trimmed = (NameBox.Text ?? "").Trim();
        if (app is null || string.IsNullOrEmpty(trimmed) || _busy)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        _busy = true;
        IsPrimaryButtonEnabled = false;
        NameBox.IsEnabled = false;

        try
        {
            var id = await app.Library.CreatePlaylistAsync(trimmed, []);
            app.Selection = SidebarItem.Playlist(id);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            app.Library.Toast($"创建失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
            NameBox.IsEnabled = true;
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(NameBox.Text);
            deferral.Complete();
        }
    }
}

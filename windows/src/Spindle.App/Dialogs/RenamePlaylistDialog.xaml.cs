using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Dialogs;

public sealed partial class RenamePlaylistDialog : ContentDialog
{
    private readonly Playlist _playlist;
    private bool _busy;

    public RenamePlaylistDialog(Playlist playlist)
    {
        _playlist = playlist;
        InitializeComponent();
        NameBox.Text = playlist.Name;
        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(playlist.Name);
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NameBox.Focus(FocusState.Programmatic);
        NameBox.SelectAll();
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
            await app.Library.RenamePlaylistAsync(_playlist.Id, trimmed);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            app.Library.Toast($"重命名失败：{ex.Message}");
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

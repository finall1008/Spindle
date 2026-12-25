using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Models;

namespace Spindle.App.Dialogs;

public sealed partial class MetadataEditorDialog : ContentDialog
{
    private static readonly char[] ListSeparators = ['/', '、', ';'];

    private readonly Track _track;
    private bool _busy;

    public MetadataEditorDialog(Track track)
    {
        _track = track;
        InitializeComponent();

        TitleBox.Text = track.Name;
        ArtistsBox.Text = string.Join(" / ", track.Artists);
        AlbumBox.Text = track.Album;
        AlbumArtistBox.Text = track.AlbumArtist;
        GenresBox.Text = string.Join(" / ", track.Genres);
        YearBox.Text = track.Year?.ToString(CultureInfo.InvariantCulture) ?? "";
        TrackNoBox.Text = track.TrackNumber?.ToString(CultureInfo.InvariantCulture) ?? "";
        DiscNoBox.Text = track.DiscNumber?.ToString(CultureInfo.InvariantCulture) ?? "";

        PathText.Text = track.Path;
        ToolTipService.SetToolTip(PathText, track.Path);

        IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(track.Name);
    }

    private void OnTitleTextChanged(object sender, TextChangedEventArgs e)
    {
        IsPrimaryButtonEnabled = !_busy && !string.IsNullOrWhiteSpace(TitleBox.Text);
    }

    private static List<string> SplitList(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return [];
        return input
            .Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static int? ParseOptionalInt(string? input)
    {
        var trimmed = (input ?? "").Trim();
        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;
    }

    private void SetInputsEnabled(bool enabled)
    {
        TitleBox.IsEnabled = enabled;
        ArtistsBox.IsEnabled = enabled;
        AlbumBox.IsEnabled = enabled;
        AlbumArtistBox.IsEnabled = enabled;
        GenresBox.IsEnabled = enabled;
        YearBox.IsEnabled = enabled;
        TrackNoBox.IsEnabled = enabled;
        DiscNoBox.IsEnabled = enabled;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var app = AppModel.Current;
        var title = (TitleBox.Text ?? "").Trim();
        if (app is null || string.IsNullOrEmpty(title) || _busy)
        {
            args.Cancel = true;
            return;
        }

        var edit = new MetadataEdit(
            Title: title,
            Artists: SplitList(ArtistsBox.Text),
            Album: (AlbumBox.Text ?? "").Trim(),
            AlbumArtist: (AlbumArtistBox.Text ?? "").Trim(),
            Genres: SplitList(GenresBox.Text),
            Year: ParseOptionalInt(YearBox.Text),
            TrackNumber: ParseOptionalInt(TrackNoBox.Text),
            DiscNumber: ParseOptionalInt(DiscNoBox.Text));

        var deferral = args.GetDeferral();
        _busy = true;
        PrimaryButtonText = "保存中…";
        IsPrimaryButtonEnabled = false;
        SetInputsEnabled(false);

        try
        {
            await app.Library.EditMetadataAsync(_track.Id, edit);
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            app.Library.Toast($"保存失败：{ex.Message}");
        }
        finally
        {
            _busy = false;
            PrimaryButtonText = "保存";
            SetInputsEnabled(true);
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(TitleBox.Text);
            deferral.Complete();
        }
    }
}

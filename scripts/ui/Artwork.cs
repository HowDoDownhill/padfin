using System.Threading.Tasks;

namespace Padfin;

/// <summary>
/// Feeds the Artwork background: the backdrop of the title that is selected or open. Pictures load
/// only while that background is on screen.
/// </summary>
public static class Artwork
{
    // Moving quickly along a row passes over most cards, and their backdrops are never asked for.
    private const int SettleMilliseconds = 150;

    private static string _url;
    private static int _request;

    /// <summary>Shows the picture at a URL. Null shows the theme's own gradient.</summary>
    public static void Show(string url)
    {
        _url = url;
        Refresh();
    }

    /// <summary>Shows the latest picture again, for when the background has just been switched on.</summary>
    public static async void Refresh()
    {
        var request = ++_request;
        if (!ArtBackground.Showing) { return; }
        if (_url == null)
        {
            ArtBackground.Display(null);
            return;
        }
        await Task.Delay(SettleMilliseconds);
        if (request != _request) { return; }
        var picture = await ImageCache.I.GetPatientlyAsync(_url, () => request == _request);
        // Another title may have been selected while this one loaded.
        if (request == _request && ArtBackground.Showing) { ArtBackground.Display(picture); }
    }
}

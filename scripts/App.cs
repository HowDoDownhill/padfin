using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace Padfin;

/// <summary>
/// Root node. The screen stack, overlays, input routing, footer hints and toasts come from FishUI's
/// AppShell. This adds what is Padfin's own: its pages, saved settings, the server in the top bar,
/// and startup.
/// </summary>
public partial class App : AppShell
{
    public static new App I => (App)AppShell.I;

    private TextureRect _serverIcon;
    private Label _serverInitial;
    private Label _userName;
    private string _iconServer;

    /// <summary>The pages in the navigation sidebar, in order.</summary>
    protected override IReadOnlyList<ShellTab> Tabs { get; } = new[]
    {
        new ShellTab("home", "Home", () => new HomeScreen(), Ui.NavIcon("home")),
        new ShellTab("tv", "TV", () => new LibraryScreen("tv", "TV", "Series"), Ui.NavIcon("tv")),
        new ShellTab("movies", "Movies", () => new LibraryScreen("movies", "Movies", "Movie"), Ui.NavIcon("film")),
        new ShellTab("collections", "Collections", () => new LibraryScreen("collections", "Collections", "BoxSet"), Ui.NavIcon("collection")),
        new ShellTab("requests", "Requests", () => new RequestsScreen(), Ui.NavIcon("inbox")),
        new ShellTab("settings", "Settings", () => new SettingsScreen(), Ui.NavIcon("settings")),
    };

    /// <summary>The ring that LT with RT opens: the places people jump to most.</summary>
    protected override IReadOnlyList<(string Label, System.Action Action)> QuickActions => new (string, System.Action)[]
    {
        ("Search", () => Push(new SearchScreen())),
        ("Movies", () => SwitchTab("movies")),
        ("Home", () => SwitchTab("home")),
        ("TV", () => SwitchTab("tv")),
    };

    protected override string QuickActionsTitle => "Go to";

    protected override IReadOnlyList<MenuGroup> StartMenu => new[]
    {
        new MenuGroup("Padfin", new (string, System.Action)[]
        {
            ("Search", () => { if (Current is not SearchScreen) { Push(new SearchScreen()); } }),
            ("Settings", () => SwitchTab("settings")),
            ("Toggle Fullscreen", ToggleFullscreen),
            ("Switch User", () => { if (Current is not AccountsScreen) { ResetTo(new AccountsScreen()); } }),
            ("Sign Out", () => _ = SettingsScreen.SignOutAsync()),
            ("Exit Padfin", () => _ = QuitAsync()),
        }),
    };

    // ---- Saved settings ----

    protected override void ApplyAppearance()
    {
        var config = Config.I;
        ArtBackground.WallpaperPath = config.Wallpaper;
        Appearance.Apply(config.AppStyle, config.AppBackground, config.AppTheme);
    }

    /// <summary>Applies the style, palette and background saved in settings.</summary>
    public void ApplySavedAppearance()
    {
        ApplyAppearance();
        Artwork.Refresh();
    }

    protected override string InterfaceSize => Config.I.InterfaceSize;

    protected override bool StartFullscreen => Config.I.Fullscreen;

    protected override void OnFullscreenChanged(bool fullscreen) => Config.I.Fullscreen = fullscreen;

    // ---- Startup ----

    protected override async Task StartAsync(string[] args)
    {
        UiSounds.Enabled = Config.I.UiSounds;
        ClockFormat = Config.I.Clock;
        DeviceKeyboard.Preferred = Config.I.Keyboard == "device";
        SteamShortcuts.Configure("Padfin", "padfin");
        Jellyfin.I.SessionExpired += () => Callable.From(HandleSessionExpired).CallDeferred();

        // "-- --add-to-steam" writes the Steam shortcut and exits, for scripts and installers.
        if (SteamShortcuts.RunCommandLineAddIfRequested() || SteamShortcuts.RunCommandLineFixIfRequested())
        {
            GetTree().Quit();
            return;
        }

        // Developer aid: "-- --play <file or url>" opens the player directly.
        var play = Array.IndexOf(args, "--play");
        if (play >= 0 && play + 1 < args.Length)
        {
            ResetTo(new PlayerScreen(args[play + 1]));
            return;
        }

        // A sign-in from before accounts were saved joins the list here.
        Config.I.SaveCurrentAccount();
        var accounts = Config.I.Accounts.Count;
        if (!Config.I.HasSession || (accounts > 1 && Config.I.AskWhoAtStart))
        {
            ShowSignedOut();
            _ = StartupOffersAsync();
            return;
        }
        try
        {
            if (await Jellyfin.I.ValidateSessionAsync())
            {
                EnterHome();

                // Developer aid: "-- --tab <id>" opens that tab at startup, "-- --search" the search
                // page and "-- --start-menu" the start menu, so a page can be recorded unattended.
                var tab = Array.IndexOf(args, "--tab");
                if (tab >= 0 && tab + 1 < args.Length) { SwitchTab(args[tab + 1]); }
                if (Array.IndexOf(args, "--search") >= 0) { Push(new SearchScreen()); }
                if (Array.IndexOf(args, "--start-menu") >= 0) { OpenStartMenu(); }
                // "-- --sidebar" moves focus to the sidebar, so it is recorded at its full width.
                if (Array.IndexOf(args, "--sidebar") >= 0) { Callable.From(FocusSidebar).CallDeferred(); }

                _ = StartupOffersAsync();
            }
            else { ShowSignedOut(); }
        }
        catch (JellyfinException e)
        {
            if (Current == null) { ShowSignedOut(); }
            Toast(e.Message);
        }
    }

    /// <summary>The questions asked at startup, one at a time: an update first, then adding Padfin to Steam.</summary>
    private static async Task StartupOffersAsync()
    {
        if (Updater.I.TakeFailedUpdate()) { I.Toast("The last update could not be installed. The previous version is still in place."); }
        if (await UpdateFlow.CheckAndOfferAsync(false)) { return; }
        await SteamOffer.OfferIfUsefulAsync(Config.I.OfferSteamLaunch, () => Config.I.OfferSteamLaunch = false);
    }

    private void HandleSessionExpired()
    {
        Jellyfin.I.SignOut();
        if (Current is not ConnectScreen and not LoginScreen) { ShowSignedOut(); }
    }

    /// <summary>Opens Home for the account that just became active.</summary>
    public void EnterHome()
    {
        _ = Seerr.I.RestoreAsync();
        _ = Jellyfin.I.LoadPreferencesAsync(true);
        ResetTo(new HomeScreen());
    }

    /// <summary>With nobody signed in: the saved accounts when there are any, otherwise the server list.</summary>
    public void ShowSignedOut()
    {
        if (Config.I.Accounts.Count > 0) { ResetTo(new AccountsScreen()); }
        else { ResetTo(new ConnectScreen()); }
    }

    // ---- Navigation ----

    /// <summary>Opens the right screen for an item: a library, a details page, or the player.</summary>
    public void Open(BaseItem item, bool play = false)
    {
        if (item == null) { return; }
        if (item.IsContainer) { Push(new LibraryScreen(item)); }
        else if (play && item.IsPlayable) { Push(new PlayerScreen(item, false)); }
        else if (item.Type is "Movie" or "Series" or "Season" or "Episode" or "Video" or "MusicVideo") { Push(new DetailsScreen(item)); }
        else { Toast($"{item.Type} items are not supported yet."); }
    }

    // ---- Top bar ----

    protected override string TopBarTitle => Config.I.ServerName == "" ? "Jellyfin" : Config.I.ServerName;

    /// <summary>The top bar names the server, so it waits until one is chosen.</summary>
    protected override bool TopBarAvailable => Config.I.Server != "";

    /// <summary>The server's own icon, over a badge with its initial for servers that offer none.</summary>
    protected override void BuildTopBarStart(HBoxContainer row)
    {
        var badge = new PanelContainer { CustomMinimumSize = new Vector2(52, 52), SizeFlagsVertical = SizeFlags.ShrinkCenter };
        badge.AddThemeStyleboxOverride("panel", Ui.Box(Ui.AccentDim, 12));
        _serverInitial = Ui.Label("", 30);
        _serverInitial.HorizontalAlignment = HorizontalAlignment.Center;
        _serverInitial.VerticalAlignment = VerticalAlignment.Center;
        badge.AddChild(_serverInitial);
        _serverIcon = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        badge.AddChild(_serverIcon);
        row.AddChild(badge);
    }

    protected override void BuildTopBarEnd(HBoxContainer row)
    {
        _userName = Ui.Label("", variation: "CaptionLabel");
        row.AddChild(_userName);
    }

    protected override void OnChromeRefreshed(Screen screen)
    {
        if (!TopBarAvailable) { return; }
        _serverInitial.Text = TopBarTitle[..1].ToUpperInvariant();
        _userName.Text = Config.I.UserName;
        if (_iconServer != Config.I.Server) { _ = LoadServerIconAsync(Config.I.Server); }
    }

    private async Task LoadServerIconAsync(string server)
    {
        _iconServer = server;
        _serverIcon.Texture = null;
        var texture = await ImageCache.I.GetAsync(await Jellyfin.I.ServerIconUrlAsync());
        if (_iconServer != server) { return; }
        _serverIcon.Texture = texture;
        _serverInitial.Visible = texture == null;
    }
}

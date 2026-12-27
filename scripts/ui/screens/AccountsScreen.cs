using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace Padfin;

/// <summary>The accounts saved on this device. Choosing one signs in as that person.</summary>
public partial class AccountsScreen : Screen
{
    private VBoxContainer _list;
    private Button _add;
    private bool _busy;

    public override IEnumerable<(string, string)> Hints =>
        new[] { (Actions.Accept, "Select"), (Actions.X, "Remove"), (Actions.Start, "Exit") };

    public override bool ShowTopBar => false;

    public override void OnEnter()
    {
        var center = new CenterContainer();
        Ui.Fill(center);
        AddChild(center);

        var column = new VBoxContainer { CustomMinimumSize = new Vector2(760, 0) };
        column.AddThemeConstantOverride("separation", 10);
        center.AddChild(Ui.Panel(column, 36, 30));

        column.AddChild(Ui.Label("Padfin", 84, variation: "DisplayLabel"));
        column.AddChild(Ui.Label("Who's watching?", 30, variation: "CaptionLabel"));
        column.AddChild(Ui.Spacer(0, 16));

        _list = new VBoxContainer();
        _list.AddThemeConstantOverride("separation", 10);
        column.AddChild(_list);

        _add = Ui.Button("Add Account", AddAccount);
        _add.Alignment = HorizontalAlignment.Left;
        column.AddChild(_add);

        Fill();
    }

    private void Fill()
    {
        foreach (var child in _list.GetChildren())
        {
            _list.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var account in Config.I.Accounts)
        {
            var server = account.ServerName == "" ? account.Server : account.ServerName;
            var button = Ui.Button($"{account.UserName}    {server}", () => _ = ChooseAsync(account));
            button.Alignment = HorizontalAlignment.Left;
            button.ClipText = true;
            button.SetMeta("server", account.Server);
            button.SetMeta("user", account.UserId);
            button.SetMeta("name", account.UserName);
            _list.AddChild(button);
        }
    }

    public override void FocusDefault()
    {
        // The person who used Padfin last is first in reach.
        foreach (var child in _list.GetChildren())
        {
            if (child is Button button && button.GetMeta("server").AsString() == Config.I.Server
                && button.GetMeta("user").AsString() == Config.I.UserId)
            {
                button.GrabFocus();
                return;
            }
        }
        if (_list.GetChildCount() > 0) { ((Control)_list.GetChild(0)).GrabFocus(); }
        else { _add.GrabFocus(); }
    }

    private async Task ChooseAsync(Config.Account account)
    {
        if (_busy) { return; }
        _busy = true;
        try
        {
            Jellyfin.I.SwitchTo(account);
            if (await Jellyfin.I.ValidateSessionAsync())
            {
                App.I.EnterHome();
                return;
            }
            SignInAgain(account);
        }
        catch (JellyfinException e)
        {
            // An ended sign-in is handled by the session-expired event, which removes the account.
            if (e.Status == System.Net.HttpStatusCode.Unauthorized) { return; }
            App.I.Toast(e.Message);
        }
        finally { _busy = false; }
    }

    /// <summary>The server no longer accepts the saved sign-in, so the person signs in again.</summary>
    private static void SignInAgain(Config.Account account)
    {
        Jellyfin.I.SignOut();
        App.I.Toast($"{account.UserName} needs to sign in again.");
        App.I.ResetTo(new ConnectScreen());
    }

    private void AddAccount()
    {
        Jellyfin.I.Detach();
        App.I.ResetTo(new ConnectScreen());
    }

    private async Task RemoveFocusedAsync()
    {
        if (GetViewport().GuiGetFocusOwner() is not Button button || button.GetParent() != _list) { return; }
        var (server, user, name) = (button.GetMeta("server").AsString(), button.GetMeta("user").AsString(), button.GetMeta("name").AsString());
        var sure = await App.I.ConfirmHoldAsync($"Remove {name}?",
            "This account will need to sign in again to use Padfin on this device.", "Hold to remove");
        if (!sure || !IsInstanceValid(this)) { return; }
        if (Config.I.Server == server && Config.I.UserId == user && Config.I.HasSession) { Jellyfin.I.SignOut(); }
        else { Config.I.RemoveAccount(server, user); }
        Fill();
        FocusDefault();
    }

    public override bool OnInput(InputEvent e)
    {
        if (e.IsActionPressed(Actions.X))
        {
            _ = RemoveFocusedAsync();
            return true;
        }
        if (e.IsActionPressed(Actions.Start))
        {
            GetTree().Quit();
            return true;
        }
        return false;
    }

    public override bool OnBack() => true;
}

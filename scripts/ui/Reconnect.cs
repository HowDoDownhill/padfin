using System;
using System.Threading.Tasks;
using Godot;

namespace Padfin;

/// <summary>Loads a page again by itself after the server could not be reached.</summary>
public static class Reconnect
{
    private const int WaitMilliseconds = 8000;

    /// <summary>
    /// Runs the load again after a wait, once the page is the one on screen. The load calls this
    /// again if it fails again. A closed page is left alone.
    /// </summary>
    public static async void Later(Screen screen, Action load)
    {
        do { await Task.Delay(WaitMilliseconds); }
        while (GodotObject.IsInstanceValid(screen) && screen.IsInsideTree() && App.I.Current != screen);
        if (GodotObject.IsInstanceValid(screen) && screen.IsInsideTree()) { load(); }
    }
}

using H5.Adventure.Engine;
using H5.Scripting.Runtime;

namespace H5Reborn.Adventure;

// The developer console's adventure commands (H5_Game.exe adventure screen 0059c580 registers them; the controller
// 006089a0 is what they act on): GameConsole.Cheats.cs in H5.Scripting.
public partial class AdventureScreen
{
    ConsoleHook? _console;

    /// <summary>Registers this screen with the console (a new controller: the cheat flag starts cleared).</summary>
    void AttachConsole()
    {
        _console = new ConsoleHook(this);
        GameConsole.AdventureStarted(_console);
    }

    public override void _ExitTree()
    {
        if (_console != null && GameConsole.Adventure == _console) GameConsole.AdventureStarted(null);
        _console = null;
    }

    sealed class ConsoleHook(AdventureScreen screen) : IAdventureConsole
    {
        public H5.Adventure.Engine.Adventure Game => screen.Session.Game;
        // World vf 0x14: +0x88 a network game, +0x89 hot-seat.
        public bool Multiplayer => screen.Session.IsRemote || screen.Session.S.Networked || screen.Session.IsHotSeat;
        public int Player => screen.Session.Human.Index;
        public int SelectedHero => screen.SelectedHeroId;

        public AdvResult Apply(AdvCommand cmd)
        {
            var r = screen.Session.Apply(cmd with { Player = Player });
            screen.Hud.Refresh();
            if (cmd is EndTurnCmd && r.Ok) screen.RunComputerTurns();
            return r;
        }
    }
}

using Godot;
using H5Reborn.Adventure;
using H5Reborn.Ui;

namespace H5Reborn.Town;

/// <summary>
/// UI/MarketplaceAndMail over the adventure map (005a5d90 → 0062d770 with the visiting hero as the screen's only hero):
/// the Trading Post map object (BUILDING_TRADING_POST) — the market page with the "Trading Post" header
/// (Market/Texts/MainHeaderAdventure) and the 3-marketplace rates, and the hero's artifact page in sell mode — or a
/// Sacrificial Altar visited by a hero of the Haven, Sylvan, Academy or Fortress race (the artifact page in sacrifice
/// mode, market and mail hidden). Esc or the jog dial's Exit closes it.
/// </summary>
public sealed partial class TradingPostScreen : Control
{
    readonly MarketController _market;
    readonly MarketArtifactsPage _artifacts;

    /// <param name="tradingPost">The Trading Post, or -1 at an altar.</param>
    /// <param name="altar">The Sacrificial Altar (sacrifice mode), or -1.</param>
    public TradingPostScreen(AdventureScreen adv, int playerIndex, int tradingPost, int heroId, int altar = -1)
    {
        Name = "TradingPost";
        AnchorRight = 1;
        AnchorBottom = 1;
        MouseFilter = MouseFilterEnum.Stop;
        var ui = new UiScreen("UI/MarketplaceAndMail.(WindowScreen).xdb");
        AddChild(ui);
        var session = adv.Session;
        _market = new MarketController(this, ui, session, () => session.S.Players.First(p => p.Index == playerIndex), tradingPost,
            () => { TownUi.SetResourceBar(ui, session.S.Players.First(p => p.Index == playerIndex), session.Game); adv.Hud.Refresh(); }, Close);
        TownUi.SetResourceBar(ui, session.S.Players.First(p => p.Index == playerIndex), session.Game);
        _artifacts = new MarketArtifactsPage(this, ui, session, () => session.S.Players.First(p => p.Index == playerIndex), heroId, null, altar,
            () => { TownUi.SetResourceBar(ui, session.S.Players.First(p => p.Index == playerIndex), session.Game); adv.Hud.Refresh(); }, Close, _market.Show);
        if (altar >= 0) _market.Show(false);
        else
        {
            var mail = new MailPage(this, ui, session, () => session.S.Players.First(p => p.Index == playerIndex),
                () => { TownUi.SetResourceBar(ui, session.S.Players.First(p => p.Index == playerIndex), session.Game); adv.Hud.Refresh(); }, Close,
                () => { _market.Show(false); _artifacts.Leave(); });
            _artifacts.PageActivated += () => mail.Show(false);
        }
        _artifacts.Refresh();
        Callable.From(_artifacts.DevClicks).CallDeferred();
    }

    public override void _UnhandledInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            GetViewport().SetInputAsHandled();
            Close();
        }
    }

    void Close() => QueueFree();
}

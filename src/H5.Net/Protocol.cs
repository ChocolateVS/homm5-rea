using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace H5.Net;

// Wire protocol: each frame is a 4-byte little-endian length followed by a UTF-8
// JSON object with a "$t" discriminator. Gameplay payloads (commands, events,
// snapshots) are opaque JSON so the transport stays independent of the rules
// engine; the game session layer owns their schema.

public static class ProtocolInfo
{
    /// <summary>4: adventure views sync as hashed segments (<c>ViewSegments</c>, view format 2) instead of JSON-tree patches.
    /// 5: stacks carry an identity (<c>Stack.Id</c>), battle results are written back per stack (<c>ArmyOutcome</c>),
    /// tactics arrangements are part of hero/town state.
    /// 6: players carry the allies their shared reveals skip (<c>PlayerState.FogDeniedAllies</c>, CPlayer +0x66c).
    /// 7: towns carry when they joined their owner's town list (<c>TownState.Joined</c>, <c>AdvState.TownJoins</c>).
    /// 8: battle results name each side's destroyed war machines (<c>ArmyOutcome.LostMachines</c>, finish 004dc920).
    /// 9: heroes carry their spell book page (<c>HeroState.SpellBookmark</c> / <c>SpellBookFirst</c>, CSetHeroPageCmd).
    /// 10: the state carries the map objects' exe world ids (<c>AdvState.WorldIds</c>, docs/rules/WORLD_IDS.md).
    /// 11: battle side bonuses carry the Infernal Loom's luck share (<c>SideBonus.InfernalLoom</c>, summoned stacks' luck
    /// 00bbff00); the damage roll takes the exe's float range (<c>Rng.RangeX87</c>).
    /// 12: towns on no floor carry their entrance (<c>TownState.Entrance</c>, town vf 0xc4), where a tavern hire there is put.
    /// 13: a mine moat carries each cell's mine entry (<c>SiegeState.MineEntries</c>, 0085c7f0); every battle-RNG float draw
    /// is the exe's float range (<c>Rng.RangeX87</c>).
    /// 14: the state carries the version tracker's RNG (<c>AdvState.Tracker</c>), the set-up and object draws' stream.
    /// 15: a network adventure battle's start and resync records carry the two sides' owners (<c>owners</c>, the turn
    /// bar's icon colours).
    /// 16: an adventure battle keeps the armies' killed-creature lists (<c>BattleState.Kills</c>, army +0x44) and its
    /// result carries them (<c>ResolveBattleCmd.Kills</c>: necromancy 00af5460, Spoils of War 00af4010); the incorporeal
    /// miss follows 00af2900 (counter ±2, hero strike and Fist of Wrath included); an unguarded town gives no experience.
    /// 17: triple-duel rules — a leaving army keeps its summons on the field (capture 00863640), a returning unit's cell
    /// is drawn from the nearest ring (00b5f9f0), the armies' ATB rolls are drawn pair by pair (008560a0).
    /// 18: a battle's start draws come in the exe's creation order (<c>Battle.CtorDraws</c>: heroes and war machines, then
    /// the stacks from the last slot); instant combat fills the killed lists; Boots of Swiftness / Whispering Ring
    /// change the army's speed (004bc0b0).
    /// 19: heroes carry the script's role mode (<c>HeroState.AiRoleMode</c>, hero vf 0x2d0); the computer player's upgrade
    /// choice and regrades follow 00cdbcc0 / 00cdc8a0, and alternative upgrades regrade (004bbb10 goes by BaseCreature).
    /// 20: an adventure battle's arena is drawn from its ground type's CombatArenaTypes entry (008547a0); Fast and Furious
    /// counts inside the speed clamp (004bc0b0).
    /// 21: every CombatArenaTypes entry is an arena (the orc ground's Orkish_Medium* scenes, keyed by pak path); the arena
    /// ground and water kind are read at the battle object's tile, deep water (tile byte +0x1c, 00c0ec20) gives kind 2.
    /// 22: the event <c>team_creatures</c> (TEAM_RECEIVE_CREATURES, 00431ab0).
    /// 23: a side's auto combat is battle state (AutoCombatCmd): its war machines and towers then take the combat AI's turn
    /// (0053f400); the AI's shot records skip war machines and copies in a short combat (008d3950, think +0x1b7).
    /// 24: game data floats are read through the engine's own text conversion (0x00a487b0, every digit step chopped:
    /// "0.3" is 0.29999998, "0.75" is 0.74999994), so rules coefficients move by an ulp or two.
    /// 25: Summon Creatures opens the summon screen (event <c>summon_creatures_screen</c>) and each move is a
    /// <c>summon_creatures</c> command (CSummonCreaturesCmd 0042afb0).
    /// 26: players keep the start town the new game drew for them (<c>PlayerState.DrawnStartTown</c>, 00c9f7b0), the
    /// computer player's main town on maps without a MainTown.
    /// 27: advmap random() draws on the scripts' own generator (<c>AdvState.ScriptRandom</c>, CWorldScriptSystem +0x10,
    /// seeded with the world seed by 00992d00).
    /// 28: rules sites computed in the exe's chopped x87 steps (docs/rules/audit/x87_sweep.md): Poisoner / Sacred Hammer
    /// chances, hero strike damage, Death Wail, defend bonus, Power Bargain, Call of the Wasp, Disrupter, Knight training.
    /// 29: a generated map is played as the exe plays it, saved to RMGTemp/CurrentMap/ and loaded (objects item_N, players
    /// as saved, random towns / dwellings hashed from those names).
    /// 30: Arcane Forge artifacts carry their shell (<c>MicroArtifact.Shell</c>, exe +0x1c; the AI's forge 00bc4e80 sets it;
    /// written only when set, so older states read as 0); players carry the AI information's notice list of strong heroes
    /// that left (<c>PlayerState.AiNoticeHeroes</c>, 00c288a0; written only when non-empty).
    /// 31: Deadeye Shot's favoured doubling before Offender (00bc1c7d), Set Snares' roll (009bb340 → 00c506f0), siege side
    /// towers from fort level 1 (00855080), Ballista-only hero damage multiplier (004bc710), native terrain by the battle's
    /// ground type (00af1380; BattleState.GroundType).
    /// 32: a new game keeps the heroes' world ids (<c>AdvState.HeroWorldIds</c>, the Horn of Plenty's key, hero +8); the
    /// map's AvailableHeroes are read (shared references: the pool and the start heroes' order follow them); a reserve hero
    /// with an empty army draws the chain's generated army first (009aaed0 → 009a96d0).
    /// 33: a human side's war machine without its perk plays itself through the combat AI's think inside the battle
    /// (unit vf 0xd8 = 00a75f10, 00af2c60 → 00bbcb40), as does a human defender's siege tower; war machines may defend (no posture); the AI's "Chose defend" is a wait.
    /// 34: a computer player answers a monster's join offer as the exe does (00cdf1b0): AnswerChoiceCmd Option 2 (refuse:
    /// the monster is removed, CRefuseJoinMonsterCmd +0x34 = 1) and Option 10 + slot (join after emptying that slot).
    /// 35: siege side towers shoot only at fort level 3 (00bfe590 00bfe838; built from level 1 as before); Consume Artifact's
    /// amount and ATB (00984a00 case 0x40, 009789b0).
    /// 36: dynamic battles: the host's clock runs the combat's timed states and sends their expiry as the battle command
    /// <c>timeout</c> (<c>TimeoutCmd</c>); a duel room's combat turn speed is the setting <c>turn_speed</c>.
    /// 37: Ghost Mode as the exe: ghosts belong to players, not heroes (ghost commands and views carry <c>ghost</c> ids),
    /// touches take a mode (touch / dispel / guard) and the views carry the targets' lists and the flying signs.
    /// 38: <c>HeroRemoved</c> names the hero who beat him (<c>KillerId</c>: 004fe5b0 / 004fe770 → 004fe000 → sink vf 0xc,
    /// PLAYER_REMOVE_HERO's winner).
    /// 39: combat AI: a unit that plays itself thinks without the flee decision on a computer side too, a think without a
    /// command defends (00bbcb40), the town's buildings enter the AI value (tower shot damage [0], building health) with
    /// 00a2f180's tower branch, the retreat ratio in x87 steps.
    /// 40: town siege effects as 00c54880 / 00c54a80 / 00c55450 map them: the specialisations' attack-only and defence-only
    /// bonuses / penalties and the Elven Capital (+2 luck and morale), Blazing Anvil's hero defence and free runes
    /// (<c>SideBonus.BlazingAnvil</c>), clamped grail / Unholy Temple values; Infernal Looms in the gating portion and
    /// Avengers' Brotherhoods in the Avenger critical chance (combat hero <c>InfernalLooms</c> / <c>AvengerBrotherhoods</c>).
    /// 41: a heroless town garrison keeps its stored morale base across a tavern change until its next slot change
    /// (TownState.GarrisonAtTavernChange / TavernBeforeChange, 00cd04c0); map monsters' stacks take the race-mix base (004ef890).
    /// 42: Ghost Mode controls: the ghost view carries <c>countdownMs</c> (the 5 s end-of-turn countdown), <c>phase</c> /
    /// <c>phases</c> (0098e690) and every target's <c>enemyEnchanters</c> / <c>enemyGuards</c>; a touch / dispel / guard walks
    /// the ghost from any distance; unspent energy goes into the default skill at the handover.
    /// 43: the town's siege effects (side attack / defence / morale / luck, the Loom's luck) on the stacks made in the battle
    /// as on the deployed ones (00c565e0 → 00c561a0); the tavern's morale term kept apart (<c>SideBonus.Tavern</c>).
    /// 44: the puzzle's frozen visit count (<c>PlayerState.PuzzleVisits</c>, 00a7f880 not reached without a live Tear) and
    /// no Town Portal from a town (008652f0 case 0x33, hero vf 0x1c).
    /// 45: Consume Artifact takes the stack's whole artifact away (004bcb50): its stats, luck, morale and protection too.
    /// 46: a map objective's Award is given once on completion (00c5fc90; saved objective flag <c>AwardGiven</c>).
    /// 47: War Machine Factory charges the record's gold only (00cd3f50), a Cartographer without Cost asks 0 (004b9330),
    /// BUILDING_NAGA_TEMPLE is a creature bank (BankNagaTemple, 009cc570), the siege tower / moat factor is the chopped
    /// FDIV of 00cd21c0 with no minimum town level.
    /// 48: CastAdventureSpellCmd has no TownObject / Stacks: the legacy one-step Summon Creatures is gone (the screen only).
    /// 49: Warpath adds RPGStats PathOfWar_MovePointsBonus (00af3670; was 350), the warcry hero-level gate is the spell's
    /// RequiredHeroLevel, GiveHeroSkill gives only an open perk (hero vf 0x18c = 00b4e510), and the battle hand-off's
    /// grail terms are the hero getters' (00b4cc50 / 00b4ca10): per-race flags, not per town.
    /// 50: combat AI: the position value's measures, accumulation, bonus and health terms in x87 steps (single precision,
    /// chopped), the think's own unit without its ATB bonus term, flee rule 1 (FUN_00c97040), the gate open while a unit stands in it.
    /// 51: Ghost Mode possession rolled per activation in combat (<c>BattleState.GhostPossess</c>, <c>Unit.Possessed</c>;
    /// 008a6c40 → 008a19e0), no longer doubled base stats for the whole battle.
    /// 52: Ghost Mode battles against map monsters always carry the possess levels (empty with no possessor) and log each roll.
    /// 53: the flagged objects' nearest town by the new game's mode-7 flood (<c>AdvState.TownLinks</c>, 0041e600), read by
    /// the AI's capture bonus (00a79700); the AI search floods take the danger map (00872620) as node tuples (00c09d90); a
    /// battle's casualties keep a heroless garrison's stored morale base (004dc920).
    /// 54: Consume Artifact cuts the top creature through the take-damage routine (vf 0x1f4 = 008a6e20).
    /// 55: each player's strategic-goal heroes (<c>PlayerState.GoalHeroes</c>, 00afeb40) give a PB_HUNTER AI's battle estimate
    /// against a PB_VICTIM's listed hero state 3 (00bc3af0 → 00c214d0 / 009d1250).
    /// 56: the hot-seat Surrender (<c>SurrenderCmd</c>, 0042f460; saved <c>PlayerState.Surrendered</c>).
    /// 57: <c>summon_creatures</c> carries <c>ByAi</c> / <c>Back</c>: the computer's Summon Creatures (00869430 → 00cdf570).
    /// 58: a sailing hero leaving the map (beaten, fled, surrendered, dismissed) takes his ship off it (world vf 0xf0 = 00994040).
    /// 59: the Ghost Mode view carries the player's ghost fog layer (player +0xc8: "fogRev", "fog") and "inGhostMode".
    /// 60: a player's elimination (004fef30) lets his towns go first, sends each hero through the beaten-hero path
    /// (009968b0: his ship off the map, the owner's hero death 004fe5b0 / the flight path for the return set) and removes his caravans.
    /// 61: the combat AI's gating cells follow the think's spread strategy (+0x1bb = settings +0xa7, 00a2fd40): enemy units only.
    /// 62: a player in ghost mode is sent what stands on tiles only its ghosts saw (004fbf80); network saves keep Ghost Mode.
    /// 63: SetObjectOwner on a hero runs objective slot 2 for the new owner (00426fe0 → player vf 0xb8 → 004fea50).
    /// 64: ghosts keep a route (CSetWalkPathCmd / CMoveCmd, 006007f0) searched by the ghost flood (00ceb540, kind 3); the ghost
    /// layer is saved.
    /// 65: siege buildings are combat script units (DefenderBuildingDeath); catapult targets per 00b3b560 / 00bfc9d0.
    /// 66: the human's route searches (SetWalkPath, cursor / click, path mode 0) and the caravans' (modes 8 / 9) do not go
    /// through cells the owner has not explored (fog gate 00c08a32).
    /// 67: Chain Lightning hops by the squared cell distance (combat vf 0x118, two tie draws); Ammo Steal reaches
    /// FUN_00b3c870 ≤ 2 · speed (FUN_0097f610 case 0x144).
    /// 68: a random player slot's races leave out the BannedRaces of its random towns / HERO_CLASS_NONE heroes (00c9e9f0).
    /// 69: SetObjectRotation finds a script caravan (no "does not exist": the handler goes on).
    /// 70: Life Drain / Vampirism drain only the main target's raw blow on melee strikes; Ride-by Attack hits the main
    /// target too and rides by on every unforced move (00a673c0 / 00a66050).
    /// 71: Strike and Return walks its approach path back (fields, moat, Corrupted Soil, Ride-by) instead of teleporting (00a6594a).
    /// 72: Mark of the Damned also strikes a marked stack after its ability casts (00984a00 tail 0098862c).
    /// 73: Poisoner rolls only for stacks Plague can affect (009844e0 → 00982010); Master of Ice freezes for whole ticks (004e6600);
    /// Sorrow Strike lasts its power in turns (00a5e690); summoned Balors draw their ATB like every summon (00c56750);
    /// Death Wail hits the banshees' allies in range too (00b3d960).
    /// 74: Master of Ice freezes only on a hit of at least 1 damage (004e6600).
    /// 75: Refresh Rune (hero ability REFRESH_RUNE, 00984a00 case 0x103) restores one used rune of a stack.
    /// 76: Entangling Roots end when the treant starts a move or dies, or the rooted stack moves (00a6df20).
    /// 77: no Blood Rage points without an army hero that has HERO_SKILL_DEMONIC_RAGE (008a2c20 → 008a16b0).
    /// 78: Rain of Arrows strikes without the critical roll or strike riders (0097ec10); hero strike ATB with the Hunters set (008ce8e0); Teleport / Summon Other release Entangling Roots.
    /// 79: Armageddon victims in army order without off-field stacks; its stones by the field centre (0085e550); Empowered Armageddon without stones, fire rider or war machines (0085f330).
    /// 80: the computer's market trade builds every counted marketplace (008e6d60's direct build charges nothing).
    /// 81: a mutual destruction's winner gets no rewards and his hero flees (CCombat +0xf5, 00af6680).
    /// 82: Magic Attack victims in army order; luck rolls take Absolute Protection from the enemy hero (008a3ef0); Bond of Light skips Mass casts; hive targets by the cast test (00982010).
    /// 83: Howl takes Invisibility from the units on the wolves'-size footprint at the target's cell (00c558b0 flag 0).
    /// 84: Invisibility ends when an enemy is moved or teleported next to the stack (00a6d610 → vf 0x218 = 008a4b70).
    /// 85: the computer's town heroes meet an allied visitor too (004f50e0 has no owner test; the swap 004f58e0 refuses it); its grail value starts from an active BUILD_GRAAL objective (00bc7340).</summary>
    public const int Version = 85;
    public const int DefaultPort = 27615;
    public const int MaxFrameBytes = 8 * 1024 * 1024;
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$t")]
[JsonDerivedType(typeof(Hello), "hello")]
[JsonDerivedType(typeof(Welcome), "welcome")]
[JsonDerivedType(typeof(ErrorMsg), "error")]
[JsonDerivedType(typeof(Ping), "ping")]
[JsonDerivedType(typeof(Pong), "pong")]
[JsonDerivedType(typeof(ListRooms), "list_rooms")]
[JsonDerivedType(typeof(RoomList), "room_list")]
[JsonDerivedType(typeof(CreateRoom), "create_room")]
[JsonDerivedType(typeof(JoinRoom), "join_room")]
[JsonDerivedType(typeof(LeaveRoom), "leave_room")]
[JsonDerivedType(typeof(RoomState), "room_state")]
[JsonDerivedType(typeof(SetReady), "set_ready")]
[JsonDerivedType(typeof(SetPlayerOptions), "set_player_options")]
[JsonDerivedType(typeof(Chat), "chat")]
[JsonDerivedType(typeof(StartGame), "start_game")]
[JsonDerivedType(typeof(GameStarted), "game_started")]
[JsonDerivedType(typeof(GameCommand), "game_command")]
[JsonDerivedType(typeof(GameUpdate), "game_update")]
[JsonDerivedType(typeof(CommandRejected), "command_rejected")]
[JsonDerivedType(typeof(GameEnded), "game_ended")]
[JsonDerivedType(typeof(Resumed), "resumed")]
[JsonDerivedType(typeof(SetRoomSettings), "set_room_settings")]
[JsonDerivedType(typeof(SetupRequest), "setup_request")]
[JsonDerivedType(typeof(KickPlayer), "kick_player")]
[JsonDerivedType(typeof(ListSaves), "list_saves")]
[JsonDerivedType(typeof(SaveList), "save_list")]
[JsonDerivedType(typeof(GetSave), "get_save")]
[JsonDerivedType(typeof(SaveData), "save_data")]
[JsonDerivedType(typeof(DeleteSave), "delete_save")]
[JsonDerivedType(typeof(ListPlayers), "list_players")]
[JsonDerivedType(typeof(PlayerList), "player_list")]
public abstract record Message;

/// <summary>
/// Client → server, first frame. DataFingerprint guards against mismatched game data/mods.
/// ResumeToken (from an earlier Welcome) reattaches a dropped player to its seat in a
/// running game; LastSeq is the last GameUpdate it applied (null = replay everything).
/// </summary>
public sealed record Hello(int ProtocolVersion, string PlayerName, string DataFingerprint,
    string? ResumeToken = null, int? LastSeq = null) : Message;
/// <summary>Server → client. Keep ResumeToken to reconnect after a dropped connection. PlayerList: the server answers
/// <see cref="ListPlayers"/> (absent from older servers, which do not know the message: the client then never sends it).</summary>
public sealed record Welcome(int PlayerId, string ServerName, string? ResumeToken = null, bool PlayerList = false) : Message;
/// <summary>Sent after a reconnect replay; the client's game is current again.</summary>
public sealed record Resumed(int RoomId, int Seq) : Message;
public sealed record ErrorMsg(string Code, string Text) : Message;
public sealed record Ping(long Ticks) : Message;
public sealed record Pong(long Ticks) : Message;

public sealed record ListRooms : Message;
public sealed record RoomSummary(int RoomId, string Name, string Mode, int Players, int MaxPlayers, bool HasPassword, bool InProgress);
public sealed record RoomList(IReadOnlyList<RoomSummary> Rooms) : Message;

public sealed record CreateRoom(string Name, string Mode, int MaxPlayers, string? Password, JsonObject? Settings) : Message;
public sealed record JoinRoom(int RoomId, string? Password) : Message;
public sealed record LeaveRoom : Message;

/// <summary>Connected is false while a dropped player's seat is held for reconnection.</summary>
public sealed record RoomPlayer(int PlayerId, string Name, int Slot, bool Ready, bool IsHost, JsonObject? Options, bool Connected = true);
public sealed record RoomState(int RoomId, string Name, string Mode, int MaxPlayers, IReadOnlyList<RoomPlayer> Players, JsonObject? Settings, bool InProgress) : Message;
public sealed record SetReady(bool Ready) : Message;
/// <summary>Per-player lobby choices, e.g. {"preset": 4} in duel mode.</summary>
public sealed record SetPlayerOptions(JsonObject Options) : Message;
public sealed record Chat(int FromPlayerId, string Text) : Message;
/// <summary>Host only; the server validates everyone is ready.</summary>
public sealed record StartGame : Message;
/// <summary>Host only, before the game starts: replaces the room settings (e.g. the chosen map). Clears everyone's ready flag.</summary>
public sealed record SetRoomSettings(JsonObject Settings) : Message;

/// <summary>
/// A row arrow on the setup screen (UI/MPWait, CMPWaitChangeRequest 00711580: row, kind, direction); the room's
/// factory (<see cref="IRoomSetupHandler"/>) applies it on the host and the new state goes out as RoomState.
/// Kind: 1 state, 2 colour, 3 race, 4 hero, 5 bonus; Right = the "_right" arrow.
/// </summary>
public sealed record SetupRequest(int Row, int Kind, bool Right) : Message;
/// <summary>Host only, before the start: removes a player from the room (the kick question kick_header / kick_text).</summary>
public sealed record KickPlayer(int PlayerId) : Message;

/// <summary>Sent to each player when the session starts; Setup is mode-specific (seed, armies, side assignment).</summary>
public sealed record GameStarted(int YourSide, JsonNode Setup) : Message;
public sealed record GameCommand(int ClientSeq, JsonNode Command) : Message;
/// <summary>Authoritative result of an accepted command: events to animate plus the post-state hash for desync checks.</summary>
public sealed record GameUpdate(int Seq, int? ClientSeq, int FromSide, JsonNode Events, string StateHash) : Message;
public sealed record CommandRejected(int ClientSeq, string Reason) : Message;
public sealed record GameEnded(int? WinnerSide, string Reason) : Message;

// Saved games kept by a dedicated server (docs/MULTIPLAYER.md "Saving network games"); a server or host that keeps
// none answers with an empty list / an error. The entries and the archive format belong to the mode's session factory.
/// <summary>Client → server: the saved games of a mode (e.g. "adventure") this server keeps.</summary>
public sealed record ListSaves(string Mode) : Message;
/// <summary>Server → client: one JSON object per saved game (fields documented per mode).</summary>
public sealed record SaveList(string Mode, JsonArray Saves) : Message;
/// <summary>Client → server: the file of a saved game (to keep a copy in the player's own profile).</summary>
public sealed record GetSave(string Mode, string Id) : Message;
/// <summary>Server → client: the save file as base64 (Data), or Error when there is none.</summary>
public sealed record SaveData(string Mode, string Id, string? Data, string? Error = null) : Message;
/// <summary>Client → server: deletes a saved game (only one of its players may); answered with a fresh SaveList or an ErrorMsg("save").</summary>
public sealed record DeleteSave(string Mode, string Id) : Message;

/// <summary>
/// Client → server: the lobby's Player List (UI/Lobby Players panel, NUI::NLobbyPlayers 006fec30: the lobby members of
/// the channel). Mode = the client's channel (the room mode it lists), also kept as the player's lobby channel; null =
/// every channel (a LAN lobby). Sent only to a server whose <see cref="Welcome"/> has PlayerList set. Answered with
/// <see cref="PlayerList"/>.
/// </summary>
public sealed record ListPlayers(string? Mode) : Message;
/// <summary>One connected player: its lobby channel (null = not given) and the room it is in (null = in the lobby).</summary>
public sealed record LobbyPlayer(int PlayerId, string Name, string? Mode, int? RoomId);
/// <summary>Server → client: the connected players of the asked channel (in the lobby on that channel, or in a room of that mode).</summary>
public sealed record PlayerList(string? Mode, IReadOnlyList<LobbyPlayer> Players) : Message;

public static class MessageCodec
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static byte[] Encode(Message m)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(m, Options);
        var frame = new byte[4 + json.Length];
        BitConverter.TryWriteBytes(frame.AsSpan(0, 4), json.Length);
        json.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>The JSON body of a message, without length prefix (transports add their own framing).</summary>
    public static byte[] EncodeBody(Message m) => JsonSerializer.SerializeToUtf8Bytes(m, Options);

    public static Message Decode(ReadOnlySpan<byte> json) =>
        JsonSerializer.Deserialize<Message>(json, Options) ?? throw new JsonException("null message");
}

using H5.Core.Data;

namespace H5.Combat;

// Triple duel ("Chess 3x3": TTDuel3x3 "each player has three armies and can switch between them during combat").
// H5_Game.exe 3.1: every CCombatArmy owns a NWorld::CDuelArmyStorage (army vf 0xc4 = +0x60, ctor 00863b40 via 00863cf0
// from 004dcdb0); the duel command CDuelCombatCmd (00a77b10) pairs the two players' hero lists, and the loader 008560a0
// loads pair i into the two combat armies (00853e70) and adds each army as a NWorld::CDuelArmy to its side's storage
// (storage vf 0 = 00863c50, CDuelArmy ctor 008639b0), then sets current −1 and 0 on both storages (vf 0x10). Combat
// vf 0x64 (00af2230) = the attacker storage holds an army.

/// <summary>One of a side's three duel armies (exe NWorld::CDuelArmy, interface at +0x1c, vtable 00e4c4c8).</summary>
public sealed class DuelArmy
{
    /// <summary>The army's hero while the army is stored (exe +0x30); null while it is the current army, whose hero is
    /// <see cref="BattleState.Heroes"/>[side].</summary>
    public HeroState? Hero;
    /// <summary>The army's units while it is stored (exe +0x24 vector filled by the capture 00863640); empty while current
    /// (its units are then in <see cref="BattleState.Units"/>).</summary>
    public List<Unit> Units = new();
    /// <summary>The unit ids of the army's last capture (exe +0x24, filled by 00863640: at registration, when the army
    /// leaves the field and when its placement ends). The alive test (vf 0 = 00862ef0) reads only this list, so a stack
    /// that joined the side after the capture (a summon, a Phantom copy) does not keep the current army alive.</summary>
    public List<int> Captured = new();
    /// <summary>False while the army's records were never put on the field (exe +0x34..+0x38 non-empty: deploying it runs
    /// the side's placement, army vf 0xd4 = 004d9520).</summary>
    public bool Placed;
}

/// <summary>A side's duel armies (exe NWorld::CDuelArmyStorage, interface vtable 00e4c50c).</summary>
public sealed class DuelArmyStorage
{
    public List<DuelArmy> Armies = new();
    /// <summary>Index of the army on the field (vf 0x18 = 008630b0: the current army's index, −1 without one).</summary>
    public int Current = -1;
    /// <summary>+0x1c (vf 0x2c / 0x30): the side switched by choice (set by CSetCurDuelArmy while its army stands and no
    /// switch is pending); it blocks the next choice until the opponent also switched (CAcceptCurDuelArmy clears the
    /// opponent's flag when both are set).</summary>
    public bool Switched;
    /// <summary>+0x1d (vf 0x34 sets, 0x38 clears, 0x3c reads): a chosen army not yet accepted.</summary>
    public bool Pending;
    /// <summary>+0x1e (set by vf 0x38): the choice was accepted; the next capture of the current army (vf 0x28 = 00863980,
    /// from the army's placement 004dc0d0) gives its units a random ATB and clears it.</summary>
    public bool Accepted;
}

public sealed partial class Battle
{
    DuelArmyStorage? Triple(int side) => S.Triple is { } t && side is 0 or 1 ? t[side] : null;

    /// <summary>The battle is a triple duel (combat vf 0x64 = 00af2230 with more than one army per side).</summary>
    public bool IsTripleDuel => S.Triple != null;

    /// <summary>Number of duel armies of a side (storage vf 4).</summary>
    public int DuelArmyCount(int side) => Triple(side)?.Armies.Count ?? 0;

    /// <summary>The side's current army index (storage vf 0x18).</summary>
    public int CurrentDuelArmy(int side) => Triple(side)?.Current ?? -1;

    /// <summary>The hero of a side's army i (the field hero for the current army).</summary>
    public HeroState? DuelArmyHero(int side, int i)
    {
        var t = Triple(side);
        if (t == null || i < 0 || i >= t.Armies.Count) return null;
        return i == t.Current ? S.Heroes[side] : t.Armies[i].Hero;
    }

    /// <summary>A switch is chosen but not accepted (storage vf 0x3c).</summary>
    public bool DuelArmyPending(int side) => Triple(side)?.Pending ?? false;

    /// <summary>
    /// CDuelArmy vf 0 (00862ef0, on the interface at +0x1c: its +8 / +0xc is the object's +0x24 capture list): an army is
    /// alive while its records are not yet placed (+0x34 ≠ +0x38) or one of its captured units is a creature (vf 0 == 1)
    /// that is not dead (vf 0x5c) and whose vf 0x58 (008ae200, the constructor's copy flag +0xd8: <see cref="Unit.CopyFlag"/>) is false. For the army on the field the
    /// captured units are looked up on the field (was: every unit of the side, so a later summon kept a beaten army
    /// "alive"); a copy-flagged stack (<see cref="Unit.CopyFlag"/>: Phantom copies and the combat summons but Howl's) never
    /// keeps an army alive (was: a Phantom copy did, so the forced switch 00af23f0 re-chose such an army at every step).
    /// </summary>
    public bool DuelArmyAlive(int side, int i)
    {
        var t = Triple(side);
        if (t == null || i < 0 || i >= t.Armies.Count) return false;
        var a = t.Armies[i];
        if (!a.Placed) return true;
        var units = i == t.Current ? a.Captured.Select(id => S.Unit(id)).OfType<Unit>() : a.Units;
        return units.Any(u => u.Kind == UnitKind.Creature && u.Count > 0 && !u.Removed && !u.CopyFlag);
    }

    /// <summary>
    /// The capture 00863640's filter: war machines (unit vf 0x7c) and creatures (vf 0x6c) that are not dead (vf 0x5c) and
    /// either carry no copy flag (unit vf 0x58 = 008ae200, <see cref="Unit.CopyFlag"/>) or have ICombatCreature vf 0x70
    /// (vtable 00e4fe9c slot 28 = 008ae0a0: the byte at object +0x9c, cleared by the unit ctor 00a73e70 and set only by the
    /// effect-end handler 00a72650 when SPELL_ABILITY_GATING 0x9f ends — a gated stack that has arrived). So an army
    /// leaves with its gated stacks, while its other summons (elementals, phoenix, Phantom copies, …) stay on the field.
    /// </summary>
    internal static bool CapturableUnit(Unit u) => Capturable(u);

    static bool Capturable(Unit u) =>
        !u.IsObject && (u.IsWarMachine || u.Kind == UnitKind.Creature && u.Count > 0 && !u.Removed && (!u.CopyFlag || GateArrived(u)));

    /// <summary>Object +0x9c (see <see cref="Capturable"/>): only a gated stack carries the Gating use mark together with
    /// the copy flag (<see cref="CastGating"/>), and its 0x9f effect ends at its arrival (<see cref="GatedArrival"/>).</summary>
    static bool GateArrived(Unit u) => u.CopyFlag && u.AbilityUses.ContainsKey(Ab.Gating) && !u.HasEffect(GatedEffect);

    /// <summary>
    /// FUN_00b5f9f0 (from army vf 0xc8 = 004d9a00): the free cell for a returning unit whose own cell is taken. Rings of
    /// growing radius r = 1.. around the cell; a ring's candidates are, for k = 0..r in this order, (x − r, y − r + k),
    /// (x − r + k, y + r), (x + r, y + r − k), (x + r − k, y − r) — the whole ring for r = 1, four runs of r + 1 cells
    /// (4r + 4 of the 8r) beyond. Candidates outside the grid are dropped (00b5f850); a ring with none left ends the search
    /// without a cell. The blocked ones are dropped (00b5f7b0) and one of the rest is drawn with the battle RNG
    /// (combat vf 0xc → vf 0x10(count)).
    /// </summary>
    internal Cell? ReturnCell(Unit u, Cell at)
    {
        int s = u.Size - 1;
        var ring = new List<Cell>();
        for (int r = 1; ; r++)
        {
            ring.Clear();
            for (int k = 0; k <= r; k++)
            {
                ring.Add(new Cell(at.X - r, at.Y - r + k));
                ring.Add(new Cell(at.X - r + k, at.Y + r));
                ring.Add(new Cell(at.X + r, at.Y + r - k));
                ring.Add(new Cell(at.X + r - k, at.Y - r));
            }
            // The exe's grid is over the footprint's anchor (our cell + size − 1) and marks the anchors a large unit cannot take.
            ring.RemoveAll(p => p.X + s < 0 || p.X + s >= S.Width || p.Y + s < 0 || p.Y + s >= S.Height);
            if (ring.Count == 0) return null;
            ring.RemoveAll(p => p.X < 0 || p.Y < 0 || p.X > S.Width - u.Size || p.Y > S.Height - u.Size || !Fits(u, p));
            if (ring.Count > 0) return ring[S.Rng.Next(ring.Count)];
        }
    }

    /// <summary>The side's army is in its placement (army vf 0xbc: flag +100).</summary>
    bool InTactics(int side) => S.Phase == BattlePhase.Tactics && !S.TacticsDone[side];

    /// <summary>Army vf 0xe4 (004d99b0): not placing and no living creature (the Guardian Angel rule is the engine's).</summary>
    bool CurrentArmyDefeated(int side) => !InTactics(side) && !SideHasArmy(side);

    /// <summary>
    /// Army vf 0xe8 (004d8b00): with fewer than two duel armies the army defeat test; else the current army is defeated and
    /// no duel army is alive (storage vf 0x1c = vf 0x20 &gt; 0, the count of armies whose vf 0 holds).
    /// </summary>
    bool SideDefeated(int side)
    {
        var t = Triple(side);
        if (t == null || t.Armies.Count < 2) return CurrentArmyDefeated(side);
        return CurrentArmyDefeated(side) && !Enumerable.Range(0, t.Armies.Count).Any(i => DuelArmyAlive(side, i));
    }

    /// <summary>
    /// Storage vf 0x40 (00862de0): may the side choose an army now? Yes while a choice is pending; no once the side is
    /// defeated (army vf 0xe8); outside its own placement no while any army places (combat vf 0xb8 = 00af1b70); yes when
    /// its current army is defeated and the battle goes on (combat vf 0x98 / 0x9c); else, outside its placement, yes when
    /// the side has not switched by choice (+0x1c) and the actor whose turn it is (combat vf 0xbc(0)) belongs to it (vf 0xc).
    /// </summary>
    public bool CanSwitchDuelArmy(int side)
    {
        var t = Triple(side);
        if (t == null || S.Phase == BattlePhase.Finished) return false;
        if (t.Pending) return true;
        if (SideDefeated(side)) return false;
        bool placing = InTactics(side);
        if (!placing && S.Phase == BattlePhase.Tactics) return false;
        if (CurrentArmyDefeated(side)) return true;
        if (placing || t.Switched || S.Active is not int a) return false;
        return (Actor.IsHero(a) ? Actor.HeroSide(a) : S.Unit(a)?.Side) == side;
    }

    /// <summary>
    /// CSetCurDuelArmy (execute 00a77300): only while <see cref="CanSwitchDuelArmy"/> (storage vf 0x40). When the side's
    /// army stands (army vf 0xe4 false) and nothing is pending, the choice counts as the side's switch (vf 0x30(1)); a living
    /// current army without a pending choice leaves the field first (vf 0xc(0)); then from the given index the first living
    /// army (vf 0, forward with wrap-around; the index itself when none lives) becomes current (vf 0x10) and the choice is
    /// pending (vf 0x34).
    /// </summary>
    string? DoSetDuelArmy(SetDuelArmyCmd c)
    {
        var t = Triple(c.Side);
        if (t == null) return "not a triple duel";
        if (c.Index < 0 || c.Index >= t.Armies.Count) return "invalid army";
        if (!CanSwitchDuelArmy(c.Side)) return "cannot switch armies now";
        SetDuelArmy(c.Side, c.Index);
        ContinueAfterSwitch();
        return null;
    }

    void SetDuelArmy(int side, int index)
    {
        var t = Triple(side)!;
        if (!CurrentArmyDefeated(side) && !t.Pending) t.Switched = true;
        var withdrawn = new List<int>();
        if (t.Current >= 0 && DuelArmyAlive(side, t.Current) && !t.Pending) withdrawn.AddRange(Withdraw(side));
        int i = index;
        do
        {
            if (DuelArmyAlive(side, i)) break;
            i = (i + 1) % t.Armies.Count;
        } while (i != index);
        if (t.Current != i && t.Current >= 0) withdrawn.AddRange(Withdraw(side));
        var deployed = t.Current == i ? new List<int>() : Deploy(side, i);
        t.Pending = true;
        Emit(new DuelArmyChanged(side, t.Current, withdrawn, deployed, true));
        // GAP: the exe accepts only through a command — a player's, or with a combat turn speed the timed state's expiry
        // (00af4ad0 state 1 → CAcceptCurDuelArmy; ours TimeoutCmd, DynamicBattle.cs); how an AI side's choice takes effect
        // without one is not traced, so the engine accepts it at once.
        if (S.AiControlled[side]) AcceptDuelArmy(side);
    }

    /// <summary>
    /// CAcceptCurDuelArmy (execute 00a774d0): needs a pending choice (vf 0x3c). When both sides have switched by choice the
    /// opponent's flag is cleared (its vf 0x30(0)); the choice is accepted (vf 0x38: pending off, +0x1e on).
    /// </summary>
    string? DoAcceptDuelArmy(AcceptDuelArmyCmd c)
    {
        var t = Triple(c.Side);
        if (t == null) return "not a triple duel";
        if (!t.Pending) return "no army chosen";
        AcceptDuelArmy(c.Side);
        return null;
    }

    void AcceptDuelArmy(int side)
    {
        var t = Triple(side)!;
        if (!t.Pending) return;
        if (t.Switched && Triple(1 - side) is { Switched: true } other) other.Switched = false;
        t.Pending = false;
        t.Accepted = true;
        Emit(new DuelArmyAccepted(side));
        // 00a774d0 after storage vf 0x38: unless the army is placing (vf 0xbc), army vf 0xcc = 004da420 — every unit of
        // the army on the field (vf 0x6c; not vf 0x58) enters its cells as if from (−1, −1) (FUN_00a5a480 with
        // 00f30284 = {−1, −1, 25.0}): the area objects under it act (mines, Firewall). No ATB is written: a
        // returning army's units keep the ATB they left with.
        if (!S.MidBattleTactics)
            foreach (var u in S.Units.Where(u => u.Side == side && u.Kind == UnitKind.Creature && u.Alive && !u.Removed).ToList())
                if (u.Alive) EnterFields(u, u.Cells().ToList());
    }

    /// <summary>
    /// The capture (00863640) and removal (008637f0, storage vf 0xc on the old army): the side's war machines (vf 0x7c) and
    /// living creatures (not vf 0x5c; a vf 0x58 one only when gated in: <see cref="Capturable"/>) go with the army, its hero leaves the field (army vf 0x48(0));
    /// the dead stay as corpses. Returns the ids that left.
    /// </summary>
    List<int> Withdraw(int side)
    {
        var t = Triple(side)!;
        var army = t.Armies[t.Current];
        var captured = S.Units.Where(u => u.Side == side && Capturable(u)).ToList();
        foreach (var u in captured) S.Units.Remove(u);
        army.Units = captured;
        army.Captured = captured.Select(u => u.Id).ToList();
        army.Hero = S.Heroes[side];
        S.Heroes[side] = new HeroState { Side = side };
        if (S.Active is int a && (Actor.IsHero(a) ? Actor.HeroSide(a) == side : captured.Any(u => u.Id == a))) S.Active = null;
        t.Current = -1;
        return captured.Select(u => u.Id).ToList();
    }

    /// <summary>
    /// Deploy (008631f0): the army's hero takes the field (army vf 0x48), its units join the side (vf 0x4c). Units of an
    /// army placed before keep their cells; a creature (not dead, no copy flag vf 0x58, no effect 0x28) whose cell is taken
    /// is moved to a free cell of the nearest ring (army vf 0xc8 = 004d9a00 → <see cref="ReturnCell"/>), in unit order. An army never placed starts its placement
    /// (army vf 0xd4 = 004d9520): the deployment columns are recomputed for both sides (004d8c10), the stacks auto-placed
    /// (vf 0x44 → FUN_0085a190) and the side places them like the battle's tactics phase.
    /// </summary>
    List<int> Deploy(int side, int index)
    {
        var t = Triple(side)!;
        var army = t.Armies[index];
        t.Current = index;
        S.Heroes[side] = army.Hero ?? new HeroState { Side = side };
        army.Hero = null;
        var units = army.Units;
        army.Units = new List<Unit>();
        S.Units.AddRange(units);
        if (army.Placed)
        {
            foreach (var u in units)
            {
                if (u.IsWarMachine || u.Count <= 0 || u.Removed || u.CopyFlag || u.HasEffect("SPELL_PHANTOM")) continue;
                if (!Fits(u, u.Pos) && ReturnCell(u, u.Pos) is Cell p) u.Pos = p;
            }
            return units.Select(u => u.Id).ToList();
        }
        (S.DeployColumns0, S.DeployColumns1) = BattleSetup.TacticsColumns(S.Heroes[0], S.Heroes[1]);
        var stacks = units.Where(u => !u.IsWarMachine && !u.IsObject).ToList();
        var blocked = S.Units.Where(u => u.Alive && !stacks.Contains(u)).SelectMany(u => u.Cells());
        var cells = ExeAutoPlacement.Place(Db, S, side, stacks.Select(u => new ArmySlot(u.CreatureId, u.Count)).ToList(), blocked);
        for (int k = 0; k < stacks.Count; k++)
        {
            if (cells[k] is Cell c) { stacks[k].Pos = stacks[k].StartPos = c; stacks[k].Reserve = false; }
            else stacks[k].Reserve = true;
        }
        S.Phase = BattlePhase.Tactics;
        S.TacticsDone[side] = false;
        S.TacticsDone[1 - side] = true;
        S.MidBattleTactics = true;
        S.Active = null;
        Emit(new PhaseChanged(BattlePhase.Tactics));
        return units.Select(u => u.Id).ToList();
    }

    /// <summary>After a switch command: the turn of a withdrawn actor is gone; the battle goes on unless a side places.</summary>
    void ContinueAfterSwitch()
    {
        if (S.Phase == BattlePhase.Combat && S.Active == null) AdvanceUntilDecision();
    }

    /// <summary>
    /// The end of a placement that began mid-battle (army vf 0xd0 = 004d9400 → both armies' vf 0x128 = 004dc0d0): stacks
    /// left in the army bar sit out, the army counts as placed, and its capture with the accepted flag (storage vf 0x28 →
    /// 00863640(army, +0x1e)) sets every unit's ATB to the battle RNG's float vf 8(0, 1.0) in unit order, then clears the flag.
    /// </summary>
    void EndMidBattleTactics()
    {
        S.MidBattleTactics = false;
        S.Phase = BattlePhase.Combat;
        for (int side = 0; side < 2; side++)
        {
            if (Triple(side) is not { Current: >= 0 } t) continue;
            var army = t.Armies[t.Current];
            var mine = S.Units.Where(u => u.Side == side).ToList();
            if (!army.Placed)
            {
                army.Placed = true;
                foreach (var u in mine) { if (u.Reserve) u.Removed = true; else u.StartPos = u.Pos; }
            }
            // The placement's capture (storage vf 0x28 → 00863640) renews the army's list.
            army.Captured = mine.Where(Capturable).Select(u => u.Id).ToList();
            if (t.Accepted)
            {
                foreach (var u in mine.Where(u => u.IsWarMachine || u.Kind == UnitKind.Creature && u.Count > 0 && !u.Removed))
                    SetAtb(u.Id, S.Rng.RangeX87(0f, 1f));
                t.Accepted = false;
            }
        }
        Emit(new PhaseChanged(BattlePhase.Combat));
        AdvanceUntilDecision();
    }

    /// <summary>
    /// The combat step's switch check (00af23f0, run by the step 00af5930 after the end check 00af4f40 and before a turn
    /// is handed out): in a triple duel while no army places (combat vf 0xb8), for the attacker then the defender, a side
    /// whose current army is defeated (army vf 0xe4) and that may switch (storage vf 0x40) gets CSetCurDuelArmy(its current
    /// index), i.e. the next living army. Returns true when a switch was made.
    /// </summary>
    bool TripleForcedSwitch()
    {
        if (S.Triple == null || S.Phase != BattlePhase.Combat) return false;
        bool any = false;
        // 00af23f0 tests vf 0x84(1) (the attacker, our side 0) first, then vf 0x84(0) (the defender, side 1).
        foreach (int side in new[] { 0, 1 })
        {
            if (S.Phase != BattlePhase.Combat) break;
            var t = Triple(side)!;
            if (t.Armies.Count < 2 || !CurrentArmyDefeated(side) || !CanSwitchDuelArmy(side)) continue;
            int cur = t.Current;
            SetDuelArmy(side, cur < 0 ? 0 : cur);
            any = true;
        }
        return any;
    }
}

public static class TripleDuelSetup
{
    /// <summary>
    /// A triple duel: the battle of the first pair (army 0 of each side placed as in a duel), the other heroes' armies
    /// stored unplaced in each side's storage. UNVERIFIED: the exe loads every pair into the combat (00853e70) before the
    /// storages switch to army 0; the RNG draws of those loads are not reproduced.
    /// </summary>
    public static BattleState Create(GameDatabase db, IReadOnlyList<HeroInstance> a, IReadOnlyList<HeroInstance> b, ulong seed,
        string? arena = null)
    {
        int n = Math.Min(a.Count, b.Count);
        if (n < 1) throw new ArgumentException("no heroes");
        var s = BattleSetup.CreateDuel(db, a[0], b[0], seed, arena: arena);
        s.Triple = new[] { new DuelArmyStorage(), new DuelArmyStorage() };
        var lists = new[] { a, b };
        for (int side = 0; side < 2; side++)
        {
            var t = s.Triple[side];
            // The registration capture (008639b0 → 00863640) of the army on the field.
            t.Armies.Add(new DuelArmy { Placed = true, Captured = s.Units.Where(u => u.Side == side && Battle.CapturableUnit(u)).Select(u => u.Id).ToList() });
            t.Current = 0;
            for (int i = 1; i < n; i++)
            {
                var hero = BattleSetup.MakeHero(db, lists[side][i], side);
                var keep = s.Heroes[side];
                s.Heroes[side] = hero;
                int before = s.Units.Count;
                var hi = lists[side][i];
                foreach (var slot in hi.Army.Where(x => x.Count > 0 && db.Creatures.ContainsKey(x.Creature)).Take(7))
                {
                    var u = BattleSetup.AddCreature(db, s, side, slot.Creature, slot.Count, new Cell(-1, -1), summoned: false, micro: slot.MicroArtifact);
                    u.ArtifactEffects = slot.MicroArtifact is { Effects.Count: > 0 } m ? m.Effects.Count : slot.ArtifactEffects;
                }
                if (hi.Ballista) BattleSetup.AddWarMachine(db, s, side, "WAR_MACHINE_BALLISTA");
                if (hi.FirstAidTent) BattleSetup.AddWarMachine(db, s, side, "WAR_MACHINE_FIRST_AID_TENT");
                if (hi.AmmoCart) BattleSetup.AddWarMachine(db, s, side, "WAR_MACHINE_AMMO_CART");
                var units = s.Units.GetRange(before, s.Units.Count - before);
                s.Units.RemoveRange(before, units.Count);
                s.Heroes[side] = keep;
                t.Armies.Add(new DuelArmy { Hero = hero, Units = units, Placed = false, Captured = units.Select(u => u.Id).ToList() });
            }
        }
        return s;
    }
}

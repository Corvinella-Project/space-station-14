// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Audio.Systems;

namespace Content.Shared._Grit.Weapons;

/// <summary>
/// Corvinella - break-action guns (the Dominator): broken open and closed with an alternative verb (alt-click or the
/// context menu); while open, using the gun in hand (Z) closes it, while closed Z wields it as usual. Shells go in only
/// while it is open, it can't fire while open. Nothing is ever said to the player, there are no
/// popups here; the gun only makes a sound. Shared, so the client predicts all of it.
/// </summary>
public sealed class BreakActionSystem : EntitySystem
{
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedGunSystem _gun = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BreakActionComponent, ComponentStartup>(OnStartup);
        // An alternative verb: alt-click runs the highest priority one, and the context menu shows it too.
        SubscribeLocalEvent<BreakActionComponent, GetVerbsEvent<AlternativeVerb>>(OnGetAltVerbs);
        SubscribeLocalEvent<BreakActionComponent, GetVerbsEvent<InteractionVerb>>(OnGetVerbs);
        // Before wielding: an open gun is closed by Z and must not be wielded by the same press. A closed gun is left
        // to wielding, which takes it as usual.
        SubscribeLocalEvent<BreakActionComponent, UseInHandEvent>(OnUseInHand,
            before: new[] { typeof(SharedWieldableSystem) });
        SubscribeLocalEvent<BreakActionComponent, AttemptShootEvent>(OnAttemptShoot);
        // Before the ballistic provider, which would load the shell (or start pouring from a box) into a closed gun.
        SubscribeLocalEvent<BreakActionComponent, InteractUsingEvent>(OnInteractUsing,
            before: new[] { typeof(SharedGunSystem) });
    }

    private void OnStartup(Entity<BreakActionComponent> ent, ref ComponentStartup args)
    {
        _appearance.SetData(ent, BreakActionVisuals.Open, ent.Comp.Open);
    }

    /// <summary>
    /// Breaks the gun open or closes it. Fired casings left in the barrels are thrown out; live shells stay.
    /// The sound goes through PlayPredicted with the user: a verb runs on the client on every re-predicted tick, and
    /// PlayPredicted only plays on the first prediction (and the server leaves the user out), so it is heard once.
    /// </summary>
    public void SetOpen(Entity<BreakActionComponent> ent, bool open, EntityUid? user = null)
    {
        if (ent.Comp.Open == open)
            return;

        ent.Comp.Open = open;
        Dirty(ent);
        _appearance.SetData(ent, BreakActionVisuals.Open, open);

        _audio.PlayPredicted(open ? ent.Comp.OpenSound : ent.Comp.CloseSound, ent, user);

        // A fired casing never stays in the barrels: it goes out when the gun is opened (and when a spent one is
        // slipped in and the gun is closed on it).
        if (TryComp<BallisticAmmoProviderComponent>(ent, out var ballistic))
            _gun.BreakActionEjectSpent((ent, ballistic), user);
    }

    private void OnGetAltVerbs(Entity<BreakActionComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        var user = args.User;
        var self = ent;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(ent.Comp.Open ? "grit-break-action-verb-close" : "grit-break-action-verb-open"),
            Priority = 10,
            Act = () => SetOpen(self, !self.Comp.Open, user),
        });
    }

    private void OnGetVerbs(Entity<BreakActionComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        if (!ent.Comp.Open || !TryComp<BallisticAmmoProviderComponent>(ent, out var ballistic))
            return;

        var user = args.User;
        var self = ent;
        var hasShells = ballistic.Count > 0;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("grit-break-action-verb-unload"),
            Priority = 4,
            Disabled = !hasShells,
            Act = () => TakeOut(self, user),
        });
    }

    /// <summary>Takes every shell out of the open gun, into the user's hands where there is room and onto the floor otherwise.</summary>
    private void TakeOut(Entity<BreakActionComponent> ent, EntityUid user)
    {
        if (!ent.Comp.Open || !TryComp<BallisticAmmoProviderComponent>(ent, out var ballistic))
            return;

        var taken = _gun.BreakActionTake((ent, ballistic), false);
        if (taken.Count == 0)
            return;

        // Once per take-out, however many shells come out. PlayPredicted: the verb re-runs on re-predicted ticks.
        _audio.PlayPredicted(ent.Comp.UnloadSound, ent, user);

        foreach (var shell in taken)
        {
            _transform.SetCoordinates(shell, Transform(user).Coordinates);
            _hands.TryPickupAnyHand(user, shell);
        }
    }

    private void OnUseInHand(Entity<BreakActionComponent> ent, ref UseInHandEvent args)
    {
        // Closed: left alone, so wielding takes the use in hand as usual. Open: Z closes the barrels.
        if (args.Handled || !ent.Comp.Open)
            return;

        args.Handled = true;
        SetOpen(ent, false, args.User);
    }

    private void OnAttemptShoot(Entity<BreakActionComponent> ent, ref AttemptShootEvent args)
    {
        if (!ent.Comp.Open)
            return;

        // No message, so no popup: the gun is only silent but for the click.
        args.Cancelled = true;
        if (TryComp<GunComponent>(ent, out var gun))
            _audio.PlayPredicted(gun.SoundEmpty, ent, args.User);
    }

    private void OnInteractUsing(Entity<BreakActionComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || ent.Comp.Open)
            return;

        // Only what the gun would take as ammunition is swallowed (silently); any other item goes on to its usual interaction.
        if (!TryComp<BallisticAmmoProviderComponent>(ent, out var ballistic) ||
            !_gun.BreakActionIsAmmoFor((ent, ballistic), args.Used))
            return;

        args.Handled = true;
    }
}

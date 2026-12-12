// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// «Уворот»: a short window that negates melee hits and arms a counter. Checked before the «Блок».
/// </summary>
public sealed partial class CombatDodgeSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private CombatPopupSystem _combatPopup = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private CombatBlockSystem _block = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private Content.Shared._Grit.Exoskeleton.ExoskeletonSystem _exo = default!; // Corvinella - «шкуродёр»

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CombatDodgeComponent, CombatMeleeDefenseEvent>(OnDefense, before: [typeof(CombatBlockSystem)]);
        SubscribeAllEvent<CombatDodgeRequestEvent>(OnDodgeRequest);
        SubscribeAllEvent<CombatDodgeReleaseEvent>(OnDodgeRelease);
    }

    private void OnDodgeRelease(CombatDodgeReleaseEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is { Valid: true } uid)
            ReleaseDodge(uid);
    }

    /// <summary>The «Уворот» key went up: the hold ends.</summary>
    public void ReleaseDodge(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        if (!Resolve(uid, ref dodge, false) || !dodge.Held)
            return;

        dodge.Held = false;
        Dirty(uid, dodge);
    }

    /// <summary>A dodge was started and its key is still held (in combat mode, alive, on its feet).</summary>
    public bool IsDodgeHeld(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        return Resolve(uid, ref dodge, false)
               && dodge.Held
               && _combatMode.IsInCombatMode(uid)
               && _mobState.IsAlive(uid)
               && !_standing.IsDown(uid)
               && !HasComp<StunnedComponent>(uid);
    }

    private void OnDodgeRequest(CombatDodgeRequestEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is { Valid: true } uid && !TryDodge(uid))
            Hold(uid);
    }

    /// <summary>
    /// The key is down even though no dodge started (cooldown, stamina): the hold still counts from now on, for arts
    /// that use it («Драконий раж» blinks away from shots). Melee only ever cares about the dodge window.
    /// </summary>
    public void Hold(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        if (!Resolve(uid, ref dodge, false) || dodge.Held || !_combatMode.IsInCombatMode(uid) || !_mobState.IsAlive(uid))
            return;

        dodge.Held = true;
        Dirty(uid, dodge);
    }

    public bool IsDodging(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        return Resolve(uid, ref dodge, false) && _timing.CurTime < dodge.ActiveUntil;
    }

    /// <summary>The head icon shows while dodging and a moment after (longer after an actual dodge).</summary>
    public static bool IconVisible(CombatDodgeComponent dodge, TimeSpan now)
    {
        if (dodge.DodgeStart == TimeSpan.Zero || now < dodge.DodgeStart)
            return false;

        var until = dodge.ActiveUntil + dodge.IconLinger;
        if (dodge.LastDodged != TimeSpan.Zero && dodge.LastDodged + dodge.IconLinger > until)
            until = dodge.LastDodged + dodge.IconLinger;

        return now < until;
    }

    public bool CanDodge(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        if (!Resolve(uid, ref dodge, false))
            return false;

        if (_timing.CurTime < dodge.NextDodge)
            return false;

        // An exoskeleton frame is too heavy to dodge in. Refused silently.
        if (_exo.ForbidsDodge(uid))
            return false;

        if (!_combatMode.IsInCombatMode(uid) || !_mobState.IsAlive(uid))
            return false;

        if (_standing.IsDown(uid) || HasComp<StunnedComponent>(uid))
            return false;

        if (TryComp<StaminaComponent>(uid, out var stamina)
            && (stamina.Critical || stamina.StaminaDamage + dodge.StaminaCost >= stamina.CritThreshold))
        {
            return false;
        }

        return true;
    }

    public bool TryDodge(EntityUid uid, CombatDodgeComponent? dodge = null)
    {
        if (!Resolve(uid, ref dodge, false) || !CanDodge(uid, dodge))
            return false;

        var now = _timing.CurTime;
        dodge.DodgeStart = now;
        dodge.ActiveUntil = now + dodge.Duration;
        dodge.NextDodge = dodge.ActiveUntil + dodge.Cooldown;
        dodge.Held = true;
        Dirty(uid, dodge);

        _stamina.TakeStaminaDamage(uid, dodge.StaminaCost, visual: false, immediate: true);

        // Ducking out of the way interrupts your own swing: a feint, you may attack again right away.
        _windup.CancelWindup(uid, feint: true);
        return true;
    }

    private void OnDefense(Entity<CombatDodgeComponent> ent, ref CombatMeleeDefenseEvent args)
    {
        if (args.Parried || args.Dodged)
            return;

        var now = _timing.CurTime;
        if (now >= ent.Comp.ActiveUntil || _standing.IsDown(ent.Owner))
            return;

        args.Dodged = true;
        args.DamageMultiplier = 0f;

        ent.Comp.LastDodged = now;
        // A successful dodge resets the dodge cooldown: the next one is ready once this one ends.
        if (ent.Comp.NextDodge > ent.Comp.ActiveUntil)
            ent.Comp.NextDodge = ent.Comp.ActiveUntil;
        Dirty(ent);

        _audio.PlayPredicted(ent.Comp.DodgeSound, ent, args.User);
        _combatPopup.Popup(Loc.GetString("combat-dodge-popup"), ent, PopupType.Medium);

        var ev = new CombatDodgedEvent(ent, args.User, args.Weapon);
        RaiseLocalEvent(ent, ref ev);
        RaiseLocalEvent(args.User, ref ev);
    }
}

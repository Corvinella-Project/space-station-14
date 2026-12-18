// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Content.Shared.Alert;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Robust.Shared.Network;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// «Стойкость»: what the «Блок» spends. Scales with body mass, gets the held shield's bonus, regenerates after a pause.
/// Running out breaks the guard: a stun and the daze.
/// </summary>
public sealed partial class CombatStructureSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private CombatPopupSystem _combatPopup = default!;
    [Dependency] private CombatShieldSystem _shield = default!;
    [Dependency] private Content.Shared._Grit.Exoskeleton.ExoskeletonSystem _exo = default!; // Corvinella - «шкуродёр»
    [Dependency] private DamageableSystem _damageable = default!;

    private static readonly TimeSpan AlertPeriod = TimeSpan.FromSeconds(0.2);
    private TimeSpan _nextAlertUpdate;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CombatStructureComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<CombatStructureComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnMapInit(Entity<CombatStructureComponent> ent, ref MapInitEvent args)
    {
        UpdateAlert(ent, true);
    }

    private void OnShutdown(Entity<CombatStructureComponent> ent, ref ComponentShutdown args)
    {
        _alerts.ClearAlert(ent.Owner, ent.Comp.Alert);
    }

    /// <summary>The body's own «Стойкость» (by mass, clamped), without a shield.</summary>
    public float GetBaseMax(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return 0f;

        var relative = 0f;
        if (TryComp<PhysicsComponent>(uid, out var physics) && physics.Mass > 0f && comp.BaselineMass > 0f)
            relative = physics.Mass / comp.BaselineMass - 1f;

        return Math.Clamp(comp.BaseStructure * (1f + relative * comp.MassFactor), comp.MinStructure, comp.MaxStructure);
    }

    /// <summary>Maximum «Стойкость»: the body's own plus the held shield's and the worn exoskeleton's bonus.</summary>
    public float GetMax(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return 0f;

        return GetBaseMax(uid, comp) + _shield.GetHeldStructureBonus(uid) + _exo.GetStructureBonus(uid);
    }

    private float GetDrained(CombatStructureComponent comp, float max, TimeSpan now)
    {
        var drained = MathF.Min(comp.Drained, max);
        if (now <= comp.RegenStart)
            return drained;

        var elapsed = (float) (now - comp.RegenStart).TotalSeconds;
        var normalRate = comp.RegenRate * max;
        if (normalRate <= 0f)
            return drained;

        // After a break the doubled rate applies only until the fast-regen threshold; above it the normal rate.
        if (comp.Broken && comp.BrokenRegenMultiplier > 1f)
        {
            var fastFloorDrained = max * (1f - Math.Clamp(comp.BrokenFastRegenThreshold, 0f, 1f));
            if (drained > fastFloorDrained)
            {
                var fastRate = normalRate * comp.BrokenRegenMultiplier;
                var fastTime = (drained - fastFloorDrained) / fastRate;
                if (elapsed <= fastTime)
                    return drained - elapsed * fastRate;

                drained = fastFloorDrained;
                elapsed -= fastTime;
            }
        }

        return MathF.Max(0f, drained - elapsed * normalRate);
    }

    /// <summary>Drained amount at which a broken guard reaches <see cref="CombatStructureComponent.BrokenFastRegenThreshold"/>.</summary>
    private static float FastFloorDrained(CombatStructureComponent comp, float max)
    {
        return max * (1f - Math.Clamp(comp.BrokenFastRegenThreshold, 0f, 1f));
    }

    public float GetStructure(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return 0f;

        var max = GetMax(uid, comp);
        return max - GetDrained(comp, max, _timing.CurTime);
    }

    public float GetFraction(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return 1f;

        var max = GetMax(uid, comp);
        return max <= 0f ? 0f : Math.Clamp((max - GetDrained(comp, max, _timing.CurTime)) / max, 0f, 1f);
    }

    /// <summary>A broken guard can be raised again only from <see cref="CombatStructureComponent.RaiseThreshold"/>.</summary>
    public bool CanRaiseGuard(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return true;

        var fraction = GetFraction(uid, comp);
        if (fraction <= 0f)
            return false;

        return !comp.Broken || fraction >= comp.RaiseThreshold;
    }

    /// <summary>A beaten-up body pays more «Стойкость» per hit: +2 % per Brute point above 50.</summary>
    public float GetDrainMultiplier(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return 1f;

        var brute = 0f;
        if (TryComp<DamageableComponent>(uid, out var damageable)
            && damageable.DamagePerGroup.TryGetValue("Brute", out var group))
        {
            brute = group.Float();
        }

        return 1f + comp.DrainPerBrute * MathF.Max(0f, brute - comp.DrainBruteThreshold);
    }

    /// <summary>Spends up to <paramref name="absorb"/> «Стойкость». Returns how much was actually paid.</summary>
    public float Drain(EntityUid uid, float absorb, EntityUid? attacker, out bool broken, CombatStructureComponent? comp = null)
    {
        broken = false;
        if (!Resolve(uid, ref comp, false))
            return absorb;

        if (absorb <= 0f)
            return 0f;

        var now = _timing.CurTime;
        var max = GetMax(uid, comp);
        var drained = GetDrained(comp, max, now);

        // Recovered past the fast-regen threshold after a break: the break is over, a new drain regenerates normally.
        if (comp.Broken && drained <= FastFloorDrained(comp, max) + 0.001f)
            comp.Broken = false;

        var left = max - drained;
        var absorbed = MathF.Min(absorb, left);

        drained += absorbed;
        comp.Drained = drained;
        comp.RegenStart = now + comp.RegenDelay;

        if (left - absorbed <= 0.001f)
        {
            broken = true;
            Break(uid, comp, attacker);
        }

        Dirty(uid, comp);
        UpdateAlert((uid, comp), false);
        return absorbed;
    }

    private void Break(EntityUid uid, CombatStructureComponent comp, EntityUid? attacker)
    {
        var now = _timing.CurTime;
        comp.Drained = GetMax(uid, comp);
        comp.Broken = true;
        comp.RegenStart = now + comp.BreakStun;

        // The stun (a status effect entity) and the daze are not predicted: they arrive from the server.
        if (_net.IsClient)
            return;

        if (!_stun.TryUpdateStunDuration(uid, comp.BreakStun) || !HasComp<StunnedComponent>(uid))
            Log.Warning($"Guard break of {ToPrettyString(uid)} did not stun it");

        var dazed = EnsureComp<CombatDazedComponent>(uid);
        dazed.StartTime = now;
        dazed.EndTime = now + comp.BreakStun;
        Dirty(uid, dazed);

        _combatPopup.Popup(Loc.GetString("combat-guard-broken-popup"), uid, PopupType.MediumCaution);

        var ev = new CombatGuardBrokenEvent(uid, attacker);
        RaiseLocalEvent(uid, ref ev);
    }

    public void Restore(EntityUid uid, CombatStructureComponent? comp = null)
    {
        if (!Resolve(uid, ref comp, false))
            return;

        comp.Drained = 0f;
        comp.Broken = false;
        comp.RegenStart = _timing.CurTime;
        Dirty(uid, comp);
        UpdateAlert((uid, comp), false);
    }

    private void UpdateAlert(Entity<CombatStructureComponent> ent, bool force)
    {
        if (_net.IsClient)
            return;

        var levels = Math.Max((short) 2, ent.Comp.AlertLevels);
        var fraction = GetFraction(ent, ent.Comp);

        // Empty only at zero, full only at the maximum.
        short severity;
        if (fraction <= 0f)
            severity = 0;
        else if (fraction >= 0.999f)
            severity = (short) (levels - 1);
        else
            severity = (short) Math.Clamp(1 + (int) (fraction * (levels - 2)), 1, levels - 2);

        if (!force && severity == ent.Comp.LastSeverity)
            return;

        ent.Comp.LastSeverity = severity;
        _alerts.ShowAlert(ent.Owner, ent.Comp.Alert, severity);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var now = _timing.CurTime;

        var dazed = EntityQueryEnumerator<CombatDazedComponent>();
        while (dazed.MoveNext(out var uid, out var daze))
        {
            if (daze.EndTime <= now)
                RemCompDeferred<CombatDazedComponent>(uid);
        }

        if (now < _nextAlertUpdate)
            return;

        _nextAlertUpdate = now + AlertPeriod;

        var query = EntityQueryEnumerator<CombatStructureComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Drained > 0f && now > comp.RegenStart)
            {
                var max = GetMax(uid, comp);
                var currentDrained = GetDrained(comp, max, now);
                if (currentDrained <= 0f)
                {
                    // Fully regenerated: normalise the stored state.
                    comp.Drained = 0f;
                    comp.Broken = false;
                    Dirty(uid, comp);
                }
                else if (comp.Broken && currentDrained <= FastFloorDrained(comp, max) + 0.001f)
                {
                    // Past the fast-regen threshold: the break is over. Rebase so the normal rate continues from here.
                    comp.Drained = currentDrained;
                    comp.RegenStart = now;
                    comp.Broken = false;
                    Dirty(uid, comp);
                }
            }

            UpdateAlert((uid, comp), false);
        }
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Goobstation.Shared.Sprinting;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Body.Part;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Jittering;
using Content.Shared.Medical;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusEffect;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Grit.Pain;

/// <summary>
/// Corvinella - persistent effects of the current general pain level (states 80 / 160 / 220).
/// All rolls are made here on the server; the client only draws the networked state.
/// </summary>
public sealed class PainStatesSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly BodyPainSystem _pain = default!;
    [Dependency] private readonly PainEffectsSystem _effects = default!;
    [Dependency] private readonly SoftCritSystem _softCrit = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedWieldableSystem _wieldable = default!;
    [Dependency] private readonly SharedJitteringSystem _jitter = default!;
    [Dependency] private readonly StatusEffectsSystem _statusEffects = default!;
    [Dependency] private readonly VomitSystem _vomit = default!;
    [Dependency] private readonly SharedSprintingSystem _sprinting = default!;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(0.5);

    // Episodes (concussion + darkening, from the state 2 also disorientation), by state.
    public static readonly TimeSpan[] EpisodeInterval =
        { TimeSpan.Zero, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(20) };
    public static readonly TimeSpan EpisodeDuration = TimeSpan.FromSeconds(10);
    public static readonly float[] EpisodeStrength = { 0f, 0.7f, 0.85f, 1f };
    public static readonly float[] EpisodeDarkness = { 0f, 0.45f, 0.6f, 0.75f };
    public static readonly float[] DisorientSway = { 0f, 0f, 0.3f, 0.4f };
    // The state message of every episode is not repeated more often than this.
    public static readonly TimeSpan EpisodeMessageCooldown = TimeSpan.FromSeconds(120);

    // Sprint (state 1 only: from the state 2 sprinting is impossible).
    public const float SprintFallChance = 0.2f;

    // Hits, by state.
    public static readonly FixedPoint2 HitDamageMin = 10;
    public static readonly float[] LegHitFallChance = { 0f, 0f, 0.3f, 0.4f };
    public static readonly float[] DropChance = { 0f, 0f, 0.25f, 0.35f };
    public static readonly float[] HitFallChance = { 0f, 0f, 0.25f, 0.35f };
    public static readonly TimeSpan FallTime = TimeSpan.FromSeconds(2);

    // Constant light shaking of the states 1 and 2 (the state 3 shakes harder).
    public const float LightJitterAmplitude = 1f;
    public const float LightJitterFrequency = 2f;

    // State 3.
    public static readonly TimeSpan VomitInterval = TimeSpan.FromSeconds(60);
    public const float VomitChance = 0.5f;
    public static readonly TimeSpan JitterRefresh = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan JitterTime = TimeSpan.FromSeconds(2);
    public const float JitterAmplitude = 3f;
    public const float JitterFrequency = 3f;

    // Damage types that count as a hit.
    private static readonly string[] HitTypes = { "Blunt", "Slash", "Piercing", "Heat", "Cold", "Shock", "Caustic" };

    /// <summary>
    /// Forces every roll of this system: below the chance hits, otherwise misses (tests). Null - real random.
    /// </summary>
    public float? ForcedRoll;

    private TimeSpan _nextCheck;

    private enum PendingAction : byte
    {
        Fall,
        Drop,
        LightShock,
    }

    /// <summary>
    /// Knockdowns and drops are applied on the next tick, never from inside damage, melee or sprint handlers.
    /// </summary>
    private readonly List<(EntityUid Uid, PendingAction Action)> _pending = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainStateComponent, SprintStartEvent>(OnSprintStart);
        SubscribeLocalEvent<PainStateComponent, ComponentShutdown>(OnStateShutdown);
        SubscribeLocalEvent<PainCrawlComponent, ComponentShutdown>(OnCrawlShutdown);
        SubscribeLocalEvent<BodyPartComponent, DamageChangedEvent>(OnPartDamaged);
        SubscribeLocalEvent<MeleeHitEvent>(OnMeleeHit);
        SubscribeLocalEvent<PainComponent, PainSpikeEvent>(OnPainSpike);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_pending.Count > 0)
        {
            var pending = _pending.ToArray();
            _pending.Clear();
            foreach (var (uid, action) in pending)
            {
                if (TerminatingOrDeleted(uid))
                    continue;

                // The light shock needs no pain state: the spike itself is the cause.
                if (action == PendingAction.LightShock)
                {
                    LightShock(uid);
                    continue;
                }

                if (GetState(uid) == 0)
                    continue;

                switch (action)
                {
                    case PendingAction.Fall:
                        Fall(uid);
                        break;
                    case PendingAction.Drop:
                        DropAll(uid);
                        break;
                }
            }
        }

        var now = _timing.CurTime;

        var disoriented = EntityQueryEnumerator<PainDisorientedComponent>();
        while (disoriented.MoveNext(out var uid, out var comp))
        {
            if (now >= comp.EndTime)
                RemCompDeferred<PainDisorientedComponent>(uid);
        }

        if (now >= _nextCheck)
        {
            _nextCheck = now + CheckInterval;
            var query = EntityQueryEnumerator<PainComponent>();
            while (query.MoveNext(out var uid, out var pain))
            {
                Evaluate((uid, pain));
            }
        }

        var states = EntityQueryEnumerator<PainStateComponent>();
        while (states.MoveNext(out var uid, out var state))
        {
            if (state.State == 0)
                continue;

            if (now >= state.NextEpisode)
                StartEpisode((uid, state));

            if (now >= state.NextJitter)
            {
                state.NextJitter = now + JitterRefresh;
                var strong = state.State >= 3;
                // The value is forced: the light shaking must take over from the strong one when the state drops.
                _jitter.DoJitter(uid, JitterTime, true,
                    strong ? JitterAmplitude : LightJitterAmplitude,
                    strong ? JitterFrequency : LightJitterFrequency,
                    forceValueChange: true);
                state.OwnsJitter = true;
            }

            if (state.State < 3)
                continue;

            if (now >= state.NextVomit)
            {
                state.NextVomit = now + VomitInterval;
                if (Roll(VomitChance))
                    _vomit.Vomit(uid);
            }
        }
    }

    public byte GetState(EntityUid uid)
    {
        return CompOrNull<PainStateComponent>(uid)?.State ?? 0;
    }

    /// <summary>
    /// True when the pain of the body may have persistent effects at all.
    /// </summary>
    public bool CanHaveEffects(Entity<PainComponent> ent)
    {
        return !ent.Comp.Ignored
               && !_pain.IsPainIgnored(ent)
               && _mobState.IsAlive(ent)
               && !_softCrit.IsSoftCrit(ent);
    }

    /// <summary>
    /// Picks the state from the current general pain and applies the change (server).
    /// </summary>
    public void Evaluate(Entity<PainComponent> ent)
    {
        // The pain at its cap: a coma, once for each reaching of the cap.
        if (ent.Comp.GeneralPain < ent.Comp.GeneralPainCap)
            ent.Comp.ComaLatched = false;
        else if (!ent.Comp.ComaLatched && CanHaveEffects(ent)
                 && (_timing.CurTime < ent.Comp.ComaEnd || _effects.TryComa(ent)))
            ent.Comp.ComaLatched = true; // (a coma already running is not started again)

        var current = GetState(ent);
        var target = CanHaveEffects(ent)
            ? PainStateSystem.StateOf(current, ent.Comp.GeneralPain)
            : (byte) 0;

        if (target == current)
            return;

        SetState(ent.Owner, target);
    }

    private void SetState(EntityUid uid, byte state)
    {
        var now = _timing.CurTime;
        if (state == 0)
        {
            if (TryComp<PainStateComponent>(uid, out var old))
            {
                ClearEffects((uid, old));
                RemComp<PainStateComponent>(uid);
            }

            return;
        }

        var comp = EnsureComp<PainStateComponent>(uid);
        var previous = comp.State;
        comp.State = state;
        Dirty(uid, comp);

        // Constant shaking from the very start of the state.
        if (previous == 0)
            comp.NextJitter = now;

        // Episodes: first one a full interval after entering, never later than the new interval allows.
        if (previous == 0 || comp.NextEpisode > now + EpisodeInterval[state])
            comp.NextEpisode = now + EpisodeInterval[state];

        // Sprint.
        if (state >= 2)
        {
            if (!HasComp<SprintDisabledComponent>(uid))
            {
                AddComp<SprintDisabledComponent>(uid);
                comp.OwnsSprintDisabled = true;
            }

            if (TryComp<SprinterComponent>(uid, out var sprinter) && sprinter.IsSprinting)
                _sprinting.ToggleSprint(uid, sprinter, false);
        }
        else if (comp.OwnsSprintDisabled)
        {
            RemComp<SprintDisabledComponent>(uid);
            comp.OwnsSprintDisabled = false;
        }

        // The strength of the shaking changes with the state: refresh it at once.
        if (state != previous)
            comp.NextJitter = now;

        // Crawl.
        if (state >= 3)
        {
            comp.NextVomit = now + VomitInterval;
            if (!HasComp<PainCrawlComponent>(uid))
            {
                AddComp<PainCrawlComponent>(uid);
                if (!_stun.TryKnockdown(uid, FallTime, refresh: true, autoStand: false, drop: false, force: true))
                    _standing.Down(uid, dropHeldItems: false);
                _stun.SetAutoStand(uid, false);
            }
        }
        else
        {
            RemComp<PainCrawlComponent>(uid);
        }

        if (state > previous)
            SendStateMessage((uid, comp), $"pain-state-{state}", PainEffectsSystem.LevelMessageCooldown);
        else if (previous >= 3)
            SendStateMessage((uid, comp), "pain-state-crawl-end", PainEffectsSystem.LevelMessageCooldown);
    }

    private void ClearEffects(Entity<PainStateComponent> ent)
    {
        if (ent.Comp.OwnsSprintDisabled)
        {
            RemComp<SprintDisabledComponent>(ent);
            ent.Comp.OwnsSprintDisabled = false;
        }

        // The constant shaking ends with the state (the status effect would only fade after its last refresh).
        if (ent.Comp.OwnsJitter)
        {
            _statusEffects.TryRemoveStatusEffect(ent, "Jitter");
            ent.Comp.OwnsJitter = false;
        }

        RemComp<PainCrawlComponent>(ent);
        RemComp<PainDisorientedComponent>(ent);
    }

    private void OnStateShutdown(Entity<PainStateComponent> ent, ref ComponentShutdown args)
    {
        if (TerminatingOrDeleted(ent))
            return;

        ClearEffects(ent);
    }

    private void OnCrawlShutdown(Entity<PainCrawlComponent> ent, ref ComponentShutdown args)
    {
        // Soft crit keeps its own crawl.
        if (!TerminatingOrDeleted(ent) && _mobState.IsAlive(ent) && !_softCrit.IsSoftCrit(ent))
            _stun.SetAutoStand(ent.Owner, true);
    }

    /// <summary>
    /// Concussion with darkening for <see cref="EpisodeDuration"/>; from the state 2 also the disorientation.
    /// </summary>
    public void StartEpisode(Entity<PainStateComponent> ent)
    {
        var state = ent.Comp.State;
        if (state == 0)
            return;

        var now = _timing.CurTime;
        ent.Comp.NextEpisode = now + EpisodeInterval[state];

        var concussion = EnsureComp<PainConcussionComponent>(ent);
        var running = concussion.EndTime > now;
        concussion.StartTime = now;
        concussion.Strength = running ? Math.Max(concussion.Strength, EpisodeStrength[state]) : EpisodeStrength[state];
        concussion.Darkness = running ? Math.Max(concussion.Darkness, EpisodeDarkness[state]) : EpisodeDarkness[state];
        if (now + EpisodeDuration > concussion.EndTime)
            concussion.EndTime = now + EpisodeDuration;
        Dirty(ent, concussion);

        if (state >= 2)
        {
            var disoriented = EnsureComp<PainDisorientedComponent>(ent);
            disoriented.EndTime = now + EpisodeDuration;
            disoriented.Phase = _random.NextFloat(0f, MathF.Tau);
            disoriented.Sway = DisorientSway[state];
            Dirty(ent, disoriented);
        }

        SendStateMessage(ent, "pain-state-episode", EpisodeMessageCooldown);
    }

    #region Triggers

    private void OnSprintStart(Entity<PainStateComponent> ent, ref SprintStartEvent args)
    {
        // Rolled once per sprint start: a lucky start runs on without new rolls.
        if (ent.Comp.State != 1 || !Roll(SprintFallChance))
            return;

        _pending.Add((ent.Owner, PendingAction.Fall));
        SendStateMessage(ent, "pain-state-sprint-fall", TimeSpan.Zero);
    }

    private void OnPartDamaged(Entity<BodyPartComponent> ent, ref DamageChangedEvent args)
    {
        if (!args.DamageIncreased || args.DamageDelta == null || ent.Comp.Body is not { } body)
            return;

        var state = GetState(body);
        if (state < 2)
            return;

        var hit = FixedPoint2.Zero;
        foreach (var type in HitTypes)
        {
            if (args.DamageDelta.DamageDict.TryGetValue(type, out var value) && value > 0)
                hit += value;
        }

        if (hit < HitDamageMin)
            return;

        if (Roll(DropChance[state]))
            _pending.Add((body, PendingAction.Drop));

        var fall = Roll(HitFallChance[state]);
        if (ent.Comp.PartType is BodyPartType.Leg or BodyPartType.Foot)
            fall |= Roll(LegHitFallChance[state]);

        if (fall)
            _pending.Add((body, PendingAction.Fall));
    }

    private void OnPainSpike(Entity<PainComponent> ent, ref PainSpikeEvent args)
    {
        // The blackout bonus of a big increase (20 and more) and the light shock (50 and more) share the one event.
        _effects.OnPainSpike(ent, args.Amount);

        if (args.Amount < PainStateSystem.LightShockThreshold || !CanHaveEffects(ent))
            return;

        // Applied on the next tick: this is raised from inside the damage and pain handling.
        _pending.Add((ent.Owner, PendingAction.LightShock));
    }

    private void OnMeleeHit(MeleeHitEvent args)
    {
        var user = args.User;
        // Only a hit on someone (a mob), not on a wall or an item.
        if (!args.IsHit || !args.HitEntities.Any(e => e != user && HasComp<MobStateComponent>(e)))
            return;

        var state = GetState(user);
        if (state < 2 || !Roll(DropChance[state]))
            return;

        _pending.Add((user, PendingAction.Drop));
    }

    #endregion

    /// <summary>
    /// «Лёгкий шок»: knocks the body down and stuns it for <see cref="PainStateSystem.LightShockTime"/>.
    /// </summary>
    private void LightShock(EntityUid uid)
    {
        if (!TryComp<PainComponent>(uid, out var pain) || !CanHaveEffects((uid, pain)))
            return;

        var time = PainStateSystem.LightShockTime;
        var autoStand = !HasComp<PainCrawlComponent>(uid);
        var knocked = _stun.TryKnockdown(uid, time, refresh: true, autoStand: autoStand, drop: false);
        var stunned = _stun.TryUpdateStunDuration(uid, time);
        if (knocked || stunned)
            _pain.SendMessage(uid, Loc.GetString("pain-light-shock"));
    }

    private void Fall(EntityUid uid)
    {
        if (_standing.IsDown(uid))
            return;

        var autoStand = !HasComp<PainCrawlComponent>(uid);
        if (_stun.TryKnockdown(uid, FallTime, refresh: true, autoStand: autoStand, drop: false))
            _pain.SendMessage(uid, Loc.GetString("pain-legs-give-way"));
    }

    private void DropAll(EntityUid uid)
    {
        var dropped = false;
        foreach (var held in _hands.EnumerateHeld(uid).ToArray())
        {
            if (HasComp<VirtualItemComponent>(held))
                continue;

            if (TryComp<WieldableComponent>(held, out var wield) && wield.Wielded)
                _wieldable.TryUnwield(held, wield, uid, force: true);

            if (_hands.TryDrop(uid, held, checkActionBlocker: false))
                dropped = true;
        }

        if (dropped && TryComp<PainStateComponent>(uid, out var comp))
            SendStateMessage((uid, comp), "pain-state-drop", TimeSpan.Zero);
    }

    private void SendStateMessage(Entity<PainStateComponent> ent, string message, TimeSpan cooldown)
    {
        var now = _timing.CurTime;
        if (cooldown > TimeSpan.Zero && ent.Comp.MessageTimes.TryGetValue(message, out var last) && now < last + cooldown)
            return;

        ent.Comp.MessageTimes[message] = now;
        _pain.SendMessage(ent, Loc.GetString(message));
    }

    private bool Roll(float chance)
    {
        if (chance <= 0)
            return false;

        return ForcedRoll is { } roll ? roll < chance : _random.Prob(chance);
    }
}

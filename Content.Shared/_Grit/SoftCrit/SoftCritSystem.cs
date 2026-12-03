// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Buckle.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Doors.Components;
using Content.Shared.Emoting;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Content.Shared.Interaction.Events;
using Content.Shared.Medical.Healing;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Pulling.Events;
using Content.Shared.Rejuvenate;
using Content.Shared.Pointing;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._Grit.SoftCrit;

/// <summary>
/// Corvinella - soft crit. The mob stays <see cref="MobState.Alive"/> (no new mob state, so every crit check in the
/// game keeps working) and gets <see cref="SoftCritStateComponent"/> while its damage is between the soft
/// crit and the (raised) crit threshold. In soft crit it lies down and can only crawl, cannot fight, throw, point or
/// emote, only touches doors, its own body and its inventory, and cannot treat itself except with injectors.
/// </summary>
public sealed class SoftCritSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly MobThresholdSystem _thresholds = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly SharedCombatModeSystem _combatMode = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedMindSystem _mind = default!;

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(0.5);
    private TimeSpan _nextCheck;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SoftCritComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<SoftCritComponent, DamageChangedEvent>(OnDamageChanged, after: [typeof(MobThresholdSystem)]);
        SubscribeLocalEvent<SoftCritComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<SoftCritComponent, RejuvenateEvent>(OnRejuvenate);
        SubscribeLocalEvent<SoftCritComponent, UpdateMobStateEvent>(OnUpdateMobState, after: [typeof(MobThresholdSystem)]);
        SubscribeLocalEvent<SoftCritComponent, MindAddedMessage>(OnMindAdded);
        SubscribeLocalEvent<SoftCritComponent, MindRemovedMessage>(OnMindRemoved);

        SubscribeLocalEvent<SoftCritStateComponent, ComponentStartup>(OnStateStartup);
        SubscribeLocalEvent<SoftCritStateComponent, ComponentShutdown>(OnStateShutdown);
        SubscribeLocalEvent<SoftCritStateComponent, AfterAutoHandleStateEvent>(OnStateHandled);

        SubscribeLocalEvent<SoftCritStateComponent, StandUpAttemptEvent>(OnStandUpAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, StandAttemptEvent>(OnStandAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, ThrowAttemptEvent>(OnCancellable);
        SubscribeLocalEvent<SoftCritStateComponent, AttackAttemptEvent>(OnCancellable);
        SubscribeLocalEvent<SoftCritStateComponent, EmoteAttemptEvent>(OnCancellable);
        SubscribeLocalEvent<SoftCritStateComponent, PointAttemptEvent>(OnCancellable);
        SubscribeLocalEvent<SoftCritStateComponent, StartPullAttemptEvent>(OnPullAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, UseAttemptEvent>(OnUseAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, InteractionAttemptEvent>(OnInteractionAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, UnbuckleAttemptEvent>(OnUnbuckleAttempt);
        SubscribeLocalEvent<SoftCritStateComponent, ToggleCombatActionEvent>(OnToggleCombat, before: [typeof(SharedCombatModeSystem)]);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient || _timing.CurTime < _nextCheck)
            return;

        _nextCheck = _timing.CurTime + CheckInterval;
        var query = EntityQueryEnumerator<SoftCritComponent, MobStateComponent>();
        while (query.MoveNext(out var uid, out var soft, out var state))
        {
            Evaluate((uid, soft), state);
            if (HasComp<SoftCritStateComponent>(uid) && _combatMode.IsInCombatMode(uid))
                _combatMode.SetInCombatMode(uid, false);
        }
    }

    #region Thresholds

    private void OnMapInit(Entity<SoftCritComponent> ent, ref MapInitEvent args)
    {
        ApplyThresholds(ent);
    }

    /// <summary>
    /// Moves the crit threshold up: the old crit threshold becomes the start of the soft crit.
    /// </summary>
    public void ApplyThresholds(Entity<SoftCritComponent> ent)
    {
        if (ent.Comp.Applied || !TryComp<MobThresholdsComponent>(ent, out var thresholds) ||
            !_thresholds.TryGetThresholdForState(ent, MobState.Critical, out var crit, thresholds))
            return;

        var newCrit = crit.Value * ent.Comp.CritMultiplier;
        if (_thresholds.TryGetThresholdForState(ent, MobState.Dead, out var dead, thresholds))
            newCrit = FixedPoint2.Min(newCrit, dead.Value - 1);

        ent.Comp.Applied = true;
        Dirty(ent);
        if (newCrit <= crit.Value)
            return;

        _thresholds.SetMobStateThreshold(ent, newCrit, MobState.Critical, thresholds);
    }

    /// <summary>
    /// Damage at which the soft crit starts, or null.
    /// </summary>
    public FixedPoint2? GetSoftCritThreshold(Entity<SoftCritComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !ent.Comp.Applied ||
            !_thresholds.TryGetThresholdForState(ent, MobState.Critical, out var crit))
            return null;

        return crit.Value / ent.Comp.CritMultiplier;
    }

    #endregion

    #region State

    private void OnDamageChanged(EntityUid uid, SoftCritComponent comp, DamageChangedEvent args)
    {
        var ent = new Entity<SoftCritComponent>(uid, comp);
        if (_net.IsClient)
            return;

        Evaluate(ent);
    }

    private void OnMobStateChanged(Entity<SoftCritComponent> ent, ref MobStateChangedEvent args)
    {
        if (_net.IsClient)
            return;

        Evaluate(ent, args.Component);
    }


    /// <summary>
    /// After a full crit, keep the mob in Critical while its damage is still at or above the soft crit threshold.
    /// Otherwise MobThresholds would flip it to Alive as soon as the damage is below the raised crit (e.g. 150),
    /// and the mob would stand up in the 100–150 band.
    /// </summary>
    private void OnUpdateMobState(Entity<SoftCritComponent> ent, ref UpdateMobStateEvent args)
    {
        // Corvinella - the mob state of a soft crit mob is the server's: the client's thresholds, damage and body parts
        // arrive piecemeal (a mob coming into view reads as undamaged for a moment), and a client-side recompute would
        // put an NPC in the full crit back to alive. The state itself comes over the network.
        if (_net.IsClient)
        {
            args.State = args.Component.CurrentState;
            return;
        }

        // Corvinella - do not pull a dead mob back; AllowRevives / defib handle that themselves.
        if (args.State == MobState.Dead)
        {
            if (!ent.Comp.WentCrit)
            {
                ent.Comp.WentCrit = true;
                Dirty(ent);
            }
            return;
        }

        if (!ent.Comp.Applied || HasComp<GodmodeComponent>(ent) ||
            GetSoftCritThreshold((ent, ent.Comp)) is not { } soft ||
            !TryComp<DamageableComponent>(ent, out var damageable))
            return;

        var damage = _thresholds.CheckVitalDamage(ent, damageable);

        // Corvinella - no soft crit without a player: an NPC goes into the full crit where the soft crit would start.
        // The client uses the networked HasPlayer flag, so it computes the same state as the server.
        // (args.State can still be Invalid here: MobThresholds leaves it alone when it has no threshold state.)
        if (args.State is MobState.Alive or MobState.Invalid && damage >= soft && !HasPlayer(ent))
            args.State = MobState.Critical;
        if (ent.Comp.WentCrit)
        {
            if (damage >= soft)
                args.State = MobState.Critical;
            else if (_net.IsServer) // Corvinella - the latch is the server's; the client only follows it.
            {
                ent.Comp.WentCrit = false;
                Dirty(ent);
            }
            return;
        }

        if (args.State == MobState.Critical && _net.IsServer)
        {
            ent.Comp.WentCrit = true;
            Dirty(ent);
        }
    }

    private void OnMindAdded(Entity<SoftCritComponent> ent, ref MindAddedMessage args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, args.Mind.Comp.UserId != null);
    }

    private void OnMindRemoved(Entity<SoftCritComponent> ent, ref MindRemovedMessage args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, false);
    }

    private void SetHasPlayer(Entity<SoftCritComponent> ent, bool value)
    {
        if (ent.Comp.HasPlayer == value)
            return;

        ent.Comp.HasPlayer = value;
        Dirty(ent);
    }

    private void OnRejuvenate(Entity<SoftCritComponent> ent, ref RejuvenateEvent args)
    {
        // Corvinella - a full heal (admin heal, cryo, ...) is the way back: the next soft crit is a fresh one.
        if (ent.Comp.WentCrit)
        {
            ent.Comp.WentCrit = false;
            Dirty(ent);
        }
    }

    /// <summary>
    /// Corvinella - a player is in this body: its mind belongs to someone (disconnected counts, a ghosted-out or
    /// never-played body doesn't). Only such bodies get the soft crit.
    /// </summary>
    public bool HasPlayer(EntityUid uid)
    {
        // Corvinella - the client doesn't know other bodies' minds: it reads the flag the server keeps in sync.
        if (_net.IsClient)
            return TryComp<SoftCritComponent>(uid, out var comp) && comp.HasPlayer;

        var hasPlayer = _mind.TryGetMind(uid, out _, out var mind) && mind.UserId != null;
        if (TryComp<SoftCritComponent>(uid, out var soft))
            SetHasPlayer((uid, soft), hasPlayer);
        return hasPlayer;
    }

    public bool IsSoftCrit(EntityUid uid)
    {
        return HasComp<SoftCritStateComponent>(uid);
    }

    /// <summary>
    /// Adds or removes the soft crit state from the current damage (server).
    /// </summary>
    public void Evaluate(Entity<SoftCritComponent> ent, MobStateComponent? mobState = null)
    {
        if (!Resolve(ent, ref mobState, false) || TerminatingOrDeleted(ent))
            return;

        var inSoftCrit = false;
        var progress = 0f;

        // Corvinella - once in the full crit (or dead) the mob stays in Critical until it is healed below the
        // soft crit threshold (OnUpdateMobState). This flag just keeps Evaluate from putting it in the soft crit.
        if (mobState.CurrentState is MobState.Critical or MobState.Dead && !ent.Comp.WentCrit)
        {
            ent.Comp.WentCrit = true;
            Dirty(ent);
        }

        if (mobState.CurrentState == MobState.Alive &&
            !HasComp<GodmodeComponent>(ent) &&
            GetSoftCritThreshold((ent, ent.Comp)) is { } soft &&
            TryComp<DamageableComponent>(ent, out var damageable))
        {
            var damage = _thresholds.CheckVitalDamage(ent, damageable);
            if (damage < soft && ent.Comp.WentCrit)
            {
                ent.Comp.WentCrit = false;
                Dirty(ent);
            }

            // Corvinella - an NPC skips the soft crit: straight to the full crit (OnUpdateMobState).
            if (damage >= soft && !ent.Comp.WentCrit && !HasPlayer(ent))
            {
                if (HasComp<SoftCritStateComponent>(ent))
                    RemComp<SoftCritStateComponent>(ent);
                _mobState.UpdateMobState(ent, mobState);
                return;
            }

            if (damage >= soft && !ent.Comp.WentCrit)
            {
                inSoftCrit = true;
                if (_thresholds.TryGetThresholdForState(ent, MobState.Critical, out var crit) && crit.Value > soft)
                    progress = Math.Clamp(((damage - soft) / (crit.Value - soft)).Float(), 0f, 1f);
            }
        }

        if (!inSoftCrit)
        {
            if (HasComp<SoftCritStateComponent>(ent))
                RemComp<SoftCritStateComponent>(ent);
            return;
        }

        var state = EnsureComp<SoftCritStateComponent>(ent);
        if (Math.Abs(state.Progress - progress) > 0.01f)
        {
            state.Progress = progress;
            Dirty(ent, state);
        }
    }

    private void OnStateStartup(Entity<SoftCritStateComponent> ent, ref ComponentStartup args)
    {
        if (_net.IsServer)
        {
            if (_combatMode.IsInCombatMode(ent))
                _combatMode.SetInCombatMode(ent, false);
            if (!_stun.TryKnockdown(ent.Owner, TimeSpan.FromSeconds(2), refresh: true, autoStand: false, drop: false, force: true))
                _standing.Down(ent, dropHeldItems: false);
            _stun.SetAutoStand(ent.Owner, false);
            _popup.PopupEntity(Loc.GetString("softcrit-enter"), ent, ent, PopupType.MediumCaution);
        }

        RaiseLocalEvent(new LocalSoftCritChangedEvent());
    }

    private void OnStateShutdown(Entity<SoftCritStateComponent> ent, ref ComponentShutdown args)
    {
        if (_net.IsServer && !TerminatingOrDeleted(ent) && _mobState.IsAlive(ent))
            _stun.SetAutoStand(ent.Owner, true);

        RaiseLocalEvent(new LocalSoftCritChangedEvent());
    }

    private void OnStateHandled(Entity<SoftCritStateComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        RaiseLocalEvent(new LocalSoftCritChangedEvent());
    }

    #endregion

    #region Blockers

    private void OnStandUpAttempt(Entity<SoftCritStateComponent> ent, ref StandUpAttemptEvent args)
    {
        args.Cancelled = true;
        args.Autostand = false;
        args.Message = (Loc.GetString("softcrit-cant-stand"), PopupType.SmallCaution);
    }

    private void OnStandAttempt(EntityUid uid, SoftCritStateComponent comp, StandAttemptEvent args)
    {
        var ent = new Entity<SoftCritStateComponent>(uid, comp);
        args.Cancel();
    }

    private void OnCancellable(EntityUid uid, SoftCritStateComponent comp, CancellableEntityEventArgs args)
    {
        args.Cancel();
    }

    private void OnPullAttempt(EntityUid uid, SoftCritStateComponent comp, StartPullAttemptEvent args)
    {
        var ent = new Entity<SoftCritStateComponent>(uid, comp);
        // Too weak to drag anyone; being dragged is fine.
        if (args.Puller == ent.Owner)
            args.Cancel();
    }

    private void OnUnbuckleAttempt(Entity<SoftCritStateComponent> ent, ref UnbuckleAttemptEvent args)
    {
        if (args.User == ent.Owner)
            args.Cancelled = true;
    }

    private void OnUseAttempt(EntityUid uid, SoftCritStateComponent comp, UseAttemptEvent args)
    {
        var ent = new Entity<SoftCritStateComponent>(uid, comp);
        // Using something in hand: only injectors (medipens, autoinjectors, syringes).
        if (!HasComp<InjectorComponent>(args.Used))
            args.Cancel();
    }

    private void OnInteractionAttempt(Entity<SoftCritStateComponent> ent, ref InteractionAttemptEvent args)
    {
        if (args.Target is not { } target)
            return;

        if (target == ent.Owner)
        {
            // No bandages, ointments and other self treatment; injecting yourself is fine.
            if (_hands.GetActiveItem(ent.Owner) is { } held && HasComp<HealingComponent>(held))
                args.Cancelled = true;
            return;
        }

        // Doors can be opened while crawling.
        if (HasComp<DoorComponent>(target))
            return;

        // Own inventory: hands, worn items and everything inside them.
        if (IsInInventory(ent.Owner, target))
            return;

        args.Cancelled = true;
    }

    private bool IsInInventory(EntityUid user, EntityUid target)
    {
        var xform = Transform(target);
        for (var i = 0; i < 8 && xform.ParentUid.IsValid(); i++)
        {
            if (xform.ParentUid == user)
                return true;

            if (xform.GridUid == xform.ParentUid || xform.MapUid == xform.ParentUid)
                return false;

            xform = Transform(xform.ParentUid);
        }

        return false;
    }

    private void OnToggleCombat(EntityUid uid, SoftCritStateComponent comp, ToggleCombatActionEvent args)
    {
        var ent = new Entity<SoftCritStateComponent>(uid, comp);
        if (args.Handled)
            return;

        args.Handled = true;
        if (_combatMode.IsInCombatMode(ent))
            _combatMode.SetInCombatMode(ent, false);
        _popup.PopupClient(Loc.GetString("softcrit-cant-fight"), ent, ent);
    }

    #endregion
}

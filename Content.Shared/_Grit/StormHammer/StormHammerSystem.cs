// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Shitmed.Damage;
using Content.Shared.Electrocution;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory;
using Content.Shared.Damage.Systems;
using Content.Shared.Examine;
using Content.Shared.GameTicking; // Corvinella
using Content.Shared.Humanoid;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Content.Shared.Sound;
using Content.Shared.Sound.Components;
using Content.Shared.Mobs.Components;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Shared._Grit.StormHammer;

/// <summary>
/// Corvinella - charge, active mode and the charged hit of the <see cref="StormHammerComponent"/>.
/// </summary>
public sealed class StormHammerSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly DamageableSystem _damageable = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly ThrowingSystem _throwing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly SharedEmitSoundSystem _emitSound = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly InventorySystem _inventory = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly IRobustRandom _random = default!;

    /// <summary>Hammers grabbed in active mode with bare (not insulated) hands, shocked next tick (server).</summary>
    private readonly List<(EntityUid Hammer, EntityUid User, TargetBodyPart Part)> _pendingShocks = new();

    private static readonly TimeSpan VisualsPeriod = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The defense of every target of the melee hit being resolved now: <c>MeleeHitEvent</c> comes after the defense
    /// checks and before the damage, and doesn't say which targets were blocked.
    /// </summary>
    private readonly Dictionary<EntityUid, (bool Blocked, float Multiplier, GameTick Tick)> _hitDefense = new();
    private TimeSpan _nextVisuals;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<StormHammerComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<StormHammerComponent, MeleeHitEvent>(OnMeleeHit);
        SubscribeLocalEvent<StormHammerComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<StormHammerComponent, GetVerbsEvent<AlternativeVerb>>(OnGetVerbs);
        SubscribeLocalEvent<StormHammerComponent, GotEquippedHandEvent>(OnEquippedHand);
        SubscribeLocalEvent<CombatMeleeDefenseCheckEvent>(OnDefenseCheck);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup); // Corvinella
    }

    /// <summary>
    /// Grabbing the hammer in active mode without insulated gloves shocks the grabbing hand and the hammer jumps out.
    /// Server only and deferred to the next tick: the hand must not be emptied while it is still being filled.
    /// </summary>
    private void OnEquippedHand(Entity<StormHammerComponent> ent, ref GotEquippedHandEvent args)
    {
        if (_net.IsClient || _timing.ApplyingState || ent.Comp.PickupShockDamage.Empty)
            return;

        if (!IsActive((ent, ent.Comp)) || !HasComp<MobStateComponent>(args.User) || HasInsulatedGloves(args.User))
            return;

        _pendingShocks.Add((ent.Owner, args.User, BodyPainSystem.HandLimb(args.Hand.Location)));
    }

    private bool HasInsulatedGloves(EntityUid user)
    {
        return _inventory.TryGetSlotEntity(user, "gloves", out var gloves) && HasComp<InsulatedComponent>(gloves);
    }

    private void ProcessPickupShocks()
    {
        if (_pendingShocks.Count == 0)
            return;

        var pending = _pendingShocks.ToArray();
        _pendingShocks.Clear();
        foreach (var (hammer, user, part) in pending)
        {
            if (TerminatingOrDeleted(hammer) || TerminatingOrDeleted(user) || !TryComp<StormHammerComponent>(hammer, out var comp))
                continue;

            // Still held (not dropped or put away meanwhile).
            if (!_hands.IsHolding(user, hammer, out var hand))
                continue;

            _damageable.TryChangeDamage(user,
                comp.PickupShockDamage,
                origin: hammer,
                targetPart: part,
                splitDamage: SplitDamageBehavior.None,
                canMiss: false);

            _audio.PlayPvs(comp.PickupShockSound, user);
            Spawn(comp.PickupShockEffect, Transform(user).Coordinates);

            _popup.PopupEntity(Loc.GetString("storm-hammer-pickup-shock-self", ("item", hammer)), user, user, PopupType.MediumCaution);
            _popup.PopupEntity(Loc.GetString("storm-hammer-pickup-shock-others", ("user", Identity.Entity(user, EntityManager)), ("item", hammer)),
                user, Filter.PvsExcept(user), true, PopupType.SmallCaution);

            if (!_hands.TryDrop(user, hand, checkActionBlocker: false))
                continue;

            if (comp.PickupThrowDistance > 0f)
                _throwing.TryThrow(hammer, _random.NextAngle().ToVec() * comp.PickupThrowDistance, 4f, user, doSpin: true);
        }
    }

    private void OnGetVerbs(Entity<StormHammerComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        var user = args.User;
        var enabled = ent.Comp.Enabled;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(enabled ? "storm-hammer-verb-disable" : "storm-hammer-verb-enable"),
            Act = () => SetEnabled(ent, !enabled, user),
        });
    }

    /// <summary>Turns the discharge on or off. The charge itself keeps growing either way.</summary>
    public void SetEnabled(Entity<StormHammerComponent> ent, bool enabled, EntityUid? user = null)
    {
        if (ent.Comp.Enabled == enabled)
            return;

        ent.Comp.Enabled = enabled;
        Dirty(ent);
        UpdateVisuals(ent);

        if (user != null)
            _popup.PopupPredicted(Loc.GetString(enabled ? "storm-hammer-popup-enabled" : "storm-hammer-popup-disabled"), ent, user.Value);
    }

    private void OnMapInit(Entity<StormHammerComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.ChargeStart = ent.Comp.StartCharged
            ? _timing.CurTime - ent.Comp.RechargeTime
            : _timing.CurTime;
        Dirty(ent);
        UpdateVisuals(ent);
    }

    /// <summary>Charge from 0 to 1, linear over <see cref="StormHammerComponent.RechargeTime"/>.</summary>
    public float GetCharge(Entity<StormHammerComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return 0f;

        if (ent.Comp.RechargeTime <= TimeSpan.Zero)
            return 1f;

        var elapsed = _timing.CurTime - ent.Comp.ChargeStart;
        return Math.Clamp((float) (elapsed.TotalSeconds / ent.Comp.RechargeTime.TotalSeconds), 0f, 1f);
    }

    /// <summary>Whole percent shown on examine; 100 only when the charge is really full.</summary>
    public int GetChargePercent(Entity<StormHammerComponent?> ent)
    {
        var charge = GetCharge(ent);
        return charge >= 1f ? 100 : Math.Min(99, (int) MathF.Floor(charge * 100f));
    }

    /// <summary>Strikes the current charge is enough for (0 .. <see cref="StormHammerComponent.Charges"/>).</summary>
    public int GetReadyCharges(Entity<StormHammerComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false))
            return 0;

        var charges = Math.Max(1, ent.Comp.Charges);
        if (ent.Comp.RechargeTime <= TimeSpan.Zero)
            return charges;

        // Whole strikes only; a hair of tolerance so that "exactly half" is not lost to float rounding.
        return Math.Clamp((int) MathF.Floor(GetCharge(ent) * charges + 0.0001f), 0, charges);
    }

    /// <summary>Active mode: discharge enabled and the charge enough for at least one strike.</summary>
    public bool IsActive(Entity<StormHammerComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !ent.Comp.Enabled)
            return false;

        return GetReadyCharges(ent) >= 1;
    }

    /// <summary>Active mode with the full store: every strike still in it (the crackle only shows then).</summary>
    public bool IsFull(Entity<StormHammerComponent?> ent)
    {
        if (!Resolve(ent, ref ent.Comp, false) || !ent.Comp.Enabled)
            return false;

        return GetReadyCharges(ent) >= Math.Max(1, ent.Comp.Charges);
    }

    /// <summary>Empties the whole charge: passive mode, recharge starts now.</summary>
    public void Discharge(Entity<StormHammerComponent> ent)
    {
        ent.Comp.ChargeStart = _timing.CurTime;
        Dirty(ent);
        UpdateVisuals(ent);
    }

    /// <summary>
    /// A charged hit spends one strike's share (1 / <see cref="StormHammerComponent.Charges"/>) of the full charge and
    /// leaves the rest; the bar then refills linearly from where it stands.
    /// </summary>
    public void SpendCharge(Entity<StormHammerComponent> ent)
    {
        var now = _timing.CurTime;
        var charges = Math.Max(1, ent.Comp.Charges);
        var share = ent.Comp.RechargeTime / charges;

        // A bar that has sat full for a while must not bank extra time: count from the moment it became full.
        var start = ent.Comp.ChargeStart;
        var fullSince = now - ent.Comp.RechargeTime;
        if (start < fullSince)
            start = fullSince;

        ent.Comp.ChargeStart = start + share;
        Dirty(ent);
        UpdateVisuals(ent);
    }

    private void OnExamined(Entity<StormHammerComponent> ent, ref ExaminedEvent args)
    {
        var percent = GetChargePercent((ent, ent.Comp));
        var ready = GetReadyCharges((ent, ent.Comp));
        var key = !ent.Comp.Enabled
            ? "storm-hammer-examine-charge-disabled"
            : ready >= Math.Max(1, ent.Comp.Charges) ? "storm-hammer-examine-charge-full"
            : ready >= 1 ? "storm-hammer-examine-charge-ready"
            : "storm-hammer-examine-charge";
        args.PushMarkup(Loc.GetString(key, ("percent", percent)));
    }

    private void OnDefenseCheck(ref CombatMeleeDefenseCheckEvent args)
    {
        // Corvinella - only StormHammer hits ever read this, so hits with other weapons are not recorded
        // (this check runs for every melee hit in the game).
        if (!HasComp<StormHammerComponent>(args.Weapon))
            return;

        _hitDefense[args.Target] = (args.Blocked, args.Multiplier, _timing.CurTick);
    }

    // Corvinella
    private void OnRoundRestartCleanup(RoundRestartCleanupEvent args)
    {
        _hitDefense.Clear();
    }

    private void OnMeleeHit(Entity<StormHammerComponent> ent, ref MeleeHitEvent args)
    {
        // Examining a melee weapon raises this with IsHit = false; a miss has no targets.
        if (!args.IsHit || args.Handled || args.HitEntities.Count == 0)
        {
            _hitDefense.Clear(); // Corvinella
            return;
        }

        if (!IsActive((ent, ent.Comp)))
        {
            _hitDefense.Clear(); // Corvinella
            return;
        }

        // The extra damage rides on the normal hit, so it goes through the same blocks and resistances.
        args.BonusDamage += ent.Comp.ChargedBonusDamage;

        var userPos = _transform.GetWorldPosition(args.User);
        foreach (var target in args.HitEntities)
        {
            if (target == args.User)
                continue;

            // A hit on a guard: the shock, the knockdown and the throw are scaled by the share that got through,
            // like the hit's damage and the combat knockback. A fully absorbed hit never gets here (it is stopped before).
            var share = 1f;
            // Corvinella - only a defense check of this very swing (same tick) counts; the entry is used up here.
            if (_hitDefense.Remove(target, out var defense) && defense.Blocked && defense.Tick == _timing.CurTick)
                share = Math.Clamp(defense.Multiplier, 0f, 1f);

            // Corvinella - the shock damage is the server's, like the melee damage itself.
            if (_net.IsServer && share > 0f)
            {
                if (!HasComp<HumanoidAppearanceComponent>(target) && !ent.Comp.NonHumanoidShockDamage.Empty)
                {
                    // Not a humanoid (animals, borgs, constructs, machines): no limbs to count, one big jolt to the whole thing.
                    _damageable.TryChangeDamage(target,
                        ent.Comp.NonHumanoidShockDamage * share,
                        origin: args.User,
                        splitDamage: SplitDamageBehavior.None,
                        canMiss: false);
                }
                else
                {
                    // The full amount to each part, not split over them.
                    if (!ent.Comp.ShockDamage.Empty)
                    {
                        _damageable.TryChangeDamage(target,
                            ent.Comp.ShockDamage * share,
                            origin: args.User,
                            targetPart: ent.Comp.ShockParts,
                            splitDamage: SplitDamageBehavior.None,
                            canMiss: false);
                    }

                    if (!ent.Comp.HeadShockDamage.Empty)
                    {
                        _damageable.TryChangeDamage(target,
                            ent.Comp.HeadShockDamage * share,
                            origin: args.User,
                            targetPart: ent.Comp.HeadShockParts,
                            splitDamage: SplitDamageBehavior.None,
                            canMiss: false);
                    }
                }
            }

            // Victims are mobs; walls and machines only take the damage.
            // Knockdown and throw are server-only, like the combat module's knockdowns and shoves:
            // the attacker's client must not predict someone else's body.
            if (_net.IsClient || !HasComp<MobStateComponent>(target) || share <= 0f)
                continue;

            _stun.TryKnockdown(target, ent.Comp.KnockdownTime * share, refresh: true, autoStand: true, drop: true, force: true);

            var direction = _transform.GetWorldPosition(target) - userPos;
            if (direction.LengthSquared() < 0.0001f)
                direction = args.Direction ?? System.Numerics.Vector2.UnitX;

            _throwing.TryThrow(target,
                System.Numerics.Vector2.Normalize(direction) * ent.Comp.ThrowDistance * share,
                ent.Comp.ThrowSpeed,
                args.User,
                pushbackRatio: 0f,
                compensateFriction: true,
                recoil: false,
                doSpin: false);
        }

        SpendCharge(ent);
        _hitDefense.Clear();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        ProcessPickupShocks();

        var now = _timing.CurTime;
        if (now < _nextVisuals)
            return;
        _nextVisuals = now + VisualsPeriod;

        var query = EntityQueryEnumerator<StormHammerComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            UpdateVisuals((uid, comp));
        }
    }

    private void UpdateVisuals(Entity<StormHammerComponent> ent)
    {
        var active = IsActive((ent, ent.Comp));
        var full = IsFull((ent, ent.Comp));
        if (ent.Comp.VisualActive == active && ent.Comp.VisualFull == full)
            return;

        ent.Comp.VisualActive = active;
        ent.Comp.VisualFull = full;
        // Veins glow while there is at least one strike in the head; the jumping crackle (and its sparks) only while it is brimming.
        _appearance.SetData(ent, StormHammerVisuals.Active, active);
        _appearance.SetData(ent, StormHammerVisuals.Full, full);
        _emitSound.SetEnabled((ent.Owner, CompOrNull<SpamEmitSoundComponent>(ent)), full);
    }
}

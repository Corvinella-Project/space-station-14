// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Grit.Combat;
using Content.Shared.Body.Components;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.Components;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Popups;
using Content.Shared.Random.Helpers;
using Robust.Shared.Random;

namespace Content.Grit.Shared.Combat.Systems;

// The melee hooks: guard and dodge, momentum, «Контратака», knockback, the shove guard.
public sealed partial class CombatWindupSystem
{
    [Dependency] private SharedBodySystem _body = default!;

    public static readonly TimeSpan CounterShoveKnockdown = TimeSpan.FromSeconds(2);

    /// <summary>The counter shove also stuns the parried attacker for a moment (it still keeps what it holds).</summary>
    public static readonly TimeSpan CounterShoveStun = TimeSpan.FromSeconds(1);

    private EntityUid? _counterUser;
    private float _counterBonus;
    private EntityUid? _counterDisarmTarget;
    private EntityUid? _counterDisarmWeapon;

    /// <summary>The counter of a swing that was not wound up is taken by its first hit.</summary>
    private bool _lazyCounter;

    /// <summary>
    /// The first target of this swing that gets the «Контратака»: the first one whose hit is not on a guard and
    /// carries damage. Every later target of a wide swing takes a normal hit, without the bonus and the counter effects.
    /// </summary>
    private EntityUid? _counterTarget;

    /// <summary>
    /// Corvinella - the picked <see cref="_counterTarget"/> took no damage (invulnerable, fully resisted...): the pick is
    /// released and the counter stays available for the next target of the same swing. While set, the released target
    /// itself doesn't get the bonus (see <see cref="ApplyCombatMomentum"/>).
    /// </summary>
    private EntityUid? _counterReleased;

    #region «Контратака»

    private float BeginCounterSwing(EntityUid user)
    {
        _counterUser = user;
        _counterBonus = 0f;
        _counterDisarmTarget = null;
        _counterDisarmWeapon = null;
        _counterTarget = null; // Corvinella
        _counterReleased = null; // Corvinella

        if (!TryComp<CombatCounterComponent>(user, out var counter))
            return 0f;

        var started = _resolvingWindupStart ?? _timing.CurTime;
        if (started <= counter.Expires)
        {
            _counterBonus = counter.Bonus;
            _counterDisarmTarget = counter.DisarmTarget;
            _counterDisarmWeapon = counter.DisarmWeapon;
        }

        RemComp<CombatCounterComponent>(user);
        return _counterBonus;
    }

    private void EndCounterSwing()
    {
        _counterUser = null;
        _counterBonus = 0f;
        _counterDisarmTarget = null;
        _counterDisarmWeapon = null;
        _lazyCounter = false;
        _counterTarget = null; // Corvinella
        _counterReleased = null; // Corvinella
    }

    public bool HasCounter(EntityUid user)
    {
        return TryComp<CombatCounterComponent>(user, out var counter) && _timing.CurTime <= counter.Expires && counter.Bonus > 0f;
    }

    public bool HasDisarmCounter(EntityUid user, EntityUid target)
    {
        if (!TryComp<CombatCounterComponent>(user, out var counter) || counter.DisarmTarget != target)
            return false;

        var started = _resolvingWindupStart ?? _timing.CurTime;
        return started <= counter.Expires;
    }

    /// <summary>A counter hit at the arm / hand that holds the parried weapon knocks it out.</summary>
    private bool TryCounterDisarm(EntityUid user, EntityUid target)
    {
        if (_counterUser != user
            || _counterDisarmTarget != target
            || _counterDisarmWeapon is not { } weapon
            || !TryGetAimedArmSide(user, out var left)
            || GetHeldOnSide(target, left) != weapon)
        {
            return false;
        }

        if (!_hands.TryDrop(target, weapon, checkActionBlocker: false))
            return false;

        _counterDisarmTarget = null; // once per swing
        _combatPopup.Popup(Loc.GetString("combat-counter-disarm-popup",
                ("target", Identity.Entity(target, EntityManager)), ("item", Identity.Entity(weapon, EntityManager))),
            target, PopupType.MediumCaution);
        return true;
    }

    /// <summary>A shove during the counter after a parry knocks the parried attacker down and stuns it for a second (it keeps what it holds).</summary>
    private bool TryCounterShove(EntityUid user, EntityUid target, bool blocked)
    {
        if (!HasDisarmCounter(user, target))
            return false;

        RemComp<CombatCounterComponent>(user);
        if (blocked)
            return false;

        CombatKnockdown(target, CounterShoveKnockdown);
        CombatStunKeepHands(target, CounterShoveStun);
        RaiseCounterLanded(user, target, CombatCounterKind.Shove);
        _combatPopup.Popup(Loc.GetString("combat-counter-shove-popup", ("target", Identity.Entity(target, EntityManager))),
            target, PopupType.MediumCaution);
        return true;
    }

    #endregion

    #region Body helpers

    public bool TryGetAimedArmSide(EntityUid user, out bool left)
    {
        left = false;
        if (!TryComp<TargetingComponent>(user, out var targeting))
            return false;

        switch (targeting.Target)
        {
            case TargetBodyPart.LeftArm:
            case TargetBodyPart.LeftHand:
                left = true;
                return true;
            case TargetBodyPart.RightArm:
            case TargetBodyPart.RightHand:
                return true;
            default:
                return false;
        }
    }

    public EntityUid? GetHeldOnSide(EntityUid target, bool left)
    {
        if (!TryComp<HandsComponent>(target, out var hands))
            return null;

        var location = left ? HandLocation.Left : HandLocation.Right;
        foreach (var (handId, hand) in hands.Hands)
        {
            if (hand.Location != location || !_hands.TryGetHeldItem((target, hands), handId, out var held))
                continue;

            if (TryComp<VirtualItemComponent>(held, out var virtualItem))
                return Exists(virtualItem.BlockingEntity) ? virtualItem.BlockingEntity : null;

            return held;
        }

        return null;
    }

    public bool HasLegs(EntityUid user)
    {
        if (!HasComp<BodyComponent>(user))
            return true;

        return _body.GetBodyChildrenOfType(user, BodyPartType.Leg).Any();
    }

    /// <summary>What gets through a guard goes into a random intact arm and its hand, split evenly.</summary>
    public TargetBodyPart? GetBlockLeakPart(EntityUid target)
    {
        if (!HasComp<BodyComponent>(target))
            return null;

        var left = _body.GetBodyChildrenOfType(target, BodyPartType.Arm, symmetry: BodyPartSymmetry.Left).Any();
        var right = _body.GetBodyChildrenOfType(target, BodyPartType.Arm, symmetry: BodyPartSymmetry.Right).Any();
        if (!left && !right)
            return null;

        var pickLeft = left && (!right
            || SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(target)).Prob(0.5f));

        // Two parts in the mask: the damage system splits it evenly over the ones that exist.
        return pickLeft
            ? TargetBodyPart.LeftArm | TargetBodyPart.LeftHand
            : TargetBodyPart.RightArm | TargetBodyPart.RightHand;
    }

    #endregion

    #region Melee hooks: hits

    /// <summary>
    /// Asks the target's dodge and guard. Returns true when the hit is stopped outright (parried, dodged, fully absorbed).
    /// </summary>
    private bool CheckCombatDefense(EntityUid target, EntityUid user, EntityUid weapon, DamageSpecifier damage,
        out float multiplier, out bool parried, out bool blocked)
    {
        // «Тяжёлая атака» hits the guard harder too.
        var power = PowerFactor(user);
        if (power != 1f)
            damage = damage * power;

        var ev = new CombatMeleeDefenseEvent(user, weapon, damage);
        RaiseLocalEvent(target, ref ev);

        multiplier = Math.Clamp(ev.DamageMultiplier, 0f, 1f);
        parried = ev.Parried;
        blocked = ev.Blocked || ev.Parried;

        // A parried «Тяжёлая атака» leaves the attacker open.
        if (parried && power != 1f && _powerUser == user)
            CombatStun(user, _powerParriedStun);

        return ev.Parried || ev.Dodged || multiplier <= 0f;
    }

    private void OnDefenseCheck(ref CombatMeleeDefenseCheckEvent args)
    {
        // Your own body doesn't guard against you.
        if (args.User == args.Target)
            return;

        args.Stopped = CheckCombatDefense(args.Target, args.User, args.Weapon, args.Damage, out var multiplier, out _, out var blocked);
        args.Blocked = blocked;
        args.Multiplier = multiplier;
    }

    private void OnMeleeDamage(ref CombatMeleeDamageEvent args)
    {
        // A swing that was not wound up (a mob exempt from it) still uses up the counter, on its first hit.
        if (_counterUser != args.User && HasCounter(args.User))
        {
            BeginCounterSwing(args.User);
            _lazyCounter = true;
        }

        var damage = args.Damage;
        if (args.Multiplier < 1f)
            damage = damage * args.Multiplier;

        // Corvinella - a wide swing gives the «Контратака» to its first target whose hit is not on a guard and carries damage.
        if (_counterTarget == null
            && !args.Blocked
            && args.User != args.Target
            && _counterUser == args.User
            && _counterBonus > 0f
            && damage.GetTotal() > FixedPoint2.Zero)
        {
            _counterTarget = args.Target;
        }

        args.Damage = ApplyCombatMomentum(args.User, args.Target, damage);

        // Remember the damage this target takes, to tell whether the hit really deals some (see OnMeleeLanded).
        _pendingHitDamage = args.Target;
        _pendingHitDamageTotal = args.Damage.GetTotal();

        if (args.Blocked)
            args.TargetPart = GetBlockLeakPart(args.Target);

        // A shield doesn't reduce a hit taken on the «Блок» a second time.
        if (_block.IsBlocking(args.Target))
            _shield.BeginGuardedHit(args.Target);
    }

    private void RaiseCounterLanded(EntityUid user, EntityUid target, CombatCounterKind kind = CombatCounterKind.Light)
    {
        var ev = new CombatCounterLandedEvent(user, target, kind);
        RaiseLocalEvent(user, ref ev);
    }

    /// <summary>True when a martial art of the attacker replaces the generic extras of this counter with its own.</summary>
    public bool IsCounterOverridden(EntityUid user, EntityUid target, CombatCounterKind kind)
    {
        var ev = new CombatCounterOverrideEvent(user, target, kind);
        RaiseLocalEvent(user, ref ev);
        return ev.Handled;
    }

    private void OnMeleeLanded(ref CombatMeleeLandedEvent args)
    {
        _shield.EndGuardedHit();

        // Corvinella - the counter goes to the first target of the swing that takes damage, once.
        var counter = TakesDamage(args) && !args.Blocked && args.User != args.Target && _counterUser == args.User && _counterBonus > 0f
            && _counterTarget == args.Target;
        // Corvinella - the picked target took no damage: it doesn't use the counter up, the next target of the swing may get it.
        if (!counter && _counterTarget == args.Target && !TakesDamage(args) && _counterUser == args.User && _counterBonus > 0f)
        {
            _counterReleased = _counterTarget;
            _counterTarget = null;
        }
        if (counter)
        {
            // Used up: the rest of the swing hits normally. The disarm fields stay for TryCounterDisarm.
            _counterBonus = 0f;
        }
        var kind = IsResolvingPowerAttack(args.User) ? CombatCounterKind.Heavy : CombatCounterKind.Light;
        var overridden = counter && IsCounterOverridden(args.User, args.Target, kind);
        if (counter)
            RaiseCounterLanded(args.User, args.Target, kind);

        if (args.Dealt && !args.Blocked && !overridden)
            TryCounterDisarm(args.User, args.Target);

        if (args.Dealt && !(overridden && kind == CombatCounterKind.Heavy))
        {
            var knockback = CompOrNull<MeleeWindupComponent>(args.Weapon)?.Knockback ?? DefaultKnockback;
            ApplyCombatKnockback(args.User, args.Target, knockback, args.Multiplier);
        }

        // Corvinella - a lazy counter swing stays open while its picked target took no damage and the counter is unused,
        // so a later target of the same wide swing can still get it; the next attack closes it (CloseLazyCounter).
        if (_lazyCounter && !(_counterReleased != null && _counterTarget == null && _counterBonus > 0f))
            EndCounterSwing();
    }

    private void OnShoveCheck(ref CombatShoveCheckEvent args)
    {
        if (args.User == args.Target)
            return;

        var ev = new CombatShoveDefenseEvent(args.User, args.StaminaDamage);
        RaiseLocalEvent(args.Target, ref ev);
        args.StaminaMultiplier = ev.StaminaMultiplier;

        if (ev.Blocked)
        {
            // The guard still uses the counter up.
            TryCounterShove(args.User, args.Target, blocked: true);
            args.Blocked = true;
            return;
        }

        if (TryCounterShove(args.User, args.Target, blocked: false))
            args.CounterShove = true;
    }

    private EntityUid? _pendingHitDamage;
    private FixedPoint2 _pendingHitDamageTotal;

    /// <summary>
    /// Whether this landed hit deals damage. The server knows it from the damage it dealt. The client never deals
    /// melee damage itself, so it goes by the damage the hit carries; otherwise its prediction would hand the counter
    /// bonus of a wide swing to every target.
    /// </summary>
    private bool TakesDamage(CombatMeleeLandedEvent args)
    {
        if (_net.IsServer)
            return args.Dealt;

        return _pendingHitDamage == args.Target && _pendingHitDamageTotal > FixedPoint2.Zero;
    }

    /// <summary>Momentum, then the «Тяжёлая атака» and «Контратака» multipliers.</summary>
    private DamageSpecifier ApplyCombatMomentum(EntityUid user, EntityUid target, DamageSpecifier damage)
    {
        var result = ApplyMomentumOnly(user, target, damage);

        var factor = PowerFactor(user);
        var counter = _counterUser == user && _counterBonus > 0f && user != target;
        // Corvinella - a wide swing gives the counter bonus to its first damaged target only
        // (a kick or a shield bash is a single target and never picks one before this).
        if (counter && _counterTarget != null && _counterTarget != target)
            counter = false;
        // Corvinella - a target that was picked and took no damage doesn't get the bonus again if it is hit again in the swing.
        if (counter && _counterTarget == null && _counterReleased == target)
            counter = false;
        if (counter)
            factor *= 1f + _counterBonus;

        if (MathF.Abs(factor - 1f) < 0.0001f)
            return result;

        if (counter)
            _combatPopup.Popup(Loc.GetString("combat-counter-popup"), target, PopupType.MediumCaution);

        return ScalePositive(result, factor);
    }

    private static DamageSpecifier ScalePositive(DamageSpecifier damage, float factor)
    {
        var scaled = new DamageSpecifier(damage);
        foreach (var type in damage.DamageDict.Keys)
        {
            var value = scaled.DamageDict[type];
            if (value > FixedPoint2.Zero) // don't touch healing
                scaled.DamageDict[type] = value * factor;
        }

        return scaled;
    }

    #endregion
}

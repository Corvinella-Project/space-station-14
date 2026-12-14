// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Common.Grab;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Common.Weapons.Ranged;
using Content.Shared.FixedPoint;
using Content.Goobstation.Shared._Grit.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Goobstation.Shared.Sprinting;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared._Grit.Combat;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.ActionBlocker;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Fluids;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Item;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.MouseRotator;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Tag;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Hitscan.Events;
using Content.Shared.Weapons.Hitscan.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.MartialArts.BoardingCombat;

/// <summary>
/// Corvinella - «Основы абордажного боя», the captain's art: the captain's sabre and the antique laser pistol.
/// Passives «Кровавая жатва» and «Игра ног», no hand swap delay, grabs with the sabre / pistol in hand, no pistol
/// spread; combos «Обезоруживание», «Натиск», «Расчленение», «Потрошение».
/// </summary>
public sealed partial class BoardingCombatSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private WoundSystem _wounds = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private SharedPuddleSystem _puddle = default!;
    [Dependency] private ThrowingSystem _throwing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSprintingSystem _sprinting = default!;
    [Dependency] private SharedContainerSystem _container = default!;

    public static readonly ProtoId<TagPrototype> SabreTag = "CaptainSabre";
    public static readonly ProtoId<TagPrototype> PistolTag = "WeaponAntiqueLaser";
    public static readonly EntProtoId DefaultLaser = "RedMediumLaser";
    public static readonly EntProtoId ExecutionBeam = "GritBoardingExecutionBeam";
    private const string Heat = "Heat";
    private const string Slash = "Slash";

    /// <summary>True while the art fires its own shots (burst, execution): they are not combo steps.</summary>
    private bool _firingSpecial;

    /// <summary>The antique laser shot being resolved right now (set before its damage, read after).</summary>
    private (EntityUid Hitscan, EntityUid Shooter, EntityUid Gun, EntityUid Hit)? _shot;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GritBoardingCombatComponent, ComboWeaponStepEvent>(OnWeaponStep);
        SubscribeLocalEvent<GritBoardingCombatComponent, ComboAttackPerformedEvent>(OnAttackPerformed);
        SubscribeLocalEvent<GritBoardingCombatComponent, ComboResetDelayEvent>(OnComboResetDelay);
        SubscribeLocalEvent<GritBoardingCombatComponent, CombatCounterLandedEvent>(OnCounterLanded);
        SubscribeLocalEvent<GritBoardingCombatComponent, SprintKeyPressedEvent>(OnSprintKey);
        SubscribeLocalEvent<GritBoardingCombatComponent, HandSwapDelayAttemptEvent>(OnSwapDelay);
        SubscribeLocalEvent<GritBoardingCombatComponent, ActiveHandSwappedEvent>(OnHandSwapped);
        SubscribeLocalEvent<GritBoardingCombatComponent, FindGrabbingItemEvent>(OnFindGrabbingItem);
        SubscribeLocalEvent<GritBoardingCombatComponent, GetRecoilModifiersEvent>(OnRecoil);
        SubscribeLocalEvent<GritBoardingDisarmedComponent, PickupAttemptEvent>(OnPickupAttempt);

        SubscribeLocalEvent<HitscanBasicRaycastComponent, HitscanRaycastFiredEvent>(OnHitscanFired,
            before: new[] { typeof(HitscanBasicDamageSystem) });
        SubscribeLocalEvent<HitscanBasicDamageComponent, HitscanDamageDealtEvent>(OnHitscanDamageDealt);

        SubscribeLocalEvent<GritBoardingCombatComponent, GritBoardingDisarmPerformedEvent>(OnDisarm);
        SubscribeLocalEvent<GritBoardingCombatComponent, GritBoardingAssaultPerformedEvent>(OnAssault);
        SubscribeLocalEvent<GritBoardingCombatComponent, GritBoardingDismemberPerformedEvent>(OnDismember);
        SubscribeLocalEvent<GritBoardingCombatComponent, GritBoardingGutPerformedEvent>(OnGut);
    }

    #region Helpers

    /// <summary>Knows «Основы абордажного боя» right now.</summary>
    public bool IsBoarder(EntityUid uid)
    {
        return HasComp<GritBoardingCombatComponent>(uid)
               && TryComp<MartialArtsKnowledgeComponent>(uid, out var knowledge)
               && knowledge.MartialArtsForm == MartialArtsForms.GritBoardingCombat
               && !knowledge.Blocked;
    }

    public bool IsSabre(EntityUid? item)
    {
        return item != null && _tags.HasTag(item.Value, SabreTag);
    }

    public bool IsPistol(EntityUid? item)
    {
        return item != null && _tags.HasTag(item.Value, PistolTag);
    }

    /// <summary>
    /// Takes <paramref name="amount"/> of the body's blood out of the bloodstream and spills it as a puddle (server).
    /// Returns how much was spilled.
    /// </summary>
    public FixedPoint2 SpillBlood(EntityUid uid, FixedPoint2 amount)
    {
        if (_net.IsClient
            || amount <= FixedPoint2.Zero
            || !TryComp<BloodstreamComponent>(uid, out var bloodstream)
            || !_solution.ResolveSolution(uid, bloodstream.BloodSolutionName, ref bloodstream.BloodSolution))
            return FixedPoint2.Zero;

        var blood = _solution.SplitSolution(bloodstream.BloodSolution.Value, amount);
        var spilled = blood.Volume;
        if (spilled <= FixedPoint2.Zero)
            return FixedPoint2.Zero;

        _puddle.TrySpillAt(uid, blood, out _, sound: false);
        return spilled;
    }

    /// <summary>The victim of the finished combo; the series is spent either way. A dead victim gets nothing,
    /// unless <paramref name="allowDead"/>.</summary>
    private bool TryGetComboTarget(EntityUid uid, out EntityUid target, bool allowDead = false)
    {
        target = default;
        if (!TryComp<CanPerformComboComponent>(uid, out var combo) || combo.CurrentTarget is not { } current)
            return false;

        combo.LastAttacks.Clear();
        Dirty(uid, combo);
        target = current;
        return !TerminatingOrDeleted(target) && (allowDead || !_mobState.IsDead(target));
    }

    /// <summary>The sabre or the antique laser pistol.</summary>
    public bool IsArtWeapon(EntityUid? item)
    {
        return IsSabre(item) || IsPistol(item);
    }

    private void ComboPopup(EntityUid user, EntityUid target, LocId name)
    {
        _popup.PopupEntity(Loc.GetString("grit-boarding-combo-popup",
                ("user", Identity.Entity(user, EntityManager)), ("combo", Loc.GetString(name))),
            target, PopupType.MediumCaution);
    }

    private EntityUid? GetHeldPistol(EntityUid uid)
    {
        if (_hands.GetActiveItem(uid) is { } active && IsPistol(active))
            return active;

        foreach (var held in _hands.EnumerateHeld(uid))
        {
            if (IsPistol(held))
                return held;
        }

        return null;
    }

    /// <summary>Toward the mouse (the mouse rotator goal), else where he faces.</summary>
    public Vector2 AimDirection(EntityUid uid)
    {
        if (TryComp<MouseRotatorComponent>(uid, out var rotator) && rotator.GoalRotation is { } goal)
        {
            var towards = goal.ToWorldVec();
            if (towards.LengthSquared() > 0.0001f)
                return Vector2.Normalize(towards);
        }

        var facing = _transform.GetWorldRotation(uid).ToWorldVec();
        return facing.LengthSquared() > 0.0001f ? Vector2.Normalize(facing) : Vector2.UnitX;
    }

    /// <summary>Fires one hitscan of <paramref name="proto"/> from the user (no charge spent, not a combo step).</summary>
    public void FireHitscan(EntityUid user, EntityUid gun, EntProtoId proto, Vector2 direction, EntityUid? target = null)
    {
        if (_net.IsClient || direction.LengthSquared() < 0.0001f)
            return;

        var from = Transform(user).Coordinates;
        var ray = Spawn(proto, _transform.ToMapCoordinates(from));
        var ev = new HitscanTraceEvent
        {
            FromCoordinates = from,
            ShotDirection = Vector2.Normalize(direction),
            Gun = gun,
            Shooter = user,
            Target = target,
        };

        var wasSpecial = _firingSpecial;
        _firingSpecial = true;
        try
        {
            RaiseLocalEvent(ray, ref ev);
        }
        finally
        {
            _firingSpecial = wasSpecial;
            QueueDel(ray);
        }

        if (TryComp<GunComponent>(gun, out var gunComp))
            _audio.PlayPvs(gunComp.SoundGunshotModified, gun);
    }

    #endregion

    #region Combo steps

    private void OnWeaponStep(Entity<GritBoardingCombatComponent> ent, ref ComboWeaponStepEvent args)
    {
        if (args.Step != null || !IsBoarder(ent))
            return;

        if (IsSabre(args.Weapon))
        {
            args.Step = args.Type switch
            {
                ComboAttackType.Harm => _windup.IsResolvingPowerAttack(ent) ? ComboAttackType.SwordHeavy : ComboAttackType.Sword,
                ComboAttackType.Heavy => ComboAttackType.SwordHeavy,
                ComboAttackType.HarmLight => ComboAttackType.SwordWide,
                _ => null,
            };
        }
        else if (IsPistol(args.Weapon))
        {
            args.Step = args.Type switch
            {
                ComboAttackType.HarmLight => ComboAttackType.PistolWide,
                ComboAttackType.Pistol => ComboAttackType.Pistol,
                _ => null,
            };
        }

        // One wide swing is one step: the first victim of the swing counts, the others of the same swing don't.
        if (args.Step is not (ComboAttackType.SwordWide or ComboAttackType.PistolWide))
            return;

        var tick = _timing.CurTick;
        if (ent.Comp.LastWideTick == tick
            && ent.Comp.LastWideWeapon == args.Weapon
            && ent.Comp.LastWideTarget != args.Target)
        {
            args.Step = null;
            args.Skip = true;
            return;
        }

        ent.Comp.LastWideTick = tick;
        ent.Comp.LastWideWeapon = args.Weapon;
        ent.Comp.LastWideTarget = args.Target;
    }

    /// <summary>The series lasts longer than with other arts.</summary>
    private void OnComboResetDelay(Entity<GritBoardingCombatComponent> ent, ref ComboResetDelayEvent args)
    {
        if (IsBoarder(ent))
            args.Delay = ent.Comp.ComboResetDelay;
    }

    private void OnAttackPerformed(Entity<GritBoardingCombatComponent> ent, ref ComboAttackPerformedEvent args)
    {
        // Only a grab that the series can count (a mob, not yourself).
        if (args.Type == ComboAttackType.Grab && args.Target != ent.Owner && HasComp<MobStateComponent>(args.Target))
            ent.Comp.GrabStepTarget = args.Target;
    }

    #endregion

    #region Passives

    /// <summary>«Кровавая жатва»: a sabre counterattack after a parry spills the victim's blood.</summary>
    private void OnCounterLanded(Entity<GritBoardingCombatComponent> ent, ref CombatCounterLandedEvent args)
    {
        if (_net.IsClient
            || args.Kind is not (CombatCounterKind.Light or CombatCounterKind.Heavy)
            || args.Target == ent.Owner
            || !IsBoarder(ent)
            || !IsSabre(_hands.GetActiveItem(ent.Owner)))
            return;

        SpillBlood(args.Target, ent.Comp.HarvestBlood);
    }

    /// <summary>«Игра ног»: the sprint key dashes instead of sprinting.</summary>
    private void OnSprintKey(Entity<GritBoardingCombatComponent> ent, ref SprintKeyPressedEvent args)
    {
        if (!IsBoarder(ent))
            return;

        args.Handled = true;

        // Learned the art mid-sprint: the key-up no longer reaches the sprint, so end it here.
        if (TryComp<SprinterComponent>(ent, out var sprinter) && sprinter.IsSprinting)
            _sprinting.ToggleSprint(ent, sprinter, false);

        // Corvinella - predicted: the client starts the lunge itself and the server's state corrects it. No first-time guard:
        // the client re-runs the pending key press after every server state, and the lunge has to be started again then.
        if (args.Down)
            TryDash(ent);
    }

    /// <summary>One «Игра ног» dash: where he walks, or straight back from where he faces when standing.</summary>
    public bool TryDash(Entity<GritBoardingCombatComponent> ent)
    {
        var uid = ent.Owner;
        var now = _timing.CurTime;
        if (now < ent.Comp.NextDash
            || _standing.IsDown(uid)
            || !_blocker.CanMove(uid)
            || TryComp<PullableComponent>(uid, out var pullable) && pullable.BeingPulled
            || TryComp<StaminaComponent>(uid, out var stamina) && stamina.Critical
            || _container.IsEntityOrParentInContainer(uid)
            || !_windup.HasLegs(uid))
            return false;

        var direction = Vector2.Zero;
        if (TryComp<InputMoverComponent>(uid, out var mover))
        {
            var buttons = (int) mover.HeldMoveButtons;
            var local = Vector2.Zero;
            if ((buttons & 1) != 0) local.Y += 1;
            if ((buttons & 2) != 0) local.Y -= 1;
            if ((buttons & 4) != 0) local.X -= 1;
            if ((buttons & 8) != 0) local.X += 1;
            if (local.LengthSquared() > 0.0001f)
                direction = _mover.GetParentGridAngle(mover).RotateVec(local);
        }

        if (direction.LengthSquared() < 0.0001f)
            direction = -_transform.GetWorldRotation(uid).ToWorldVec();

        if (direction.LengthSquared() < 0.0001f)
            return false;

        ent.Comp.NextDash = now + ent.Comp.DashCooldown;
        Dirty(ent);

        _stamina.TakeStaminaDamage(uid, ent.Comp.DashStamina, visual: false);
        _throwing.TryThrow(uid,
            Vector2.Normalize(direction) * ent.Comp.DashDistance,
            ent.Comp.DashSpeed,
            null,
            pushbackRatio: 0f,
            friction: ent.Comp.DashFriction,
            compensateFriction: true,
            recoil: false,
            animated: false,
            playSound: false,
            doSpin: false,
            predicted: true);
        return true;
    }

    /// <summary>No swap delay on the sabre or the pistol in the new hand (other items keep it).</summary>
    private void OnSwapDelay(Entity<GritBoardingCombatComponent> ent, ref HandSwapDelayAttemptEvent args)
    {
        if (IsArtWeapon(args.Item) && IsBoarder(ent))
            args.Cancelled = true;
    }

    /// <summary>The shared attack cooldown (the swing of the other hand) does not hold the sabre or the pistol in the
    /// new hand back. Any other item in the new hand waits as usual.</summary>
    private void OnHandSwapped(Entity<GritBoardingCombatComponent> ent, ref ActiveHandSwappedEvent args)
    {
        if (!IsArtWeapon(_hands.GetActiveItem(ent.Owner))
            || !IsBoarder(ent)
            || !TryComp<CombatAttackCooldownComponent>(ent, out var cooldown))
            return;

        var now = _timing.CurTime;
        if (cooldown.NextAttack <= now)
            return;

        cooldown.NextAttack = now;
        Dirty(ent.Owner, cooldown);
    }

    /// <summary>The sabre and the antique pistol don't take the hand a grab needs.</summary>
    private void OnFindGrabbingItem(Entity<GritBoardingCombatComponent> ent, ref FindGrabbingItemEvent args)
    {
        if (args.GrabbingItem != null || !IsBoarder(ent) || _hands.TryGetEmptyHand(ent.Owner, out _))
            return;

        foreach (var held in _hands.EnumerateHeld(ent.Owner))
        {
            if (HasComp<VirtualItemComponent>(held) || !IsSabre(held) && !IsPistol(held))
                continue;

            args.GrabbingItem = held;
            return;
        }
    }

    /// <summary>The antique laser pistol has no spread in his hands.</summary>
    private void OnRecoil(Entity<GritBoardingCombatComponent> ent, ref GetRecoilModifiersEvent args)
    {
        if (IsPistol(args.Gun) && IsBoarder(ent))
            args.Modifier = 0f;
    }

    private void OnPickupAttempt(Entity<GritBoardingDisarmedComponent> ent, ref PickupAttemptEvent args)
    {
        if (_timing.CurTime < ent.Comp.Until)
            args.Cancel();
    }

    #endregion

    #region Antique laser hits

    private void OnHitscanFired(Entity<HitscanBasicRaycastComponent> ent, ref HitscanRaycastFiredEvent args)
    {
        // A shot that hit but dealt no damage leaves nothing behind for the next one.
        if (_shot is { } stale && stale.Hitscan != ent.Owner)
            _shot = null;

        if (_net.IsClient
            || _firingSpecial
            || args.Data.HitEntity is not { } hit
            || args.Data.Shooter is not { } shooter
            || !IsPistol(args.Data.Gun)
            || !TryComp<GritBoardingCombatComponent>(shooter, out var boarder)
            || !IsBoarder(shooter))
            return;

        _shot = (ent.Owner, shooter, args.Data.Gun, hit);

        // «Натиск»: the next hit on someone deals more (a wall or a crate doesn't take the buff).
        var now = _timing.CurTime;
        if (now <= boarder.AssaultBuffUntil
            && HasComp<MobStateComponent>(hit)
            && TryComp<HitscanBasicDamageComponent>(ent, out var damage))
        {
            damage.Damage = damage.Damage * boarder.AssaultBuffMultiplier;
            boarder.AssaultBuffUntil = TimeSpan.Zero;
        }
    }

    private void OnHitscanDamageDealt(Entity<HitscanBasicDamageComponent> ent, ref HitscanDamageDealtEvent args)
    {
        if (_shot is not { } shot || shot.Hitscan != ent.Owner)
            return;

        _shot = null;
        OnPistolHit(shot.Shooter, shot.Gun, shot.Hit);
    }

    /// <summary>An antique laser shot of a boarder hit someone: follow-ups, then the combo step.</summary>
    public void OnPistolHit(EntityUid shooter, EntityUid gun, EntityUid hit)
    {
        if (!TryComp<GritBoardingCombatComponent>(shooter, out var boarder) || hit == shooter)
            return;

        var now = _timing.CurTime;
        if (boarder.DisarmFollowupTarget == hit && now <= boarder.DisarmFollowupUntil)
        {
            boarder.DisarmFollowupTarget = null;
            _windup.CombatKnockdown(hit, DisarmKnockdown(shooter));
        }

        RaiseLocalEvent(shooter, new ComboAttackPerformedEvent(shooter, hit, gun, ComboAttackType.Pistol));
    }

    private TimeSpan DisarmKnockdown(EntityUid shooter)
    {
        return CompOrNull<GritBoardingCombatComponent>(shooter)?.DisarmKnockdown ?? TimeSpan.FromSeconds(2);
    }

    #endregion

    #region Combos

    /// <summary>«Обезоруживание»: the items fall out of the victim's hands, no pickup for a while; a pistol hit soon after knocks it down.</summary>
    private void OnDisarm(Entity<GritBoardingCombatComponent> ent, ref GritBoardingDisarmPerformedEvent args)
    {
        if (_net.IsClient || !IsBoarder(ent) || !TryGetComboTarget(ent, out var target))
            return;

        foreach (var held in _hands.EnumerateHeld(target).ToList())
        {
            if (!HasComp<VirtualItemComponent>(held))
                _hands.TryDrop(target, held, checkActionBlocker: false);
        }

        var now = _timing.CurTime;
        var disarmed = EnsureComp<GritBoardingDisarmedComponent>(target);
        disarmed.Until = now + args.NoPickupTime;
        Dirty(target, disarmed);

        ent.Comp.DisarmFollowupTarget = target;
        ent.Comp.DisarmFollowupUntil = now + args.FollowupWindow;
        ent.Comp.DisarmKnockdown = args.FollowupKnockdown;
        ComboPopup(ent, target, "grit-boarding-combo-disarm");
    }

    /// <summary>«Натиск»: push, stamina damage and a short stun; the next antique laser hit deals more.</summary>
    private void OnAssault(Entity<GritBoardingCombatComponent> ent, ref GritBoardingAssaultPerformedEvent args)
    {
        if (_net.IsClient || !IsBoarder(ent) || !TryGetComboTarget(ent, out var target))
            return;

        _stamina.TakeStaminaDamage(target, args.Stamina, source: ent);
        _windup.CombatStunKeepHands(target, args.Stun);
        _windup.ApplyCombatKnockback(ent, target, args.Knockback, 1f, exact: true);
        ent.Comp.AssaultBuffUntil = _timing.CurTime + args.BuffWindow;
        ComboPopup(ent, target, "grit-boarding-combo-assault");
    }

    /// <summary>«Расчленение»: a limb takes extra slash and is cut off if it was already badly hurt; the torso,
    /// groin or head spills blood.</summary>
    private void OnDismember(Entity<GritBoardingCombatComponent> ent, ref GritBoardingDismemberPerformedEvent args)
    {
        if (_net.IsClient || !IsBoarder(ent) || !TryGetComboTarget(ent, out var target))
            return;

        var aimed = CompOrNull<TargetingComponent>(ent)?.Target ?? TargetBodyPart.Chest;
        var (partType, symmetry) = _body.ConvertTargetBodyPart(aimed);
        var limb = partType is BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot;

        if (limb)
        {
            EntityUid? part = null;
            foreach (var (id, _) in _body.GetBodyChildrenOfType(target, partType, symmetry: symmetry))
            {
                part = id;
                break;
            }

            // The damage the limb had before this combo's own slash.
            var before = part != null && TryComp<DamageableComponent>(part, out var partDamage)
                ? partDamage.TotalDamage
                : FixedPoint2.Zero;

            var slash = new DamageSpecifier(_proto.Index<Content.Shared.Damage.Prototypes.DamageTypePrototype>(Slash), args.LimbSlash);
            _damageable.TryChangeDamage(target, slash, origin: ent, targetPart: aimed, canMiss: false);

            if (part != null
                && before >= args.SeverDamage
                && !TerminatingOrDeleted(part.Value)
                && TryComp<WoundableComponent>(part, out var woundable)
                && woundable.ParentWoundable is { } parent)
            {
                _wounds.AmputateWoundable(parent, part.Value, woundable);
            }
        }
        else
        {
            SpillBlood(target, args.Blood);
        }

        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, "grit-boarding-combo-dismember");
    }

    /// <summary>«Потрошение»: a free three-shot burst at the cursor, or one execution shot into the head of the one
    /// grabbed in this series when the last shot hit it.</summary>
    private void OnGut(Entity<GritBoardingCombatComponent> ent, ref GritBoardingGutPerformedEvent args)
    {
        // The burst goes at the cursor, so it doesn't need a living victim; the execution does.
        if (_net.IsClient || !IsBoarder(ent) || !TryGetComboTarget(ent, out var target, allowDead: true))
            return;

        var gun = GetHeldPistol(ent);
        var grabbed = ent.Comp.GrabStepTarget;
        ent.Comp.GrabStepTarget = null;

        if (grabbed == target && !_mobState.IsDead(target))
        {
            Execute(ent, target, gun, args);
            ComboPopup(ent, target, "grit-boarding-combo-execution");
            return;
        }

        if (gun == null)
            return;

        ent.Comp.BurstGun = gun;
        ent.Comp.BurstShotsLeft = args.BurstShots;
        ent.Comp.NextBurstShot = _timing.CurTime;
        ComboPopup(ent, target, "grit-boarding-combo-gut");
        UpdateBurst(ent);
    }

    /// <summary>The execution shot: head damage (more and through armor on a victim in crit), push and stun.</summary>
    public void Execute(Entity<GritBoardingCombatComponent> ent, EntityUid target, EntityUid? gun, GritBoardingGutPerformedEvent args)
    {
        var crit = _mobState.IsCritical(target);

        if (gun != null)
        {
            var dir = _transform.GetWorldPosition(target) - _transform.GetWorldPosition(ent);
            FireHitscan(ent, gun.Value, ExecutionBeam, dir.LengthSquared() > 0.0001f ? dir : AimDirection(ent), target);
        }

        var heat = new DamageSpecifier(_proto.Index<Content.Shared.Damage.Prototypes.DamageTypePrototype>(Heat),
            crit ? args.CritExecutionDamage : args.ExecutionDamage);
        _damageable.TryChangeDamage(target, heat, ignoreResistances: crit, origin: ent, targetPart: TargetBodyPart.Head, canMiss: false);

        if (TryComp<PullableComponent>(target, out var pullable) && pullable.Puller == ent.Owner)
            _pulling.TryStopPull(target, pullable, ent, true);

        _windup.CombatStunKeepHands(target, args.ExecutionStun);
        _windup.ApplyCombatKnockback(ent, target, args.ExecutionKnockback, 1f, exact: true);
    }

    private void UpdateBurst(Entity<GritBoardingCombatComponent> ent)
    {
        var now = _timing.CurTime;
        while (ent.Comp.BurstShotsLeft > 0 && now >= ent.Comp.NextBurstShot)
        {
            // The gun is gone or dropped, or the shooter went down (crit, dead, stunned, cuffed) or lost the art.
            if (ent.Comp.BurstGun is not { } gun
                || TerminatingOrDeleted(gun)
                || !_hands.IsHolding(ent.Owner, gun)
                || !IsBoarder(ent)
                || _mobState.IsIncapacitated(ent)
                || !_blocker.CanUseHeldEntity(ent, gun))
            {
                ent.Comp.BurstShotsLeft = 0;
                ent.Comp.BurstGun = null;
                return;
            }

            var proto = CompOrNull<BatteryAmmoProviderComponent>(gun)?.Prototype ?? DefaultLaser;
            FireHitscan(ent, gun, proto, AimDirection(ent));
            ent.Comp.BurstShotsLeft--;
            ent.Comp.NextBurstShot += ent.Comp.BurstInterval;
        }

        if (ent.Comp.BurstShotsLeft <= 0)
            ent.Comp.BurstGun = null;
    }

    #endregion

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var boarders = EntityQueryEnumerator<GritBoardingCombatComponent>();
        while (boarders.MoveNext(out var uid, out var comp))
        {
            if (comp.BurstShotsLeft > 0)
                UpdateBurst((uid, comp));
        }

        var now = _timing.CurTime;
        var disarmed = EntityQueryEnumerator<GritBoardingDisarmedComponent>();
        List<EntityUid>? expired = null;
        while (disarmed.MoveNext(out var uid, out var comp))
        {
            if (now >= comp.Until)
                (expired ??= new List<EntityUid>()).Add(uid);
        }

        if (expired == null)
            return;

        foreach (var uid in expired)
            RemComp<GritBoardingDisarmedComponent>(uid);
    }
}

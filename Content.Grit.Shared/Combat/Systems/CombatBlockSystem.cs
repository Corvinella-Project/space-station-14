// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Common.CCVar;
using Content.Grit.Shared.Combat.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Body.Components;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Interaction.Events;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Content.Goobstation.Common.MartialArts;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// «Блок» (hold the key in combat mode): blocks melee from every side and spends «Стойкость» instead of stamina.
/// The first moments of a raised guard are a parry. The only parry in the game against melee: held items no longer parry on their own.
/// </summary>
public sealed partial class CombatBlockSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private MovementSpeedModifierSystem _speed = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private CombatPopupSystem _combatPopup = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private CombatStructureSystem _structure = default!;
    [Dependency] private CombatShieldSystem _shield = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private Content.Shared._Grit.Exoskeleton.ExoskeletonSystem _exo = default!; // Corvinella - «шкуродёр»
    [Dependency] private Content.Shared.Damage.Systems.DamageableSystem _damageable = default!;

    private float _classBypassPerStep = 0.2f;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, CombatCVars.CombatClassBypassPerStep, v => _classBypassPerStep = v, true);

        SubscribeLocalEvent<CombatBlockComponent, CombatMeleeDefenseEvent>(OnDefense);
        SubscribeLocalEvent<CombatBlockComponent, CombatShoveDefenseEvent>(OnShoveDefense);
        SubscribeLocalEvent<CombatBlockComponent, AttackAttemptEvent>(OnBlockerAttackAttempt);
        SubscribeLocalEvent<CombatBlockComponent, RefreshMovementSpeedModifiersEvent>(OnBlockerSpeed);
        SubscribeLocalEvent<CombatBlockComponent, AfterAutoHandleStateEvent>(OnBlockState);

        SubscribeLocalEvent<CombatStaggeredComponent, AttackAttemptEvent>(OnStaggeredAttackAttempt);
        SubscribeLocalEvent<CombatStaggeredComponent, RefreshMovementSpeedModifiersEvent>(OnStaggeredSpeed);
        SubscribeLocalEvent<CombatStaggeredComponent, ComponentStartup>(OnStaggerStartup);
        SubscribeLocalEvent<CombatStaggeredComponent, ComponentShutdown>(OnStaggerShutdown);
        SubscribeLocalEvent<CombatStaggeredComponent, AfterAutoHandleStateEvent>(OnStaggerState);

        // The «Блок» key is read on the client (it only consumes the key in combat mode) and sent as a predicted request.
        SubscribeAllEvent<CombatBlockRequestEvent>(OnBlockRequest);
    }

    private void OnBlockRequest(CombatBlockRequestEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { Valid: true } uid || TerminatingOrDeleted(uid))
            return;

        // The cooldown (BlockCooldown after a block ends, see TryStartBlock) is checked here on the server as well as in the client's prediction.
        if (msg.Blocking)
            TryStartBlock(uid);
        else
            StopBlock(uid);
    }

    #region Public API

    public bool IsBlocking(EntityUid uid)
    {
        return TryComp<CombatBlockComponent>(uid, out var block) && block.Blocking;
    }

    public bool IsStaggered(EntityUid uid)
    {
        return TryComp<CombatStaggeredComponent>(uid, out var stagger) && stagger.EndTime > _timing.CurTime;
    }

    public bool CanBlock(EntityUid uid)
    {
        if (!_combatMode.IsInCombatMode(uid) || !_mobState.IsAlive(uid))
            return false;

        if (HasComp<StunnedComponent>(uid))
            return false;

        if (TryComp<StaminaComponent>(uid, out var stamina) && stamina.Critical)
            return false;

        // No arms, no guard. Refused silently.
        return HasArms(uid);
    }

    public bool HasArms(EntityUid uid)
    {
        if (!HasComp<BodyComponent>(uid))
            return true;

        return _body.GetBodyChildrenOfType(uid, BodyPartType.Arm).Any();
    }

    public bool CanParryNow(EntityUid uid)
    {
        return !_standing.IsDown(uid);
    }

    /// <summary>«Контратака»: the next attack within the window hits harder.</summary>
    public void ArmCounter(EntityUid uid, float bonus, EntityUid? disarmTarget = null, EntityUid? disarmWeapon = null)
    {
        if (bonus <= 0f)
            return;

        var now = _timing.CurTime;
        var counter = EnsureComp<CombatCounterComponent>(uid);
        var expired = counter.Expires < now;
        if (expired || bonus > counter.Bonus)
            counter.Bonus = bonus;

        // A parry arms the disarm against the parried attacker; any other re-arm (a dodge) keeps a still running one.
        if (disarmTarget != null)
        {
            counter.DisarmTarget = disarmTarget;
            counter.DisarmWeapon = disarmWeapon;
        }
        else if (expired)
        {
            counter.DisarmTarget = null;
            counter.DisarmWeapon = null;
        }

        counter.Expires = now + CombatCounterComponent.Window;
        Dirty(uid, counter);
    }

    public CombatWeaponClass? GetWeaponClass(EntityUid weapon)
    {
        if (HasComp<CombatEnergyBladeComponent>(weapon) && !IsActiveEnergyBlade(weapon))
            return null;

        return TryComp<CombatWeaponClassComponent>(weapon, out var cls) ? cls.WeaponClass : null;
    }

    public CombatWeaponClass? GetHeldWeaponClass(EntityUid uid)
    {
        if (!_melee.TryGetWeapon(uid, out var weapon, out _) || weapon == uid)
            return null;

        return GetWeaponClass(weapon);
    }

    /// <summary>Share of a blocked hit that ignores the guard: per class step above the guard's weapon.</summary>
    public static float ClassBypass(CombatWeaponClass? attacker, CombatWeaponClass? defender, float perStep)
    {
        if (attacker is not { } a || defender is not { } d || a <= d)
            return 0f;

        return Math.Clamp(((int) a - (int) d) * perStep, 0f, 1f);
    }

    public bool IsActiveEnergyBlade(EntityUid? weapon)
    {
        return weapon is { } w
               && HasComp<CombatEnergyBladeComponent>(w)
               && (!TryComp<ItemToggleComponent>(w, out var toggle) || _toggle.IsActivated((w, toggle)));
    }

    /// <summary>
    /// An active energy blade cuts through a guard, unless the guard is an active energy blade or an active energy shield.
    /// </summary>
    public bool PiercesGuard(EntityUid defender, EntityUid attacker, EntityUid weapon)
    {
        if (weapon == attacker || !IsActiveEnergyBlade(weapon))
            return false;

        if (_shield.HoldsActiveEnergyShield(defender))
            return false;

        return !_melee.TryGetWeapon(defender, out var guard, out _) || guard == defender || !IsActiveEnergyBlade(guard);
    }

    public bool HasMartialArt(EntityUid uid)
    {
        return TryComp<MartialArtsKnowledgeComponent>(uid, out var knowledge) && !knowledge.Blocked
            || HasComp<Content.Grit.Shared.MartialArts.KravMaga.KravMagaActiveComponent>(uid); // Corvinella
    }

    /// <summary>Nothing in the hands to block with. A held shield counts as armed.</summary>
    public bool IsBareHanded(EntityUid uid)
    {
        if (_shield.HoldsShield(uid))
            return false;

        return !_melee.TryGetWeapon(uid, out var weapon, out _) || weapon == uid;
    }

    /// <summary>Bare hands without a martial art (or an exoskeleton frame) against a weapon.</summary>
    public bool IsOutmatched(EntityUid defender, EntityUid attacker, EntityUid weapon)
    {
        return weapon != attacker && IsBareHanded(defender) && !HasMartialArt(defender) && !_exo.GuardsWithoutWeapon(defender);
    }

    public bool TryStartBlock(EntityUid uid, CombatBlockComponent? block = null)
    {
        if (!Resolve(uid, ref block, false) || block.Blocking || !CanBlock(uid))
            return false;

        var now = _timing.CurTime;

        // Anti-spam: a moment after the previous block ended. Refused silently.
        if (now < block.NextBlock)
            return false;

        // A broken guard has to recover a bit first.
        if (!_structure.CanRaiseGuard(uid))
            return false;

        block.Blocking = true;
        block.BlockStart = now;

        if (now >= block.NextParryReady)
        {
            block.ParryWindowEnd = now + block.ParryWindow;
            block.NextParryReady = now + block.ParryCooldown;
        }
        else
        {
            block.ParryWindowEnd = TimeSpan.Zero;
        }

        Dirty(uid, block);

        // Raising the guard interrupts your own wind-up: a feint, you may attack again right away.
        _windup.CancelWindup(uid, feint: true);

        _speed.RefreshMovementSpeedModifiers(uid);
        return true;
    }

    public void StopBlock(EntityUid uid, CombatBlockComponent? block = null)
    {
        if (!Resolve(uid, ref block, false) || !block.Blocking)
            return;

        block.Blocking = false;
        block.ParryWindowEnd = TimeSpan.Zero;
        // A guard that parried something comes back after ParryBlockCooldown (0.25 s by default); any other block waits BlockCooldown.
        block.NextBlock = block.LastParry >= block.BlockStart && block.LastParry != TimeSpan.Zero
            ? _timing.CurTime + block.ParryBlockCooldown
            : _timing.CurTime + block.BlockCooldown;
        Dirty(uid, block);
        _speed.RefreshMovementSpeedModifiers(uid);
    }

    public bool IsInFrontArc(EntityUid defender, EntityUid attacker, float arcDegrees)
    {
        if (arcDegrees >= 360f)
            return true;

        var (defPos, defRot) = _transform.GetWorldPositionRotation(defender);
        var attPos = _transform.GetWorldPosition(attacker);

        var toAttacker = attPos - defPos;
        if (toAttacker.LengthSquared() < 0.0001f)
            return true;

        var facing = defRot.ToWorldVec();
        var cos = Vector2.Dot(Vector2.Normalize(toAttacker), Vector2.Normalize(facing));
        var angle = MathF.Acos(Math.Clamp(cos, -1f, 1f)) * 180f / MathF.PI;
        return angle <= arcDegrees / 2f + 0.01f;
    }

    public void Stagger(EntityUid uid, TimeSpan duration)
    {
        var stagger = EnsureComp<CombatStaggeredComponent>(uid);
        var end = _timing.CurTime + duration;
        if (end > stagger.EndTime)
            stagger.EndTime = end;
        Dirty(uid, stagger);

        _windup.CancelWindup(uid);
        _speed.RefreshMovementSpeedModifiers(uid);
    }

    public bool IsParryFlashing(EntityUid uid, CombatBlockComponent? block = null)
    {
        if (!Resolve(uid, ref block, false) || block.LastParry == TimeSpan.Zero)
            return false;

        var now = _timing.CurTime;
        return now >= block.LastParry && now < block.LastParry + block.ParryFlashDuration;
    }

    #endregion

    private void OnShoveDefense(Entity<CombatBlockComponent> ent, ref CombatShoveDefenseEvent args)
    {
        var block = ent.Comp;
        if (args.Blocked || !block.Blocking || !CanBlock(ent) || !IsInFrontArc(ent, args.User, block.ArcDegrees))
            return;

        // The guard takes the shove's stamina damage into «Стойкость».
        var paidShare = 1f;
        var broken = false;
        if (HasComp<CombatStructureComponent>(ent) && args.StaminaDamage > 0f)
        {
            var cost = args.StaminaDamage * _structure.GetDrainMultiplier(ent);
            var paid = _structure.Drain(ent, cost, args.User, out broken);
            if (cost > 0f)
                paidShare = Math.Clamp(paid / cost, 0f, 1f);
        }

        if (broken)
        {
            StopBlock(ent, block);
            args.StaminaMultiplier *= 1f - paidShare;
            return;
        }

        args.Blocked = true;
        _audio.PlayPredicted(block.BlockSound, ent, args.User);
        _combatPopup.Popup(Loc.GetString("combat-block-popup"), ent);
    }

    private void OnDefense(Entity<CombatBlockComponent> ent, ref CombatMeleeDefenseEvent args)
    {
        var block = ent.Comp;
        if (!block.Blocking || args.Parried || args.Dodged || !CanBlock(ent))
            return;

        if (!IsInFrontArc(ent, args.User, block.ArcDegrees))
            return;

        var now = _timing.CurTime;
        var attacker = args.User;

        // An active energy blade cuts through a non-energy guard: no parry, no block, full damage.
        if (PiercesGuard(ent, attacker, args.Weapon))
        {
            _combatPopup.Popup(Loc.GetString("combat-energy-pierce-popup"), ent, PopupType.SmallCaution);
            return;
        }

        var outmatched = IsOutmatched(ent, attacker, args.Weapon);

        // Bare hands can't parry a weapon without a martial art; nobody parries lying down.
        if (now <= block.ParryWindowEnd && !outmatched && CanParryNow(ent))
        {
            args.Parried = true;
            args.DamageMultiplier = 0f;

            // One parry per window; a successful parry resets the parry cooldown (and the block one, see StopBlock).
            block.ParryWindowEnd = TimeSpan.Zero;
            block.LastParry = now;
            block.NextParryReady = now;
            block.NextBlock = now + block.ParryBlockCooldown;
            Dirty(ent);

            Stagger(attacker, block.ParryStagger);
            _stamina.TakeStaminaDamage(attacker, block.ParryStaminaDamage, source: ent, visual: false);

            // «Контратака»: the next attack within 3 s hits harder; at the weapon arm it disarms, a shove knocks down.
            ArmCounter(ent, block.ParryCounterBonus, attacker, args.Weapon != attacker ? args.Weapon : null);

            _audio.PlayPredicted(block.ParrySound, ent, attacker);
            _combatPopup.Popup(Loc.GetString("combat-parry-popup"), ent, PopupType.MediumCaution);
            _combatPopup.Popup(Loc.GetString("combat-parried-attacker-popup"), attacker, attacker, PopupType.SmallCaution);

            var parried = new CombatParriedEvent(ent, attacker, args.Weapon);
            RaiseLocalEvent(ent, ref parried);
            RaiseLocalEvent(attacker, ref parried);
            return;
        }

        args.Blocked = true;

        EntityUid? shield = null;
        float reduction;
        if (args.Weapon == attacker)
            reduction = block.UnarmedReduction;
        else if (outmatched)
            reduction = block.BareHandsWeaponReduction;
        else
            reduction = _shield.GetGuardReduction(ent, block.WeaponReduction, args.Damage, out shield);

        // A higher weapon class dominates: per class step above the guard's weapon a share of the hit ignores the block.
        if (args.Weapon != attacker && !outmatched)
            reduction *= 1f - ClassBypass(GetWeaponClass(args.Weapon), GetHeldWeaponClass(ent), _classBypassPerStep);

        reduction = Math.Clamp(reduction, 0f, 1f);

        // The block absorbs its share of the damage, but spends «Стойкость» on the WHOLE hit (more when already beaten up).
        // If it can't pay the full cost, it only absorbs that part, the guard breaks and the rest goes through.
        var total = args.Damage.GetTotal().Float();
        var absorbed = total * reduction;
        var broken = false;
        if (HasComp<CombatStructureComponent>(ent) && total > 0f)
        {
            var cost = total * _structure.GetDrainMultiplier(ent);
            var paid = _structure.Drain(ent, cost, attacker, out broken);
            if (cost > 0f)
                absorbed *= Math.Clamp(paid / cost, 0f, 1f);
        }

        var absorbedShare = total > 0f ? Math.Clamp(absorbed / total, 0f, 1f) : reduction;
        args.DamageMultiplier *= 1f - absorbedShare;

        // A shield takes what it absorbed, like its own blocking does.
        if (shield != null && absorbedShare > 0f && _net.IsServer)
            _damageable.ChangeDamage(shield.Value, args.Damage * absorbedShare);

        if (broken)
            StopBlock(ent, block);

        _audio.PlayPredicted(block.BlockSound, ent, attacker);
        if (!broken)
            _combatPopup.Popup(Loc.GetString("combat-block-popup"), ent);

        var blocked = new CombatHitBlockedEvent(ent, attacker, args.Weapon, absorbed);
        RaiseLocalEvent(ent, ref blocked);
        RaiseLocalEvent(attacker, ref blocked);
    }

    private void OnBlockerAttackAttempt(Entity<CombatBlockComponent> ent, ref AttackAttemptEvent args)
    {
        // Only melee attempts by the blocker itself.
        if (ent.Comp.Blocking && args.Uid == ent.Owner && args.Weapon != null)
            args.Cancel();
    }

    private void OnStaggeredAttackAttempt(Entity<CombatStaggeredComponent> ent, ref AttackAttemptEvent args)
    {
        if (args.Uid == ent.Owner && args.Weapon != null && ent.Comp.EndTime > _timing.CurTime)
            args.Cancel();
    }

    private void OnBlockerSpeed(Entity<CombatBlockComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.Blocking)
            args.ModifySpeed(ent.Comp.MoveSpeedModifier, ent.Comp.MoveSpeedModifier);
    }

    private void OnStaggeredSpeed(Entity<CombatStaggeredComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.EndTime > _timing.CurTime && ent.Comp.LifeStage < ComponentLifeStage.Stopping)
            args.ModifySpeed(ent.Comp.MoveSpeedModifier, ent.Comp.MoveSpeedModifier);
    }

    private void OnBlockState(Entity<CombatBlockComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _speed.RefreshMovementSpeedModifiers(ent.Owner);
    }

    private void OnStaggerState(Entity<CombatStaggeredComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _speed.RefreshMovementSpeedModifiers(ent.Owner);
    }

    private void OnStaggerStartup(Entity<CombatStaggeredComponent> ent, ref ComponentStartup args)
    {
        _speed.RefreshMovementSpeedModifiers(ent.Owner);
    }

    private void OnStaggerShutdown(Entity<CombatStaggeredComponent> ent, ref ComponentShutdown args)
    {
        _speed.RefreshMovementSpeedModifiers(ent.Owner);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;

        var blockers = EntityQueryEnumerator<CombatBlockComponent>();
        while (blockers.MoveNext(out var uid, out var block))
        {
            if (block.Blocking && !CanBlock(uid))
                StopBlock(uid, block);
        }

        if (_net.IsClient)
            return;

        var staggered = EntityQueryEnumerator<CombatStaggeredComponent>();
        while (staggered.MoveNext(out var uid, out var stagger))
        {
            if (stagger.EndTime <= now)
                RemCompDeferred<CombatStaggeredComponent>(uid);
        }
    }
}

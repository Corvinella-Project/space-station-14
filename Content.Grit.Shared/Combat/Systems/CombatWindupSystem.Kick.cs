// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.IdentityManagement;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.Grit.Shared.Combat.Systems;

// «Пинок» (its own key): a wound-up kick to the body, harder against someone lying down. Blocked and parried like a punch.
// A countering kick throws the victim back and stuns it; a kick right after lying down on purpose gets you up at once.
// «Удар щитом»: with a shield in hand the same key bashes with it instead: twice the cooldown and the knockback,
// extra «Стойкость» damage by the shield's size, and as a counter it knocks the victim down and out of its hands.
public sealed partial class CombatWindupSystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private CombatStructureSystem _structure = default!;

    private void InitializeKick()
    {
        SubscribeAllEvent<CombatKickRequestEvent>(OnKickRequest);
        SubscribeLocalEvent<CombatKickComponent, KnockDownAttemptEvent>(OnKnockDownAttempt, after: [typeof(SharedStunSystem)]);
    }

    private void OnKickRequest(CombatKickRequestEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { Valid: true } user || !CanSendCombatRequest(user) || !TryAcceptRequest(user))
            return;

        // Garbage coordinates drop the whole request.
        if (!TrySanitizeAim(user, GetReach(user), GetCoordinates(msg.Coordinates), out var coordinates))
            return;

        TryGetEntity(msg.Target, out var target);
        target = SanitizeTarget(user, user, target, selfAllowed: false, args.SenderSession);
        TryStartKick(user, coordinates, target);
    }

    /// <summary>
    /// Remembers when a mob lay down on purpose (no auto-stand, nothing dropped), for the kick from the floor.
    /// The soft crit, the pain crawl and the leg / joint traumas fall the same way (<c>TryKnockdown(autoStand: false, drop: false, force: true)</c>),
    /// but those are not a choice: they never arm the spring-up.
    /// </summary>
    private void OnKnockDownAttempt(Entity<CombatKickComponent> ent, ref KnockDownAttemptEvent args)
    {
        if (args.Cancelled || args.AutoStand || args.Drop || !CanSpringUp(ent))
            return;

        ent.Comp.LayDownTime = _timing.CurTime;
        Dirty(ent);
    }

    /// <summary>
    /// May this mob get up on its own right now, the way the stun system would let it? Alive and not in crit, not knocked down by someone
    /// (auto-stand) and nothing vetoes <see cref="StandUpAttemptEvent"/> (soft crit, pain crawl, shattered legs, sleep, a knockdown effect...).
    /// The wind-up of a kick must never stand up a mob the stun system keeps down.
    /// </summary>
    public bool CanSpringUp(EntityUid user)
    {
        if (TerminatingOrDeleted(user) || _mobState.IsIncapacitated(user))
            return false;

        if (TryComp<KnockedDownComponent>(user, out var knocked) && knocked.AutoStand)
            return false;

        var ev = new StandUpAttemptEvent(false);
        RaiseLocalEvent(user, ref ev);
        return !ev.Cancelled;
    }

    public bool CanKick(EntityUid user, EntityUid? target = null)
    {
        if (target == user)
            return false;

        if (!TryComp<CombatKickComponent>(user, out var kick)
            || !TryComp<MeleeWeaponComponent>(user, out var melee)
            || !HasComp<MeleeWindupComponent>(user)
            || HasComp<MeleeWindupExemptComponent>(user))
        {
            return false;
        }

        var now = _timing.CurTime;
        if (now < kick.NextKick || melee.NextAttack > now || IsWindingUp(user))
            return false;

        // One cooldown for punches, kicks and «Тяжёлая атака»; and no legs, no kick.
        if (now < GetSharedAttackReady(user) || !HasLegs(user))
            return false;

        if (!_combatMode.IsInCombatMode(user) || _mobState.IsIncapacitated(user))
            return false;

        // Blocking and staggered mobs can't attack.
        return _blocker.CanAttack(user, target, (user, melee));
    }

    public bool TryStartKick(EntityUid user, EntityCoordinates coordinates, EntityUid? target)
    {
        if (!CanKick(user, target))
            return false;

        var kick = Comp<CombatKickComponent>(user);
        var melee = Comp<MeleeWeaponComponent>(user);
        var windup = Comp<MeleeWindupComponent>(user);

        if (target == user)
            target = null;

        var now = _timing.CurTime;
        var duration = kick.Windup * GetWindupModifier(user, user, MeleeWindupKind.Kick);
        BeginWindup(user, user, windup, MeleeWindupKind.Kick, target, coordinates, duration);

        // Uses the normal attack interval of the fists too, but never ends before the kick lands.
        var interval = TimeSpan.FromSeconds(1f / MathF.Max(0.01f, _melee.GetAttackRate(user, user, melee)));
        var next = now + interval;
        melee.NextAttack = next > windup.WindupEnd ? next : windup.WindupEnd;
        DirtyField(user, melee, nameof(MeleeWeaponComponent.NextAttack));
        StartSharedAttackCooldown(user, melee.NextAttack);

        // Kick from the floor: lay down on purpose a moment ago -> you spring up. It stays a kick even with a shield.
        kick.PendingGroundKick = _standing.IsDown(user)
                                 && kick.LayDownTime > TimeSpan.Zero
                                 && now - kick.LayDownTime <= kick.GroundKickWindow
                                 && CanSpringUp(user);
        kick.PendingShieldBash = !kick.PendingGroundKick && _shield.TryGetBashShield(user, out _, out _);
        kick.NextKick = now + (kick.PendingShieldBash ? kick.Cooldown * kick.BashCooldownMultiplier : kick.Cooldown);
        Dirty(user, kick);

        PlayWindupSound(user, windup, 1f);
        return true;
    }

    /// <summary>The mob's base unarmed damage total as Blunt, more against a downed, critical or dead target.</summary>
    public DamageSpecifier GetKickDamage(EntityUid user, EntityUid? target, CombatKickComponent? kick = null, MeleeWeaponComponent? melee = null)
    {
        var damage = new DamageSpecifier();
        if (!Resolve(user, ref kick, ref melee, false))
            return damage;

        var total = melee.Damage.GetTotal() * kick.DamageMultiplier;
        if (target != null && IsLyingDown(target.Value))
            total *= kick.ProneMultiplier;

        if (total > FixedPoint2.Zero)
            damage.DamageDict[kick.DamageType] = total;

        return damage;
    }

    private bool IsLyingDown(EntityUid target)
    {
        return _standing.IsDown(target) || _mobState.IsCritical(target) || _mobState.IsDead(target);
    }

    private void StandUpNow(EntityUid user)
    {
        if (HasComp<KnockedDownComponent>(user))
        {
            _stun.CancelKnockdownDoAfter(user);
            RemComp<KnockedDownComponent>(user);
        }
        else if (_standing.IsDown(user))
        {
            _standing.Stand(user);
        }
    }

    private void ResolveKick(EntityUid user, MeleeWeaponComponent melee, EntityUid? target, EntityCoordinates coordinates, float assistDegrees)
    {
        if (!TryComp<CombatKickComponent>(user, out var kick))
            return;

        // Whatever happened during the wind-up (soft crit, a pain crawl, a knockdown by someone else): no spring-up then.
        var ground = kick.PendingGroundKick && CanSpringUp(user);
        var bash = kick.PendingShieldBash;
        if (kick.PendingGroundKick || bash)
        {
            kick.PendingGroundKick = false;
            kick.PendingShieldBash = false;
            Dirty(user, kick);
        }

        // The kick from the floor gets you up at once.
        if (ground)
            StandUpNow(user);

        // Dropped the shield while winding up: an ordinary kick.
        float bashStructure = 0f;
        if (bash && !_shield.TryGetBashShield(user, out _, out bashStructure))
            bash = false;

        // A kick is an attack too: it uses up (and can carry) the counter.
        var counter = BeginCounterSwing(user) > 0f;
        try
        {
            ResolveKickInner(user, kick, melee, target, coordinates, assistDegrees, ground, counter, bash, bashStructure);
        }
        finally
        {
            EndCounterSwing();
        }
    }

    private void ResolveKickInner(EntityUid user, CombatKickComponent kick, MeleeWeaponComponent melee, EntityUid? target,
        EntityCoordinates coordinates, float assistDegrees, bool ground, bool counter, bool bash, float bashStructure)
    {
        RemComp<PowerKnifeSeriesComponent>(user); // Corvinella - a kick between two power attacks ends the knife series

        if (target != null && !CanHitWindupTarget(user, user, melee, target.Value))
            target = null;

        target ??= FindAimAssistTarget(user, user, melee, coordinates, assistDegrees);

        if (target == null)
        {
            _melee.DoCombatLunge(user, user, melee, _transform.ToMapCoordinates(coordinates), miss: true);
            _audio.PlayPredicted(kick.MissSound, user, user);
            _adminLog.Add(LogType.MeleeHit, LogImpact.Low, $"{ToPrettyString(user):actor} kicked and missed");
            return;
        }

        var lunge = _transform.ToMapCoordinates(Transform(target.Value).Coordinates);
        var damage = GetKickDamage(user, target, kick, melee) * _exo.GetMeleeMultiplier(user, user); // Corvinella - exoskeleton

        // Blocked or parried like a punch.
        if (CheckCombatDefense(target.Value, user, user, damage, out var multiplier, out _, out var blocked))
        {
            _melee.DoCombatLunge(user, user, melee, lunge);
            return;
        }

        if (multiplier < 1f)
            damage *= multiplier;

        // A shield bash also batters the victim's «Стойкость», guarded or not.
        if (bash && bashStructure > 0f)
            _structure.Drain(target.Value, bashStructure, user, out _);

        damage = ApplyCombatMomentum(user, target.Value, damage);

        _melee.DoCombatLunge(user, user, melee, lunge);
        _interaction.DoContactInteraction(user, target);

        // What leaks through a guard hits the arms; a kick from the floor goes to the legs, otherwise to the body.
        TargetBodyPart? part;
        if (blocked)
            part = GetBlockLeakPart(target.Value) ?? KickPart(ground);
        else
        {
            // Arts can send the kick elsewhere («Головоруб»: into the head).
            var partEv = new CombatGetKickPartEvent(user, target.Value, ground, KickPart(ground));
            RaiseLocalEvent(user, ref partEv);
            part = partEv.Part;
        }

        if (_block.IsBlocking(target.Value))
            _shield.BeginGuardedHit(target.Value);

        bool dealt;
        DamageSpecifier result;
        try
        {
            // Corvinella - only the server damages the target: the attacker's client may only be guessing that it is still in reach.
            if (_net.IsServer)
            {
                dealt = _damageable.TryChangeDamage(target.Value, damage, out result, origin: user, targetPart: part, canMiss: false);
            }
            else
            {
                dealt = false;
                result = damage;
            }
        }
        finally
        {
            _shield.EndGuardedHit();
        }

        _audio.PlayPredicted(bash ? kick.BashHitSound : kick.HitSound, target.Value, user);

        if (dealt)
        {
            if (bash)
                ApplyBashEffects(user, target.Value, kick, multiplier, counter);
            else
                ApplyKickEffects(user, target.Value, kick, multiplier, counter);
        }

        // A clean kick is a combo step, like a punch (a guarded one isn't).
        if (!blocked)
            RaiseLocalEvent(user, new ComboAttackPerformedEvent(user, target.Value, user, ComboAttackType.Kick));

        _adminLog.Add(LogType.MeleeHit, LogImpact.Medium,
            $"{ToPrettyString(user):actor} {(bash ? "shield-bashed" : "kicked")} {ToPrettyString(target.Value):subject} and dealt {result.GetTotal():damage} damage");
    }

    private TargetBodyPart KickPart(bool ground)
    {
        if (!ground)
            return TargetBodyPart.Chest;

        return _net.IsServer && _random.Prob(0.5f) ? TargetBodyPart.RightLeg : TargetBodyPart.LeftLeg;
    }

    private void ApplyKickEffects(EntityUid user, EntityUid target, CombatKickComponent kick, float multiplier, bool counter)
    {
        if (counter)
        {
            // Countering kick: 3 tiles back and a short stun.
            ApplyCombatKnockback(user, target, kick.CounterKnockback * _exo.GetKnockbackMultiplier(user), 1f, exact: true);
            CombatStun(target, kick.CounterStun);
            RaiseCounterLanded(user, target);
            return;
        }

        ApplyCombatKnockback(user, target, kick.Knockback * _exo.GetKnockbackMultiplier(user), multiplier);
    }

    private void ApplyBashEffects(EntityUid user, EntityUid target, CombatKickComponent kick, float multiplier, bool counter)
    {
        if (counter)
        {
            // Countering bash: twice as far back, onto the floor, and whatever it held goes flying.
            ApplyCombatKnockback(user, target, kick.CounterKnockback * kick.BashKnockbackMultiplier * _exo.GetKnockbackMultiplier(user), 1f, exact: true);
            CombatKnockdown(target, kick.BashCounterKnockdown, drop: true);
            RaiseCounterLanded(user, target);
            _combatPopup.Popup(Loc.GetString("combat-shield-bash-counter-popup", ("target", Identity.Entity(target, EntityManager))),
                target, PopupType.MediumCaution);
            return;
        }

        ApplyCombatKnockback(user, target, kick.Knockback * kick.BashKnockbackMultiplier * _exo.GetKnockbackMultiplier(user), multiplier);
    }
}

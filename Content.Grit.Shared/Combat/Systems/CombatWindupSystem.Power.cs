// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Grit.Shared.Combat.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Map;

namespace Content.Grit.Shared.Combat.Systems;

// «Тяжёлая атака» (its own key): a long wind-up, +50 % damage and a stamina cost; parried, it leaves the attacker stunned.
// The stock heavy (wide) swing on the attack-alt key is untouched.
public sealed partial class CombatWindupSystem
{
    private EntityUid? _powerUser;
    private float _powerMultiplier = 1f;
    private TimeSpan _powerParriedStun;

    private void InitializePower()
    {
        SubscribeAllEvent<CombatPowerAttackRequestEvent>(OnPowerAttackRequest);
        SubscribeLocalEvent<ComboRecordAttackEvent>(OnComboRecordAttack);
    }

    /// <summary>A harm landed by «Тяжёлая атака» goes into the combo history (and its UI) as Heavy.</summary>
    private void OnComboRecordAttack(ref ComboRecordAttackEvent args)
    {
        if (args.Type == ComboAttackType.Harm && _powerUser == args.Performer)
            args.Type = ComboAttackType.Heavy;
    }

    private void OnPowerAttackRequest(CombatPowerAttackRequestEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { Valid: true } user || !CanSendCombatRequest(user) || !TryAcceptRequest(user))
            return;

        // Only what the user really holds (or its fists) swings.
        if (!_melee.TryGetWeapon(user, out var weaponUid, out _))
            return;

        // Garbage coordinates drop the whole request.
        if (!TrySanitizeAim(user, GetReach(weaponUid), GetCoordinates(msg.Coordinates), out var coordinates))
            return;

        // A deliberate click on yourself stays on yourself (a self-hit); anything else must be in reach.
        TryGetEntity(msg.Target, out var target);
        target = SanitizeTarget(user, weaponUid, target, selfAllowed: true, args.SenderSession);
        TryStartPowerAttack(user, coordinates, target);
    }

    public TimeSpan GetPowerWindup(EntityUid user, EntityUid weaponUid, MeleeWindupComponent windup)
    {
        var light = windup.LightWindup * windup.PowerWindupFactor;
        var duration = light > windup.PowerWindupMin ? light : windup.PowerWindupMin;
        return duration * GetWindupModifier(user, weaponUid, MeleeWindupKind.Power);
    }

    public bool CanPowerAttack(EntityUid user, out EntityUid weaponUid, out MeleeWeaponComponent? melee, out MeleeWindupComponent? windup)
    {
        windup = null;
        if (!_melee.TryGetWeapon(user, out weaponUid, out melee)
            || !TryComp(weaponUid, out windup)
            || HasComp<MeleeWindupExemptComponent>(user))
        {
            return false;
        }

        var now = _timing.CurTime;
        if (melee.NextAttack > now || IsWindingUp(user) || now < GetNextPowerAttack(user))
            return false;

        if (now < GetSharedAttackReady(user))
            return false;

        if (!_combatMode.IsInCombatMode(user) || _mobState.IsIncapacitated(user))
            return false;

        if (TryComp<StaminaComponent>(user, out var stamina)
            && (stamina.Critical || stamina.StaminaDamage + windup.PowerStaminaCost >= stamina.CritThreshold))
        {
            return false;
        }

        return _blocker.CanAttack(user, null, (weaponUid, melee));
    }

    public bool TryStartPowerAttack(EntityUid user, EntityCoordinates coordinates, EntityUid? target)
    {
        if (!CanPowerAttack(user, out var weaponUid, out var melee, out var windup) || melee == null || windup == null)
            return false;

        var now = _timing.CurTime;
        var duration = GetPowerWindup(user, weaponUid, windup);

        // A deliberate click on yourself stays on yourself (a self-hit), see ResolveLightWindup.
        BeginWindup(user, weaponUid, windup, MeleeWindupKind.Power, target, coordinates, duration);

        var interval = TimeSpan.FromSeconds(1f / MathF.Max(0.01f, _melee.GetAttackRate(weaponUid, user, melee)));
        var next = now + interval;
        melee.NextAttack = next > windup.WindupEnd ? next : windup.WindupEnd;
        melee.Attacking = true;
        DirtyField(weaponUid, melee, nameof(MeleeWeaponComponent.NextAttack));
        DirtyField(weaponUid, melee, nameof(MeleeWeaponComponent.Attacking));
        StartSharedAttackCooldown(user, melee.NextAttack);

        _stamina.TakeStaminaDamage(user, windup.PowerStaminaCost, visual: false, immediate: true);
        PlayWindupSound(user, windup, 0.8f);
        return true;
    }

    private void ResolvePowerWindup(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, MeleeWindupComponent windup,
        EntityUid? target, EntityCoordinates coordinates)
    {
        _powerUser = user;
        _powerMultiplier = windup.PowerDamageMultiplier;
        _powerParriedStun = windup.PowerParriedStun;
        try
        {
            ResolveLightWindup(user, weaponUid, weapon, target, coordinates, windup.AimAssistDegrees);
        }
        finally
        {
            _powerUser = null;
            _powerMultiplier = 1f;
        }
    }

    public TimeSpan GetNextPowerAttack(EntityUid user)
    {
        return TryComp<CombatPowerCooldownComponent>(user, out var cooldown) ? cooldown.NextPowerAttack : TimeSpan.Zero;
    }

    /// <summary>The cooldown counts from the end of the attack (landed or interrupted).</summary>
    private void StartPowerCooldown(EntityUid user, EntityUid weaponUid, MeleeWindupComponent windup)
    {
        var now = _timing.CurTime;
        var cooldown = EnsureComp<CombatPowerCooldownComponent>(user);
        cooldown.NextPowerAttack = now + windup.PowerCooldown;
        Dirty(user, cooldown);

        if (TryComp<MeleeWeaponComponent>(weaponUid, out var melee))
        {
            var next = now + TimeSpan.FromSeconds(1f / MathF.Max(0.01f, _melee.GetAttackRate(weaponUid, user, melee)));
            if (melee.NextAttack < next)
            {
                melee.NextAttack = next;
                DirtyField(weaponUid, melee, nameof(MeleeWeaponComponent.NextAttack));
            }

            // No kick / punch the instant it lands either.
            StartSharedAttackCooldown(user, next);
        }
    }

    /// <summary>
    /// Tests: when set, <see cref="IsResolvingPowerAttack"/> is true for that user. Cleared by the tests themselves.
    /// </summary>
    public EntityUid? ForcedPowerUser;

    /// <summary>True while the swing of the user that is being resolved is a «Тяжёлая атака».</summary>
    public bool IsResolvingPowerAttack(EntityUid user)
    {
        return _powerUser == user || ForcedPowerUser == user;
    }

    private float PowerFactor(EntityUid user)
    {
        return _powerUser == user ? _powerMultiplier : 1f;
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Combat;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared.Body.Part;
using Content.Shared.Inventory.Events;
using Content.Shared.Movement.Components;
using Robust.Shared.Timing;

namespace Content.Shared._Grit.Exoskeleton;

/// <summary>
/// Corvinella - the exoskeleton frame worn in its slot: gives the wearer its marker (read by the combat module:
/// «Стойкость», guard, dodge, kicks), scales melee damage and shove force, braces the bones of the covered parts
/// and replaces the footsteps.
/// </summary>
public sealed class ExoskeletonSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ExoskeletonFrameComponent, GotEquippedEvent>(OnEquipped);
        SubscribeLocalEvent<ExoskeletonFrameComponent, GotUnequippedEvent>(OnUnequipped);

        SubscribeLocalEvent<CombatMeleeDamageEvent>(OnMeleeDamage);
        SubscribeLocalEvent<CombatShoveCheckEvent>(OnShoveCheck);
        SubscribeLocalEvent<WoundableComponent, BeforeTraumaInducedEvent>(OnBeforeTrauma);
    }

    private void OnEquipped(Entity<ExoskeletonFrameComponent> ent, ref GotEquippedEvent args)
    {
        if (_timing.ApplyingState || args.Slot != ent.Comp.Slot)
            return;

        var wearer = EnsureComp<ExoskeletonWearerComponent>(args.Equipee);
        wearer.Frame = ent;
        wearer.WeaponDamageMultiplier = ent.Comp.WeaponDamageMultiplier;
        wearer.UnarmedDamageMultiplier = ent.Comp.UnarmedDamageMultiplier;
        wearer.KnockbackMultiplier = ent.Comp.KnockbackMultiplier;
        wearer.StructureBonus = ent.Comp.StructureBonus;
        wearer.GuardWithoutWeapon = ent.Comp.GuardWithoutWeapon;
        wearer.ForbidDodge = ent.Comp.ForbidDodge;
        wearer.BracedParts = new List<BodyPartType>(ent.Comp.BracedParts);

        if (ent.Comp.FootstepSound != null && !HasComp<FootstepModifierComponent>(args.Equipee))
        {
            var steps = AddComp<FootstepModifierComponent>(args.Equipee);
            steps.FootstepSoundCollection = ent.Comp.FootstepSound;
            Dirty(args.Equipee, steps);
            wearer.AddedFootsteps = true;
        }

        Dirty(args.Equipee, wearer);
    }

    private void OnUnequipped(Entity<ExoskeletonFrameComponent> ent, ref GotUnequippedEvent args)
    {
        if (_timing.ApplyingState
            || args.Slot != ent.Comp.Slot
            || !TryComp<ExoskeletonWearerComponent>(args.Equipee, out var wearer)
            || wearer.Frame != ent.Owner)
            return;

        if (wearer.AddedFootsteps)
            RemComp<FootstepModifierComponent>(args.Equipee);

        RemComp<ExoskeletonWearerComponent>(args.Equipee);
    }

    #region API

    /// <summary>Melee damage multiplier of the wearer: <paramref name="weapon"/> == <paramref name="user"/> is unarmed.</summary>
    public float GetMeleeMultiplier(EntityUid user, EntityUid weapon)
    {
        if (!TryComp<ExoskeletonWearerComponent>(user, out var wearer))
            return 1f;

        return weapon == user ? wearer.UnarmedDamageMultiplier : wearer.WeaponDamageMultiplier;
    }

    public float GetKnockbackMultiplier(EntityUid user)
    {
        return CompOrNull<ExoskeletonWearerComponent>(user)?.KnockbackMultiplier ?? 1f;
    }

    public float GetStructureBonus(EntityUid uid)
    {
        return CompOrNull<ExoskeletonWearerComponent>(uid)?.StructureBonus ?? 0f;
    }

    public bool GuardsWithoutWeapon(EntityUid uid)
    {
        return CompOrNull<ExoskeletonWearerComponent>(uid)?.GuardWithoutWeapon ?? false;
    }

    public bool ForbidsDodge(EntityUid uid)
    {
        return CompOrNull<ExoskeletonWearerComponent>(uid)?.ForbidDodge ?? false;
    }

    /// <summary>The frame holds the bones of this part of <paramref name="body"/> (no fractures, no dislocations).</summary>
    public bool IsBraced(EntityUid? body, BodyPartType part)
    {
        return body != null
            && TryComp<ExoskeletonWearerComponent>(body, out var wearer)
            && wearer.BracedParts.Contains(part);
    }

    #endregion

    private void OnMeleeDamage(ref CombatMeleeDamageEvent args)
    {
        var multiplier = GetMeleeMultiplier(args.User, args.Weapon);
        if (multiplier != 1f)
            args.Damage = args.Damage * multiplier;
    }

    private void OnShoveCheck(ref CombatShoveCheckEvent args)
    {
        args.ForceMultiplier *= GetKnockbackMultiplier(args.User);
    }

    private void OnBeforeTrauma(Entity<WoundableComponent> ent, ref BeforeTraumaInducedEvent args)
    {
        if (args.Cancelled
            || args.TraumaType != TraumaSystem.BoneDamage
            || !TryComp<BodyPartComponent>(ent, out var part)
            || !IsBraced(part.Body, part.PartType))
            return;

        args.Cancelled = true;
    }
}

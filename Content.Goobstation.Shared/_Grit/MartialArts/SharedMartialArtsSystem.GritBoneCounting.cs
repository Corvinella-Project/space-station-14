// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared._Grit.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Armor;
using Content.Shared.Body.Part;
using Content.Shared.Damage;
using Content.Shared.Hands.Components;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Interaction.Events;
using Robust.Shared.Utility;

namespace Content.Goobstation.Shared.MartialArts;

/// <summary>
/// Corvinella - the bone-counting manual (<see cref="MartialArtsForms.GritBoneCounting"/>).
/// </summary>
public abstract partial class SharedMartialArtsSystem
{
    [Dependency] private SpecialTraumaSystem _gritTraumas = default!;
    [Dependency] private OrdinaryDamageTraumaSystem _gritOrdinaryTraumas = default!;

    private const string GritBlunt = "Blunt";

    private void InitializeGritBoneCounting()
    {
        SubscribeLocalEvent<CanPerformComboComponent, GritRibCrusherPerformedEvent>(OnGritRibCrusher);
        SubscribeLocalEvent<CanPerformComboComponent, GritJointBreakerPerformedEvent>(OnGritJointBreaker);
        SubscribeLocalEvent<CanPerformComboComponent, GritBoneSeekerPerformedEvent>(OnGritBoneSeeker);
        SubscribeLocalEvent<GrantGritBoneCountingComponent, UseInHandEvent>(OnGrantCQCUse);
    }

    private void OnGritRibCrusher(Entity<CanPerformComboComponent> ent, ref GritRibCrusherPerformedEvent args)
    {
        if (!_proto.TryIndex(ent.Comp.BeingPerformed, out var proto)
            || !TryUseMartialArt(ent, proto, out var target, out _))
            return;

        // The bone state counts as it was before the combo's own damage.
        var chest = _body.GetBodyChildrenOfType(target, BodyPartType.Chest).FirstOrNull();
        var wasBroken = chest != null && _gritTraumas.GetBoneSeverity(chest.Value.Id) == BoneSeverity.Broken;

        // The damage of the combo itself doesn't roll the chances of ordinary damage: the combo has its own.
        // Restore the previous value: forcing it off would turn ordinary rolls on in tests (and mid-combo) after every fire.
        var suppressRolls = _gritOrdinaryTraumas.SuppressRolls;
        _gritOrdinaryTraumas.SuppressRolls = true;
        try
        {
            DoDamage(ent, target, proto.DamageType, proto.ExtraDamage, out _, TargetBodyPart.Chest);
        }
        finally
        {
            _gritOrdinaryTraumas.SuppressRolls = suppressRolls;
        }

        // Knock the air out of the lungs: the block stacks.
        var blocked = EnsureComp<KravMagaBlockedBreathingComponent>(target);
        var now = _timing.CurTime;
        blocked.BlockedTime = (blocked.BlockedTime > now ? blocked.BlockedTime : now) + args.BreathBlockTime;

        if (!GritHasChestArmor(target))
        {
            _stamina.TakeStaminaDamage(target, proto.StaminaDamage);
            _movementMod.TryUpdateMovementSpeedModDuration(target,
                MartsGenericSlow,
                args.SlowdownTime,
                args.SpeedModifier,
                args.SpeedModifier);
        }

        if (wasBroken && _netManager.IsServer)
            _gritTraumas.TryAddTrauma(chest!.Value.Id, SpecialTrauma.BrokenRibs, playSound: false);

        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, proto.ID);
        ent.Comp.LastAttacks.Clear();
    }

    /// <summary>
    /// «перелом сустава»: everything depends on the part the last hit is aimed at (the attacker's target selector).
    /// Chest, groin, head - only the extra damage. Arm, hand, leg, foot - more damage, a hand drops what it holds, a
    /// broken bone gets a shattered joint.
    /// </summary>
    private void OnGritJointBreaker(Entity<CanPerformComboComponent> ent, ref GritJointBreakerPerformedEvent args)
    {
        if (!_proto.TryIndex(ent.Comp.BeingPerformed, out var proto)
            || !TryUseMartialArt(ent, proto, out var target, out _))
            return;

        var aimed = CompOrNull<TargetingComponent>(ent)?.Target ?? TargetBodyPart.Chest;
        var (partType, symmetry) = _body.ConvertTargetBodyPart(aimed);
        var limb = partType is BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot;

        // The bone state counts as it was before the combo's own damage.
        EntityUid? part = null;
        foreach (var (id, _) in _body.GetBodyChildrenOfType(target, partType, symmetry: symmetry))
        {
            part = id;
            break;
        }

        var wasBroken = limb && part != null && _gritTraumas.GetBoneSeverity(part.Value) == BoneSeverity.Broken;

        var amount = proto.ExtraDamage + (limb ? args.LimbExtraDamage : 0f);
        GritDoDamage(ent, target, proto.DamageType, amount, aimed);

        if (partType == BodyPartType.Hand && _netManager.IsServer)
            GritDisarmHand(target, symmetry);

        if (wasBroken && _netManager.IsServer)
            _gritTraumas.TryAddTrauma(part!.Value, SpecialTrauma.ShatteredJoint);

        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, proto.ID);
        ent.Comp.LastAttacks.Clear();
    }

    /// <summary>
    /// «искатель костей»: extra blunt and stamina damage to the targeted part and more of both for every broken bone of
    /// the victim's body; if the bone of the targeted part itself is broken, also a chance to crumble the bones of the part.
    /// </summary>
    private void OnGritBoneSeeker(Entity<CanPerformComboComponent> ent, ref GritBoneSeekerPerformedEvent args)
    {
        if (!_proto.TryIndex(ent.Comp.BeingPerformed, out var proto)
            || !TryUseMartialArt(ent, proto, out var target, out _))
            return;

        var aimed = CompOrNull<TargetingComponent>(ent)?.Target ?? TargetBodyPart.Chest;
        var (partType, symmetry) = _body.ConvertTargetBodyPart(aimed);

        // The bone state counts as it was before the combo's own damage.
        EntityUid? part = null;
        foreach (var (id, _) in _body.GetBodyChildrenOfType(target, partType, symmetry: symmetry))
        {
            part = id;
            break;
        }

        var wasBroken = part != null && _gritTraumas.GetBoneSeverity(part.Value) == BoneSeverity.Broken;
        // Corvinella - the seeker finds every broken bone of the victim, wherever the hit lands (it used to count them
        // only when the very bone of the aimed part was broken, so a hit on a whole bone showed no bonus at all).
        var broken = wasBroken || !args.BonusNeedsBrokenAimedBone ? _gritTraumas.CountBrokenBones(target) : 0;

        GritDoDamage(ent, target, proto.DamageType, proto.ExtraDamage + args.DamagePerBrokenBone * broken, aimed);
        _stamina.TakeStaminaDamage(target, proto.StaminaDamage + args.StaminaPerBrokenBone * broken);

        if (wasBroken && _netManager.IsServer && _gritTraumas.Roll(args.CrumbleChance))
            _gritTraumas.TryAddTrauma(part!.Value, SpecialTrauma.CrumbledBones);

        _audio.PlayPvs(args.Sound, target);
        ComboPopup(ent, target, proto.ID);
        ent.Comp.LastAttacks.Clear();
    }

    /// <summary>
    /// Like <see cref="DoDamage"/>, but the hit always lands on the given part.
    /// </summary>
    private void GritDoDamage(EntityUid ent, EntityUid target, string damageType, float amount, TargetBodyPart part)
    {
        var damage = new DamageSpecifier();
        damage.DamageDict.Add(damageType, amount);
        if (TryComp(ent, out MartialArtModifiersComponent? modifiers))
        {
            var (mult, mod) = GetMultiplierModifier((ent, modifiers), MartialArtModifierType.Damage, false);
            damage = DamageSpecifier.ApplyModifierSet(damage, GetDamageModifierSet(damage, mult, mod));
        }

        // The damage of the combo itself doesn't roll the chances of ordinary damage: the combo has its own.
        var suppressRolls = _gritOrdinaryTraumas.SuppressRolls;
        _gritOrdinaryTraumas.SuppressRolls = true;
        try
        {
            _damageable.TryChangeDamage(target, damage, origin: ent, targetPart: part, canMiss: false);
        }
        finally
        {
            _gritOrdinaryTraumas.SuppressRolls = suppressRolls;
        }
    }

    /// <summary>
    /// Knocks the item out of the hand on the given side.
    /// </summary>
    private void GritDisarmHand(EntityUid target, BodyPartSymmetry symmetry)
    {
        var location = symmetry switch
        {
            BodyPartSymmetry.Left => HandLocation.Left,
            BodyPartSymmetry.Right => HandLocation.Right,
            _ => HandLocation.Middle,
        };

        foreach (var handId in _hands.EnumerateHands(target))
        {
            if (!_hands.TryGetHand(target, handId, out var hand)
                || hand.Value.Location != location
                || !_hands.TryGetHeldItem(target, handId, out var held)
                || HasComp<VirtualItemComponent>(held))
                continue;

            _hands.TryDrop(target, handId, checkActionBlocker: false);
        }
    }

    /// <summary>
    /// True if something worn covers the chest and reduces blunt damage.
    /// </summary>
    private bool GritHasChestArmor(EntityUid target)
    {
        if (!_inventory.TryGetSlots(target, out var slots))
            return false;

        foreach (var slot in slots)
        {
            if (!_inventory.TryGetSlotEntity(target, slot.Name, out var worn)
                || !TryComp<ArmorComponent>(worn, out var armor)
                || !armor.ArmorCoverage.Contains(BodyPartType.Chest))
                continue;

            var modifiers = armor.Modifiers;
            if (modifiers.Coefficients.TryGetValue(GritBlunt, out var coeff) && coeff < 1f
                || modifiers.FlatReduction.TryGetValue(GritBlunt, out var flat) && flat > 0f)
                return true;
        }

        return false;
    }
}

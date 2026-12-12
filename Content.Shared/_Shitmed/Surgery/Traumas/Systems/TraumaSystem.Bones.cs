// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Movement; // Corvinella
using Content.Shared._Shitmed.DoAfter;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Weapons.Melee.Events;
using Content.Shared._Shitmed.Weapons.Ranged.Events;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Damage.Components; // Corvinella
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Bed.Sleep;
using Content.Shared.Movement.Components;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Robust.Shared.Audio;
using Robust.Shared.Utility;
using System.Linq;

namespace Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;

public partial class TraumaSystem
{
    private void InitBones()
    {
        SubscribeLocalEvent<BoneComponent, BoneSeverityChangedEvent>(OnBoneSeverityChanged);
        SubscribeLocalEvent<BoneComponent, BoneIntegrityChangedEvent>(OnBoneIntegrityChanged);
        SubscribeLocalEvent<BoneComponent, GetDoAfterDelayMultiplierEvent>(OnGetDoAfterDelayMultiplier);
        SubscribeLocalEvent<BoneComponent, AttemptHandsMeleeEvent>(OnAttemptHandsMelee);
        SubscribeLocalEvent<BoneComponent, AttemptHandsShootEvent>(OnAttemptHandsShoot);
    }

    #region Event Handling

    private void OnBoneSeverityChanged(Entity<BoneComponent> bone, ref BoneSeverityChangedEvent args)
    {
        if (bone.Comp.BoneWoundable == null
            || args.NewSeverity < args.OldSeverity)
            return;

        var bodyComp = Comp<BodyPartComponent>(bone.Comp.BoneWoundable.Value);

        if (!bodyComp.Body.HasValue)
            return;

        var part = bodyComp.ParentSlot is null
            ? bodyComp.PartType.ToString().ToLower()
            : bodyComp.ParentSlot.Value.Id;

        _popup.PopupClient(Loc.GetString($"popup-trauma-BoneDamage-{args.NewSeverity.ToString()}", ("part", part)),
            bodyComp.Body.Value,
            PopupType.SmallCaution);

        var volumeFloat = args.NewSeverity switch
        {
            BoneSeverity.Damaged => -8f,
            BoneSeverity.Cracked => 1f,
            BoneSeverity.Broken => 6f,
            _ => 0f,
        };

        _audio.PlayPvs(bone.Comp.BoneBreakSound, bodyComp.Body.Value, AudioParams.Default.WithVolume(volumeFloat));
    }

    private void OnBoneIntegrityChanged(Entity<BoneComponent> bone, ref BoneIntegrityChangedEvent args)
    {
        if (bone.Comp.BoneWoundable == null)
            return;

        var bodyComp = Comp<BodyPartComponent>(bone.Comp.BoneWoundable.Value);
        if (!bodyComp.Body.HasValue)
            return;

        if (args.NewIntegrity == bone.Comp.IntegrityCap)
        {
            if (bodyComp.PartType == BodyPartType.Hand)
                _virtual.DeleteInHandsMatching(bodyComp.Body.Value, bone);

            if (TryGetWoundableTrauma(bone.Comp.BoneWoundable.Value, out var traumas, BoneDamage))
                foreach (var trauma in traumas.Where(trauma => trauma.Comp.TraumaTarget == bone))
                    RemoveTrauma(trauma);
        }

        switch (bodyComp.PartType)
        {
            case BodyPartType.Leg:
            case BodyPartType.Foot:
                ProcessLegsState(bodyComp.Body.Value);

                break;
        }
    }

    private void OnGetDoAfterDelayMultiplier(Entity<BoneComponent> bone, ref GetDoAfterDelayMultiplierEvent args)
    {
        args.Multiplier *= bone.Comp.BoneSeverity switch
        {
            BoneSeverity.Damaged => 1.09f,
            BoneSeverity.Cracked => 1.19f,
            BoneSeverity.Broken => 1.33f,
            _ => 1f,
        };
    }

    private void OnAttemptHandsMelee(Entity<BoneComponent> bone, ref AttemptHandsMeleeEvent args)
    {
        var odds = bone.Comp.BoneSeverity switch
        {
            BoneSeverity.Cracked => 0.10f,
            BoneSeverity.Broken => 0.25f,
            _ => 0f,
        };

        if (odds == 0f
            || args.Handled
            || bone.Comp.BoneWoundable is null
            || !TryComp(bone.Comp.BoneWoundable.Value, out BodyPartComponent? bodyPart)
            || bodyPart.Body is not { } body)
            return;

        if (_wound.TryFumble("arm-fumble", new SoundPathSpecifier("/Audio/Effects/slip.ogg"), body, odds))
        {
            args.Handled = true;
            args.Cancel();
        }
    }

    private void OnAttemptHandsShoot(Entity<BoneComponent> bone, ref AttemptHandsShootEvent args)
    {
        var odds = bone.Comp.BoneSeverity switch
        {
            BoneSeverity.Cracked => 0.10f,
            BoneSeverity.Broken => 0.25f,
            _ => 0f,
        };

        if (odds == 0f
            || args.Handled
            || bone.Comp.BoneWoundable is null
            || !TryComp(bone.Comp.BoneWoundable.Value, out BodyPartComponent? bodyPart)
            || bodyPart.Body is not { } body)
            return;

        if (_wound.TryFumble("arm-fumble", new SoundPathSpecifier("/Audio/Effects/slip.ogg"), body, odds))
            args.Handled = true;
    }

    #endregion

    #region Public API

    public bool ApplyDamageToBone(EntityUid bone, FixedPoint2 severity, BoneComponent? boneComp = null)
    {
        if (severity == 0
            || !Resolve(bone, ref boneComp))
            return false;

        var newIntegrity = FixedPoint2.Clamp(boneComp.BoneIntegrity - severity, 0, boneComp.IntegrityCap);
        if (boneComp.BoneIntegrity == newIntegrity)
            return false;

        var ev = new BoneIntegrityChangedEvent((bone, boneComp), boneComp.BoneIntegrity, newIntegrity);
        RaiseLocalEvent(bone, ref ev);

        boneComp.BoneIntegrity = newIntegrity;
        CheckBoneSeverity(bone, boneComp);

        Dirty(bone, boneComp);
        return true;
    }

    public bool ApplyBoneTrauma(
        EntityUid boneEnt,
        Entity<WoundableComponent> woundable,
        Entity<TraumaInflicterComponent> inflicter,
        FixedPoint2 inflicterSeverity,
        BoneComponent? boneComp = null)
    {
        if (!Resolve(boneEnt, ref boneComp))
            return false;

        if (_net.IsServer)
            AddTrauma(boneEnt, woundable, inflicter, BoneDamage, inflicterSeverity);

        ApplyDamageToBone(boneEnt, inflicterSeverity, boneComp);

        return true;
    }

    public bool SetBoneIntegrity(EntityUid bone, FixedPoint2 integrity, BoneComponent? boneComp = null)
    {
        if (!Resolve(bone, ref boneComp))
            return false;

        var newIntegrity = FixedPoint2.Clamp(integrity, 0, boneComp.IntegrityCap);
        if (boneComp.BoneIntegrity == newIntegrity)
            return false;

        var ev = new BoneIntegrityChangedEvent((bone, boneComp), boneComp.BoneIntegrity, newIntegrity);
        RaiseLocalEvent(bone, ref ev);

        boneComp.BoneIntegrity = newIntegrity;
        CheckBoneSeverity(bone, boneComp);

        Dirty(bone, boneComp);
        return true;
    }

    /// <summary>
    /// Updates the broken bones alert for a body based on its current bone state
    /// </summary>
    public void UpdateBodyBoneAlert(EntityUid body, BodyComponent? bodyComp = null)
    {
        if (!Resolve(body, ref bodyComp))
            return;

        bool hasBrokenBones = false;

        var rootPart = bodyComp.RootContainer?.ContainedEntity;
        if (rootPart.HasValue)
        {
            foreach (var (_, woundable) in _wound.GetAllWoundableChildren(rootPart.Value))
            {
                if (woundable.Bone == null)
                    continue;

                foreach (var boneEntity in woundable.Bone.ContainedEntities)
                {
                    if (!TryComp(boneEntity, out BoneComponent? boneComp))
                        continue;

                    if (boneComp.BoneSeverity == BoneSeverity.Broken)
                    {
                        hasBrokenBones = true;
                        break;
                    }
                }

                if (hasBrokenBones)
                    break;
            }
        }

        // Update the alert based on whether any bones are broken
        if (hasBrokenBones)
            _alert.ShowAlert(body, _brokenBonesAlertId);
        else
            _alert.ClearAlert(body, _brokenBonesAlertId);
    }

    #endregion

    #region Private API

    private void CheckBoneSeverity(EntityUid bone, BoneComponent boneComp)
    {
        var nearestSeverity = boneComp.BoneSeverity;

        foreach (var (severity, value) in BoneThresholds)
        {
            if (boneComp.BoneIntegrity < value)
                continue;

            nearestSeverity = severity;
            break;
        }

        if (nearestSeverity != boneComp.BoneSeverity)
        {
            var ev = new BoneSeverityChangedEvent((bone, boneComp), boneComp.BoneSeverity, nearestSeverity);
            RaiseLocalEvent(bone, ref ev, true);
        }

        var severityChanged = boneComp.BoneSeverity != nearestSeverity; // Corvinella
        boneComp.BoneSeverity = nearestSeverity;
        Dirty(bone, boneComp);

        // Corvinella - the bone events above fire before the severity is stored: count the leg speed again with the new one.
        if (severityChanged
            && boneComp.BoneWoundable != null
            && TryComp<BodyPartComponent>(boneComp.BoneWoundable.Value, out var legPart)
            && legPart.PartType is BodyPartType.Leg or BodyPartType.Foot
            && legPart.Body is { } legBody)
            ProcessLegsState(legBody);

        if (boneComp.BoneWoundable != null
            && TryComp<BodyPartComponent>(boneComp.BoneWoundable.Value, out var bodyPartComp)
            && bodyPartComp.Body is { } body)
            UpdateBodyBoneAlert(body);
    }


    // Corvinella-start
    /// <summary>
    /// Recounts the leg speed from the bones (e.g. after <see cref="IgnoreSlowOnDamageComponent"/> was added or removed).
    /// Does nothing unless every leg has a bone, like the bone events themselves.
    /// </summary>
    public void RefreshLegsState(EntityUid body, BodyComponent? bodyComp = null)
    {
        if (!Resolve(body, ref bodyComp, false) || bodyComp.RequiredLegs <= 0 || bodyComp.LegEntities.Count == 0)
            return;

        foreach (var leg in bodyComp.LegEntities)
        {
            if (!TryComp<WoundableComponent>(leg, out var woundable)
                || !HasComp<BoneComponent>(woundable.Bone.ContainedEntities.FirstOrNull()))
                return;
        }

        ProcessLegsState(body, bodyComp);
    }
    // Corvinella-end

    private void ProcessLegsState(EntityUid body, BodyComponent? bodyComp = null)
    {
        if (!Resolve(body, ref bodyComp) || bodyComp.RequiredLegs <= 0)
            return;

        // Corvinella - damage doesn't slow this body: fractured bones count as whole (a missing foot still does).
        var ignoreDamage = HasComp<IgnoreSlowOnDamageComponent>(body);

        // Corvinella-start - every leg multiplies the speed the body has (one broken leg of two: x0.5, both: x0.25,
        // never 0 from adding up); a missing leg counts as a broken one.
        var baseWalk = 0f;
        var baseSprint = 0f;
        var baseAcceleration = 0f;
        var present = 0;
        var factor = 1f;

        foreach (var legEntity in bodyComp.LegEntities)
        {
            if (!TryComp<MovementBodyPartComponent>(legEntity, out var movement))
                continue;

            present++;
            baseWalk += movement.WalkSpeed;
            baseSprint += movement.SprintSpeed;
            baseAcceleration += movement.Acceleration;

            // How well this leg works: the foot penalty times the leg bone.
            var contribution = 1f;
            var footEnt =
                _body.GetBodyChildrenOfType(body,
                        BodyPartType.Foot,
                        symmetry: Comp<BodyPartComponent>(legEntity).Symmetry)
                    .FirstOrNull();

            if (footEnt != null)
            {
                if (TryComp<WoundableComponent>(footEnt.Value.Id, out var footWoundable)
                    && TryComp<BoneComponent>(footWoundable.Bone.ContainedEntities.FirstOrNull(), out var footBone))
                {
                    contribution = ignoreDamage ? 1f : footBone.BoneSeverity switch // Corvinella - ignoreDamage
                    {
                        BoneSeverity.Damaged => 0.77f,
                        BoneSeverity.Cracked => 0.66f,
                        BoneSeverity.Broken => 0.55f,
                        _ => contribution,
                    };
                }
            }
            else
            {
                // You are supposed to have one
                contribution = 0.44f;
            }

            if (!ignoreDamage
                && TryComp<WoundableComponent>(legEntity, out var legWoundable)
                && TryComp<BoneComponent>(legWoundable.Bone.ContainedEntities.FirstOrNull(), out var boneComp))
            {
                contribution *= boneComp.BoneSeverity switch
                {
                    BoneSeverity.Cracked => 1f / 2f,
                    BoneSeverity.Damaged => 1f / 1.6f,
                    BoneSeverity.Normal => 1f,
                    _ => 0f, // Broken
                };
            }

            factor *= LegSpeedRules.LegFactor(contribution, bodyComp.RequiredLegs);
        }

        factor *= LegSpeedRules.MissingLegsFactor(bodyComp.RequiredLegs - present, bodyComp.RequiredLegs);

        var walkSpeed = (present > 0 ? baseWalk / present : LegSpeedRules.DefaultWalk) * factor;
        var sprintSpeed = (present > 0 ? baseSprint / present : LegSpeedRules.DefaultSprint) * factor;
        var acceleration = (present > 0 ? baseAcceleration / present : LegSpeedRules.DefaultAcceleration) * factor;
        // Corvinella-end

        _movementSpeed.ChangeBaseSpeed(body, walkSpeed, sprintSpeed, acceleration);

        if (factor < LegSpeedRules.ForceDownFactor) // Corvinella - was walkSpeed < rawWalkSpeed / 3.4
            _standing.Down(body);
        else if (_standing.IsDown(body)
            && !HasComp<KnockedDownComponent>(body)
            && !HasComp<SleepingComponent>(body)
            && !_mobState.IsIncapacitated(body))
            _standing.Stand(body);
    }

    #endregion
}

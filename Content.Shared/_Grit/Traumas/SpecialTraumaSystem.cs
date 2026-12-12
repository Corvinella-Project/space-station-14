// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Damage.Components;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.DoAfter;
using Content.Shared._Shitmed.Medical.HealthAnalyzer;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared._Shitmed.Medical.Surgery.Tools;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Events;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.IdentityManagement;
using Content.Shared.Movement.Systems;
using Content.Shared.Nutrition;
using Content.Shared.Popups;
using Content.Shared.Speech;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Melee;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Utility;

using Content.Shared.Rejuvenate;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Content.Shared.Stunnable;

namespace Content.Shared._Grit.Traumas;

/// <summary>
/// Corvinella - special traumas: dislocations (jaw, arms, hands, legs, feet), the cut throat and internal bleeding.
/// <list type="bullet">
/// <item>Dislocated jaw: <see cref="JawChance"/> when the head bone reaches its first damage stage (Damaged).
/// Eating takes <see cref="JawEatingDelayMultiplier"/> times longer, every bite hurts (+<see cref="BitePain"/>).</item>
/// <item>Dislocated arm / hand / leg / foot: <see cref="LimbDislocationChance"/> when the bone of the part reaches its
/// second damage stage (Cracked). Arm - its hand is blocked; hand - +<see cref="HandDoAfterPenalty"/> do-after time
/// per hand (additive); leg / foot - slower movement.</item>
/// <item>Internal bleeding: <see cref="BoneBleedChance"/> when a bone breaks (Broken), <see cref="OrganBleedChance"/>
/// when an organ drops to <see cref="OrganBleedThreshold"/> (40%) integrity or lower, always when an organ is destroyed. On the part
/// where it happened.</item>
/// <item>Cut throat: from a knife attack during a suffocating grab (Goobstation grab, see the
/// <c>NeckCutGrabSystem</c>).</item>
/// </list>
/// The traumas are treated through the surgery menu: dislocations and cauterizing the throat are crude surgeries
/// that work on a standing patient and on yourself, the rest needs a real operation.
/// </summary>
public sealed class SpecialTraumaSystem : EntitySystem
{
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;
    [Dependency] private readonly BodyPainSystem _pain = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;
    [Dependency] private readonly DamageableSystem _damageable = default!;
    [Dependency] private readonly SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedSurgerySystem _surgery = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly StatusEffectsSystem _statusEffects = default!;
    [Dependency] private readonly Content.Shared._Grit.Exoskeleton.ExoskeletonSystem _exo = default!; // Corvinella - «шкуродёр»

    public const float JawChance = 0.3f;
    public const float LimbDislocationChance = 0.3f;
    public const float BoneBleedChance = 0.2f;
    public const float OrganBleedChance = 0.4f;
    public const float OrganDestroyedBleedChance = 1f;

    /// <summary>
    /// Organ integrity fraction (of its cap) that rolls <see cref="OrganBleedChance"/> when crossed downwards.
    /// </summary>
    public const float OrganBleedThreshold = 0.4f;

    public const float JawEatingDelayMultiplier = 2f;
    public static readonly FixedPoint2 BitePain = 1;
    public static readonly TimeSpan BitePainDuration = TimeSpan.FromSeconds(60);

    /// <summary>
    /// How long the pain of a crude treatment takes to fade.
    /// </summary>
    public static readonly TimeSpan TreatmentPainDuration = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Extra do-after time per dislocated hand (0.5 = +50%), additive: one hand x1.5, both hands x2.
    /// </summary>
    public const float HandDoAfterPenalty = 0.5f;

    /// <summary>
    /// Movement speed lost per dislocated leg / foot (5% each), each one multiplies the current speed: all four make x0.95^4.
    /// </summary>
    public const float LegSlowdown = 0.05f;
    public const float FootSlowdown = 0.05f;

    /// <summary>
    /// Bleeding (BleedAmount) of a cut throat: the maximum of the bloodstream (topped up every second).
    /// </summary>
    public const float NeckCutBleeding = 10f;

    /// <summary>
    /// Bleeding (BleedAmount) of every internal bleeding.
    /// </summary>
    public const float InternalBleeding = 1.5f;

    private static readonly ProtoId<DamageTypePrototype> Heat = "Heat";

    /// <summary>
    /// Broken ribs: breathing is this many times faster (+20%).
    /// </summary>
    public const float RibsBreathRate = 1.2f;

    /// <summary>
    /// Broken ribs: general pain of every breath (fades over <see cref="RibsBreathPainDuration"/>), not while the body
    /// lies or is buckled.
    /// </summary>
    public static readonly FixedPoint2 RibsBreathPain = 1;
    public static readonly TimeSpan RibsBreathPainDuration = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Broken ribs: stamina regenerates 70% slower.
    /// </summary>
    public const float RibsStaminaRegenMultiplier = 0.3f;

    /// <summary>
    /// Broken ribs: incoming stamina damage +20%.
    /// </summary>
    public const float RibsStaminaDamageMultiplier = 1.2f;

    /// <summary>
    /// Broken ribs: constant general pain while the trauma is there.
    /// </summary>
    public static readonly FixedPoint2 RibsPain = 30;

    /// <summary>
    /// Shattered joint: constant general pain of every shattered part.
    /// </summary>
    public static readonly FixedPoint2 JointPain = 30;

    /// <summary>
    /// Shattered joint: movement speed multiplier of every shattered leg / foot (-40%), multiplied together.
    /// Both legs shattered - the body falls and can't stand up (<see cref="ShatteredLegsComponent"/>).
    /// </summary>
    public const float JointSpeedMultiplier = 0.6f;

    /// <summary>
    /// How long the fall from two shattered legs lasts before the body is left crawling.
    /// </summary>
    public static readonly TimeSpan JointFallTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Crumbled bones: movement speed multiplier of every crumbled leg / foot (-50%), multiplied with the rest.
    /// Both legs (a leg or its foot, crumbled or shattered) - the body falls and can't stand up.
    /// </summary>
    public const float CrumbledLegSpeedMultiplier = 0.5f;

    /// <summary>
    /// Crumbled groin: the body falls (it can stand up again) and walks 40% slower.
    /// </summary>
    public const float CrumbledGroinSpeedMultiplier = 0.6f;

    /// <summary>
    /// Crumbled chest: 30% slower.
    /// </summary>
    public const float CrumbledChestSpeedMultiplier = 0.7f;

    /// <summary>
    /// How long the fall from a crumbled groin keeps the body down before it can stand up.
    /// </summary>
    public static readonly TimeSpan CrumbledGroinFallTime = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Crumbled head: the body falls asleep for this long.
    /// </summary>
    public static readonly TimeSpan CrumbledHeadSleepTime = TimeSpan.FromSeconds(30);

    public static readonly EntProtoId ForcedSleepEffect = "StatusEffectForcedSleeping";

    /// <summary>
    /// Crumbled head: incoming damage of the brain and the eyes; crumbled chest: of every other organ (+50%).
    /// </summary>
    public const float CrumbledOrganDamageMultiplier = 1.5f;

    /// <summary>
    /// Crumbled bones: constant general pain of every crumbled part.
    /// </summary>
    public static readonly FixedPoint2 CrumbledPain = 40;

    /// <summary>
    /// Plays when a joint (or the jaw) comes out: the bone break sounds of Shitmed (the "BoneGone" collection).
    /// </summary>
    public static readonly SoundSpecifier DislocationSound = new SoundCollectionSpecifier("BoneGone");

    /// <summary>
    /// Plays when a joint (or the jaw) is put back: the bone setter sound of the Shitmed surgery tools.
    /// </summary>
    public static readonly SoundSpecifier ResetSound = new SoundPathSpecifier("/Audio/_Shitmed/Medical/Surgery/bone_setter.ogg");

    /// <summary>
    /// Tests: replaces every chance roll, a trauma happens if the roll is below its chance.
    /// </summary>
    public float? ForcedRoll;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BoneSeverityChangedEvent>(OnBoneSeverityChanged);

        SubscribeLocalEvent<SpecialTraumaBodyComponent, SpeakAttemptEvent>(OnSpeakAttempt);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, GetDoAfterDelayMultiplierEvent>(OnDoAfterDelay);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, IngestingEvent>(OnIngesting);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, GetVerbsEvent<Verb>>(OnGetVerbs);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, ComponentShutdown>(OnBodyShutdown);
        SubscribeLocalEvent<SpecialTraumaBodyComponent, RejuvenateEvent>(OnRejuvenate, after: [typeof(SharedBodySystem)]);

        SubscribeLocalEvent<BrokenRibsComponent, ComponentStartup>(OnRibsStartup);
        SubscribeLocalEvent<BrokenRibsComponent, ComponentShutdown>(OnRibsShutdown);
        SubscribeLocalEvent<BrokenRibsComponent, BeforeStaminaDamageEvent>(OnRibsStaminaDamage);

        SubscribeLocalEvent<ShatteredLegsComponent, ComponentStartup>(OnShatteredLegsStartup);
        SubscribeLocalEvent<ShatteredLegsComponent, ComponentShutdown>(OnShatteredLegsShutdown);
        SubscribeLocalEvent<ShatteredLegsComponent, StandUpAttemptEvent>(OnShatteredLegsStandUp);
        SubscribeLocalEvent<ShatteredLegsComponent, StandAttemptEvent>(OnShatteredLegsStand);

        SubscribeLocalEvent<SpecialTraumaConditionComponent, SurgeryValidEvent>(OnConditionValid);
        SubscribeLocalEvent<BoneRepairBlockedConditionComponent, SurgeryValidEvent>(OnBoneRepairBlockedValid);
        SubscribeLocalEvent<CrudeTreatmentStepComponent, SurgeryCanPerformStepEvent>(OnCrudeCanPerform);
        SubscribeLocalEvent<CrudeTreatmentStepComponent, SurgeryStepEvent>(OnCrudeStep);
        SubscribeLocalEvent<CrudeTreatmentStepComponent, SurgeryStepCompleteCheckEvent>(OnCrudeCheck);
        SubscribeLocalEvent<TraumaTreatmentStepComponent, SurgeryStepEvent>(OnTreatmentStep);
        SubscribeLocalEvent<TraumaTreatmentStepComponent, SurgeryStepCompleteCheckEvent>(OnTreatmentCheck);
    }

    #region Chances

    public bool Roll(float chance)
    {
        if (chance >= 1f)
            return true;

        return ForcedRoll is { } roll ? roll < chance : _random.Prob(chance);
    }

    private void OnBoneSeverityChanged(ref BoneSeverityChangedEvent args)
    {
        if (_net.IsClient
            || args.NewSeverity <= args.OldSeverity
            || args.Bone.Comp.BoneWoundable is not { } part
            || !TryComp<BodyPartComponent>(part, out var partComp)
            || partComp.Body == null)
            return;

        OnBoneDamaged((part, partComp), args.OldSeverity, args.NewSeverity);
    }

    /// <summary>
    /// Rolls the traumas of every bone stage crossed between <paramref name="oldSeverity"/> and
    /// <paramref name="newSeverity"/> (server).
    /// </summary>
    public void OnBoneDamaged(Entity<BodyPartComponent> part, BoneSeverity oldSeverity, BoneSeverity newSeverity)
    {
        bool Crossed(BoneSeverity stage) => oldSeverity < stage && newSeverity >= stage;

        switch (part.Comp.PartType)
        {
            case BodyPartType.Head when Crossed(BoneSeverity.Cracked) && !_exo.IsBraced(part.Comp.Body, part.Comp.PartType) && Roll(JawChance): // Corvinella - the second stage
                TryAddTrauma(part.AsNullable(), SpecialTrauma.Dislocation, playSound: true);
                break;
            case BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot
                when Crossed(BoneSeverity.Cracked) && !_exo.IsBraced(part.Comp.Body, part.Comp.PartType) && Roll(LimbDislocationChance): // Corvinella - an exoskeleton holds the joints
                TryAddTrauma(part.AsNullable(), SpecialTrauma.Dislocation, playSound: true);
                break;
        }

        if (Crossed(BoneSeverity.Broken) && Roll(BoneBleedChance))
            TryAddTrauma(part.AsNullable(), SpecialTrauma.InternalBleeding);
    }

    /// <summary>
    /// Called by the Shitmed trauma system when the integrity of an organ changes (server): internal bleeding in the
    /// part holding the organ.
    /// </summary>
    public void OnOrganIntegrityChanged(Entity<OrganComponent> organ, FixedPoint2 oldIntegrity, FixedPoint2 newIntegrity)
    {
        if (_net.IsClient
            || newIntegrity >= oldIntegrity
            || organ.Comp.Body == null
            || organ.Comp.IntegrityCap <= 0
            || !_container.TryGetContainingContainer((organ.Owner, null, null), out var container)
            || !TryComp<BodyPartComponent>(container.Owner, out var part))
            return;

        var threshold = organ.Comp.IntegrityCap * OrganBleedThreshold;
        var chance = 0f;
        if (oldIntegrity > 0 && newIntegrity <= 0)
            chance = OrganDestroyedBleedChance;
        else if (oldIntegrity > threshold && newIntegrity <= threshold)
            chance = OrganBleedChance;

        if (chance > 0 && Roll(chance))
            TryAddTrauma((container.Owner, part), SpecialTrauma.InternalBleeding);
    }

    #endregion

    #region API

    public bool HasTrauma(EntityUid part, SpecialTrauma trauma)
    {
        return TryComp<SpecialTraumasComponent>(part, out var comp) && comp.Has(trauma);
    }

    /// <summary>
    /// True if the part type can get the trauma.
    /// </summary>
    public static bool CanHave(BodyPartType type, SpecialTrauma trauma)
    {
        return trauma switch
        {
            SpecialTrauma.Dislocation => type is BodyPartType.Head or BodyPartType.Arm or BodyPartType.Hand
                or BodyPartType.Leg or BodyPartType.Foot,
            SpecialTrauma.NeckCut => type == BodyPartType.Head,
            SpecialTrauma.BrokenRibs => type == BodyPartType.Chest,
            SpecialTrauma.ShatteredJoint => type is BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg
                or BodyPartType.Foot,
            SpecialTrauma.CrumbledBones => type is BodyPartType.Head or BodyPartType.Chest or BodyPartType.Groin
                or BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot,
            _ => true,
        };
    }

    /// <summary>
    /// Gives the part the trauma. False if it already has it or the part can't have it.
    /// </summary>
    public bool TryAddTrauma(Entity<BodyPartComponent?> part, SpecialTrauma trauma, bool playSound = false)
    {
        if (!Resolve(part, ref part.Comp, false)
            || part.Comp.Body is not { } body
            || !CanHave(part.Comp.PartType, trauma))
            return false;

        var comp = EnsureComp<SpecialTraumasComponent>(part);
        if (comp.Has(trauma))
            return false;

        SetFlag(comp, trauma, true);
        Dirty(part, comp);
        UpdateBody(body);

        var ev = new SpecialTraumasChangedEvent(part, trauma, true);
        RaiseLocalEvent(body, ref ev);

        SendTraumaMessage(body, part.Comp, trauma);

        if (playSound && trauma == SpecialTrauma.Dislocation && _net.IsServer)
            _audio.PlayPvs(DislocationSound, body);

        if (trauma == SpecialTrauma.CrumbledBones && _net.IsServer)
            CrumbledOnset(body, part.Comp.PartType);

        return true;
    }

    /// <summary>
    /// Removes the trauma from the part. False if it did not have it.
    /// </summary>
    public bool TryRemoveTrauma(EntityUid part, SpecialTrauma trauma, bool playSound = false)
    {
        if (!TryComp<SpecialTraumasComponent>(part, out var comp) || !comp.Has(trauma))
            return false;

        SetFlag(comp, trauma, false);
        if (comp.Any)
            Dirty(part, comp);
        else
            RemComp(part, comp);

        if (TryComp<BodyPartComponent>(part, out var partComp) && partComp.Body is { } body)
        {
            UpdateBody(body);
            var ev = new SpecialTraumasChangedEvent(part, trauma, false);
            RaiseLocalEvent(body, ref ev);

            if (playSound && trauma == SpecialTrauma.Dislocation && _net.IsServer)
                _audio.PlayPvs(ResetSound, body);
        }

        return true;
    }

    private static void SetFlag(SpecialTraumasComponent comp, SpecialTrauma trauma, bool value)
    {
        switch (trauma)
        {
            case SpecialTrauma.Dislocation:
                comp.Dislocation = value;
                break;
            case SpecialTrauma.NeckCut:
                comp.NeckCut = value;
                break;
            case SpecialTrauma.InternalBleeding:
                comp.InternalBleeding = value;
                break;
            case SpecialTrauma.BrokenRibs:
                comp.BrokenRibs = value;
                break;
            case SpecialTrauma.ShatteredJoint:
                comp.ShatteredJoint = value;
                break;
            case SpecialTrauma.CrumbledBones:
                comp.CrumbledBones = value;
                break;
        }
    }

    /// <summary>
    /// Recounts the special traumas of the body parts currently attached to the body.
    /// </summary>
    public void UpdateBody(EntityUid body)
    {
        var jaw = false;
        var neck = false;
        var ribs = false;
        int arms = 0, hands = 0, legs = 0, feet = 0, bleeds = 0;
        int sArms = 0, sHands = 0, sLegs = 0, sFeet = 0;
        int cArms = 0, cHands = 0, cLegs = 0, cFeet = 0;
        bool cGroin = false, cHead = false, cChest = false;
        bool leftLegDown = false, rightLegDown = false;

        foreach (var (partId, part) in _body.GetBodyChildren(body))
        {
            if (!TryComp<SpecialTraumasComponent>(partId, out var traumas))
                continue;

            if (traumas.InternalBleeding)
                bleeds++;

            if (traumas.NeckCut)
                neck = true;

            if (traumas.BrokenRibs && part.PartType == BodyPartType.Chest)
                ribs = true;

            // A leg is out if its joint is shattered or the bones of the leg or its foot are crumbled.
            if (traumas.ShatteredJoint && part.PartType == BodyPartType.Leg
                || traumas.CrumbledBones && part.PartType is BodyPartType.Leg or BodyPartType.Foot)
            {
                if (part.Symmetry == BodyPartSymmetry.Left)
                    leftLegDown = true;
                else if (part.Symmetry == BodyPartSymmetry.Right)
                    rightLegDown = true;
            }

            if (traumas.CrumbledBones)
            {
                switch (part.PartType)
                {
                    case BodyPartType.Arm:
                        cArms++;
                        break;
                    case BodyPartType.Hand:
                        cHands++;
                        break;
                    case BodyPartType.Leg:
                        cLegs++;
                        break;
                    case BodyPartType.Foot:
                        cFeet++;
                        break;
                    case BodyPartType.Groin:
                        cGroin = true;
                        break;
                    case BodyPartType.Head:
                        cHead = true;
                        break;
                    case BodyPartType.Chest:
                        cChest = true;
                        break;
                }
            }

            if (traumas.ShatteredJoint)
            {
                switch (part.PartType)
                {
                    case BodyPartType.Arm:
                        sArms++;
                        break;
                    case BodyPartType.Hand:
                        sHands++;
                        break;
                    case BodyPartType.Leg:
                        sLegs++;
                        break;
                    case BodyPartType.Foot:
                        sFeet++;
                        break;
                }
            }

            if (!traumas.Dislocation)
                continue;

            switch (part.PartType)
            {
                case BodyPartType.Head:
                    jaw = true;
                    break;
                case BodyPartType.Arm:
                    arms++;
                    break;
                case BodyPartType.Hand:
                    hands++;
                    break;
                case BodyPartType.Leg:
                    legs++;
                    break;
                case BodyPartType.Foot:
                    feet++;
                    break;
            }
        }

        var crumbled = cArms + cHands + cLegs + cFeet + (cGroin ? 1 : 0) + (cHead ? 1 : 0) + (cChest ? 1 : 0);
        var shattered = sArms + sHands + sLegs + sFeet;
        UpdateBoneTraumaEffects(body, ribs, sLegs >= 2 || leftLegDown && rightLegDown, crumbled, shattered);

        if (!jaw && !neck && !ribs && arms + hands + legs + feet + bleeds + sArms + sHands + sLegs + sFeet + crumbled == 0)
        {
            if (HasComp<SpecialTraumaBodyComponent>(body))
                RemComp<SpecialTraumaBodyComponent>(body);
            return;
        }

        var comp = EnsureComp<SpecialTraumaBodyComponent>(body);
        var speedChanged = comp.DislocatedLegs != legs || comp.DislocatedFeet != feet
            || comp.ShatteredLegs != sLegs || comp.ShatteredFeet != sFeet
            || comp.CrumbledLegs != cLegs || comp.CrumbledFeet != cFeet
            || comp.CrumbledGroin != cGroin || comp.CrumbledChest != cChest;
        if (comp.DislocatedJaw == jaw && comp.NeckCut == neck && comp.DislocatedArms == arms
            && comp.DislocatedHands == hands && !speedChanged && comp.InternalBleedings == bleeds
            && comp.BrokenRibs == ribs && comp.ShatteredArms == sArms && comp.ShatteredHands == sHands
            && comp.CrumbledArms == cArms && comp.CrumbledHands == cHands && comp.CrumbledHead == cHead)
            return;

        comp.DislocatedJaw = jaw;
        comp.NeckCut = neck;
        comp.DislocatedArms = arms;
        comp.DislocatedHands = hands;
        comp.DislocatedLegs = legs;
        comp.DislocatedFeet = feet;
        comp.InternalBleedings = bleeds;
        comp.BrokenRibs = ribs;
        comp.ShatteredArms = sArms;
        comp.ShatteredHands = sHands;
        comp.ShatteredLegs = sLegs;
        comp.ShatteredFeet = sFeet;
        comp.CrumbledArms = cArms;
        comp.CrumbledHands = cHands;
        comp.CrumbledLegs = cLegs;
        comp.CrumbledFeet = cFeet;
        comp.CrumbledGroin = cGroin;
        comp.CrumbledHead = cHead;
        comp.CrumbledChest = cChest;
        Dirty(body, comp);

        if (speedChanged)
            _movement.RefreshMovementSpeedModifiers(body);
    }

    /// <summary>
    /// A full heal (admin rejuvenate, cryo, ...) cures every special trauma and the leftovers of their surgeries.
    /// </summary>
    private void OnRejuvenate(Entity<SpecialTraumaBodyComponent> ent, ref RejuvenateEvent args)
    {
        if (_net.IsClient)
            return;

        ClearTraumas(ent);
    }

    /// <summary>
    /// Removes every special trauma (and the surgery markers of their treatment) from the parts of the body (server).
    /// </summary>
    public void ClearTraumas(EntityUid body)
    {
        var parts = new List<EntityUid>();
        foreach (var (partId, _) in _body.GetBodyChildren(body))
            parts.Add(partId);

        foreach (var part in parts)
        {
            foreach (var trauma in Enum.GetValues<SpecialTrauma>())
                TryRemoveTrauma(part, trauma);

            RemComp<NeckVesselsClampedComponent>(part);
            RemComp<InternalBleedExposedComponent>(part);
            RemComp<InternalBleedClampedComponent>(part);
            RemComp<InternalBleedSuturedComponent>(part);
            RemComp<CrumbledBonesGluedComponent>(part);
            RemComp<CrumbledBonesClampedComponent>(part);
            RemComp<CrumbledBonesSewnComponent>(part);
            RemComp<CrumbledBonesRegluedComponent>(part);
        }

        UpdateBody(body);
    }

    private void OnBodyShutdown(Entity<SpecialTraumaBodyComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent))
            _movement.RefreshMovementSpeedModifiers(ent);
    }

    /// <summary>
    /// True if a crude treatment (reset a dislocation, cauterize the throat) can help the body.
    /// </summary>
    public static bool HasCrudeTreatable(SpecialTraumaBodyComponent comp)
    {
        return comp.DislocatedJaw || comp.NeckCut
            || comp.DislocatedArms + comp.DislocatedHands + comp.DislocatedLegs + comp.DislocatedFeet > 0;
    }

    /// <summary>
    /// Ingestion time multiplier of the eater (dislocated jaw).
    /// </summary>
    public float GetIngestDelayMultiplier(EntityUid eater)
    {
        return TryComp<SpecialTraumaBodyComponent>(eater, out var comp) && comp.DislocatedJaw
            ? JawEatingDelayMultiplier
            : 1f;
    }

    /// <summary>
    /// Movement speed multiplier of the dislocated (<c>1 - slowdown</c> each) and the shattered
    /// (<see cref="JointSpeedMultiplier"/> each) legs and feet; every one multiplies the speed, none adds up.
    /// </summary>
    public static float GetSpeedMultiplier(SpecialTraumaBodyComponent comp)
    {
        var dislocated = MathF.Pow(1f - LegSlowdown, comp.DislocatedLegs) * MathF.Pow(1f - FootSlowdown, comp.DislocatedFeet); // Corvinella - multiplied
        var speed = dislocated * MathF.Pow(JointSpeedMultiplier, comp.ShatteredLegs + comp.ShatteredFeet);
        speed *= MathF.Pow(CrumbledLegSpeedMultiplier, comp.CrumbledLegs + comp.CrumbledFeet);
        if (comp.CrumbledGroin)
            speed *= CrumbledGroinSpeedMultiplier;
        if (comp.CrumbledChest)
            speed *= CrumbledChestSpeedMultiplier;
        return speed;
    }

    /// <summary>
    /// Health analyzer lines of the special traumas of a part.
    /// </summary>
    public void AddAnalyzerData(EntityUid part, List<WoundableTraumaData> list)
    {
        if (!TryComp<SpecialTraumasComponent>(part, out var comp))
            return;

        var name = ToPrettyString(part).ToString();
        var head = TryComp<BodyPartComponent>(part, out var partComp) && partComp.PartType == BodyPartType.Head;
        if (comp.Dislocation)
            list.Add(new WoundableTraumaData(name, head ? "JawDislocation" : "Dislocation", 0));
        if (comp.NeckCut)
            list.Add(new WoundableTraumaData(name, "NeckCut", 0));
        if (comp.InternalBleeding)
            list.Add(new WoundableTraumaData(name, "InternalBleeding", 0));
        if (comp.BrokenRibs)
            list.Add(new WoundableTraumaData(name, "BrokenRibs", 0));
        if (comp.ShatteredJoint)
            list.Add(new WoundableTraumaData(name, "ShatteredJoint", 0));
        if (comp.CrumbledBones)
            list.Add(new WoundableTraumaData(name, "CrumbledBones", 0));
    }

    private void SendTraumaMessage(EntityUid body, BodyPartComponent part, SpecialTrauma trauma)
    {
        var key = trauma switch
        {
            SpecialTrauma.Dislocation when part.PartType == BodyPartType.Head => "trauma-jaw-dislocated",
            SpecialTrauma.Dislocation => $"trauma-dislocated-{part.PartType.ToString().ToLowerInvariant()}",
            SpecialTrauma.NeckCut => "trauma-neck-cut",
            SpecialTrauma.BrokenRibs => "trauma-broken-ribs",
            SpecialTrauma.ShatteredJoint => $"trauma-shattered-{part.PartType.ToString().ToLowerInvariant()}",
            SpecialTrauma.CrumbledBones => $"trauma-crumbled-{part.PartType.ToString().ToLowerInvariant()}",
            _ => null, // internal bleeding is not felt right away
        };

        if (key != null)
            _pain.SendMessage(body, Loc.GetString(key));
    }

    /// <summary>
    /// True if the trauma has to be treated before the bones of its part can be mended.
    /// </summary>
    public static bool BlocksBoneRepair(SpecialTrauma trauma)
    {
        return trauma is SpecialTrauma.BrokenRibs or SpecialTrauma.ShatteredJoint or SpecialTrauma.CrumbledBones;
    }

    /// <summary>
    /// True if the part has a special trauma that blocks its bone repair.
    /// </summary>
    public bool HasBoneRepairBlock(EntityUid part)
    {
        if (!TryComp<SpecialTraumasComponent>(part, out var comp))
            return false;

        foreach (var trauma in Enum.GetValues<SpecialTrauma>())
        {
            if (BlocksBoneRepair(trauma) && comp.Has(trauma))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The damage stage of the bone of the part, null if it has none.
    /// </summary>
    public BoneSeverity? GetBoneSeverity(EntityUid part)
    {
        if (!TryComp<WoundableComponent>(part, out var woundable))
            return null;

        foreach (var bone in woundable.Bone.ContainedEntities)
        {
            if (TryComp<BoneComponent>(bone, out var boneComp))
                return boneComp.BoneSeverity;
        }

        return null;
    }

    /// <summary>
    /// How many parts of the body have a bone at its last damage stage (Broken).
    /// </summary>
    public int CountBrokenBones(EntityUid body)
    {
        var count = 0;
        foreach (var (partId, _) in _body.GetBodyChildren(body))
        {
            if (GetBoneSeverity(partId) == BoneSeverity.Broken)
                count++;
        }

        return count;
    }

    /// <summary>
    /// The damage stages of all the bones of the body added up: Damaged 1, Cracked 2, Broken 3 (the
    /// <see cref="BoneSeverity"/> value), a whole bone 0.
    /// </summary>
    public int SumBoneStages(EntityUid body)
    {
        var sum = 0;
        foreach (var (partId, _) in _body.GetBodyChildren(body))
        {
            if (GetBoneSeverity(partId) is { } severity)
                sum += (int) severity;
        }

        return sum;
    }

    /// <summary>
    /// Incoming damage multiplier of an organ from the crumbled bones of its body: the head for the brain and the
    /// eyes, the chest for every other organ.
    /// </summary>
    public float GetOrganDamageMultiplier(EntityUid organ)
    {
        if (!TryComp<OrganComponent>(organ, out var organComp)
            || organComp.Body is not { } body
            || !TryComp<SpecialTraumaBodyComponent>(body, out var comp))
            return 1f;

        var headOrgan = organComp.SlotId is "brain" or "eyes";
        return headOrgan && comp.CrumbledHead || !headOrgan && comp.CrumbledChest
            ? CrumbledOrganDamageMultiplier
            : 1f;
    }

    /// <summary>
    /// Server: what happens right when the bones of a part crumble - the groin drops the body, the head puts it to sleep.
    /// </summary>
    private void CrumbledOnset(EntityUid body, BodyPartType type)
    {
        switch (type)
        {
            case BodyPartType.Groin:
                if (!_stun.TryKnockdown(body, CrumbledGroinFallTime, refresh: true, autoStand: true, drop: false, force: true))
                    _standing.Down(body, dropHeldItems: false);
                break;
            case BodyPartType.Head:
                _statusEffects.TryAddStatusEffectDuration(body, ForcedSleepEffect, CrumbledHeadSleepTime);
                break;
        }
    }

    #endregion

    #region Bone traumas

    /// <summary>
    /// Server: the body components and the constant pain of the bone traumas (broken ribs, shattered joints, crumbled bones).
    /// </summary>
    private void UpdateBoneTraumaEffects(EntityUid body, bool ribs, bool legs, int crumbled, int shattered)
    {
        if (_net.IsClient || TerminatingOrDeleted(body))
            return;

        if (legs)
            EnsureComp<ShatteredLegsComponent>(body);
        else if (HasComp<ShatteredLegsComponent>(body))
            RemComp<ShatteredLegsComponent>(body);

        if (ribs)
            EnsureComp<BrokenRibsComponent>(body);
        else if (HasComp<BrokenRibsComponent>(body))
            RemComp<BrokenRibsComponent>(body);

        _pain.SetTraumaPain(body, (ribs ? RibsPain : FixedPoint2.Zero) + JointPain * shattered + CrumbledPain * crumbled);
    }

    private void OnRibsStartup(Entity<BrokenRibsComponent> ent, ref ComponentStartup args)
    {
        if (_net.IsClient || !TryComp<StaminaComponent>(ent, out var stamina))
            return;

        stamina.Decay *= RibsStaminaRegenMultiplier;
        ent.Comp.AppliedDecayMultiplier = RibsStaminaRegenMultiplier;
        Dirty(ent.Owner, stamina);
    }

    private void OnRibsShutdown(Entity<BrokenRibsComponent> ent, ref ComponentShutdown args)
    {
        if (_net.IsClient
            || ent.Comp.AppliedDecayMultiplier == 1f
            || TerminatingOrDeleted(ent)
            || !TryComp<StaminaComponent>(ent, out var stamina))
            return;

        stamina.Decay /= ent.Comp.AppliedDecayMultiplier;
        ent.Comp.AppliedDecayMultiplier = 1f;
        Dirty(ent.Owner, stamina);
    }

    private void OnRibsStaminaDamage(Entity<BrokenRibsComponent> ent, ref BeforeStaminaDamageEvent args)
    {
        // Only damage (and the melee hit multipliers), never the regeneration.
        if (args.Value > 0)
            args.Value *= RibsStaminaDamageMultiplier;
    }

    private void OnShatteredLegsStartup(Entity<ShatteredLegsComponent> ent, ref ComponentStartup args)
    {
        if (_net.IsClient)
            return;

        if (!_stun.TryKnockdown(ent.Owner, JointFallTime, refresh: true, autoStand: false, drop: false, force: true))
            _standing.Down(ent, dropHeldItems: false);
        _stun.SetAutoStand(ent.Owner, false);
    }

    private void OnShatteredLegsShutdown(Entity<ShatteredLegsComponent> ent, ref ComponentShutdown args)
    {
        // The pain crawl and the soft crit keep their own crawl.
        if (_net.IsClient
            || TerminatingOrDeleted(ent)
            || !_mobState.IsAlive(ent)
            || HasComp<PainCrawlComponent>(ent)
            || HasComp<SoftCritStateComponent>(ent))
            return;

        _stun.SetAutoStand(ent.Owner, true);
    }

    private void OnShatteredLegsStandUp(Entity<ShatteredLegsComponent> ent, ref StandUpAttemptEvent args)
    {
        args.Cancelled = true;
        args.Autostand = false;
        args.Message = (Loc.GetString("trauma-shattered-legs-cant-stand"), PopupType.SmallCaution);
    }

    private void OnShatteredLegsStand(EntityUid uid, ShatteredLegsComponent comp, StandAttemptEvent args)
    {
        args.Cancel();
    }

    #endregion

    #region Body effects

    private void OnSpeakAttempt(Entity<SpecialTraumaBodyComponent> ent, ref SpeakAttemptEvent args)
    {
        if (!ent.Comp.NeckCut)
            return;

        args.Cancel();
        _popup.PopupEntity(Loc.GetString("trauma-neck-cut-speak"), ent, ent);
    }

    private void OnDoAfterDelay(Entity<SpecialTraumaBodyComponent> ent, ref GetDoAfterDelayMultiplierEvent args)
    {
        if (ent.Comp.DislocatedHands > 0)
            args.Multiplier *= 1f + HandDoAfterPenalty * ent.Comp.DislocatedHands;
    }

    private void OnRefreshSpeed(Entity<SpecialTraumaBodyComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        // Corvinella - damage doesn't slow this body («Драконий раж»).
        if (HasComp<IgnoreSlowOnDamageComponent>(ent))
            return;

        var modifier = GetSpeedMultiplier(ent.Comp);
        if (modifier < 1f)
            args.ModifySpeed(modifier, modifier);
    }

    private void OnIngesting(Entity<SpecialTraumaBodyComponent> ent, ref IngestingEvent args)
    {
        if (ent.Comp.DislocatedJaw)
            _pain.AddTimedPain(ent, BitePain, BitePainDuration);
    }

    private void OnGetVerbs(Entity<SpecialTraumaBodyComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess
            || !args.CanInteract
            || !HasCrudeTreatable(ent.Comp)
            || !HasComp<SurgeryTargetComponent>(ent))
            return;

        var user = args.User;
        var target = args.Target;
        args.Verbs.Add(new Verb
        {
            Act = () => _surgery.OpenSurgeryUi(user, target),
            Text = Loc.GetString("trauma-verb-text"),
            Message = Loc.GetString("trauma-verb-message"),
            Icon = new SpriteSpecifier.Texture(new("/Textures/_Shitmed/Interface/Examine/scalpel.png")),
            DoContactInteraction = true,
        });
    }

    #endregion

    #region Surgery

    private void OnConditionValid(Entity<SpecialTraumaConditionComponent> ent, ref SurgeryValidEvent args)
    {
        if (args.Cancelled)
            return;

        if (HasTrauma(args.Part, ent.Comp.Trauma) == ent.Comp.Inverted)
            args.Cancelled = true;
    }

    private void OnBoneRepairBlockedValid(Entity<BoneRepairBlockedConditionComponent> ent, ref SurgeryValidEvent args)
    {
        if (!args.Cancelled && HasBoneRepairBlock(args.Part))
            args.Cancelled = true;
    }

    /// <summary>
    /// True if the item can cauterize: a cautery, or a melee weapon dealing at least <paramref name="heat"/> Heat.
    /// </summary>
    public bool CanCauterize(EntityUid item, EntityUid user, FixedPoint2 heat)
    {
        if (item == user)
            return false;

        if (HasComp<CauteryComponent>(item))
            return true;

        if (!TryComp<MeleeWeaponComponent>(item, out var melee))
            return false;

        var damage = _melee.GetDamage(item, user, melee);
        return damage.DamageDict.TryGetValue(Heat, out var value) && value >= heat;
    }

    private void OnCrudeCanPerform(Entity<CrudeTreatmentStepComponent> ent, ref SurgeryCanPerformStepEvent args)
    {
        if (args.IsInvalid || ent.Comp.RequiredHeat <= 0)
            return;

        if (CanCauterize(args.Tool, args.User, ent.Comp.RequiredHeat))
            return;

        args.Invalid = StepInvalidReason.MissingTool;
        args.Popup = Loc.GetString("trauma-need-heat");
    }

    private void OnCrudeStep(Entity<CrudeTreatmentStepComponent> ent, ref SurgeryStepEvent args)
    {
        if (_net.IsClient)
            return;

        if (ent.Comp.RequiredHeat > 0 && !CanCauterize(args.Tool, args.User, ent.Comp.RequiredHeat))
            return;

        var self = args.User == args.Body;

        if (TryComp<RelocationStepComponent>(ent, out var relocation))
        {
            // A bone setter: always works, no pain. By hand: only sometimes, and it hurts every time.
            if (!IsBoneSetter(args.Tool, args.User))
            {
                _pain.AddTimedPain(args.Body, self ? ent.Comp.SelfPain : ent.Comp.OtherPain, TreatmentPainDuration);

                if (!Roll(relocation.HandChance))
                {
                    if (self)
                    {
                        _popup.PopupEntity(Loc.GetString("trauma-relocate-failed-self"), args.Body, args.Body, PopupType.MediumCaution);
                    }
                    else
                    {
                        _popup.PopupEntity(Loc.GetString("trauma-relocate-failed-user", ("target", Identity.Entity(args.Body, EntityManager))),
                            args.Body, args.User, PopupType.MediumCaution);
                        _popup.PopupEntity(Loc.GetString("trauma-relocate-failed-target", ("user", Identity.Entity(args.User, EntityManager))),
                            args.Body, args.Body, PopupType.MediumCaution);
                    }

                    return;
                }
            }

            TryRemoveTrauma(args.Part, ent.Comp.Trauma, playSound: true);
            return;
        }

        if (!TryRemoveTrauma(args.Part, ent.Comp.Trauma, playSound: true))
            return;

        var pain = self ? ent.Comp.SelfPain : ent.Comp.OtherPain;
        _pain.AddTimedPain(args.Body, pain, TreatmentPainDuration);

        if (ent.Comp.HeatDamage > 0 && TryComp<BodyPartComponent>(args.Part, out var part))
        {
            _damageable.TryChangeDamage(args.Body,
                new DamageSpecifier { DamageDict = { [Heat] = ent.Comp.HeatDamage } },
                true,
                origin: args.User,
                targetPart: _body.GetTargetBodyPart(part),
                canMiss: false);
        }
    }

    /// <summary>
    /// True if the item is a bone setter held by <paramref name="user"/> (not the user himself, the empty hand).
    /// </summary>
    public bool IsBoneSetter(EntityUid tool, EntityUid user)
    {
        return tool != user && HasComp<BoneSetterComponent>(tool);
    }

    private void OnCrudeCheck(Entity<CrudeTreatmentStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        if (HasTrauma(args.Part, ent.Comp.Trauma))
            args.Cancelled = true;
    }

    private void OnTreatmentStep(Entity<TraumaTreatmentStepComponent> ent, ref SurgeryStepEvent args)
    {
        if (_net.IsClient)
            return;

        TryRemoveTrauma(args.Part, ent.Comp.Trauma);

        if (ent.Comp.RemoveMarkers == null)
            return;

        foreach (var reg in ent.Comp.RemoveMarkers.Values)
            RemComp(args.Part, reg.Component.GetType());
    }

    private void OnTreatmentCheck(Entity<TraumaTreatmentStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        if (HasTrauma(args.Part, ent.Comp.Trauma))
            args.Cancelled = true;
    }

    #endregion
}

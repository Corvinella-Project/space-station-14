// SPDX-License-Identifier: AGPL-3.0-or-later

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
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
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
    /// Movement speed lost per dislocated leg / foot (5% each), additive: all four make -20%, the most it can get.
    /// </summary>
    public const float LegSlowdown = 0.05f;
    public const float FootSlowdown = 0.05f;
    public const float MinSpeed = 0.8f;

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

        SubscribeLocalEvent<SpecialTraumaConditionComponent, SurgeryValidEvent>(OnConditionValid);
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
            case BodyPartType.Head when Crossed(BoneSeverity.Cracked) && Roll(JawChance): // Corvinella - the second stage
                TryAddTrauma(part.AsNullable(), SpecialTrauma.Dislocation, playSound: true);
                break;
            case BodyPartType.Arm or BodyPartType.Hand or BodyPartType.Leg or BodyPartType.Foot
                when Crossed(BoneSeverity.Cracked) && Roll(LimbDislocationChance):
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
        }
    }

    /// <summary>
    /// Recounts the special traumas of the body parts currently attached to the body.
    /// </summary>
    public void UpdateBody(EntityUid body)
    {
        var jaw = false;
        var neck = false;
        int arms = 0, hands = 0, legs = 0, feet = 0, bleeds = 0;

        foreach (var (partId, part) in _body.GetBodyChildren(body))
        {
            if (!TryComp<SpecialTraumasComponent>(partId, out var traumas))
                continue;

            if (traumas.InternalBleeding)
                bleeds++;

            if (traumas.NeckCut)
                neck = true;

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

        if (!jaw && !neck && arms + hands + legs + feet + bleeds == 0)
        {
            if (HasComp<SpecialTraumaBodyComponent>(body))
                RemComp<SpecialTraumaBodyComponent>(body);
            return;
        }

        var comp = EnsureComp<SpecialTraumaBodyComponent>(body);
        var speedChanged = comp.DislocatedLegs != legs || comp.DislocatedFeet != feet;
        if (comp.DislocatedJaw == jaw && comp.NeckCut == neck && comp.DislocatedArms == arms
            && comp.DislocatedHands == hands && !speedChanged && comp.InternalBleedings == bleeds)
            return;

        comp.DislocatedJaw = jaw;
        comp.NeckCut = neck;
        comp.DislocatedArms = arms;
        comp.DislocatedHands = hands;
        comp.DislocatedLegs = legs;
        comp.DislocatedFeet = feet;
        comp.InternalBleedings = bleeds;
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
    /// Movement speed multiplier of the dislocated legs and feet.
    /// </summary>
    public static float GetSpeedMultiplier(SpecialTraumaBodyComponent comp)
    {
        return Math.Max(MinSpeed, 1f - LegSlowdown * comp.DislocatedLegs - FootSlowdown * comp.DislocatedFeet);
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
    }

    private void SendTraumaMessage(EntityUid body, BodyPartComponent part, SpecialTrauma trauma)
    {
        var key = trauma switch
        {
            SpecialTrauma.Dislocation when part.PartType == BodyPartType.Head => "trauma-jaw-dislocated",
            SpecialTrauma.Dislocation => $"trauma-dislocated-{part.PartType.ToString().ToLowerInvariant()}",
            SpecialTrauma.NeckCut => "trauma-neck-cut",
            _ => null, // internal bleeding is not felt right away
        };

        if (key != null)
            _pain.SendMessage(body, Loc.GetString(key));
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

        if (!TryRemoveTrauma(args.Part, ent.Comp.Trauma, playSound: true))
            return;

        var pain = args.User == args.Body ? ent.Comp.SelfPain : ent.Comp.OtherPain;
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

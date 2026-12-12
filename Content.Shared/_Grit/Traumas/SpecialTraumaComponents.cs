// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Grit.Traumas;

/// <summary>
/// Corvinella - special traumas of a body part. A dislocation on the head is the dislocated jaw.
/// </summary>
[Serializable, NetSerializable]
public enum SpecialTrauma : byte
{
    /// <summary>
    /// Dislocated jaw (head) or a dislocated arm / hand / leg / foot.
    /// </summary>
    Dislocation,

    /// <summary>
    /// Cut throat (head): constant maximum bleeding, no speech. From a knife during a suffocating grab, or from two
    /// «Тяжёлая атака» in a row with a knife (<c>PowerKnifeNeckCutSystem</c>).
    /// </summary>
    NeckCut,

    /// <summary>
    /// Internal bleeding: constant small bleeding, surgery only.
    /// </summary>
    InternalBleeding,

    /// <summary>
    /// Broken ribs (chest): from the «дробление рёбер» combo of the bone-counting manual on a broken chest bone, or from
    /// ordinary damage (<see cref="OrdinaryDamageTraumaSystem"/>).
    /// Faster breathing, every breath hurts, slower stamina regeneration, more stamina damage, constant pain.
    /// Blocks the normal bone repair of the chest until treated.
    /// </summary>
    BrokenRibs,

    /// <summary>
    /// Shattered joint (arm / hand / leg / foot): from the «перелом сустава» combo of the bone-counting manual on a
    /// broken bone, or from ordinary damage (<see cref="OrdinaryDamageTraumaSystem"/>). Arm / hand - the hand can't be used; leg / foot - slower movement; both legs - the body falls and
    /// can't stand up. Blocks the normal bone repair of the part until treated.
    /// </summary>
    ShatteredJoint,

    /// <summary>
    /// Crumbled bones (any part): from the «искатель костей» combo of the bone-counting manual on a broken bone (15%), or
    /// from ordinary damage (<see cref="OrdinaryDamageTraumaSystem"/>).
    /// Arm / hand - the hand can't be used; leg / foot - slower movement, both legs - the body falls and can't stand
    /// up; groin - the body falls and walks slower; head - sleep, more brain and eye damage; chest - slower movement,
    /// more damage to the other organs. Constant pain. Blocks the normal bone repair of the part until treated.
    /// </summary>
    CrumbledBones,
}

/// <summary>
/// Corvinella - the special traumas that a body part currently has. Added on the first trauma, removed when the
/// last one is treated.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class SpecialTraumasComponent : Component
{
    [DataField, AutoNetworkedField, ViewVariables]
    public bool Dislocation;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool NeckCut;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool InternalBleeding;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool BrokenRibs;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool ShatteredJoint;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool CrumbledBones;

    public bool Has(SpecialTrauma trauma)
    {
        return trauma switch
        {
            SpecialTrauma.Dislocation => Dislocation,
            SpecialTrauma.NeckCut => NeckCut,
            SpecialTrauma.InternalBleeding => InternalBleeding,
            SpecialTrauma.BrokenRibs => BrokenRibs,
            SpecialTrauma.ShatteredJoint => ShatteredJoint,
            SpecialTrauma.CrumbledBones => CrumbledBones,
            _ => false,
        };
    }

    public bool Any => Dislocation || NeckCut || InternalBleeding || BrokenRibs || ShatteredJoint || CrumbledBones;
}

/// <summary>
/// Corvinella - summary of the special traumas of all parts of a body, kept by
/// <see cref="SpecialTraumaSystem"/>. Drives the body effects (speech, eating, do-afters, movement,
/// bleeding). Removed when the body has no special trauma left.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class SpecialTraumaBodyComponent : Component
{
    [DataField, AutoNetworkedField, ViewVariables]
    public bool DislocatedJaw;

    [DataField, AutoNetworkedField, ViewVariables]
    public int DislocatedArms;

    [DataField, AutoNetworkedField, ViewVariables]
    public int DislocatedHands;

    [DataField, AutoNetworkedField, ViewVariables]
    public int DislocatedLegs;

    [DataField, AutoNetworkedField, ViewVariables]
    public int DislocatedFeet;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool NeckCut;

    [DataField, AutoNetworkedField, ViewVariables]
    public int InternalBleedings;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool BrokenRibs;

    [DataField, AutoNetworkedField, ViewVariables]
    public int ShatteredArms;

    [DataField, AutoNetworkedField, ViewVariables]
    public int ShatteredHands;

    [DataField, AutoNetworkedField, ViewVariables]
    public int ShatteredLegs;

    [DataField, AutoNetworkedField, ViewVariables]
    public int ShatteredFeet;

    [DataField, AutoNetworkedField, ViewVariables]
    public int CrumbledArms;

    [DataField, AutoNetworkedField, ViewVariables]
    public int CrumbledHands;

    [DataField, AutoNetworkedField, ViewVariables]
    public int CrumbledLegs;

    [DataField, AutoNetworkedField, ViewVariables]
    public int CrumbledFeet;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool CrumbledGroin;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool CrumbledHead;

    [DataField, AutoNetworkedField, ViewVariables]
    public bool CrumbledChest;

    public int CrumbledCount => CrumbledArms + CrumbledHands + CrumbledLegs + CrumbledFeet
        + (CrumbledGroin ? 1 : 0) + (CrumbledHead ? 1 : 0) + (CrumbledChest ? 1 : 0);
}

/// <summary>
/// Corvinella - the body has broken ribs (<see cref="SpecialTrauma.BrokenRibs"/>), kept by
/// <see cref="SpecialTraumaSystem"/> on the server. Breathing is <see cref="SpecialTraumaSystem.RibsBreathRate"/>
/// times faster, every breath hurts unless the body lies or is buckled, stamina regenerates
/// <see cref="SpecialTraumaSystem.RibsStaminaRegenMultiplier"/> times as fast and incoming stamina damage is
/// <see cref="SpecialTraumaSystem.RibsStaminaDamageMultiplier"/> times bigger.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class BrokenRibsComponent : Component
{
    /// <summary>
    /// The stamina decay multiplier this component applied (server), undone on removal.
    /// </summary>
    [ViewVariables]
    public float AppliedDecayMultiplier = 1f;
}

/// <summary>
/// Corvinella - both legs of the body have a shattered joint (<see cref="SpecialTrauma.ShatteredJoint"/>) or crumbled
/// bones in the leg or the foot (<see cref="SpecialTrauma.CrumbledBones"/>), in any mix: it lies
/// and can't stand up (it can still crawl). Kept by <see cref="SpecialTraumaSystem"/> on the server.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class ShatteredLegsComponent : Component;

/// <summary>
/// Corvinella - a knife held in the second hand of a suffocating grab. It stays in the hand (like a two-handed hold)
/// until the grab weakens or ends.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class LockedKnifeComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Holder;

    [DataField, AutoNetworkedField]
    public EntityUid Victim;
}

#region Surgery

/// <summary>
/// Corvinella - surgery condition: the operated part has (or, inverted, has not) the special trauma.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class SpecialTraumaConditionComponent : Component
{
    [DataField(required: true)]
    public SpecialTrauma Trauma;

    [DataField]
    public bool Inverted;
}

/// <summary>
/// Corvinella - surgery condition: the operated part has no special trauma that blocks the bone repair
/// (<see cref="SpecialTraumaSystem.BlocksBoneRepair"/>). Added to the normal bone repair (<c>SurgeryMendBones</c>).
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class BoneRepairBlockedConditionComponent : Component;

/// <summary>
/// Corvinella - a crude surgery (reset a dislocation, cauterize a cut throat). It works on a standing patient and on
/// yourself. Only these surgeries ignore the lying down and the self surgery rules.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrudeSurgeryComponent : Component;

/// <summary>
/// Corvinella - the step of a crude surgery: treats the special trauma, no surgical tool needed and the clothes stay on.
/// Hurts: <see cref="SelfPain"/> general pain when you do it to yourself, <see cref="OtherPain"/> when someone else does.
/// With <see cref="RequiredHeat"/> the item in the active hand has to deal at least that much Heat damage in melee
/// (or be a cautery); the part then takes <see cref="HeatDamage"/> Heat.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrudeTreatmentStepComponent : Component
{
    [DataField(required: true)]
    public SpecialTrauma Trauma;

    [DataField]
    public FixedPoint2 SelfPain = 30;

    [DataField]
    public FixedPoint2 OtherPain = 15;

    [DataField]
    public FixedPoint2 RequiredHeat;

    [DataField]
    public FixedPoint2 HeatDamage;
}

/// <summary>
/// Corvinella - the relocation of a dislocation (jaw or joint, a <see cref="CrudeTreatmentStepComponent"/> step).
/// The time of the step depends on who does it and what with. With a bone setter (<c>BoneSetterComponent</c> on the
/// item in the active hand) the relocation always succeeds and does not hurt. By hand it only works with the
/// <see cref="HandChance"/> chance and hurts on every attempt, the failed ones too (the dislocation stays).
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class RelocationStepComponent : Component
{
    /// <summary>Seconds, by hand, on yourself.</summary>
    [DataField]
    public float HandSelfDuration = 16f;

    /// <summary>Seconds, by hand, somebody helps you.</summary>
    [DataField]
    public float HandOtherDuration = 10f;

    /// <summary>Seconds, with the bone setter, on yourself.</summary>
    [DataField]
    public float SetterSelfDuration = 9f;

    /// <summary>Seconds, with the bone setter, somebody helps you.</summary>
    [DataField]
    public float SetterOtherDuration = 5f;

    /// <summary>Chance to relocate by hand.</summary>
    [DataField]
    public float HandChance = 0.4f;

    public float GetDuration(bool setter, bool self)
    {
        return setter
            ? self ? SetterSelfDuration : SetterOtherDuration
            : self ? HandSelfDuration : HandOtherDuration;
    }
}

/// <summary>
/// Corvinella - the last step of a medical treatment surgery: removes the special trauma (and the marker components
/// of the previous steps). Complete when the part no longer has the trauma.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class TraumaTreatmentStepComponent : Component
{
    [DataField(required: true)]
    public SpecialTrauma Trauma;

    [DataField]
    public ComponentRegistry? RemoveMarkers;
}

/// <summary>
/// Corvinella - neck cut treatment: the vessels of the throat are clamped with a hemostat.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class NeckVesselsClampedComponent : Component;

/// <summary>
/// Corvinella - internal bleeding treatment: the bleeding vessel is exposed with a retractor.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class InternalBleedExposedComponent : Component;

/// <summary>
/// Corvinella - internal bleeding treatment: the bleeding vessel is clamped with a hemostat.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class InternalBleedClampedComponent : Component;

/// <summary>
/// Corvinella - internal bleeding treatment: the vessel is sutured.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class InternalBleedSuturedComponent : Component;

/// <summary>
/// Corvinella - crumbled bones treatment: the bone fragments are glued with bone gel.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrumbledBonesGluedComponent : Component;

/// <summary>
/// Corvinella - crumbled bones treatment: the internal bleeding between the fragments is clamped with a hemostat.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrumbledBonesClampedComponent : Component;

/// <summary>
/// Corvinella - crumbled bones treatment: the fragments are sewn together with medical thread.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrumbledBonesSewnComponent : Component;

/// <summary>
/// Corvinella - crumbled bones treatment: the sewn fragments are glued once more.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class CrumbledBonesRegluedComponent : Component;

#endregion

/// <summary>
/// Raised on the body (server and client) when the special traumas of one of its parts change.
/// </summary>
[ByRefEvent]
public readonly record struct SpecialTraumasChangedEvent(EntityUid Part, SpecialTrauma Trauma, bool Added);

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

    public bool Has(SpecialTrauma trauma)
    {
        return trauma switch
        {
            SpecialTrauma.Dislocation => Dislocation,
            SpecialTrauma.NeckCut => NeckCut,
            SpecialTrauma.InternalBleeding => InternalBleeding,
            _ => false,
        };
    }

    public bool Any => Dislocation || NeckCut || InternalBleeding;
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
}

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

#endregion

/// <summary>
/// Raised on the body (server and client) when the special traumas of one of its parts change.
/// </summary>
[ByRefEvent]
public readonly record struct SpecialTraumasChangedEvent(EntityUid Part, SpecialTrauma Trauma, bool Added);

// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Body.Part;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared._Grit.Exoskeleton;

/// <summary>
/// Corvinella - a powered exoskeleton frame («шкуродёр»). Its effects only work while it is worn in <see cref="Slot"/>:
/// the wearer gets an <see cref="ExoskeletonWearerComponent"/> copying the numbers below.
/// Armour and slowdown are the usual Armor / ClothingSpeedModifier components on the same item.
/// </summary>
[RegisterComponent, NetworkedComponent]
[Access(typeof(ExoskeletonSystem))]
public sealed partial class ExoskeletonFrameComponent : Component
{
    [DataField]
    public string Slot = "neck";

    /// <summary>Damage multiplier of melee hits with a weapon.</summary>
    [DataField]
    public float WeaponDamageMultiplier = 1.5f;

    /// <summary>Damage multiplier of unarmed hits: punches, kicks and shield bashes.</summary>
    [DataField]
    public float UnarmedDamageMultiplier = 2.5f;

    /// <summary>Knockback multiplier of shoves and kicks.</summary>
    [DataField]
    public float KnockbackMultiplier = 1.5f;

    /// <summary>Added to the wearer's maximum «Стойкость».</summary>
    [DataField]
    public float StructureBonus = 100f;

    /// <summary>Bare hands block and parry weapons as if armed.</summary>
    [DataField]
    public bool GuardWithoutWeapon = true;

    [DataField]
    public bool ForbidDodge = true;

    /// <summary>Body parts held by the frame: no bone damage traumas (fractures) and no dislocations there.</summary>
    [DataField]
    public List<BodyPartType> BracedParts = new()
    {
        BodyPartType.Chest, BodyPartType.Groin, BodyPartType.Arm, BodyPartType.Hand, BodyPartType.Leg, BodyPartType.Foot,
    };

    /// <summary>Replaces the wearer's footsteps (over the shoes).</summary>
    [DataField]
    public SoundSpecifier? FootstepSound;
}

/// <summary>
/// Corvinella - added to a mob while it wears an <see cref="ExoskeletonFrameComponent"/> in its slot.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
[Access(typeof(ExoskeletonSystem))]
public sealed partial class ExoskeletonWearerComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid Frame;

    [DataField, AutoNetworkedField]
    public float WeaponDamageMultiplier = 1f;

    [DataField, AutoNetworkedField]
    public float UnarmedDamageMultiplier = 1f;

    [DataField, AutoNetworkedField]
    public float KnockbackMultiplier = 1f;

    [DataField, AutoNetworkedField]
    public float StructureBonus;

    [DataField, AutoNetworkedField]
    public bool GuardWithoutWeapon;

    [DataField, AutoNetworkedField]
    public bool ForbidDodge;

    [DataField, AutoNetworkedField]
    public List<BodyPartType> BracedParts = new();

    /// <summary>The wearer got its FootstepModifier from the frame (removed with it).</summary>
    [DataField, AutoNetworkedField]
    public bool AddedFootsteps;
}

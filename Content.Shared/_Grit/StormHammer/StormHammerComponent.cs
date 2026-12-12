// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Shitmed.Targeting;
using Content.Shared.Damage;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Grit.StormHammer;

/// <summary>
/// Corvinella - «штормовой молот». It recharges by itself from 0 % to 100 % over <see cref="RechargeTime"/>.
/// A full bar holds <see cref="Charges"/> charged hits (two): with the discharge <see cref="Enabled"/> (context menu verb)
/// and at least one hit's share in the bar it is in active mode (glowing veins on the head; the jumping crackle only
/// while the bar is full) and its next landed hit is a charged one: <see cref="ChargedBonusDamage"/> on top of the normal damage,
/// <see cref="ShockDamage"/> to EACH of <see cref="ShockParts"/>, <see cref="HeadShockDamage"/> to each of
/// <see cref="HeadShockParts"/> (a victim that is not a humanoid takes <see cref="NonHumanoidShockDamage"/> once instead), and every victim is knocked down and thrown <see cref="ThrowDistance"/> tiles away.
/// A charged hit spends one hit's share of the bar (the first leaves half, the second empties it). With the discharge disabled the charge keeps growing but is never spent.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
[Access(typeof(StormHammerSystem))]
public sealed partial class StormHammerComponent : Component
{
    /// <summary>
    /// How many charged hits a full charge is enough for. Each charged hit spends 1 / Charges of the bar and the rest
    /// stays; the bar refills linearly over <see cref="RechargeTime"/> from wherever it stands.
    /// </summary>
    [DataField]
    public int Charges = 1;

    [DataField]
    public TimeSpan RechargeTime = TimeSpan.FromMinutes(10);

    /// <summary>The moment the charge was (or would have been) 0 %. Charge grows linearly from here.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan ChargeStart;

    /// <summary>The wielder can turn the discharge off (context menu); off = plain sledgehammer hits.</summary>
    [DataField, AutoNetworkedField]
    public bool Enabled = true;

    /// <summary>A freshly spawned hammer starts fully charged.</summary>
    [DataField]
    public bool StartCharged = true;

    /// <summary>Added to every target of the charged hit (Structural: walls, mechs, barricades).</summary>
    [DataField]
    public DamageSpecifier ChargedBonusDamage = new();

    /// <summary>Dealt to EACH of <see cref="ShockParts"/> of every victim of the charged hit (not split).</summary>
    [DataField]
    public DamageSpecifier ShockDamage = new();

    /// <summary>Torso, arms, hands, legs and feet.</summary>
    [DataField]
    public TargetBodyPart ShockParts = TargetBodyPart.Chest | TargetBodyPart.FullArms | TargetBodyPart.FullLegs;

    /// <summary>Dealt to EACH of <see cref="HeadShockParts"/> (weaker than the limbs).</summary>
    [DataField]
    public DamageSpecifier HeadShockDamage = new();

    [DataField]
    public TargetBodyPart HeadShockParts = TargetBodyPart.Head | TargetBodyPart.Groin;

    /// <summary>
    /// Dealt once, in total, to a victim that is not a humanoid (no <c>HumanoidAppearance</c>: animals, borgs, machines)
    /// instead of the per-limb <see cref="ShockDamage"/> / <see cref="HeadShockDamage"/>. Empty = treat everyone as a humanoid.
    /// </summary>
    [DataField]
    public DamageSpecifier NonHumanoidShockDamage = new();

    [DataField]
    public float ThrowDistance = 3f;

    [DataField]
    public float ThrowSpeed = 10f;

    [DataField]
    public TimeSpan KnockdownTime = TimeSpan.FromSeconds(3);

    /// <summary>Last active state sent to the appearance (server side bookkeeping).</summary>
    [ViewVariables]
    public bool? VisualActive;

    /// <summary>Last "store is full" state sent to the appearance (server side bookkeeping).</summary>
    [ViewVariables]
    public bool? VisualFull;
}

[Serializable, NetSerializable]
public enum StormHammerVisuals : byte
{
    /// <summary>At least one charged hit is ready (veins).</summary>
    Active,

    /// <summary>The store is full (crackle).</summary>
    Full,
}

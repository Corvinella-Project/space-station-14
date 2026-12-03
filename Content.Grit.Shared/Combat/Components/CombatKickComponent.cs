// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// «Пинок»: a wound-up kick (own key, combat mode only). Deals the mob's base unarmed damage total as Blunt,
/// more against someone lying down, pushes the victim back a tile. Blockable and parriable like a punch.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class CombatKickComponent : Component
{
    /// <summary>Wind-up before the mass multiplier.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan Windup = TimeSpan.FromSeconds(0.45);

    [DataField, AutoNetworkedField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(1.5);

    /// <summary>Damage type the whole unarmed damage is converted to.</summary>
    [DataField, AutoNetworkedField]
    public string DamageType = "Blunt";

    /// <summary>Multiplier of the unarmed damage total.</summary>
    [DataField, AutoNetworkedField]
    public float DamageMultiplier = 1f;

    /// <summary>Damage multiplier against targets lying down (knocked down, prone, crit).</summary>
    [DataField, AutoNetworkedField]
    public float ProneMultiplier = 1.5f;

    /// <summary>Base knockback, tiles (scaled by mass and speed like any hit).</summary>
    [DataField, AutoNetworkedField]
    public float Knockback = 1f;

    [DataField]
    public SoundSpecifier? HitSound = new SoundCollectionSpecifier("CombatKickHit", AudioParams.Default.WithPitchScale(0.8f).WithVariation(0.08f));

    [DataField]
    public SoundSpecifier? MissSound = new SoundPathSpecifier("/Audio/Weapons/punchmiss.ogg", AudioParams.Default.WithPitchScale(0.8f));

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextKick;

    /// <summary>A countering kick (after a parry or a dodge) pushes the victim exactly this far, tiles...</summary>
    [DataField, AutoNetworkedField]
    public float CounterKnockback = 3f;

    /// <summary>...and stuns it this long.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan CounterStun = TimeSpan.FromSeconds(1);

    /// <summary>A kick started within this time after deliberately lying down goes to the legs and gets you up at once.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan GroundKickWindow = TimeSpan.FromSeconds(2);

    /// <summary>When this mob last lay down on purpose (the «лечь» key).</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan LayDownTime;

    /// <summary>The kick being wound up is a kick from the floor.</summary>
    [DataField, AutoNetworkedField]
    public bool PendingGroundKick;

    // --- «Удар щитом»: replaces the kick while a shield is held (a kick from the floor stays a kick) ---

    /// <summary>The kick being wound up is a shield bash.</summary>
    [DataField, AutoNetworkedField]
    public bool PendingShieldBash;

    /// <summary>Shield bash cooldown = kick cooldown x this.</summary>
    [DataField, AutoNetworkedField]
    public float BashCooldownMultiplier = 2f;

    /// <summary>Shield bash knockback (normal and countering) = kick knockback x this.</summary>
    [DataField, AutoNetworkedField]
    public float BashKnockbackMultiplier = 2f;

    /// <summary>A countering shield bash knocks the victim down this long (dropping what it holds) instead of the stun.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan BashCounterKnockdown = TimeSpan.FromSeconds(2);

    [DataField]
    public SoundSpecifier? BashHitSound = new SoundPathSpecifier("/Audio/Weapons/smash.ogg", AudioParams.Default.WithPitchScale(0.9f).WithVariation(0.06f));

}

/// <summary>Client asks to kick towards a point (and the entity under the cursor).</summary>
[Serializable, NetSerializable]
public sealed class CombatKickRequestEvent : EntityEventArgs
{
    public readonly NetCoordinates Coordinates;
    public readonly NetEntity? Target;

    public CombatKickRequestEvent(NetCoordinates coordinates, NetEntity? target)
    {
        Coordinates = coordinates;
        Target = target;
    }
}

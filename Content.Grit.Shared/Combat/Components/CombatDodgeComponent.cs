// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

using Content.Grit.Shared.Combat.Systems;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// «Уворот» (Shift+Space in combat mode): for <see cref="Duration"/> every melee hit is fully avoided.
/// Costs <see cref="StaminaCost"/> stamina per use. Not while lying, and not for the victim of a parter.
/// A successful dodge resets the dodge cooldown.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
[Access(typeof(CombatDodgeSystem))]
public sealed partial class CombatDodgeComponent : Component
{
    /// <summary>Melee hits landing before this time are dodged.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan ActiveUntil;

    /// <summary>When the current dodge started (for the icon).</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan DodgeStart;

    /// <summary>No new dodge before this time.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextDodge;

    /// <summary>When the last hit was actually dodged (the icon lingers a bit).</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan LastDodged;

    [DataField, AutoNetworkedField]
    public TimeSpan Duration = TimeSpan.FromSeconds(0.3);

    /// <summary>
    /// Anti-spam: no new dodge for this long after the dodge window ends (start + <see cref="Duration"/>).
    /// Scaled by the body's physics mass relative to <see cref="BaselineMass"/>, like the «Стойкость» maximum:
    /// 0.5 s for light mobs (&lt;= 42.72 kg), 1 s for a human (71.2 kg), 1.5 s for heavy mobs (&gt;= 99.68 kg).
    /// </summary>
    [DataField, AutoNetworkedField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(1);

    /// <summary>Mass of a baseline mob (a human), whose dodge cooldown is <see cref="Cooldown"/>.</summary>
    [DataField, AutoNetworkedField]
    public float BaselineMass = 71.2f;

    /// <summary>How strongly the relative mass changes the cooldown (1.25: +-40 % mass gives +-50 %).</summary>
    [DataField, AutoNetworkedField]
    public float MassFactor = 1.25f;

    /// <summary>Cooldown multiplier floor for light mobs.</summary>
    [DataField, AutoNetworkedField]
    public float MinCooldownMultiplier = 0.5f;

    /// <summary>Cooldown multiplier ceiling for heavy mobs.</summary>
    [DataField, AutoNetworkedField]
    public float MaxCooldownMultiplier = 1.5f;

    [DataField, AutoNetworkedField]
    public float StaminaCost = 8f;

    /// <summary>How long the yellow icon stays after the dodge window (or after a dodged hit).</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan IconLinger = TimeSpan.FromSeconds(0.4);

    [DataField, AutoNetworkedField]
    public float IconAlpha = 0.75f;

    [DataField]
    public SoundSpecifier DodgeSound = new SoundPathSpecifier("/Audio/Weapons/punchmiss.ogg", AudioParams.Default.WithPitchScale(1.3f).WithVolume(-4f).WithVariation(0.05f));
}

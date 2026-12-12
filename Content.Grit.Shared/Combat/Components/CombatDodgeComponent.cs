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
    /// The «Уворот» key is still held since the last dodge started. Melee only cares about the window; arts may use
    /// the hold (e.g. «Драконий раж» blinks away from shots while it is held).
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool Held;

    /// <summary>
    /// Anti-spam: no new dodge for this long after the dodge window ends (start + <see cref="Duration"/>).
    /// Scaled by <see cref="CombatGetDodgeCooldownEvent"/> («Маятник» halves it).
    /// </summary>
    [DataField, AutoNetworkedField]
    public TimeSpan Cooldown = TimeSpan.FromSeconds(1);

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

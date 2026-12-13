// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - persistent pain state of a body, picked from the current general pain (with hysteresis):
/// 0 none, 1 from 80, 2 from 160, 3 from 220. Set by the server, read by the client for the constant dizziness.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class PainStateComponent : Component
{
    [DataField, AutoNetworkedField, ViewVariables]
    public byte State;

    /// <summary>
    /// Next dizziness / darkening episode (server).
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextEpisode;

    /// <summary>
    /// Next vomit roll in the state 3 (server).
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextVomit;

    /// <summary>
    /// Next refresh of the constant shaking: light in the states 1 and 2, strong in the state 3 (server).
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextJitter;

    /// <summary>
    /// The shaking was started by this state, so it is taken away when the state ends (server).
    /// </summary>
    [ViewVariables]
    public bool OwnsJitter;

    /// <summary>
    /// True when this state added the SprintDisabled component (and so has to remove it).
    /// </summary>
    [ViewVariables]
    public bool OwnsSprintDisabled;

    /// <summary>
    /// When every state message was sent last (server), for the message cooldown.
    /// </summary>
    [ViewVariables]
    public Dictionary<string, TimeSpan> MessageTimes = new();
}

/// <summary>
/// Corvinella - the pain does not let the body stand up (pain state 3): it lies and crawls.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PainCrawlComponent : Component;

/// <summary>
/// Corvinella - pain disorientation: the movement input is inverted and sways left and right.
/// Applied in the shared mover code, so the client predicts it.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class PainDisorientedComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan EndTime;

    /// <summary>
    /// Random phase of the sway, so every episode sways differently.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Phase;

    /// <summary>
    /// Maximum sway angle, radians.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Sway = 0.3f;
}

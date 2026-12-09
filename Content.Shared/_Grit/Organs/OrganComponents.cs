// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Grit.Organs;

/// <summary>
/// Corvinella - organ kinds that have their own damage stages.
/// </summary>
public enum OrganType : byte
{
    Lungs,
    Heart,
    Stomach,
    Kidneys,
    Liver,
}

/// <summary>
/// Corvinella - current damage stage of every tracked organ kind of a body (0 = healthy, 1..3 = worse).
/// The stage comes from the best organ of that kind: integrity / integrity cap compared with
/// <see cref="OrganSystem"/> thresholds. Added by the server to bodies that have such organs.
/// Only sent to the owner, the player never gets a message about it, only the effects.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class OrganStateComponent : Component
{
    public override bool SendOnlyToOwner => true;

    [DataField, AutoNetworkedField, ViewVariables]
    public byte Lungs;

    [DataField, AutoNetworkedField, ViewVariables]
    public byte Heart;

    [DataField, AutoNetworkedField, ViewVariables]
    public byte Stomach;

    [DataField, AutoNetworkedField, ViewVariables]
    public byte Kidneys;

    [DataField, AutoNetworkedField, ViewVariables]
    public byte Liver;

    // Server timers of the periodic effects.

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextCough;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextApnea;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextNausea;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextBloodVomit;

    /// <summary>
    /// Pending cough emotes of the lungs (server).
    /// </summary>
    [ViewVariables]
    public int PendingCoughs;

    [ViewVariables]
    public TimeSpan NextPendingCough;

    /// <summary>
    /// When the one-off effect of entering a worse stage last played for every organ kind (server). Healing and
    /// re-damaging an organ around a threshold does not repeat it more often than once per cooldown.
    /// </summary>
    [ViewVariables]
    public Dictionary<(OrganType Organ, byte Stage), TimeSpan> LastEntryEffect = new();
}

/// <summary>
/// Raised on the body (server) when the stage of an organ kind changes.
/// </summary>
[ByRefEvent]
public readonly record struct OrganStageChangedEvent(OrganType Organ, byte OldStage, byte NewStage);

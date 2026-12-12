// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared._Shitmed.Targeting;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - per-limb pain state of a body that has a nerve system.
/// Every limb holds its own pain (capped by its integrity cap); the limbs feed the general pain at
/// <see cref="LimbToGeneral"/> and the general pain is capped by <see cref="GeneralPainCap"/>.
/// Added automatically to every body whose pain is calculated by the Shitmed pain system.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
public sealed partial class PainComponent : Component
{
    /// <summary>
    /// Pain of every limb after painkillers, in absolute units.
    /// </summary>
    [DataField, AutoNetworkedField, ViewVariables]
    public Dictionary<TargetBodyPart, FixedPoint2> LimbPain = new();

    /// <summary>
    /// Reached threshold of every limb: 0 none, 1 warning, 2 medium, 3 strong.
    /// </summary>
    [DataField, AutoNetworkedField, ViewVariables]
    public Dictionary<TargetBodyPart, byte> Levels = new();

    /// <summary>
    /// General pain (the one reflexes react to).
    /// </summary>
    [DataField, AutoNetworkedField, ViewVariables]
    public FixedPoint2 GeneralPain;

    [DataField]
    public FixedPoint2 GeneralPainCap = 300;

    [DataField]
    public float LimbToGeneral = 0.5f;

    /// <summary>
    /// True while the pain is ignored (analgesia or an inorganic body): no limb pain, no effects.
    /// </summary>
    [DataField, AutoNetworkedField, ViewVariables]
    public bool Ignored;

    // Raw input (server): pain of every nerve entity before painkillers, painkiller pool and the decay factor.
    [ViewVariables]
    public Dictionary<EntityUid, FixedPoint2> RawPain = new();

    [ViewVariables]
    public FixedPoint2 Suppression;

    /// <summary>
    /// Suppression at the previous recalculation: a painkiller wearing off brings the pain back, that is not a new blow.
    /// </summary>
    [ViewVariables]
    public FixedPoint2 PreviousSuppression;

    [ViewVariables]
    public FixedPoint2 OtherPain;

    /// <summary>
    /// Pain of every nerve entity (key <see cref="EntityUid.Invalid"/> = the other pain) already taken away by the
    /// Shitmed pain decay after a full heal (server). The relief only grows while a decay runs, never exceeds the raw
    /// pain and does not touch pain that came after the decay started, so a recompute can never bring it back.
    /// </summary>
    [ViewVariables]
    public Dictionary<EntityUid, FixedPoint2> Relief = new();

    /// <summary>
    /// Raw pain and relief of every nerve entity when the current decay started (server).
    /// </summary>
    [ViewVariables]
    public Dictionary<EntityUid, FixedPoint2> DecayBase = new();

    [ViewVariables]
    public Dictionary<EntityUid, FixedPoint2> DecayReliefStart = new();

    /// <summary>
    /// Start time of the Shitmed decay the snapshot above belongs to.
    /// </summary>
    [ViewVariables]
    public TimeSpan DecayStart;

    /// <summary>
    /// Corvinella organs - general pain of the organ damage stages (25 per stage of every organ), lowered by painkillers.
    /// </summary>
    [ViewVariables]
    public FixedPoint2 OrganPain;

    /// <summary>
    /// Corvinella bone traumas - constant general pain of the special traumas (broken ribs), not halved, does not
    /// decay, lowered by painkillers. Server only.
    /// </summary>
    [ViewVariables]
    public FixedPoint2 TraumaPain;

    /// <summary>
    /// Corvinella special traumas - short general pain bumps (resetting a dislocation, cauterizing, eating with a
    /// dislocated jaw). Every bump fades linearly to zero by its end. Not halved, lowered by painkillers. Server only.
    /// </summary>
    [ViewVariables]
    public List<TimedPainEntry> TimedPain = new();

    /// <summary>
    /// Timed slowdown from leg / foot pain.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan SlowUntil;

    [DataField, AutoNetworkedField]
    public float SlowModifier = 1f;

    /// <summary>
    /// Next periodic roll of every limb at its highest threshold (server).
    /// </summary>
    [ViewVariables]
    public Dictionary<TargetBodyPart, TimeSpan> NextPeriodic = new();

    [ViewVariables]
    public TimeSpan NextRefresh;

    /// <summary>
    /// Pending cough emotes (server).
    /// </summary>
    [ViewVariables]
    public int PendingCoughs;

    [ViewVariables]
    public TimeSpan NextCough;

    /// <summary>
    /// Number of personal pain messages sent to this body (server, debugging and tests).
    /// </summary>
    [ViewVariables]
    public int MessagesSent;

    /// <summary>
    /// When every limb threshold message (limb, level) was sent last (server). The same message is not repeated
    /// within <c>PainEffectsSystem.LevelMessageCooldown</c>.
    /// </summary>
    [ViewVariables]
    public Dictionary<(TargetBodyPart Limb, byte Level), TimeSpan> LevelMessageTimes = new();

    /// <summary>
    /// Corvinella pain blackouts - chance and forced sleep time rolled when a general pain reflex fires.
    /// The body is put to forced sleep for <see cref="PainBlackout.Duration"/>; after it the «Проснуться» action wakes it.
    /// </summary>
    [DataField]
    public Dictionary<PainThresholdTypes, PainBlackout> Blackouts = new()
    {
        { PainThresholdTypes.Agony, new PainBlackout { Chance = 0.20f, Duration = TimeSpan.FromSeconds(10) } },
        { PainThresholdTypes.PainShock, new PainBlackout { Chance = 0.40f, Duration = TimeSpan.FromSeconds(20) } },
        { PainThresholdTypes.PainShockAndAgony, new PainBlackout { Chance = 0.70f, Duration = TimeSpan.FromSeconds(50) } },
    };

    /// <summary>
    /// Number of pain blackouts this body had (server, debugging and tests).
    /// </summary>
    [ViewVariables]
    public int BlackoutCount;

    /// <summary>
    /// Number of comas of the maximal pain this body had (server, debugging and tests).
    /// </summary>
    [ViewVariables]
    public int ComaCount;

    /// <summary>
    /// The coma of the maximal pain was started and the general pain has not dropped below the cap since (server):
    /// one coma for one reaching of the cap.
    /// </summary>
    [ViewVariables]
    public bool ComaLatched;

    /// <summary>
    /// When the running coma of the maximal pain ends (server); no new coma starts before.
    /// </summary>
    [ViewVariables]
    public TimeSpan ComaEnd;

    /// <summary>
    /// Number of blackout chance rolls made for this body (server, debugging and tests).
    /// </summary>
    [ViewVariables]
    public int BlackoutRolls;

    /// <summary>
    /// Bonus to the next blackout roll from a big single pain increase (server): taken by the reflex roll if one
    /// fires for the same increase, otherwise rolled on its own at <see cref="SpikeDue"/> for <see cref="SpikeLevel"/>.
    /// </summary>
    [ViewVariables]
    public float SpikeBonus;

    [ViewVariables]
    public PainThresholdTypes SpikeLevel;

    [ViewVariables]
    public TimeSpan SpikeDue;
}

/// <summary>
/// Corvinella - one pain blackout roll: the chance to pass out and the minimal forced sleep.
/// </summary>
[DataDefinition]
public sealed partial class PainBlackout
{
    [DataField]
    public float Chance;

    [DataField]
    public TimeSpan Duration = TimeSpan.FromSeconds(10);
}

/// <summary>
/// Corvinella - a general pain bump that fades from <see cref="Amount"/> at <see cref="Start"/> to 0 at <see cref="End"/>.
/// <see cref="Pooled"/> marks the single pool of slow fading pain (Krav Maga): new pain is added to what is left of it,
/// so however much of it stacks, the whole pool falls at one slow rate.
/// </summary>
public record struct TimedPainEntry(FixedPoint2 Amount, TimeSpan Start, TimeSpan End, bool Pooled = false);

/// <summary>
/// Corvinella - bodies (inorganic races) that never feel pain.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PainImmuneComponent : Component;

/// <summary>
/// Corvinella - the lungs refuse to work for a while because of chest pain.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class PainApneaComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan EndTime;
}

/// <summary>
/// Corvinella - cosmetic concussion from head pain, drawn by the client.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class PainConcussionComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan StartTime;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan EndTime;

    /// <summary>
    /// Strength of the screen distortion, 0..1.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Strength;

    /// <summary>
    /// Darkening of the screen edges, 0..1 (pain state episodes only).
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Darkness;
}

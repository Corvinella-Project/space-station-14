// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Alert;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

using Content.Grit.Shared.Combat.Systems;

namespace Content.Grit.Shared.Combat.Components;

/// <summary>
/// «Стойкость»: the resource the block spends. Every blocked hit drains the damage the block absorbed;
/// a parry costs nothing. At zero the guard breaks and the defender is stunned and dazed.
/// It regenerates like Goob stamina: after <see cref="RegenDelay"/> without a drain, at <see cref="RegenRate"/> of the maximum per second.
/// The maximum scales with the physics mass: Base x (1 + (m / BaselineMass - 1) x MassFactor), clamped to Min..Max.
/// The current value is stored lazily (<see cref="Drained"/> at <see cref="RegenStart"/>) so it predicts without per-tick state.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), AutoGenerateComponentPause]
[Access(typeof(CombatStructureSystem))]
public sealed partial class CombatStructureComponent : Component
{
    /// <summary>Structure of a baseline-mass (71.2 kg, a human) mob.</summary>
    [DataField, AutoNetworkedField]
    public float BaseStructure = 100f;

    [DataField, AutoNetworkedField]
    public float BaselineMass = 71.2f;

    /// <summary>How strongly the relative mass changes the maximum (1.25: +-40 % mass gives +-50 %).</summary>
    [DataField, AutoNetworkedField]
    public float MassFactor = 1.25f;

    [DataField, AutoNetworkedField]
    public float MinStructure = 50f;

    [DataField, AutoNetworkedField]
    public float MaxStructure = 200f;

    /// <summary>Structure missing at <see cref="RegenStart"/> (0 = full).</summary>
    [DataField, AutoNetworkedField]
    public float Drained;

    /// <summary>Regeneration starts at this time.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan RegenStart;

    /// <summary>Pause after the last drain before regeneration starts (Goob stamina: 5 s).</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan RegenDelay = TimeSpan.FromSeconds(5);

    /// <summary>Share of the maximum regenerated per second (0.05: 5 per second for a human, like Goob stamina decay).</summary>
    [DataField, AutoNetworkedField]
    public float RegenRate = 0.05f;

    /// <summary>Was the guard broken: regenerates faster up to <see cref="BrokenFastRegenThreshold"/> (like stamina after a crit) and can't be raised below <see cref="RaiseThreshold"/>.</summary>
    [DataField, AutoNetworkedField]
    public bool Broken;

    /// <summary>Regeneration multiplier after a break.</summary>
    [DataField, AutoNetworkedField]
    public float BrokenRegenMultiplier = 2f;

    /// <summary>After a break the faster regeneration lasts only up to this share of the maximum; above it the normal rate applies.</summary>
    [DataField, AutoNetworkedField]
    public float BrokenFastRegenThreshold = 0.5f;

    /// <summary>After a break the block can be raised again only from this share of the maximum.</summary>
    [DataField, AutoNetworkedField]
    public float RaiseThreshold = 0.25f;

    /// <summary>Stun when the structure runs out.</summary>
    [DataField, AutoNetworkedField]
    public TimeSpan BreakStun = TimeSpan.FromSeconds(3);

    [DataField]
    public ProtoId<AlertPrototype> Alert = "CombatPoise";

    /// <summary>Number of alert icons (severity 0 = empty .. Levels-1 = full).</summary>
    [DataField]
    public short AlertLevels = 11;

    /// <summary>Server: last alert severity shown.</summary>
    [ViewVariables]
    public short LastSeverity = -1;

    /// <summary>Drain multiplier per point of the defender's Brute above <see cref="DrainBruteThreshold"/>.</summary>
    [DataField, AutoNetworkedField]
    public float DrainPerBrute = 0.02f;

    [DataField, AutoNetworkedField]
    public float DrainBruteThreshold = 50f;
}

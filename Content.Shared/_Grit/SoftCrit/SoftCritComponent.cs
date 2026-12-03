// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared._Grit.SoftCrit;

/// <summary>
/// Corvinella - the mob has a soft crit between its old crit threshold and old crit × <see cref="CritMultiplier"/>,
/// where the normal crit starts now. Example for a human: soft crit 100, crit 150, death 200.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class SoftCritComponent : Component
{
    /// <summary>
    /// The crit threshold is moved from X to X × this at map init; soft crit starts at crit / this.
    /// </summary>
    [DataField]
    public float CritMultiplier = 1.5f;

    [DataField, AutoNetworkedField]
    public bool Applied;

    /// <summary>
    /// The mob went into the full crit (or died). It stays in the full crit (unconscious, lying down) until it is healed
    /// below the soft crit threshold (it does not stand up in the band between the two thresholds).
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool WentCrit;

    /// <summary>
    /// Corvinella - a player is in this body (set by the server). Only such bodies get the soft crit; others go into the
    /// full crit at the soft crit threshold. Networked so the client computes the same mob state and health bar.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool HasPlayer;
}

/// <summary>
/// Corvinella - present while the mob is in soft crit (alive, crawling, weak).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class SoftCritStateComponent : Component
{
    /// <summary>
    /// 0 at the start of the soft crit, 1 at the normal crit. Used by the screen overlay.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Progress;
}

/// <summary>
/// Corvinella - raised on the speaker by the chat system to change the chat type (soft crit only whispers).
/// </summary>
[ByRefEvent]
public record struct SpeechTypeEvent(bool Whisper);

/// <summary>
/// Corvinella - raised on the speaker by the chat system before a message goes out on the radio.
/// </summary>
[ByRefEvent]
public record struct RadioMessageEvent(string Message);

/// <summary>
/// Corvinella - broadcast on the client when the local player's soft crit changed (screen overlay).
/// </summary>
public sealed class LocalSoftCritChangedEvent : EntityEventArgs;

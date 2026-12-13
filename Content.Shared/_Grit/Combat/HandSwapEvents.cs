// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.Combat;

/// <summary>
/// Corvinella - raised on the user when an item in its newly selected hand would get the swap delay (melee and guns).
/// Cancelled: the item keeps its own cooldown, no extra delay for the swap.
/// </summary>
[ByRefEvent]
public record struct HandSwapDelayAttemptEvent(EntityUid User, EntityUid Item)
{
    public bool Cancelled;
}

/// <summary>Corvinella - raised on the hands owner after its active hand changed.</summary>
[ByRefEvent]
public readonly record struct ActiveHandSwappedEvent(EntityUid User);

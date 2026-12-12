// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Shared._Grit.Weapons;

/// <summary>
/// Raised on the shooter of a hitscan for each entity its ray crosses (server and the predicting client alike).
/// Set <see cref="Ignored"/> and the ray carries on to whatever is behind the entity (the Krav Maga «Отведение»).
/// </summary>
[ByRefEvent]
public record struct HitscanPassThroughEvent(EntityUid Shooter, EntityUid Crossed, bool Ignored = false);

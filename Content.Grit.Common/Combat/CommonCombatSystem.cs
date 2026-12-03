// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Grit.Common.Combat;

/// <summary>
/// Corvinella - the bits of the combat module that code outside of it (NPC melee) needs.
/// Implemented in Content.Grit.Shared.
/// </summary>
public abstract class CommonCombatSystem : EntitySystem
{
    /// <summary>Is <paramref name="user"/> winding up an attack (light, heavy, kick or power attack) right now.</summary>
    public abstract bool IsWindingUp(EntityUid user);

    /// <summary>
    /// Share of the weapon reach at which an NPC should start a swing: a wound-up swing lands later,
    /// so it is started with some reach to spare. 1 when the swing is not wound up.
    /// </summary>
    public abstract float GetNpcAttackRangeFactor(EntityUid user, EntityUid weapon);
}

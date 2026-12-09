// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>Body helpers for the combat tests.</summary>
public static class CombatTestBody
{
    /// <summary>Deletes the body part of <paramref name="body"/> matching <paramref name="part"/>, with whatever hangs off it.</summary>
    public static bool Amputate(IEntityManager entMan, SharedBodySystem parts, EntityUid body, TargetBodyPart part)
    {
        foreach (var (id, _) in parts.GetBodyChildren(body))
        {
            if (parts.GetTargetBodyPart(id) != part)
                continue;

            entMan.DeleteEntity(id);
            return true;
        }

        return false;
    }
}

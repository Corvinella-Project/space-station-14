// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Weapons;
using Content.Shared.Weapons.Ranged.Components;

namespace Content.Shared.Weapons.Ranged.Systems;

/// <summary>
/// Corvinella - what <see cref="BreakActionSystem"/> needs from a ballistic gun, kept here so that the ballistic
/// provider itself stays as it is upstream.
/// </summary>
public abstract partial class SharedGunSystem
{
    /// <summary>
    /// True if <paramref name="used"/> is something this ballistic gun takes as ammunition (a cartridge it accepts,
    /// or an ammo box that can pour its cartridges into guns).
    /// </summary>
    public bool BreakActionIsAmmoFor(Entity<BallisticAmmoProviderComponent> gun, EntityUid used)
    {
        if (!_whitelistSystem.IsWhitelistFailOrNull(gun.Comp.Whitelist, used))
            return true;

        return TryComp<BallisticAmmoProviderComponent>(used, out var box) && box.MayTransfer;
    }

    /// <summary>
    /// Takes the loaded shells out of the gun and returns them, spawning the ones that are still only counted.
    /// With <paramref name="spentOnly"/> only fired casings come out and live shells stay where they are.
    /// </summary>
    public List<EntityUid> BreakActionTake(Entity<BallisticAmmoProviderComponent> gun, bool spentOnly)
    {
        var taken = new List<EntityUid>();

        for (var i = gun.Comp.Entities.Count - 1; i >= 0; i--)
        {
            var shell = gun.Comp.Entities[i];
            if (spentOnly && !(TryComp<CartridgeAmmoComponent>(shell, out var cartridge) && cartridge.Spent))
                continue;

            gun.Comp.Entities.RemoveAt(i);
            Containers.Remove(shell, gun.Comp.Container);
            taken.Add(shell);
        }

        if (!spentOnly && gun.Comp.UnspawnedCount > 0 && gun.Comp.Proto != null)
        {
            var coordinates = Transform(gun).Coordinates;
            for (var i = 0; i < gun.Comp.UnspawnedCount; i++)
                taken.Add(PredictedSpawnAtPosition(gun.Comp.Proto, coordinates));

            gun.Comp.UnspawnedCount = 0;
            DirtyField(gun.AsNullable(), nameof(BallisticAmmoProviderComponent.UnspawnedCount));
        }

        if (taken.Count > 0)
        {
            DirtyField(gun.AsNullable(), nameof(BallisticAmmoProviderComponent.Entities));
            UpdateBallisticAppearance(gun);
            UpdateAmmoCount(gun);
        }

        return taken;
    }

    /// <summary>Throws the fired casings out of the gun, the way a casing flies out of any other gun.</summary>
    public void BreakActionEjectSpent(Entity<BallisticAmmoProviderComponent> gun, EntityUid? user)
    {
        foreach (var casing in BreakActionTake(gun, true))
            EjectCartridge(GetRandom(gun, user), user, casing);
    }
}

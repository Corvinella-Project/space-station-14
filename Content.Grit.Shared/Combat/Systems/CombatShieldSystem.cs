// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat.Components;
using Content.Shared.Blocking;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared._Grit.Combat;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// Corvinella - shields in the combat system: «Стойкость» bonus by shape, counting as armed for the «Блок»,
/// energy shields against energy blades, and no double reduction of a melee hit taken on the «Блок».
/// </summary>
public sealed partial class CombatShieldSystem : EntitySystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;

    public const float BucklerBonus = 30f;
    public const float RoundBonus = 50f;
    public const float RectangularBonus = 75f;

    public const float BucklerBashDamage = 15f;
    public const float RoundBashDamage = 20f;
    public const float RectangularBashDamage = 30f;

    /// <summary>
    /// The defender whose melee hit is being applied while its «Блок» is up. The shield's own
    /// blocking (BlockingSystem) skips that hit: the guard already took the better of the two reductions.
    /// </summary>
    private EntityUid? _guardedTarget;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CombatShieldComponent, CombatShieldBlockAttemptEvent>(OnBlockAttempt);
    }

    private void OnBlockAttempt(Entity<CombatShieldComponent> ent, ref CombatShieldBlockAttemptEvent args)
    {
        if (_guardedTarget != null && _guardedTarget == args.User)
            args.Cancelled = true;
    }

    /// <summary>Starts applying a melee hit to a defender that holds the «Блок».</summary>
    public void BeginGuardedHit(EntityUid target)
    {
        _guardedTarget = target;
    }

    public void EndGuardedHit()
    {
        _guardedTarget = null;
    }

    public static float GetBonus(CombatShieldComponent shield)
    {
        if (shield.StructureBonus is { } bonus)
            return bonus;

        return shield.Size switch
        {
            CombatShieldSize.Buckler => BucklerBonus,
            CombatShieldSize.Rectangular => RectangularBonus,
            CombatShieldSize.None => 0f,
            _ => RoundBonus,
        };
    }

    /// <summary>Extra «Стойкость» damage a bash with this shield deals.</summary>
    public static float GetBashStructureDamage(CombatShieldComponent shield)
    {
        if (shield.BashStructureDamage is { } damage)
            return damage;

        return shield.Size switch
        {
            CombatShieldSize.Buckler => BucklerBashDamage,
            CombatShieldSize.Round => RoundBashDamage,
            CombatShieldSize.Rectangular => RectangularBashDamage,
            _ => 0f,
        };
    }

    /// <summary>
    /// The held item a shield bash is done with: a combat shield (the hardest-hitting one), else any other held
    /// item that blocks like a shield (no extra «Стойкость» damage).
    /// </summary>
    public bool TryGetBashShield(EntityUid user, out EntityUid shieldUid, out float structureDamage)
    {
        shieldUid = default;
        structureDamage = 0f;
        var found = false;
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (TryComp<CombatShieldComponent>(held, out var shield))
            {
                var damage = GetBashStructureDamage(shield);
                if (!found || damage > structureDamage)
                {
                    shieldUid = held;
                    structureDamage = damage;
                    found = true;
                }

                continue;
            }

            if (!found && HasComp<BlockingComponent>(held))
            {
                shieldUid = held;
                found = true;
            }
        }

        return found;
    }

    /// <summary>The held shield with the biggest «Стойкость» bonus, if any.</summary>
    public Entity<CombatShieldComponent>? GetHeldShield(EntityUid user)
    {
        Entity<CombatShieldComponent>? best = null;
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (!TryComp<CombatShieldComponent>(held, out var shield))
                continue;

            if (best == null || GetBonus(shield) > GetBonus(best.Value.Comp))
                best = (held, shield);
        }

        return best;
    }

    public bool HoldsShield(EntityUid user)
    {
        return GetHeldShield(user) != null;
    }

    public float GetHeldStructureBonus(EntityUid user)
    {
        return GetHeldShield(user) is { } shield ? GetBonus(shield.Comp) : 0f;
    }

    /// <summary>An energy shield that is switched on (or can't be switched at all).</summary>
    public bool IsActiveEnergyShield(Entity<CombatShieldComponent> shield)
    {
        if (!shield.Comp.Energy)
            return false;

        return !TryComp<ItemToggleComponent>(shield, out var toggle) || _toggle.IsActivated((shield, toggle));
    }

    public bool HoldsActiveEnergyShield(EntityUid user)
    {
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (TryComp<CombatShieldComponent>(held, out var shield) && IsActiveEnergyShield((held, shield)))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How much of a weapon hit the «Блок» absorbs with a held shield: what the shield's own raised block would stop
    /// (its <see cref="BlockingComponent.ActiveBlockFraction"/> and active modifiers, the item's protection stats),
    /// never less than <paramref name="weaponReduction"/>. The shield's own blocking is then skipped for that hit, so the two never stack.
    /// </summary>
    public float GetGuardReduction(EntityUid user, float weaponReduction, DamageSpecifier damage, out EntityUid? shieldUid)
    {
        shieldUid = null;
        var best = weaponReduction;
        var total = damage.GetTotal().Float();
        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (!HasComp<CombatShieldComponent>(held))
                continue;

            shieldUid ??= held;
            if (total <= 0f || !TryComp<BlockingComponent>(held, out var blocking))
                continue;

            var reduction = GetShieldReduction(blocking, damage, total);
            if (reduction > best)
            {
                best = reduction;
                shieldUid = held;
            }
        }

        return Math.Clamp(best, 0f, 1f);
    }

    /// <summary>The share of <paramref name="damage"/> the shield stops when raised, by its own stats.</summary>
    public static float GetShieldReduction(BlockingComponent blocking, DamageSpecifier damage, float total)
    {
        var fraction = Math.Clamp(blocking.ActiveBlockFraction, 0f, 1f);
        var split = damage * fraction;
        var modifier = blocking.ActiveBlockDamageModifier ?? blocking.PassiveBlockDamageModifer;
        var blowthrough = DamageSpecifier.ApplyModifierSet(split, DamageSpecifier.PenetrateArmor(modifier, damage.ArmorPenetration));
        var through = total * (1f - fraction) + Math.Max(0f, blowthrough.GetTotal().Float());
        return Math.Clamp(1f - through / total, 0f, 1f);
    }
}

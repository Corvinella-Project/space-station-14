// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Wounds;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Systems;
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared._Grit.Health;

/// <summary>
/// Corvinella - health rules of body parts: per part natural regeneration limits, blunt limb destruction
/// (blunt never tears limbs off) and the damage of the vital parts for the body gib.
/// </summary>
public sealed class HealthRulesSystem : EntitySystem
{
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly WoundSystem _wounds = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;

    public static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    // Dismemberment chance curve (TraumaChance.DismembermentChance): zero at integrity^Exponent = 2 * cap.
    public const float DismemberExponent = 1.3f;

    /// <summary>
    /// Slash dismemberment starts this much damage later than the base curve.
    /// </summary>
    public const float SlashDismemberOffset = 30f;

    /// <summary>
    /// Blunt destroys a part at this multiple of the damage the slash dismemberment starts at.
    /// </summary>
    public const float BluntDestroyFactor = 2f;

    /// <summary>
    /// Flat extra blunt damage added on top of the destruction threshold of every part.
    /// </summary>
    public const float BluntDestroyExtra = 50f;

    /// <summary>
    /// Natural regeneration works while the part damage is below this.
    /// </summary>
    public static FixedPoint2 DefaultRegenLimit(BodyPartType type)
    {
        return type switch
        {
            BodyPartType.Head or BodyPartType.Chest or BodyPartType.Groin => 50,
            _ => 40, // arms, legs, hands, feet, tails and the rest
        };
    }

    public FixedPoint2 GetRegenLimit(EntityUid part)
    {
        if (TryComp<RegenLimitComponent>(part, out var limit))
            return limit.Limit;

        return DefaultRegenLimit(CompOrNull<BodyPartComponent>(part)?.PartType ?? BodyPartType.Other);
    }

    /// <summary>
    /// Replaces the Shitmed "integrity above 45" rule: the part heals by itself only while it is damaged
    /// less than its regeneration limit.
    /// </summary>
    public bool CanNaturallyHeal(EntityUid part, WoundableComponent woundable)
    {
        var damage = woundable.IntegrityCap - woundable.WoundableIntegrity;
        return damage > 0 && damage < GetRegenLimit(part);
    }

    /// <summary>
    /// Damage at which the slash dismemberment chance becomes positive (base curve, bone penalty 1, shifted by
    /// <see cref="SlashDismemberOffset"/>).
    /// </summary>
    public static float SlashDismemberStartDamage(float cap)
    {
        var zeroIntegrity = MathF.Pow(2f * cap, 1f / DismemberExponent);
        return cap - zeroIntegrity + SlashDismemberOffset;
    }

    public static float BluntDestroyDamage(float cap)
    {
        return SlashDismemberStartDamage(cap) * BluntDestroyFactor + BluntDestroyExtra;
    }

    /// <summary>
    /// Can blunt damage destroy this part at all (not the chest or the groin).
    /// </summary>
    public static bool CanBluntDestroy(BodyPartType type)
    {
        return type is not (BodyPartType.Chest or BodyPartType.Groin or BodyPartType.Other);
    }

    #region Blunt destruction

    private readonly HashSet<EntityUid> _pendingDestroy = new();

    /// <summary>
    /// Called by the wound system for every damage change of a woundable (before the Shitmed handling).
    /// Counts the blunt damage including the overflow past the integrity cap.
    /// </summary>
    public void OnWoundableDamageChanged(EntityUid part, WoundableComponent woundable, DamageChangedEvent args)
    {
        if (_net.IsClient
            || args.UncappedDamage == null
            || !args.UncappedDamage.DamageDict.TryGetValue(Blunt, out var blunt)
            || blunt == 0
            || !TryComp<BodyPartComponent>(part, out var bodyPart)
            || bodyPart.Body == null
            || !CanBluntDestroy(bodyPart.PartType))
            return;

        var actual = CompOrNull<DamageableComponent>(part)?.Damage.DamageDict.GetValueOrDefault(Blunt) ?? FixedPoint2.Zero;
        var comp = EnsureComp<BluntDamageComponent>(part);
        // Healing takes away from the total, a fully healed blunt damage clears the overflow.
        comp.Accumulated = actual <= 0 ? FixedPoint2.Zero : FixedPoint2.Max(actual, comp.Accumulated + blunt);

        if (blunt > 0 && comp.Accumulated >= BluntDestroyDamage(woundable.IntegrityCap.Float()))
            _pendingDestroy.Add(part); // Destroyed on the next tick, not from inside the damage handling.
    }

    public FixedPoint2 GetAccumulatedBlunt(EntityUid part)
    {
        return CompOrNull<BluntDamageComponent>(part)?.Accumulated ?? FixedPoint2.Zero;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_pendingDestroy.Count == 0)
            return;

        var pending = new List<EntityUid>(_pendingDestroy);
        _pendingDestroy.Clear();
        foreach (var part in pending)
        {
            if (TerminatingOrDeleted(part)
                || !TryComp<WoundableComponent>(part, out var woundable)
                || !TryComp<BodyPartComponent>(part, out var bodyPart)
                || bodyPart.Body == null
                || woundable.ParentWoundable is not { } parent
                || woundable.WoundableSeverity == WoundableSeverity.Severed)
                continue;

            _wounds.DestroyWoundable(parent, part, woundable);
        }
    }

    #endregion

    #region Body gib

    /// <summary>
    /// Damage of the given type on the attached parts of the given types (the chest and the groin for the gib).
    /// Bodies without such parts use their whole damage.
    /// </summary>
    public FixedPoint2 GetPartsDamage(EntityUid body, ProtoId<DamageTypePrototype> type, BodyPartType parts)
    {
        if (!TryComp<BodyComponent>(body, out _))
            return CompOrNull<DamageableComponent>(body)?.Damage.DamageDict.GetValueOrDefault(type) ?? FixedPoint2.Zero;

        var total = FixedPoint2.Zero;
        var found = false;
        foreach (var (uid, part) in _body.GetBodyChildren(body))
        {
            if ((part.PartType & parts) == 0 || !TryComp<DamageableComponent>(uid, out var damageable))
                continue;

            found = true;
            total += damageable.Damage.DamageDict.GetValueOrDefault(type);
        }

        // Creatures whose body has none of these parts keep the old rule (the whole damage).
        if (!found)
            return CompOrNull<DamageableComponent>(body)?.Damage.DamageDict.GetValueOrDefault(type) ?? FixedPoint2.Zero;

        return total;
    }

    #endregion
}

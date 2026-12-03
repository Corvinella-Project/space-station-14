// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Traumas.Systems;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Damage.Prototypes;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Shared._Grit.Organs;

/// <summary>
/// Corvinella - which organ an OrganDamage trauma hits, how hard, and how the "Heal Organs" surgery repairs them.
/// <list type="bullet">
/// <item>Chest hits pick among the heart, the lungs and the stomach (wherever the stomach lives) with damage type
/// weights: Blunt lungs 50 / heart 25 / stomach 25, Piercing a third each, Slash stomach 50 / heart 25 / lungs 25,
/// any other type equal.</item>
/// <item>Groin hits pick the kidneys, the liver or the stomach equally.</item>
/// <item>Other parts (head) pick any organ of the part equally.</item>
/// </list>
/// Dead (0 integrity) or missing organs are never picked, their weight goes to the living candidates.
/// A body whose species has none of the chest / groin organ kinds falls back to the organs of the hit part.
/// </summary>
public sealed class OrganTraumaSystem : EntitySystem
{
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly TraumaSystem _trauma = default!;

    /// <summary>
    /// Organ integrity lost per point of wound growth of an OrganDamage trauma.
    /// </summary>
    public const float OrganDamageMultiplier = 1.1f;

    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";
    private static readonly ProtoId<DamageTypePrototype> Piercing = "Piercing";
    private static readonly ProtoId<DamageTypePrototype> Slash = "Slash";

    private static readonly (OrganType Type, float Weight)[] ChestBlunt =
        { (OrganType.Lungs, 0.5f), (OrganType.Heart, 0.25f), (OrganType.Stomach, 0.25f) };

    private static readonly (OrganType Type, float Weight)[] ChestSlash =
        { (OrganType.Stomach, 0.5f), (OrganType.Heart, 0.25f), (OrganType.Lungs, 0.25f) };

    private static readonly (OrganType Type, float Weight)[] ChestEqual =
        { (OrganType.Heart, 1f), (OrganType.Lungs, 1f), (OrganType.Stomach, 1f) };

    private static readonly (OrganType Type, float Weight)[] GroinEqual =
        { (OrganType.Kidneys, 1f), (OrganType.Liver, 1f), (OrganType.Stomach, 1f) };

    /// <summary>
    /// Organ kind weights of a hit on the given part type, null = organs of the hit part, equally.
    /// </summary>
    public static (OrganType Type, float Weight)[]? GetKindWeights(BodyPartType partType, ProtoId<DamageTypePrototype>? damageType)
    {
        return partType switch
        {
            BodyPartType.Chest when damageType == Blunt => ChestBlunt,
            BodyPartType.Chest when damageType == Slash => ChestSlash,
            BodyPartType.Chest => ChestEqual, // Piercing and everything else: a third each
            BodyPartType.Groin => GroinEqual,
            _ => null,
        };
    }

    /// <summary>
    /// Living organs an OrganDamage trauma on <paramref name="part"/> may hit, with normalized weights (sum 1).
    /// Empty if there is nothing alive to hit.
    /// </summary>
    public List<(EntityUid Organ, float Weight)> GetTargetWeights(EntityUid part, ProtoId<DamageTypePrototype>? damageType)
    {
        var result = new List<(EntityUid Organ, float Weight)>();
        if (!TryComp<BodyPartComponent>(part, out var partComp))
            return result;

        if (partComp.Body is { } body && GetKindWeights(partComp.PartType, damageType) is { } kinds)
        {
            // Every organ of the wanted kinds in the whole body (the stomach lives in the groin).
            var anyOfKind = false;
            foreach (var (kind, weight) in kinds)
            {
                var alive = new List<EntityUid>();
                foreach (var organ in _body.GetBodyOrgans(body))
                {
                    if (!OrganSystem.TryGetOrganType(organ.Component.SlotId, out var type) || type != kind)
                        continue;

                    anyOfKind = true;
                    if (organ.Component.OrganIntegrity > 0)
                        alive.Add(organ.Id);
                }

                foreach (var organ in alive)
                    result.Add((organ, weight / alive.Count));
            }

            // A species without these organ kinds at all uses the organs of the hit part.
            if (anyOfKind)
                return Normalize(result);
        }

        foreach (var organ in _body.GetPartOrgans(part, partComp))
        {
            if (organ.Component.OrganIntegrity > 0)
                result.Add((organ.Id, 1f));
        }

        return Normalize(result);
    }

    private static List<(EntityUid Organ, float Weight)> Normalize(List<(EntityUid Organ, float Weight)> list)
    {
        var total = 0f;
        foreach (var (_, weight) in list)
            total += weight;

        if (total <= 0f)
        {
            list.Clear();
            return list;
        }

        for (var i = 0; i < list.Count; i++)
            list[i] = (list[i].Organ, list[i].Weight / total);

        return list;
    }

    /// <summary>
    /// True if an OrganDamage trauma on the part has a living organ to hit.
    /// </summary>
    public bool HasTarget(EntityUid part, ProtoId<DamageTypePrototype>? damageType)
    {
        return GetTargetWeights(part, damageType).Count > 0;
    }

    /// <summary>
    /// Picks the organ hit by an OrganDamage trauma on the part. <paramref name="roll"/> in [0, 1) replaces the
    /// random roll (tests).
    /// </summary>
    public EntityUid? SelectOrgan(EntityUid part, ProtoId<DamageTypePrototype>? damageType, float? roll = null)
    {
        var weights = GetTargetWeights(part, damageType);
        if (weights.Count == 0)
            return null;

        var value = roll ?? _random.NextFloat();
        foreach (var (organ, weight) in weights)
        {
            if (value < weight)
                return organ;

            value -= weight;
        }

        return weights[^1].Organ;
    }

    /// <summary>
    /// "Heal Organs" surgery step: repairs up to <paramref name="amount"/> organ damage in total, only on the
    /// organs of the operated part, the most damaged organ first. Returns the amount healed.
    /// </summary>
    public FixedPoint2 HealPartOrgans(EntityUid part, FixedPoint2 amount)
    {
        var healed = FixedPoint2.Zero;
        if (amount <= 0)
            return healed;

        var organs = _body.GetPartOrgans(part)
            .Where(o => o.Component.IntegrityModifiers.Count > 0)
            .OrderBy(o => o.Component.OrganIntegrity)
            .ToList();

        foreach (var (organ, comp) in organs)
        {
            foreach (var (key, value) in comp.IntegrityModifiers.ToList())
            {
                if (amount <= 0)
                    return healed;

                if (value <= amount)
                {
                    // Fully healed modifier: removed, no zero leftovers.
                    _trauma.TryRemoveOrganDamageModifier(organ, key.Item2, key.Item1, comp);
                    amount -= FixedPoint2.Max(value, 0);
                    healed += FixedPoint2.Max(value, 0);
                }
                else
                {
                    _trauma.TryChangeOrganDamageModifier(organ, -amount, key.Item2, key.Item1, comp);
                    healed += amount;
                    amount = 0;
                }
            }
        }

        return healed;
    }
}

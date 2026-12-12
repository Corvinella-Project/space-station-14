// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Traumas;
using Content.Shared.Body.Part;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared._Grit.Traumas;

/// <summary>
/// Corvinella - the traumas of the bone-counting manual (<see cref="SpecialTrauma.BrokenRibs"/>,
/// <see cref="SpecialTrauma.ShatteredJoint"/>, <see cref="SpecialTrauma.CrumbledBones"/>) can also happen from
/// ordinary damage. A body part that takes a hit of at least <see cref="SpecialTraumaChancesPrototype.MinBruteDamage"/>
/// brute damage (server) rolls the chances of its bone stage after the hit: the first stage (Damaged), the second
/// (Cracked) or the third (Broken); a whole bone never rolls.
/// <list type="bullet">
/// <item>broken ribs: the chest only (5 / 10 / 20 %);</item>
/// <item>shattered joint: an arm, a hand, a leg or a foot (5 / 10 / 20 %);</item>
/// <item>crumbled bones: any part (3.75 / 7.5 / 15 %).</item>
/// </list>
/// The damage of the combos themselves doesn't roll (<see cref="SuppressRolls"/>): their own chances stay as they were.
/// </summary>
public sealed partial class OrdinaryDamageTraumaSystem : EntitySystem
{
    public static readonly ProtoId<SpecialTraumaChancesPrototype> ChancesId = "SpecialTraumaChances";

    [Dependency] private INetManager _net = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SpecialTraumaSystem _traumas = default!;

    /// <summary>
    /// While set, the damage doesn't roll the ordinary chances. Set by the martial art combos around their own damage.
    /// </summary>
    public bool SuppressRolls;

    private static readonly string[] BruteTypes = ["Blunt", "Slash", "Piercing"];

    /// <summary>
    /// The chances in use.
    /// </summary>
    public SpecialTraumaChancesPrototype Chances => _proto.Index(ChancesId);

    /// <summary>
    /// Called by the wound system at the end of its damage handling of a body part (server), when the wounds of the hit
    /// have already put the bone into the stage this hit left it in.
    /// </summary>
    public void OnPartDamaged(EntityUid uid, DamageChangedEvent args)
    {
        if (_net.IsClient
            || SuppressRolls
            || !args.DamageIncreased
            || args.DamageDelta is not { } delta
            || !TryComp<BodyPartComponent>(uid, out var partComp)
            || partComp.Body is not { } body
            || _mobState.IsDead(body))
            return;

        var part = new Entity<BodyPartComponent>(uid, partComp);

        var brute = FixedPoint2.Zero;
        foreach (var type in BruteTypes)
        {
            if (delta.DamageDict.TryGetValue(type, out var value) && value > FixedPoint2.Zero)
                brute += value;
        }

        var chances = Chances;
        if (brute < chances.MinBruteDamage || _traumas.GetBoneSeverity(part) is not { } severity)
            return;

        RollPart(part, severity, chances);
    }

    /// <summary>
    /// Rolls the traumas the part can get from its bone stage (server).
    /// </summary>
    public void RollPart(Entity<BodyPartComponent> part, BoneSeverity severity, SpecialTraumaChancesPrototype chances)
    {
        RollTrauma(part, SpecialTrauma.BrokenRibs, chances.BrokenRibs.Get(severity));
        RollTrauma(part, SpecialTrauma.ShatteredJoint, chances.ShatteredJoint.Get(severity));
        RollTrauma(part, SpecialTrauma.CrumbledBones, chances.CrumbledBones.Get(severity));
    }

    private void RollTrauma(Entity<BodyPartComponent> part, SpecialTrauma trauma, float chance)
    {
        // Nothing to roll for: a part that can't have it, the chance of a whole bone, or the trauma it already has.
        if (chance <= 0f
            || !SpecialTraumaSystem.CanHave(part.Comp.PartType, trauma)
            || _traumas.HasTrauma(part, trauma)
            || !_traumas.Roll(chance))
            return;

        _traumas.TryAddTrauma(part.AsNullable(), trauma);
    }
}

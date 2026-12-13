// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Shared.Mobs.Components;

namespace Content.Goobstation.Shared.MartialArts;

/// <summary>
/// This handles determining if a combo was performed.
/// </summary>
public partial class SharedMartialArtsSystem
{
    private void InitializeCanPerformCombo()
    {
        SubscribeLocalEvent<CanPerformComboComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<CanPerformComboComponent, ComboAttackPerformedEvent>(OnAttackPerformed);
        SubscribeLocalEvent<CanPerformComboComponent, ComboBeingPerformedEvent>(OnComboBeingPerformed);
        SubscribeLocalEvent<CanPerformComboComponent, SaveLastAttacksEvent>(OnSave);
        SubscribeLocalEvent<CanPerformComboComponent, ResetLastAttacksEvent>(OnReset);
        SubscribeLocalEvent<CanPerformComboComponent, LoadLastAttacksEvent>(OnLoad);
    }

    private void OnLoad(Entity<CanPerformComboComponent> ent, ref LoadLastAttacksEvent args)
    {
        if (ent.Comp.LastAttacksSaved == null)
            return;

        ent.Comp.LastAttacks = ent.Comp.LastAttacksSaved;
        ent.Comp.LastAttacksSaved = null;

        if (args.Dirty)
            Dirty(ent);
    }

    private void OnReset(Entity<CanPerformComboComponent> ent, ref ResetLastAttacksEvent args)
    {
        ent.Comp.LastAttacks.Clear();

        if (args.Dirty)
            Dirty(ent);
    }

    private void OnSave(Entity<CanPerformComboComponent> ent, ref SaveLastAttacksEvent args)
    {
        ent.Comp.LastAttacksSaved = new(ent.Comp.LastAttacks);
    }

    private void OnMapInit(EntityUid uid, CanPerformComboComponent component, MapInitEvent args)
    {
        foreach (var item in component.RoundstartCombos)
        {
            component.AllowedCombos.Add(_proto.Index(item));
        }
    }

    private void OnAttackPerformed(EntityUid uid, CanPerformComboComponent component, ComboAttackPerformedEvent args)
    {
        if (!HasComp<MobStateComponent>(args.Target))
            return;

        // Corvinella - a hit on another target no longer clears the series (it counts as a step); only the reset
        // timer, a hit with a weapon and finishing a combo do.

        // Corvinella - a swing that lands on your own body (the cursor over yourself) isn't an attack on anyone: it doesn't
        // add a step, make you your own combo target or clear the series. Only the self-combos (a shove on yourself) count.
        if (args.Performer == args.Target
            && !component.AllowedCombos.Any(c => c.PerformOnSelf && c.AttackTypes.Contains(args.Type)))
            return;

        var afterEv = new AfterComboCheckEvent(uid, args.Target, args.Weapon, args.Type);

        // Corvinella - an art may count the hits of its own weapons as combo steps.
        ComboAttackType? weaponStep = null;
        if (args.Weapon != uid)
        {
            var stepEv = new ComboWeaponStepEvent(uid, args.Target, args.Weapon, args.Type);
            RaiseLocalEvent(uid, ref stepEv);
            weaponStep = stepEv.Step;

            // Corvinella - one wide swing over several victims is one step, not one per victim.
            if (stepEv.Skip)
                return;
        }

        if (args.Weapon != uid && weaponStep == null)
        {
            component.LastAttacks.Clear();
            RaiseLocalEvent(uid, ref afterEv);
            Dirty(uid, component);
            return;
        }

        component.CurrentTarget = args.Target;
        component.ResetTime = _timing.CurTime + TimeSpan.FromSeconds(5);
        // Corvinella - the combat code may record the attack as something more specific (a power attack).
        if (weaponStep is { } step) // Corvinella
            component.LastAttacks.Add(step);
        else
        {
            var recordEv = new ComboRecordAttackEvent(uid, args.Target, args.Type);
            RaiseLocalEvent(uid, ref recordEv, true);
            component.LastAttacks.Add(recordEv.Type);
        }
        if (component.LastAttacksLimit >= 0)
        {
            var difference = component.LastAttacks.Count - component.LastAttacksLimit;
            if (difference > 0)
                component.LastAttacks.RemoveRange(0, difference);
        }
        // Corvinella - an art may keep the series longer (or shorter) than the usual wait
        var resetEv = new ComboResetDelayEvent(uid);
        RaiseLocalEvent(uid, ref resetEv);
        if (resetEv.Delay is { } resetDelay)
            component.ResetTime = _timing.CurTime + resetDelay;
        CheckCombo(uid, args.Target, component);
        RaiseLocalEvent(uid, ref afterEv);
        Dirty(uid, component);
    }

    private void CheckCombo(EntityUid uid, EntityUid target, CanPerformComboComponent comp)
    {
        var success = false;

        foreach (var proto in comp.AllowedCombos)
        {
            if (success)
                break;

            // If we are targeting ourselves and combo doesn't allow it (or otherwise), then continue
            if (uid == target != proto.PerformOnSelf)
                continue;

            var sum = comp.LastAttacks.Count - proto.AttackTypes.Count;
            if (sum < 0)
                continue;

            var list = comp.LastAttacks.GetRange(sum, proto.AttackTypes.Count).AsEnumerable();
            var attackList = proto.AttackTypes.AsEnumerable();

            if (!list.SequenceEqual(attackList, proto.StrictAttackTypes ? ComboStepComparer.Strict : ComboStepComparer.Instance) || proto.ResultEvent == null) // Corvinella - comparer
                continue;
            var beingPerformedEv = new ComboBeingPerformedEvent(proto.ID);
            var ev = proto.ResultEvent;

            RaiseLocalEvent(uid, beingPerformedEv);
            RaiseLocalEvent(uid, ev);
        }
    }
    private void OnComboBeingPerformed(Entity<CanPerformComboComponent> ent, ref ComboBeingPerformedEvent args)
    {
        ent.Comp.BeingPerformed = args.ProtoId;
    }
}

// Corvinella-start
/// <summary>A combo step matches the same attack; a step asking for Harm also takes a «Тяжёлая атака».</summary>
public sealed class ComboStepComparer : IEqualityComparer<ComboAttackType>
{
    public static readonly ComboStepComparer Instance = new();

    /// <summary>For combos with <see cref="ComboPrototype.StrictAttackTypes"/>: a step matches only the very same attack.</summary>
    public static readonly IEqualityComparer<ComboAttackType> Strict = EqualityComparer<ComboAttackType>.Default;

    /// <summary><paramref name="performed"/> satisfies the combo step <paramref name="wanted"/>.</summary>
    public static bool Matches(ComboAttackType performed, ComboAttackType wanted)
    {
        return performed == wanted || performed == ComboAttackType.Heavy && wanted == ComboAttackType.Harm;
    }

    public bool Equals(ComboAttackType x, ComboAttackType y)
    {
        return Matches(x, y);
    }

    public int GetHashCode(ComboAttackType obj)
    {
        return 0;
    }
}
// Corvinella-end

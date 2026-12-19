// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Armor; // Corvinella

using Content.Shared.Clothing.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Examine;
using Content.Shared.Inventory;
using Content.Shared.Silicons.Borgs;
using Content.Shared.Verbs;
using Robust.Shared.GameStates;
using Robust.Shared.Utility;

// Shitmed Change
using System.Linq;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Localizations;

namespace Content.Shared.Armor;

/// <summary>
///     This handles logic relating to <see cref="ArmorComponent" />
/// </summary>
public abstract partial class SharedArmorSystem : EntitySystem // Goob - partial
{
    [Dependency] private readonly ExamineSystemShared _examine = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;

    private readonly List<DamageModifierSet> _armorStack = new(); // Corvinella

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ArmorComponent, InventoryRelayedEvent<DamageModifyEvent>>(OnRelayDamageModify);
        SubscribeLocalEvent<ArmorComponent, InventoryRelayedEvent<CoefficientQueryEvent>>(OnCoefficientQuery);
        SubscribeLocalEvent<ArmorComponent, BorgModuleRelayedEvent<DamageModifyEvent>>(OnBorgDamageModify);
        SubscribeLocalEvent<ArmorComponent, GetVerbsEvent<ExamineVerb>>(OnArmorVerbExamine);
    }

    private void OnDamageModify(EntityUid uid, ArmorComponent component, DamageModifyEvent args)
    {
        if (args.TargetPart == null)
            return;

        var (partType, _) = _body.ConvertTargetBodyPart(args.TargetPart);

        if (component.ArmorCoverage.Contains(partType))
            args.Damage = StaticArmor.ApplyArmor(args.Damage, component.Modifiers, args.StaticArmorPelletCount, args.StaticArmorPercentageHeat, args.StaticArmorSplitParts); // Corvinella - static armor
    }

    /// <summary>
    /// Get the total Damage reduction value of all equipment caught by the relay.
    /// </summary>
    /// <param name="ent">The item that's being relayed to</param>
    /// <param name="args">The event, contains the running count of armor percentage as a coefficient</param>
    private void OnCoefficientQuery(Entity<ArmorComponent> ent, ref InventoryRelayedEvent<CoefficientQueryEvent> args)
    {
        if (TryComp<MaskComponent>(ent, out var mask) && mask.IsToggled)
            return;

        foreach (var armorCoefficient in ent.Comp.Modifiers.Coefficients)
        {
            args.Args.DamageModifiers.Coefficients[armorCoefficient.Key] = args.Args.DamageModifiers.Coefficients.TryGetValue(armorCoefficient.Key, out var coefficient) ? coefficient * armorCoefficient.Value : armorCoefficient.Value;
        }
    }

    private void OnRelayDamageModify(EntityUid uid, ArmorComponent component, InventoryRelayedEvent<DamageModifyEvent> args)
    {
        if (TryComp<MaskComponent>(uid, out var mask) && mask.IsToggled)
            return;

        // Goob-Fix-Start
        if (args.Args.TargetPart == null)
            return;

        var (partType, _) = _body.ConvertTargetBodyPart(args.Args.TargetPart);

        if (component.ArmorCoverage.Contains(partType))
            ApplyRelayedArmor(uid, component, partType, args); // Corvinella - static armor, several pieces on one part
        // Goob-Fix-End
    }

    // Corvinella-start
    /// <summary>
    /// Several worn pieces can cover the hit body part (helmet + gas mask). The first of them in the relay order applies
    /// all of them at once through <see cref="StaticArmor.ApplyArmorStack(DamageSpecifier, IReadOnlyList{DamageModifierSet})"/>
    /// (per damage type only the strongest piece uses static armor, the rest only their percentage); the others skip.
    /// Uses the same slot enumeration as the inventory relay, so it is identical on the client and the server.
    /// </summary>
    private void ApplyRelayedArmor(EntityUid uid, ArmorComponent component, BodyPartType partType,
        InventoryRelayedEvent<DamageModifyEvent> args)
    {
        if (!TryComp<InventoryComponent>(args.Owner, out var inventory))
        {
            args.Args.Damage = StaticArmor.ApplyArmor(args.Args.Damage, component.Modifiers, args.Args.StaticArmorPelletCount, args.Args.StaticArmorPercentageHeat, args.Args.StaticArmorSplitParts);
            return;
        }

        _armorStack.Clear();
        EntityUid? leader = null;
        var found = false;
        var enumerator = new InventorySystem.InventorySlotEnumerator(inventory, args.Args.TargetSlots);
        while (enumerator.NextItem(out var item))
        {
            if (!TryComp<ArmorComponent>(item, out var armor) ||
                TryComp<MaskComponent>(item, out var mask) && mask.IsToggled ||
                !armor.ArmorCoverage.Contains(partType))
                continue;

            leader ??= item;
            found |= item == uid;
            _armorStack.Add(armor.Modifiers);
        }

        if (!found)
        {
            // Not reachable through the slots (shouldn't happen): behave as a single piece.
            _armorStack.Clear();
            args.Args.Damage = StaticArmor.ApplyArmor(args.Args.Damage, component.Modifiers, args.Args.StaticArmorPelletCount, args.Args.StaticArmorPercentageHeat, args.Args.StaticArmorSplitParts);
            return;
        }

        if (leader == uid)
            args.Args.Damage = StaticArmor.ApplyArmorStack(args.Args.Damage, _armorStack, args.Args.StaticArmorPelletCount, args.Args.StaticArmorPercentageHeat, args.Args.StaticArmorSplitParts);

        _armorStack.Clear();
    }
    // Corvinella-end

    private void OnBorgDamageModify(EntityUid uid, ArmorComponent component,
        ref BorgModuleRelayedEvent<DamageModifyEvent> args)
    {
        if (TryComp<MaskComponent>(uid, out var mask) && mask.IsToggled)
            return;

        args.Args.Damage = StaticArmor.ApplyArmor(args.Args.Damage, component.Modifiers, args.Args.StaticArmorPelletCount, args.Args.StaticArmorPercentageHeat, args.Args.StaticArmorSplitParts); // Goob edit // Corvinella - static armor
    }

    private void OnArmorVerbExamine(EntityUid uid, ArmorComponent component, GetVerbsEvent<ExamineVerb> args)
    {
        if (!args.CanInteract || !args.CanAccess || !component.ShowArmorOnExamine)
            return;

        // Shitmed Change Start
        if (component is { ArmourCoverageHidden: true, ArmourModifiersHidden: true })
            return;

        if (!component.Modifiers.Coefficients.Any() && !component.Modifiers.FlatReduction.Any())
            return;

        var examineMarkup = GetArmorExamine(component);
        // Shitmed Change End
        var ev = new ArmorExamineEvent(examineMarkup);
        RaiseLocalEvent(uid, ref ev);

        _examine.AddDetailedExamineVerb(args, component, examineMarkup,
            Loc.GetString("armor-examinable-verb-text"), "/Textures/Interface/VerbIcons/dot.svg.192dpi.png",
            Loc.GetString("armor-examinable-verb-message"));
    }

    // Shitmed Change: Mostly changed.
    private FormattedMessage GetArmorExamine(ArmorComponent component)
    {
        var msg = new FormattedMessage();
        msg.AddMarkupOrThrow(Loc.GetString("armor-examine"));

        var coverage = component.ArmorCoverage;
        var armorModifiers = component.Modifiers; // Corvinella - static armor is shown as an armor class

        if (!component.ArmourCoverageHidden)
        {
            // <Trauma>
            var coveredParts = coverage.Where(coveragePart => coveragePart != BodyPartType.Other).ToList();
            List<string> coverageText = [];
            foreach (var part in coveredParts)
                coverageText.Add(Loc.GetString("armor-coverage-type-" + part.ToString().ToLower()));

            msg.PushNewline();
            msg.AddMarkupOrThrow(Loc.GetString("armor-coverage-value", ("type", ContentLocalizationManager.FormatList(coverageText))));
            // </Trauma>
        }

        if (!component.ArmourModifiersHidden)
        {
            var classShown = new HashSet<string>(); // Corvinella
            foreach (var coefficientArmor in armorModifiers.Coefficients)
            {
                msg.PushNewline();
                // Corvinella-start - converted types with static armor show an armor class instead of numbers
                if (AddArmorClassLine(msg, armorModifiers, coefficientArmor.Key))
                {
                    classShown.Add(coefficientArmor.Key);
                    continue;
                }
                // Corvinella-end
                var armorType = Loc.GetString("armor-damage-type-" + coefficientArmor.Key.Id.ToLower());
                msg.AddMarkupOrThrow(Loc.GetString("armor-coefficient-value",
                    ("type", armorType),
                    ("value", MathF.Round((1f - coefficientArmor.Value) * 100, 1))
                ));
            }

            foreach (var flatArmor in armorModifiers.FlatReduction)
            {
                // Corvinella-start
                if (classShown.Contains(flatArmor.Key))
                    continue;

                msg.PushNewline();
                if (AddArmorClassLine(msg, armorModifiers, flatArmor.Key))
                    continue;
                // Corvinella-end

                var armorType = Loc.GetString("armor-damage-type-" + flatArmor.Key.Id.ToLower());
                msg.AddMarkupOrThrow(Loc.GetString("armor-reduction-value",
                    ("type", armorType),
                    ("value", MathF.Round(flatArmor.Value, 2)) // Corvinella - no unrounded floats
                ));
            }
        }

        return msg;
    }

    // Corvinella-start
    private static readonly string[] ArmorClassLocIds =
    {
        "static-armor-class-light", "static-armor-class-medium", "static-armor-class-heavy", "static-armor-class-superheavy",
    };

    private bool AddArmorClassLine(FormattedMessage msg, DamageModifierSet modifiers, string type)
    {
        if (!StaticArmor.TryGetArmorClass(modifiers, type, out var armorClass))
            return false;

        // Corvinella - no class line for an armor class outside the list
        if ((uint) armorClass >= (uint) ArmorClassLocIds.Length)
            return false;

        msg.AddMarkupOrThrow(Loc.GetString("static-armor-class-value",
            ("type", Loc.GetString("armor-damage-type-" + type.ToLower())),
            ("class", Loc.GetString(ArmorClassLocIds[armorClass]))));
        return true;
    }
    // Corvinella-end
}

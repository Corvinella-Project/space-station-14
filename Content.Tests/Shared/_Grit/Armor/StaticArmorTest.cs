
// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using Content.Shared._Grit.Armor;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using NUnit.Framework;

namespace Content.Tests.Shared._Grit.Armor;

/// <summary>
/// Corvinella - automatic static armor and static armor penetration.
/// </summary>
[TestFixture]
[TestOf(typeof(StaticArmor))]
public sealed class StaticArmorTest
{
    private const float Tolerance = 0.01f;

    private static DamageModifierSet Armor(
        (string Type, float Coef)[] coefficients,
        (string Type, float Flat)[]? flats = null,
        PartialArmorPierceFlags flags = PartialArmorPierceFlags.None)
    {
        var set = new DamageModifierSet { IgnoreArmorPierceFlags = (int) flags };
        foreach (var (type, coef) in coefficients)
            set.Coefficients[type] = coef;
        if (flats != null)
        {
            foreach (var (type, flat) in flats)
                set.FlatReduction[type] = flat;
        }

        return set;
    }

    // ClothingOuterArmorBasic: 45% Blunt/Slash/Piercing, 30% Heat.
    private static DamageModifierSet SecVest() => Armor(new[]
    {
        ("Blunt", 0.55f), ("Slash", 0.55f), ("Piercing", 0.55f), ("Heat", 0.7f),
    });

    // ClothingBlueshieldArmourVest (captain carapace stats).
    private static DamageModifierSet BlueshieldVest() => Armor(new[]
    {
        ("Blunt", 0.3f), ("Slash", 0.3f), ("Piercing", 0.4f), ("Heat", 0.3f), ("Caustic", 0.75f),
    });

    // ClothingOuterArmorRiot.
    private static DamageModifierSet RiotSuit() => Armor(new[]
    {
        ("Blunt", 0.35f), ("Slash", 0.35f), ("Piercing", 0.6f), ("Heat", 0.6f), ("Caustic", 0.75f),
    });

    // ClothingOuterBioSecurity.
    private static DamageModifierSet BioSecurity() => Armor(
        new[] { ("Blunt", 0.7f), ("Slash", 0.7f), ("Piercing", 0.7f), ("Heat", 0.8f), ("Caustic", 0.2f) },
        new[] { ("Slash", 1f) });

    private static DamageSpecifier Damage(float armorPenetration, params (string Type, float Value)[] values)
    {
        var spec = new DamageSpecifier { ArmorPenetration = armorPenetration };
        foreach (var (type, value) in values)
            spec.DamageDict[type] = FixedPoint2.New(value);
        return spec;
    }

    private static float Get(DamageSpecifier spec, string type)
    {
        return spec.DamageDict.TryGetValue(type, out var value) ? value.Float() : 0f;
    }

    private static DamageSpecifier Apply(DamageSpecifier damage, DamageModifierSet armor, int pellets = 1, bool percentageHeat = false)
    {
        return StaticArmor.ApplyArmor(damage, armor, pellets, percentageHeat);
    }

    [Test]
    public void SecVestConvertsToFlat()
    {
        var vest = SecVest();

        Assert.That(StaticArmor.TryGetBaseFlat(vest, "Blunt", out var blunt) && MathF.Abs(blunt - 9f) < Tolerance);
        Assert.That(StaticArmor.TryGetBaseFlat(vest, "Slash", out var slash) && MathF.Abs(slash - 9f) < Tolerance);
        Assert.That(StaticArmor.TryGetBaseFlat(vest, "Piercing", out var piercing) && MathF.Abs(piercing - 9f) < Tolerance);
        Assert.That(StaticArmor.TryGetBaseFlat(vest, "Heat", out var heat) && MathF.Abs(heat - 6f) < Tolerance);

        // 20 Piercing -> 11 after flat 9, then residual 0.55^0.2 -> 9.76.
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 20f)), vest), "Piercing"), Is.EqualTo(9.76f).Within(Tolerance));
        // 5 Piercing -> 0 (clamped, never healing).
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 5f)), vest), "Piercing"), Is.EqualTo(0f).Within(Tolerance));
        // Laser 14 Heat -> 8 after flat 6, then residual 0.7^0.2 -> 7.44.
        Assert.That(Get(Apply(Damage(0f, ("Heat", 14f)), vest), "Heat"), Is.EqualTo(7.44f).Within(Tolerance));

        // Original modifiers are not mutated.
        Assert.That(vest.Coefficients["Blunt"], Is.EqualTo(0.55f));
        Assert.That(vest.FlatReduction, Is.Empty);
    }

    [Test]
    public void StaticArmorPenetration()
    {
        var vest = SecVest();

        // 25% AP: cEff 0.55^0.75 = 0.639 -> flat 7.23, 20 -> 12.77; residual 0.639^0.2 -> 11.68.
        Assert.That(Get(Apply(Damage(0.25f, ("Piercing", 20f)), vest), "Piercing"), Is.EqualTo(11.68f).Within(Tolerance));

        // 50% AP: cEff 0.55^0.5 = 0.742 -> flat 5.17, 20 -> 14.83; residual 0.742^0.2 -> 13.97 (no longer fully pierced).
        Assert.That(Get(Apply(Damage(0.50f, ("Piercing", 20f)), vest), "Piercing"), Is.EqualTo(13.97f).Within(Tolerance));

        // 100% AP bypasses the armor completely.
        Assert.That(Get(Apply(Damage(1f, ("Piercing", 20f)), vest), "Piercing"), Is.EqualTo(20f).Within(Tolerance));

        // Negative AP -20%: cEff 0.55^1.2 = 0.488 -> flat 10.24, 20 -> 9.76; residual 0.488^0.2 -> 8.46.
        Assert.That(Get(Apply(Damage(-0.20f, ("Piercing", 20f)), vest), "Piercing"), Is.EqualTo(8.46f).Within(Tolerance));

        var ignorePositive = SecVest();
        ignorePositive.IgnoreArmorPierceFlags = (int) PartialArmorPierceFlags.Positive;
        Assert.That(Get(Apply(Damage(0.25f, ("Piercing", 20f)), ignorePositive), "Piercing"), Is.EqualTo(9.76f).Within(Tolerance));
        // Negative AP is still applied when only positive is ignored.
        Assert.That(Get(Apply(Damage(-0.20f, ("Piercing", 20f)), ignorePositive), "Piercing"), Is.EqualTo(8.46f).Within(Tolerance));

        var ignoreNegative = SecVest();
        ignoreNegative.IgnoreArmorPierceFlags = (int) PartialArmorPierceFlags.Negative;
        Assert.That(Get(Apply(Damage(-0.20f, ("Piercing", 20f)), ignoreNegative), "Piercing"), Is.EqualTo(9.76f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0.25f, ("Piercing", 20f)), ignoreNegative), "Piercing"), Is.EqualTo(11.68f).Within(Tolerance));

        var ignoreAll = SecVest();
        ignoreAll.IgnoreArmorPierceFlags = (int) PartialArmorPierceFlags.All;
        Assert.That(Get(Apply(Damage(0.25f, ("Piercing", 20f)), ignoreAll), "Piercing"), Is.EqualTo(9.76f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(-0.20f, ("Piercing", 20f)), ignoreAll), "Piercing"), Is.EqualTo(9.76f).Within(Tolerance));
    }

    [Test]
    public void MixedDamageSplitsFlatProportionally()
    {
        var vest = SecVest();

        // 8 Blunt + 8 Slash vs 9 flat: -4.5 each -> 3.5, then residual 0.55^0.2 -> 3.1.
        var mixed = Apply(Damage(0f, ("Blunt", 8f), ("Slash", 8f)), vest);
        Assert.That(Get(mixed, "Blunt"), Is.EqualTo(3.1f).Within(Tolerance));
        Assert.That(Get(mixed, "Slash"), Is.EqualTo(3.1f).Within(Tolerance));

        // Non-converted types don't take part in the split.
        var withStructural = Apply(Damage(0f, ("Blunt", 8f), ("Slash", 8f), ("Structural", 5f)), vest);
        Assert.That(Get(withStructural, "Blunt"), Is.EqualTo(3.1f).Within(Tolerance));
        Assert.That(Get(withStructural, "Structural"), Is.EqualTo(5f).Within(Tolerance));

        // Dominator pellet without spread scaling: each type meets 9 / 3 = 3 flat > 1.85 -> 0.
        var pellet = Apply(Damage(0f, ("Piercing", 1.85f), ("Slash", 1.85f), ("Blunt", 1.85f)), vest);
        Assert.That(Get(pellet, "Piercing") + Get(pellet, "Slash") + Get(pellet, "Blunt"), Is.EqualTo(0f).Within(Tolerance));
    }

    [Test]
    public void DominatorSpreadAgainstArmor()
    {
        const int pellets = 30;

        float Volley(DamageModifierSet armor)
        {
            var pellet = Apply(Damage(0f, ("Piercing", 1.85f), ("Slash", 1.85f), ("Blunt", 1.85f), ("Structural", 5f)), armor, pellets);
            return (Get(pellet, "Piercing") + Get(pellet, "Slash") + Get(pellet, "Blunt")) * pellets;
        }

        Assert.That(Volley(SecVest()), Is.EqualTo(74.7f).Within(0.05f));
        Assert.That(Volley(BlueshieldVest()), Is.EqualTo(36.3f).Within(0.05f));
        Assert.That(Volley(RiotSuit()), Is.EqualTo(53.7f).Within(0.05f));

        // Dominator pellet, mixed split, sec vest: weight 1/3, 9 / 3 / 30^0.35 = 0.912 per type.
        var one = Apply(Damage(0f, ("Piercing", 1.85f), ("Slash", 1.85f), ("Blunt", 1.85f)), SecVest(), pellets);
        Assert.That(Get(one, "Blunt"), Is.EqualTo((1.85f - 3f / MathF.Pow(30f, StaticArmor.SpreadPelletExponent)) * MathF.Pow(0.55f, StaticArmor.ResidualPercentExponent)).Within(Tolerance));
    }

    [Test]
    public void LaserSpreadAgainstSecVest()
    {
        var vest = SecVest();
        // BulletLaserSpread: 5 beams x 13 Heat, Heat flat 6 -> 6 / 5^0.35 = 3.416 per beam.
        var beam = Apply(Damage(0f, ("Heat", 13f)), vest, 5);
        Assert.That(Get(beam, "Heat") * 5f, Is.EqualTo(44.6f).Within(0.1f));

        // Single beam: 13 - 6 flat = 7, residual 0.7^0.2 -> 6.51.
        Assert.That(Get(Apply(Damage(0f, ("Heat", 13f)), vest), "Heat"), Is.EqualTo(6.51f).Within(Tolerance));
    }

    [Test]
    public void PercentageHeatFallbackForFire()
    {
        var vest = SecVest();

        // Burning: original percentage Heat (x0.7).
        Assert.That(Get(Apply(Damage(0f, ("Heat", 10f)), vest, percentageHeat: true), "Heat"), Is.EqualTo(7f).Within(Tolerance));
        // Small fire tick is not zeroed by static armor.
        Assert.That(Get(Apply(Damage(0f, ("Heat", 1f)), vest, percentageHeat: true), "Heat"), Is.EqualTo(0.7f).Within(Tolerance));
        // Direct Heat hit: hybrid static + residual 0.7^0.2.
        Assert.That(Get(Apply(Damage(0f, ("Heat", 10f)), vest), "Heat"), Is.EqualTo(3.72f).Within(Tolerance));

        // Context carried by the damage itself.
        var burning = Damage(0f, ("Heat", 10f));
        Assert.That(burning.StaticArmorPercentageHeat, Is.False);
        burning.StaticArmorPercentageHeat = true;
        Assert.That(Get(StaticArmor.ApplyArmor(burning, vest), "Heat"), Is.EqualTo(7f).Within(Tolerance));

        var pellet = Damage(0f, ("Heat", 13f));
        pellet.StaticArmorPelletCount = 5;
        Assert.That(Get(StaticArmor.ApplyArmor(pellet, vest), "Heat") * 5f, Is.EqualTo(44.6f).Within(0.1f));
        // Another damage without the context is unaffected.
        Assert.That(Get(StaticArmor.ApplyArmor(Damage(0f, ("Heat", 10f)), vest), "Heat"), Is.EqualTo(3.72f).Within(Tolerance));
    }

    [Test]
    public void UnchangedTypesVulnerabilitiesAndImmunities()
    {
        var armor = Armor(new[]
        {
            ("Blunt", 0.55f), ("Caustic", 0.75f), ("Radiation", 0.5f), ("Heat", 2f), ("Slash", 0f), ("Piercing", 1.5f),
        });

        var result = Apply(Damage(0f, ("Caustic", 10f), ("Radiation", 10f), ("Heat", 10f), ("Slash", 10f), ("Piercing", 10f), ("Blunt", 20f)), armor);
        Assert.That(Get(result, "Caustic"), Is.EqualTo(7.5f).Within(Tolerance));
        Assert.That(Get(result, "Radiation"), Is.EqualTo(5f).Within(Tolerance));
        Assert.That(Get(result, "Heat"), Is.EqualTo(20f).Within(Tolerance)); // vulnerability kept
        Assert.That(Get(result, "Slash"), Is.EqualTo(0f).Within(Tolerance)); // immunity kept
        Assert.That(Get(result, "Piercing"), Is.EqualTo(15f).Within(Tolerance)); // vulnerability kept
        // Blunt is static 9; the mixed-damage split only counts types this armor has static armor against
        // (Heat/Slash/Piercing are vulnerability/immunity here), so Blunt keeps the full 9: 20 - 9 = 11 * 0.55^0.2 -> 9.76.
        Assert.That(Get(result, "Blunt"), Is.EqualTo(9.76f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0f, ("Blunt", 20f)), armor), "Blunt"), Is.EqualTo(9.76f).Within(Tolerance)); // static 9 + residual

        // Caustic keeps percentage armor penetration.
        var penetrated = Apply(Damage(0.5f, ("Caustic", 10f)), armor);
        var expected = DamageSpecifier.ApplyModifierSet(Damage(0.5f, ("Caustic", 10f)), DamageSpecifier.PenetrateArmor(armor, 0.5f));
        Assert.That(Get(penetrated, "Caustic"), Is.EqualTo(Get(expected, "Caustic")).Within(Tolerance));
    }

    [Test]
    public void PreExistingFlatReduction()
    {
        var bio = BioSecurity();
        // Slash: (1 - 0.7) * 20 + 1 = 7.
        Assert.That(StaticArmor.TryGetBaseFlat(bio, "Slash", out var slash) && MathF.Abs(slash - 7f) < Tolerance);
        Assert.That(Get(Apply(Damage(0f, ("Slash", 20f)), bio), "Slash"), Is.EqualTo(12.1f).Within(Tolerance));
        // Blunt: 6 flat.
        Assert.That(Get(Apply(Damage(0f, ("Blunt", 20f)), bio), "Blunt"), Is.EqualTo(13.03f).Within(Tolerance));

        // Converted type with only a flat reduction and no coefficient.
        var flatOnly = Armor(System.Array.Empty<(string, float)>(), new[] { ("Piercing", 3f) });
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 10f)), flatOnly), "Piercing"), Is.EqualTo(7f).Within(Tolerance));
    }

    [Test]
    public void ExamineModifiers()
    {
        var vest = SecVest();
        vest.Coefficients["Caustic"] = 0.8f;
        var examine = StaticArmor.GetExamineModifiers(vest);

        Assert.That(examine.Coefficients["Blunt"], Is.EqualTo(0.8873f).Within(0.0001f));
        Assert.That(examine.Coefficients["Heat"], Is.EqualTo(0.9311f).Within(0.0001f));
        Assert.That(examine.Coefficients["Caustic"], Is.EqualTo(0.8f));
        Assert.That(examine.FlatReduction["Blunt"], Is.EqualTo(9f).Within(Tolerance));
        Assert.That(examine.FlatReduction["Slash"], Is.EqualTo(9f).Within(Tolerance));
        Assert.That(examine.FlatReduction["Piercing"], Is.EqualTo(9f).Within(Tolerance));
        Assert.That(examine.FlatReduction["Heat"], Is.EqualTo(6f).Within(Tolerance));

        var bio = StaticArmor.GetExamineModifiers(BioSecurity());
        Assert.That(bio.FlatReduction["Slash"], Is.EqualTo(7f).Within(Tolerance));
        Assert.That(bio.Coefficients["Caustic"], Is.EqualTo(0.2f));

        var special = StaticArmor.GetExamineModifiers(Armor(new[] { ("Heat", 2f), ("Slash", 0f), ("Blunt", 0.55f) }));
        Assert.That(special.Coefficients["Heat"], Is.EqualTo(2f));
        Assert.That(special.Coefficients["Slash"], Is.EqualTo(0f));
        Assert.That(special.FlatReduction["Blunt"], Is.EqualTo(9f).Within(Tolerance));

        // Source untouched.
        Assert.That(vest.Coefficients["Blunt"], Is.EqualTo(0.55f));
    }

    // Heavy armor.
    private static DamageModifierSet BloodRed() => Armor(new[]
    {
        ("Blunt", 0.45f), ("Slash", 0.45f), ("Piercing", 0.45f), ("Heat", 0.45f), ("Radiation", 0.45f), ("Caustic", 0.45f),
    });

    private static DamageModifierSet Juggernaut() => Armor(new[]
    {
        ("Blunt", 0.2f), ("Slash", 0.2f), ("Piercing", 0.2f), ("Heat", 0.2f), ("Caustic", 0.2f),
    });

    private static DamageModifierSet DeathSquad() => Armor(new[]
    {
        ("Blunt", 0.1f), ("Slash", 0.1f), ("Piercing", 0.1f), ("Heat", 0.1f),
    });

    [Test]
    public void HybridEnforcerSlug()
    {
        // Enforcer slug: 40 Piercing, no AP.
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 40f)), SecVest()), "Piercing"), Is.EqualTo(27.5f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 40f)), BloodRed()), "Piercing"), Is.EqualTo(24.71f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 40f)), Juggernaut()), "Piercing"), Is.EqualTo(17.39f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 40f)), DeathSquad()), "Piercing"), Is.EqualTo(13.88f).Within(Tolerance));
    }

    [Test]
    public void HybridMagnumAp()
    {
        // Magnum AP: 28 Piercing, AP 0.75. Power law: blood-red cEff 0.45^0.25 = 0.819 -> 23.43 (no longer fully pierced).
        Assert.That(Get(Apply(Damage(0.75f, ("Piercing", 28f)), BloodRed()), "Piercing"), Is.EqualTo(23.43f).Within(Tolerance));
        // Death squad cEff 0.1^0.25 = 0.562 -> flat 8.75, residual 0.562^0.2 -> 17.15.
        Assert.That(Get(Apply(Damage(0.75f, ("Piercing", 28f)), DeathSquad()), "Piercing"), Is.EqualTo(17.15f).Within(Tolerance));
    }

    // Fix 1: negative armor penetration uses c ^ (1 - ap), never a full immunity.
    [Test]
    public void NegativePenetrationNoImmunity()
    {
        // 5% vest vs nails (AP -1.75): cEff 0.95^2.75 = 0.868 -> flat 2.63 (not 36), residual 0.868^0.2.
        var light = Armor(new[] { ("Piercing", 0.95f) });
        Assert.That(Get(Apply(Damage(-1.75f, ("Piercing", 13f)), light), "Piercing"), Is.EqualTo(10.08f).Within(Tolerance));

        // Caseless 9.5 mm (25 Piercing, AP -0.3) used to deal 0 to Juggernaut / Death squad.
        Assert.That(Get(Apply(Damage(-0.3f, ("Piercing", 25f)), Juggernaut()), "Piercing"), Is.EqualTo(4.91f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(-0.3f, ("Piercing", 25f)), DeathSquad()), "Piercing"), Is.EqualTo(3.3f).Within(Tolerance));

        // Huge damage is never multiplied by 0.
        Assert.That(Get(Apply(Damage(-1.75f, ("Piercing", 1000f)), DeathSquad()), "Piercing"), Is.GreaterThan(100f));

        // Only a pre-existing flat reduction: scaled by (1 - ap) like PenetrateArmor.
        var flatOnly = Armor(new[] { ("Slash", 1f) }, new[] { ("Slash", 2f) });
        Assert.That(Get(Apply(Damage(-0.5f, ("Slash", 10f)), flatOnly), "Slash"), Is.EqualTo(7f).Within(Tolerance));
    }

    // Patch 9: positive AP uses the same power law cEff = c ^ (1 - ap) as negative AP.
    [Test]
    public void PositivePenetrationPowerLaw()
    {
        var captain = Armor(new[] { ("Piercing", 0.4f) });

        // AKMS .30: 19 Piercing, AP 0.40. Captain cEff 0.4^0.6 = 0.577 -> 9.44 (9.45 after FixedPoint2 rounding); Juggernaut cEff 0.2^0.6 = 0.381 -> 5.45.
        Assert.That(Get(Apply(Damage(0.40f, ("Piercing", 19f)), captain), "Piercing"), Is.EqualTo(9.45f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0.40f, ("Piercing", 19f)), Juggernaut()), "Piercing"), Is.EqualTo(5.45f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0.40f, ("Piercing", 19f)), SecVest()), "Piercing"), Is.EqualTo(12.08f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0.40f, ("Piercing", 19f)), DeathSquad()), "Piercing"), Is.EqualTo(3.05f).Within(Tolerance));

        // Hristov .60: 75 Piercing, AP 0.50. Juggernaut cEff sqrt(0.2) = 0.447 -> flat 11.06, residual 0.447^0.2 -> 54.44.
        Assert.That(Get(Apply(Damage(0.50f, ("Piercing", 75f)), Juggernaut()), "Piercing"), Is.EqualTo(54.44f).Within(Tolerance));
        Assert.That(Get(Apply(Damage(0.50f, ("Piercing", 75f)), captain), "Piercing"), Is.EqualTo(61.73f).Within(Tolerance));

        // ap = 0 is unchanged by the power law.
        Assert.That(Get(Apply(Damage(0f, ("Piercing", 19f)), captain), "Piercing"),
            Is.EqualTo((19f - 12f) * MathF.Pow(0.4f, StaticArmor.ResidualPercentExponent)).Within(Tolerance));

        // A flat-only converted type is scaled by (1 - ap), like PenetrateArmor scales flat reductions.
        var flatOnly = Armor(System.Array.Empty<(string, float)>(), new[] { ("Piercing", 3f) });
        Assert.That(Get(Apply(Damage(0.25f, ("Piercing", 10f)), flatOnly), "Piercing"), Is.EqualTo(7.75f).Within(Tolerance));

        // Pre-existing flat next to a coefficient is added unscaled (as for negative AP), so it still helps under AP.
        var bioSlash = Get(Apply(Damage(0.25f, ("Slash", 20f)), BioSecurity()), "Slash");
        var noExtra = Get(Apply(Damage(0.25f, ("Slash", 20f)), Armor(new[] { ("Slash", 0.7f) })), "Slash");
        Assert.That(bioSlash, Is.LessThan(noExtra));
    }

    // Fix 2: damage split between N body parts meets 1/N of the static armor on every part.
    [Test]
    public void SplitPartsKeepTotalDamage()
    {
        var vest = SecVest();
        var single = Get(Apply(Damage(0f, ("Piercing", 40f)), vest), "Piercing");

        var perPart = Damage(0f, ("Piercing", 40f)) / 11;
        var split = Get(StaticArmor.ApplyArmor(perPart, vest, 1, false, 11), "Piercing") * 11;
        Assert.That(split, Is.GreaterThan(0f));
        Assert.That(split, Is.EqualTo(single).Within(0.5f));

        // Without the split divisor every part would eat the whole 9 flat.
        Assert.That(Get(StaticArmor.ApplyArmor(perPart, vest, 1, false), "Piercing"), Is.EqualTo(0f));

        // Through the context carried by the damage.
        perPart.StaticArmorSplitParts = 11;
        Assert.That(Get(StaticArmor.ApplyArmor(perPart, vest), "Piercing") * 11, Is.EqualTo(split).Within(Tolerance));
    }

    // Fix 3: several pieces on one body part - the strongest uses static armor, the rest only their percentage.
    [Test]
    public void ArmorStackStrongestPieceIsStatic()
    {
        var helmet = Armor(new[] { ("Blunt", 0.5f), ("Slash", 0.5f), ("Piercing", 0.5f), ("Heat", 0.5f) });
        var mask = Armor(new[] { ("Blunt", 0.9f), ("Slash", 0.9f), ("Piercing", 0.9f), ("Heat", 0.9f) });
        var pieces = new[] { helmet, mask };
        var reversed = new[] { mask, helmet };

        DamageSpecifier Stack(DamageSpecifier damage, DamageModifierSet[] set) =>
            StaticArmor.ApplyArmorStack(damage, set, 1, false);

        // Mk58 16 Piercing: helmet 16 - 10 = 6 * 0.5^0.2 = 5.22, mask * 0.9 -> 4.7.
        Assert.That(Get(Stack(Damage(0f, ("Piercing", 16f)), pieces), "Piercing"), Is.EqualTo(4.7f).Within(Tolerance));
        Assert.That(Get(Stack(Damage(0f, ("Piercing", 16f)), reversed), "Piercing"), Is.EqualTo(4.7f).Within(Tolerance));
        // Lecter 17 Piercing AP 0.15: helmet cEff 0.5^0.85 -> 7.20, mask 0.9^0.85 -> 6.58.
        Assert.That(Get(Stack(Damage(0.15f, ("Piercing", 17f)), pieces), "Piercing"), Is.EqualTo(6.58f).Within(Tolerance));
        // Magnum 35 Piercing: helmet -> 21.76, mask -> 19.58.
        Assert.That(Get(Stack(Damage(0f, ("Piercing", 35f)), pieces), "Piercing"), Is.EqualTo(19.58f).Within(Tolerance));

        // Only the mask: it is the strongest piece and uses the hybrid formula (16 - 2 = 14 * 0.9^0.2).
        Assert.That(Get(Stack(Damage(0f, ("Piercing", 16f)), new[] { mask }), "Piercing"), Is.EqualTo(13.7f).Within(Tolerance));
        Assert.That(Get(Stack(Damage(0f, ("Piercing", 16f)), new[] { mask }), "Piercing"),
            Is.EqualTo(Get(Apply(Damage(0f, ("Piercing", 16f)), mask), "Piercing")).Within(Tolerance));

        // Non-converted types keep the old multiplied percentage of every piece.
        var helmetRad = Armor(new[] { ("Piercing", 0.5f), ("Radiation", 0.5f) });
        var maskRad = Armor(new[] { ("Piercing", 0.9f), ("Radiation", 0.5f) });
        Assert.That(Get(Stack(Damage(0f, ("Radiation", 20f)), new[] { helmetRad, maskRad }), "Radiation"), Is.EqualTo(5f).Within(Tolerance));
    }

    // Fix 4: an unprotected type doesn't dilute the static armor of the protected one.
    [Test]
    public void MixedWeightOnlyProtectedTypes()
    {
        var slashOnly = Armor(new[] { ("Slash", 0.5f) });
        var hit = Apply(Damage(0f, ("Slash", 15f), ("Heat", 15f)), slashOnly);
        // Slash gets the whole 10 flat: 5 * 0.5^0.2 = 4.35. Heat passes through.
        Assert.That(Get(hit, "Slash"), Is.EqualTo(4.35f).Within(Tolerance));
        Assert.That(Get(hit, "Heat"), Is.EqualTo(15f).Within(Tolerance));
    }

    // Fix 5: armor classes on examine.
    [Test]
    public void ArmorClasses()
    {
        int Class(float coef)
        {
            Assert.That(StaticArmor.TryGetArmorClass(Armor(new[] { ("Piercing", coef) }), "Piercing", out var c));
            return c;
        }

        Assert.That(Class(0.9f), Is.EqualTo(0));  // 2 flat
        Assert.That(Class(0.75f), Is.EqualTo(0)); // 5 flat
        Assert.That(Class(0.6f), Is.EqualTo(1));  // 8 flat
        Assert.That(Class(0.55f), Is.EqualTo(1)); // 9 flat
        Assert.That(Class(0.5f), Is.EqualTo(1));  // 10 flat
        Assert.That(Class(0.45f), Is.EqualTo(2)); // 11 flat
        Assert.That(Class(0.3f), Is.EqualTo(2));  // 14 flat
        Assert.That(Class(0.25f), Is.EqualTo(2)); // 15 flat
        Assert.That(Class(0.2f), Is.EqualTo(3));  // 16 flat
        Assert.That(Class(0.1f), Is.EqualTo(3));  // 18 flat

        var special = Armor(new[] { ("Heat", 2f), ("Slash", 0f), ("Radiation", 0.5f) });
        Assert.That(StaticArmor.TryGetArmorClass(special, "Heat", out _), Is.False);
        Assert.That(StaticArmor.TryGetArmorClass(special, "Slash", out _), Is.False);
        Assert.That(StaticArmor.TryGetArmorClass(special, "Radiation", out _), Is.False);
    }

    // The static armor context travels with its own damage: copies keep it, other damage never sees it.
    [Test]
    public void StaticArmorContextIsPerDamage()
    {
        var spread = Damage(0f, ("Heat", 13f), ("Piercing", 9f));
        spread.StaticArmorPelletCount = 6;
        spread.StaticArmorSplitParts = 11;
        spread.StaticArmorPercentageHeat = true;

        foreach (var copy in new[]
                 {
                     new DamageSpecifier(spread),
                     spread * 1f,
                     spread * FixedPoint2.New(1),
                     spread / 1f,
                     spread / FixedPoint2.New(1),
                     spread + new DamageSpecifier(),
                     spread - new DamageSpecifier(),
                     DamageSpecifier.ApplyModifierSet(spread, new DamageModifierSet()),
                     DamageSpecifier.GetPositive(spread),
                 })
        {
            Assert.That(copy.StaticArmorPelletCount, Is.EqualTo(6));
            Assert.That(copy.StaticArmorSplitParts, Is.EqualTo(11));
            Assert.That(copy.StaticArmorPercentageHeat, Is.True);
        }

        // A separate, independent damage (e.g. a nested reaction hit) has the default context.
        var other = Damage(0f, ("Heat", 13f));
        Assert.That(other.StaticArmorPelletCount, Is.EqualTo(1));
        Assert.That(other.StaticArmorSplitParts, Is.EqualTo(1));
        Assert.That(other.StaticArmorPercentageHeat, Is.False);

        // Armor of the independent damage is the plain one, armor of the spread pellet is the spread one.
        var vest = Armor(new[] { ("Heat", 0.7f) });
        var plain = Get(StaticArmor.ApplyArmor(other, vest), "Heat");
        Assert.That(plain, Is.EqualTo(Get(StaticArmor.ApplyArmor(Damage(0f, ("Heat", 13f)), vest, 1, false), "Heat")).Within(Tolerance));
        Assert.That(Get(StaticArmor.ApplyArmor(spread, vest), "Heat"), Is.Not.EqualTo(plain).Within(Tolerance));

        // The event snapshots the context of its damage.
        var ev = new Content.Shared.Damage.Systems.DamageModifyEvent(default, spread);
        Assert.That(ev.StaticArmorPelletCount, Is.EqualTo(6));
        Assert.That(ev.StaticArmorSplitParts, Is.EqualTo(11));
        Assert.That(ev.StaticArmorPercentageHeat, Is.True);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Damage;
using Robust.Shared.GameStates; // Corvinella
using Content.Shared.FixedPoint;

namespace Content.Shared._Grit.Armor;

/// <summary>
/// Corvinella - automatic static (flat) armor for <c>Blunt</c>, <c>Slash</c>, <c>Piercing</c> and <c>Heat</c>.
/// Armor prototypes keep their percentage coefficients untouched; the conversion happens on the fly when an
/// <see cref="Content.Shared.Armor.ArmorComponent"/> modifies incoming damage.
/// </summary>
/// <remarks>
/// A coefficient <c>c</c> with <c>0 &lt; c &lt; 1</c> becomes <c>(1 - c) * 20</c> flat reduction (0.20 flat per 1%),
/// plus any flat reduction the armor already had for that type; the percentage is not applied on top.
/// Vulnerabilities (<c>c &gt; 1</c>) and immunities (<c>c &lt;= 0</c>) stay percentage based.
/// Armor penetration is converted the same way (<c>penetration * 20</c>) and subtracted from the flat armor.
/// Hybrid: the damage left after the flat reduction is additionally multiplied by <c>(1 - pEff) ^ 0.20</c>, where
/// <c>pEff = clamp(p - penetration, 0, 1)</c>.
/// Negative penetration uses the old power law instead: <c>cEff = c ^ (1 - penetration)</c>, <c>pEff = 1 - cEff</c>, so
/// it makes the armor stronger without ever turning it into an immunity.
/// Several armor pieces on one body part: per damage type only the strongest piece uses static armor, the others
/// only apply their percentage (see <see cref="ApplyArmorStack(DamageSpecifier, IReadOnlyList{DamageModifierSet})"/>).
/// </remarks>
public static class StaticArmor
{
    /// <summary>Flat armor per unit of the original protection (20 flat per 100%).</summary>
    public const float FlatPerUnit = 20f;

    /// <summary>Exponent of the pellet count that divides static armor against one pellet of a spread.</summary>
    public const float SpreadPelletExponent = 0.35f;

    /// <summary>Exponent of the residual percentage multiplier applied after the flat reduction.</summary>
    public const float ResidualPercentExponent = 0.20f;

    private const string Heat = "Heat";

    /// <summary>Upper bounds (inclusive) of the light, medium and heavy armor classes in flat armor.</summary>
    public const float LightClassMaxFlat = 5f;
    public const float MediumClassMaxFlat = 10f;
    public const float HeavyClassMaxFlat = 15f;

    private const float ClassEpsilon = 0.001f;

    private static readonly string[] ConvertedTypes = { "Blunt", "Slash", "Piercing", Heat };

    /// <summary>Whether this damage type uses static armor instead of the percentage coefficient.</summary>
    public static bool IsConvertedType(string type)
    {
        return type is "Blunt" or "Slash" or "Piercing" or Heat;
    }

    /// <summary>
    /// Base static armor of <paramref name="modifiers"/> against <paramref name="type"/>, before armor penetration,
    /// mixed-damage weighting and spread scaling. False when the type keeps the percentage behavior.
    /// </summary>
    public static bool TryGetBaseFlat(DamageModifierSet modifiers, string type, out float flat)
    {
        flat = 0f;
        if (!IsConvertedType(type))
            return false;

        var hasFlat = modifiers.FlatReduction.TryGetValue(type, out var existingFlat);

        if (modifiers.Coefficients.TryGetValue(type, out var coef))
        {
            // Vulnerability or immunity: keep the percentage behavior untouched.
            if (coef <= 0f || coef > 1f)
                return false;

            // coef == 1: no percentage protection, only a pre-existing flat reduction can matter.
            if (coef >= 1f)
            {
                if (hasFlat && existingFlat > 0f)
                {
                    flat = existingFlat;
                    return true;
                }

                return false;
            }

            flat = (1f - coef) * FlatPerUnit;
            if (hasFlat)
                flat += existingFlat;
            return flat > 0f;
        }

        if (hasFlat && existingFlat > 0f)
        {
            flat = existingFlat;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Applies one armor modifier set to <paramref name="damage"/> using the current <see cref="StaticArmorContext"/>.
    /// </summary>
    public static DamageSpecifier ApplyArmor(DamageSpecifier damage, DamageModifierSet modifiers)
    {
        return ApplyArmor(damage, modifiers, StaticArmorContext.PelletCount, StaticArmorContext.UsePercentageHeat,
            StaticArmorContext.SplitPartCount);
    }

    /// <summary>
    /// Applies several armor pieces that cover the same body part using the current <see cref="StaticArmorContext"/>.
    /// </summary>
    public static DamageSpecifier ApplyArmorStack(DamageSpecifier damage, IReadOnlyList<DamageModifierSet> pieces)
    {
        return ApplyArmorStack(damage, pieces, StaticArmorContext.PelletCount, StaticArmorContext.UsePercentageHeat,
            StaticArmorContext.SplitPartCount);
    }

    /// <summary>
    /// Applies several armor pieces that cover the same body part (e.g. helmet + gas mask). For every converted damage
    /// type of the hit, only the strongest piece (highest base static armor, the first one on a tie) uses the hybrid
    /// static armor; every other piece applies only its old percentage (<c>c ^ (1 - penetration)</c>) to what is left.
    /// Non-converted types keep the old percentage behavior for all pieces. With a single piece this is exactly
    /// <see cref="ApplyArmor(DamageSpecifier, DamageModifierSet, int, bool, int)"/>.
    /// </summary>
    public static DamageSpecifier ApplyArmorStack(DamageSpecifier damage, IReadOnlyList<DamageModifierSet> pieces,
        int pelletCount, bool percentageHeat, int splitParts = 1)
    {
        if (pieces.Count == 0)
            return damage;

        if (pieces.Count == 1)
            return ApplyArmor(damage, pieces[0], pelletCount, percentageHeat, splitParts);

        // Strongest piece per converted damage type of this hit.
        var primary = new Dictionary<string, int>();
        foreach (var (type, value) in damage.DamageDict)
        {
            if (value <= FixedPoint2.Zero || !IsStaticCandidate(type, percentageHeat))
                continue;

            var best = -1;
            var bestFlat = 0f;
            for (var i = 0; i < pieces.Count; i++)
            {
                if (TryGetBaseFlat(pieces[i], type, out var flat) && flat > bestFlat)
                {
                    best = i;
                    bestFlat = flat;
                }
            }

            if (best >= 0)
                primary[type] = best;
        }

        var result = damage;

        // Pass 1: the strongest piece of every type applies the hybrid static armor for that type.
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var subset = new DamageModifierSet { IgnoreArmorPierceFlags = piece.IgnoreArmorPierceFlags };
            foreach (var (type, index) in primary)
            {
                if (index != i)
                    continue;

                if (piece.Coefficients.TryGetValue(type, out var coef))
                    subset.Coefficients[type] = coef;
                if (piece.FlatReduction.TryGetValue(type, out var flat))
                    subset.FlatReduction[type] = flat;
            }

            if (subset.Coefficients.Count > 0 || subset.FlatReduction.Count > 0)
                result = ApplyArmor(result, subset, pelletCount, percentageHeat, splitParts);
        }

        // Pass 2: everything else (secondary pieces, non-converted types, burning Heat) uses the old percentage armor.
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            var rest = new DamageModifierSet { IgnoreArmorPierceFlags = piece.IgnoreArmorPierceFlags };
            foreach (var (type, coef) in piece.Coefficients)
            {
                if (!(primary.TryGetValue(type, out var index) && index == i))
                    rest.Coefficients[type] = coef;
            }

            foreach (var (type, flat) in piece.FlatReduction)
            {
                if (!(primary.TryGetValue(type, out var index) && index == i))
                    rest.FlatReduction[type] = flat;
            }

            if (rest.Coefficients.Count == 0 && rest.FlatReduction.Count == 0)
                continue;

            result = DamageSpecifier.ApplyModifierSet(result, DamageSpecifier.PenetrateArmor(rest, result.ArmorPenetration));
        }

        return result;
    }

    /// <summary>
    /// Applies one armor modifier set to <paramref name="damage"/>. Converted types are reduced by static armor;
    /// every other type (and <c>Heat</c> when <paramref name="percentageHeat"/> is set, e.g. burning) keeps the old
    /// percentage + <see cref="DamageSpecifier.PenetrateArmor"/> behavior.
    /// </summary>
    public static DamageSpecifier ApplyArmor(DamageSpecifier damage, DamageModifierSet modifiers, int pelletCount, bool percentageHeat,
        int splitParts = 1)
    {
        var penetration = damage.ArmorPenetration;

        // Percentage path: old behavior, except that types handled by static armor pass through unchanged here.
        var percentSet = DamageSpecifier.PenetrateArmor(modifiers, penetration);
        var stripped = new DamageModifierSet { IgnoreArmorPierceFlags = modifiers.IgnoreArmorPierceFlags };
        foreach (var (type, coef) in percentSet.Coefficients)
        {
            if (!UsesStatic(modifiers, type, percentageHeat))
                stripped.Coefficients[type] = coef;
        }

        foreach (var (type, flat) in percentSet.FlatReduction)
        {
            if (!UsesStatic(modifiers, type, percentageHeat))
                stripped.FlatReduction[type] = flat;
        }

        // Same as the old armor call: BypassFlatReductions is not passed on to armor.
        var result = DamageSpecifier.ApplyModifierSet(damage, stripped);

        // Static armor penetration, with the same ignore flags as DamageSpecifier.PenetrateArmor.
        var penIgnored = penetration == 0f ||
                         penetration > 0f && (modifiers.IgnoreArmorPierceFlags & (int) PartialArmorPierceFlags.Positive) != 0 ||
                         penetration < 0f && (modifiers.IgnoreArmorPierceFlags & (int) PartialArmorPierceFlags.Negative) != 0;
        var ap = penIgnored ? 0f : penetration;

        // Mixed damage: split the static armor between the converted types of this hit proportionally to their share.
        // Only types this armor actually has static armor against take part, so an unprotected type doesn't dilute it.
        var totalConverted = 0f;
        foreach (var (type, value) in damage.DamageDict)
        {
            if (value > FixedPoint2.Zero && IsStaticCandidate(type, percentageHeat) &&
                TryGetBaseFlat(modifiers, type, out var candidateFlat) && candidateFlat > 0f)
                totalConverted += value.Float();
        }

        var spreadScale = pelletCount > 1 ? 1f / MathF.Pow(pelletCount, SpreadPelletExponent) : 1f;
        // Damage divided evenly between several body parts meets the same share of the static armor on every part.
        var splitScale = splitParts > 1 ? 1f / splitParts : 1f;

        foreach (var (type, value) in damage.DamageDict)
        {
            if (value <= FixedPoint2.Zero || !IsStaticCandidate(type, percentageHeat))
                continue;

            if (!TryGetBaseFlat(modifiers, type, out var baseFlat) || baseFlat <= 0f)
                continue;

            GetEffectiveArmor(modifiers, type, baseFlat, ap, out var effectiveFlat, out var residualCoef);
            var weight = totalConverted > 0f ? value.Float() / totalConverted : 1f;
            effectiveFlat *= weight * spreadScale * splitScale;

            var afterFlat = FixedPoint2.Max(FixedPoint2.Zero, value - FixedPoint2.New(effectiveFlat));
            var newValue = MathF.Max(0f, (afterFlat * residualCoef).Float());
            if (newValue <= 0f)
                result.DamageDict.Remove(type);
            else
                result.DamageDict[type] = FixedPoint2.New(newValue);
        }

        return result;
    }

    /// <summary>
    /// Static armor after armor penetration (before mixed-damage weighting and spread / split scaling) and the residual
    /// percentage multiplier for one converted damage type.
    /// </summary>
    private static void GetEffectiveArmor(DamageModifierSet modifiers, string type, float baseFlat, float ap,
        out float effectiveFlat, out float residualCoef)
    {
        var hasCoef = modifiers.Coefficients.TryGetValue(type, out var coef) && coef > 0f && coef < 1f;

        if (ap >= 0f)
        {
            // Hybrid: after the flat reduction, the remaining damage gets a residual percentage (1 - pEff) ^ 0.20,
            // where pEff is the armor's protection share reduced by armor penetration.
            effectiveFlat = MathF.Max(0f, baseFlat - ap * FlatPerUnit);
            var p = hasCoef ? 1f - coef : 0f;
            var pEff = Math.Clamp(p - ap, 0f, 1f);
            var residualBase = Math.Clamp(1f - pEff, 0f, 1f);
            residualCoef = residualBase <= 0f ? 0f : MathF.Pow(residualBase, ResidualPercentExponent);
            return;
        }

        // Negative penetration: the old power law c ^ (1 - ap) makes the armor stronger but never an immunity.
        var existingFlat = modifiers.FlatReduction.TryGetValue(type, out var flat) && flat > 0f ? flat : 0f;
        if (hasCoef)
        {
            var cEff = MathF.Pow(coef, 1f - ap);
            var pEffNegative = Math.Clamp(1f - cEff, 0f, 1f);
            effectiveFlat = pEffNegative * FlatPerUnit + existingFlat;
            residualCoef = cEff <= 0f ? 0f : MathF.Pow(cEff, ResidualPercentExponent);
            return;
        }

        // Only a pre-existing flat reduction: scaled like DamageSpecifier.PenetrateArmor scales flat reductions.
        effectiveFlat = existingFlat * (1f - ap);
        residualCoef = 1f;
    }

    /// <summary>
    /// Armor class shown on examine instead of exact numbers: 0 light, 1 medium, 2 heavy, 3 superheavy.
    /// </summary>
    public static int GetArmorClass(float flat)
    {
        if (flat <= LightClassMaxFlat + ClassEpsilon)
            return 0;
        if (flat <= MediumClassMaxFlat + ClassEpsilon)
            return 1;
        if (flat <= HeavyClassMaxFlat + ClassEpsilon)
            return 2;
        return 3;
    }

    /// <summary>
    /// Armor class of <paramref name="modifiers"/> against a converted <paramref name="type"/> that uses static armor.
    /// False for non-converted types, vulnerabilities and immunities: those keep showing their numbers.
    /// </summary>
    public static bool TryGetArmorClass(DamageModifierSet modifiers, string type, out int armorClass)
    {
        armorClass = 0;
        if (!TryGetBaseFlat(modifiers, type, out var flat) || flat <= 0f)
            return false;

        armorClass = GetArmorClass(flat);
        return true;
    }

    /// <summary>
    /// Effective modifiers for armor examine: converted types with <c>0 &lt; coef &lt; 1</c> are shown as flat reduction
    /// plus the residual percentage coefficient coef ^ 0.20; everything else (unchanged types, vulnerabilities,
    /// immunities) as before. Does not mutate <paramref name="modifiers"/>.
    /// </summary>
    public static DamageModifierSet GetExamineModifiers(DamageModifierSet modifiers)
    {
        var result = new DamageModifierSet { IgnoreArmorPierceFlags = modifiers.IgnoreArmorPierceFlags };

        foreach (var (type, coef) in modifiers.Coefficients)
        {
            // Hybrid: converted types show the residual percentage coef ^ 0.20 next to their flat reduction.
            if (coef > 0f && coef < 1f && TryGetBaseFlat(modifiers, type, out _))
            {
                result.Coefficients[type] = MathF.Pow(coef, ResidualPercentExponent);
                continue;
            }

            result.Coefficients[type] = coef;
        }

        foreach (var (type, flat) in modifiers.FlatReduction)
            result.FlatReduction[type] = flat;

        foreach (var type in ConvertedTypes)
        {
            if (!modifiers.Coefficients.TryGetValue(type, out var coef) || coef <= 0f || coef >= 1f)
                continue;

            if (TryGetBaseFlat(modifiers, type, out var flat))
                result.FlatReduction[type] = flat;
        }

        // Converted type without coefficient but with a flat reduction: already copied above.
        return result;
    }

    private static bool IsStaticCandidate(string type, bool percentageHeat)
    {
        return IsConvertedType(type) && !(percentageHeat && type == Heat);
    }

    private static bool UsesStatic(DamageModifierSet modifiers, string type, bool percentageHeat)
    {
        return IsStaticCandidate(type, percentageHeat) && TryGetBaseFlat(modifiers, type, out _);
    }
}

/// <summary>
/// Corvinella - per-thread context for static armor. The damage pipeline copies <see cref="DamageSpecifier"/> many times
/// (part multipliers, body part split) and those copies drop extra flags, so "this Heat is burning" and "this projectile is
/// one of N pellets" / "this damage was split between N body parts" are carried here for the duration of the synchronous damage call instead.
/// </summary>
public static class StaticArmorContext
{
    // Corvinella - plain static, not [ThreadStatic]: System.ThreadStaticAttribute is not allowed by the client sandbox.
    // The simulation runs on a single thread, so plain static fields are enough.
    private static int _percentageHeatDepth;
    private static int _pelletCount;
    private static int _splitPartCount;

    public static bool UsePercentageHeat => _percentageHeatDepth > 0;

    public static int PelletCount => _pelletCount > 1 ? _pelletCount : 1;

    public static int SplitPartCount => _splitPartCount > 1 ? _splitPartCount : 1;

    /// <summary>Damage applied inside the scope is burning: it uses the original percentage <c>Heat</c> armor.</summary>
    public static PercentageHeatScope WithPercentageHeat()
    {
        _percentageHeatDepth++;
        return default;
    }

    /// <summary>Damage applied inside the scope comes from one pellet of a spread of <paramref name="count"/>.</summary>
    public static SpreadScope WithSpreadPellets(int count)
    {
        var previous = _pelletCount;
        // A single projectile inside a spread scope resets to 1 (restored on dispose).
        _pelletCount = count > 1 ? count : 1;
        return new SpreadScope(previous);
    }

    /// <summary>
    /// Damage applied inside the scope was divided evenly between <paramref name="count"/> body parts: static armor
    /// on every part is divided by the same count.
    /// </summary>
    public static SplitScope WithSplitParts(int count)
    {
        var previous = _splitPartCount;
        _splitPartCount = count > 1 ? count : 1;
        return new SplitScope(previous);
    }

    public readonly struct PercentageHeatScope : IDisposable
    {
        public void Dispose()
        {
            if (_percentageHeatDepth > 0)
                _percentageHeatDepth--;
        }
    }

    public readonly struct SpreadScope : IDisposable
    {
        private readonly int _previous;

        public SpreadScope(int previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            _pelletCount = _previous;
        }
    }

    public readonly struct SplitScope : IDisposable
    {
        private readonly int _previous;

        public SplitScope(int previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            _splitPartCount = _previous;
        }
    }
}

/// <summary>
/// Corvinella - put on every pellet spawned by a <see cref="Content.Shared.Projectiles.ProjectileSpreadComponent"/>
/// (the first pellet as well as the extra ones). Static armor against such a pellet is divided by <see cref="Count"/> ^ <see cref="StaticArmor.SpreadPelletExponent"/>.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState] // Corvinella - networked so other clients see the pellet count too
public sealed partial class SpreadPelletComponent : Component
{
    [ViewVariables, AutoNetworkedField] // Corvinella
    public int Count = 1;
}

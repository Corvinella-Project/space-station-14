// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Prototypes;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - shared part of the persistent pain states: thresholds, the crawl blockers and the movement disorientation.
/// The states and their effects are driven by the server (PainStatesSystem).
/// </summary>
public sealed class PainStateSystem : EntitySystem
{
    /// <summary>
    /// General pain needed to enter the states 1, 2, 3.
    /// </summary>
    public static readonly FixedPoint2[] Thresholds = { 80, 160, 220 };

    /// <summary>
    /// A state is left only when the pain drops this much below its threshold (hysteresis).
    /// </summary>
    public static readonly FixedPoint2 Hysteresis = 10;

    /// <summary>
    /// Constant dizziness of every state (strength of the drunk shader, 0..1, of the concussion scale).
    /// </summary>
    public static readonly float[] Dizziness = { 0f, 0.15f, 0.3f, 0.45f };

    /// <summary>
    /// Multiplier of the outgoing melee damage (unarmed, melee weapons and martial arts combos) of every state:
    /// -10% in the state 1, -30% in the state 2, -50% in the state 3.
    /// </summary>
    public static readonly float[] MeleeDamageMultiplier = { 1f, 0.9f, 0.7f, 0.5f };

    /// <summary>
    /// A single increase of the general pain of at least this much (with the general pain at 80 or more) adds to the
    /// chance of the blackout of the current level, see <see cref="BlackoutBonus"/>.
    /// </summary>
    public static readonly FixedPoint2 BlackoutSpikeMin = 20;

    /// <summary>
    /// Bonus to the blackout chance of a single pain increase: 5% from 20 and 5% more for every full 10 above 20
    /// (20-29: +5%, 30-39: +10%, 40-49: +15% ...), no cap here (the total chance is capped at 100%).
    /// </summary>
    public static float BlackoutBonus(FixedPoint2 spike)
    {
        if (spike < BlackoutSpikeMin)
            return 0f;

        var steps = (int) MathF.Floor((spike - BlackoutSpikeMin).Float() / 10f);
        return 0.05f * (1 + steps);
    }

    /// <summary>
    /// «Лёгкий шок»: a single increase of the general pain by this much knocks the body down and stuns it.
    /// </summary>
    public static readonly FixedPoint2 LightShockThreshold = 50;

    /// <summary>
    /// How long the light shock keeps the body down and stunned.
    /// </summary>
    public static readonly TimeSpan LightShockTime = TimeSpan.FromSeconds(7);

    /// <summary>
    /// Period of the movement sway in the disorientation.
    /// </summary>
    public const float SwayPeriod = 2.5f;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainCrawlComponent, StandUpAttemptEvent>(OnStandUpAttempt);
        SubscribeLocalEvent<PainCrawlComponent, StandAttemptEvent>(OnStandAttempt);
        SubscribeLocalEvent<MeleeHitEvent>(OnMeleeHit);
    }

    /// <summary>
    /// Multiplier of the melee damage the body deals while in pain, 1 without a pain state.
    /// </summary>
    public float GetMeleeDamageMultiplier(EntityUid user)
    {
        var state = GetState(user);
        return state < MeleeDamageMultiplier.Length ? MeleeDamageMultiplier[state] : MeleeDamageMultiplier[^1];
    }

    /// <summary>
    /// The damage of a martial arts combo (or any other direct attack) of <paramref name="user"/>, weakened by his pain.
    /// </summary>
    public DamageSpecifier ApplyMeleePenalty(EntityUid user, DamageSpecifier damage)
    {
        var multiplier = GetMeleeDamageMultiplier(user);
        return multiplier < 1f ? damage * multiplier : damage;
    }

    private void OnMeleeHit(MeleeHitEvent args)
    {
        var multiplier = GetMeleeDamageMultiplier(args.User);
        if (multiplier >= 1f)
            return;

        var coefficients = new Dictionary<ProtoId<DamageTypePrototype>, float>();
        foreach (var type in args.BaseDamage.DamageDict.Keys)
            coefficients[type] = multiplier;
        foreach (var type in args.BonusDamage.DamageDict.Keys)
            coefficients[type] = multiplier;

        if (coefficients.Count > 0)
            args.ModifiersList.Add(new DamageModifierSet { Coefficients = coefficients });
    }

    /// <summary>
    /// New state for the given general pain, keeping the current one inside the hysteresis band.
    /// </summary>
    public static byte StateOf(byte current, FixedPoint2 pain)
    {
        byte state = 0;
        for (var i = Thresholds.Length - 1; i >= 0; i--)
        {
            var threshold = Thresholds[i];
            // Holding a state the body already has needs less pain than entering it.
            if (current > i)
                threshold -= Hysteresis;

            if (pain >= threshold)
            {
                state = (byte) (i + 1);
                break;
            }
        }

        return state;
    }

    public byte GetState(EntityUid uid)
    {
        return CompOrNull<PainStateComponent>(uid)?.State ?? 0;
    }

    /// <summary>
    /// Inverted movement input with a slow left / right sway, while the disorientation lasts.
    /// </summary>
    public static Vector2 Disorient(PainDisorientedComponent comp, Vector2 input, TimeSpan now)
    {
        if (input == Vector2.Zero || now >= comp.EndTime)
            return input;

        var t = (float) now.TotalSeconds;
        var angle = comp.Sway * MathF.Sin(t * MathF.Tau / SwayPeriod + comp.Phase);
        var inverted = -input;
        var (sin, cos) = MathF.SinCos(angle);
        return new Vector2(inverted.X * cos - inverted.Y * sin, inverted.X * sin + inverted.Y * cos);
    }

    private void OnStandUpAttempt(Entity<PainCrawlComponent> ent, ref StandUpAttemptEvent args)
    {
        args.Cancelled = true;
        args.Autostand = false;
        args.Message = (Loc.GetString("pain-state-cant-stand"), PopupType.SmallCaution);
    }

    private void OnStandAttempt(EntityUid uid, PainCrawlComponent comp, StandAttemptEvent args)
    {
        args.Cancel();
    }
}

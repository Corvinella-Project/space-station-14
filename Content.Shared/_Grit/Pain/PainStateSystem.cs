// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;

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
    /// Period of the movement sway in the disorientation.
    /// </summary>
    public const float SwayPeriod = 2.5f;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainCrawlComponent, StandUpAttemptEvent>(OnStandUpAttempt);
        SubscribeLocalEvent<PainCrawlComponent, StandAttemptEvent>(OnStandAttempt);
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

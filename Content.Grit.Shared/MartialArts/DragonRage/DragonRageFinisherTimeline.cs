// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>
/// Shared timing for the grasp finisher: discharges accumulate on the victim, then a weak bake/pop.
/// Must stay in sync with <c>dragonrage-art/gen_stage12.py</c>.
/// </summary>
public static class DragonRageFinisherTimeline
{
    /// <summary>Whole cinematic, seconds.</summary>
    public const float DurationSeconds = 1.25f;

    /// <summary>
    /// Progress (0–1) at which the victim bakes and the slam effects fire.
    /// Accumulation is ~1.15 s; a short beat after that lets the pop read before cleanup.
    /// </summary>
    public const float BakeAt = 1.15f / DurationSeconds;

    public static float Progress(TimeSpan now, TimeSpan start, TimeSpan end)
    {
        var dur = (end - start).TotalSeconds;
        if (dur <= 0)
            return 1f;
        return (float) Math.Clamp((now - start).TotalSeconds / dur, 0.0, 1.0);
    }
}

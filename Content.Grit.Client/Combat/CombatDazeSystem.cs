// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;

namespace Content.Grit.Client.Combat;

/// <summary>
/// The broken guard as the dazed player sees it: the view sways and spins a little (eye rotation),
/// doubles like when drunk and darkens towards the edges, strongest right after the break and fading out.
/// Reduced motion keeps only the darkening.
/// </summary>
public sealed partial class CombatDazeSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    private CombatDazeOverlay _overlay = default!;
    public bool ReducedMotion { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, CCVars.ReducedMotion, v => ReducedMotion = v, true);

        _overlay = new CombatDazeOverlay(this);
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay(_overlay);
    }

    /// <summary>0..1: how dazed the local player is right now.</summary>
    public float LocalIntensity()
    {
        if (_player.LocalEntity is not { } uid || !TryComp<CombatDazedComponent>(uid, out var daze))
            return 0f;

        return Intensity(daze, _timing.CurTime);
    }

    /// <summary>Quick rise, hold, then a fade over the last 40 % of the daze.</summary>
    public static float Intensity(CombatDazedComponent daze, TimeSpan now)
    {
        var total = (daze.EndTime - daze.StartTime).TotalSeconds;
        if (total <= 0 || now >= daze.EndTime || now < daze.StartTime)
            return 0f;

        var t = (now - daze.StartTime).TotalSeconds;
        var rise = Math.Clamp(t / 0.15, 0, 1);
        var left = (daze.EndTime - now).TotalSeconds;
        var fade = Math.Clamp(left / (total * 0.4), 0, 1);
        return (float) (rise * fade);
    }
}

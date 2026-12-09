// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Grit.Client.Combat;

/// <summary>Screen of a dazed player: the drunk double vision plus a darkening that closes in from the edges.</summary>
public sealed partial class CombatDazeOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> DrunkShader = "Drunk";
    private static readonly ProtoId<ShaderPrototype> CircleShader = "CircleMask";

    [Dependency] private IEntityManager _entMan = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototype = default!;

    private readonly CombatDazeSystem _system;
    private readonly ShaderInstance _drunk;
    private readonly ShaderInstance _circle;
    private float _intensity;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    public CombatDazeOverlay(CombatDazeSystem system)
    {
        IoCManager.InjectDependencies(this);
        _system = system;
        _drunk = _prototype.Index(DrunkShader).InstanceUnique();
        _circle = _prototype.Index(CircleShader).InstanceUnique();
        _circle.SetParameter("CircleMinDist", 0f);
        // alpha = min(1000 f / R, 1)^3 x 0.92, f = distance from the centre as a share of the screen height:
        // a smooth vignette, clear in the middle and ~85 % black at the top/bottom edges at full strength.
        _circle.SetParameter("CirclePow", 3f);
        _circle.SetParameter("CircleMax", 1f);
        _circle.SetParameter("CircleMult", 0.92f);
        ZIndex = 9;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (!_entMan.TryGetComponent(_player.LocalEntity, out EyeComponent? eye) || args.Viewport.Eye != eye.Eye)
            return false;

        _intensity = _system.LocalIntensity();
        return _intensity > 0.001f;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var k = _intensity;

        if (!_system.ReducedMotion && ScreenTexture != null)
        {
            _drunk.SetParameter("SCREEN_TEXTURE", ScreenTexture);
            _drunk.SetParameter("boozePower", 0.95f * k);
            handle.UseShader(_drunk);
            handle.DrawRect(args.WorldBounds, Color.White);
            handle.UseShader(null);
        }

        // Overall dimming, then the edges go black: the radius shrinks from beyond the screen to a tunnel.
        handle.DrawRect(args.WorldBounds, Color.Black.WithAlpha(0.25f * k));

        var zoom = _entMan.TryGetComponent(_player.LocalEntity, out EyeComponent? eye) ? eye.Zoom.X : 1f;
        _circle.SetParameter("Zoom", zoom);
        _circle.SetParameter("CircleRadius", 3000f - 2480f * k);
        handle.UseShader(_circle);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }
}

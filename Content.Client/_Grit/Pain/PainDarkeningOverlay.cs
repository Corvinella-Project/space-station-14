// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Pain;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Grit.Pain;

/// <summary>
/// Corvinella - the eyes darken from the edges during a pain state episode. A circle mask with a capped opacity:
/// strong shading, but even at the worst state the surroundings stay dimly visible (never pitch black).
/// </summary>
public sealed class PainDarkeningOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> Shader = "PainDarkening";

    // Radius of the clear circle without and at the full darkness.
    private const float WideRadius = 20f;
    private const float NarrowRadius = 9f;

    // Opacity of the darkest edge: MinAlpha + AlphaPerDarkness * darkness (0.61 / 0.66 / 0.71 at the 3 states).
    private const float MinAlpha = 0.45f;
    private const float AlphaPerDarkness = 0.35f;

    [Dependency] private readonly IEntityManager _entityManager = default!;
    [Dependency] private readonly IPrototypeManager _prototypeManager = default!;
    [Dependency] private readonly IPlayerManager _playerManager = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    private readonly ShaderInstance _shader;
    private float _darkness;
    private float _zoom = 1f;

    public PainDarkeningOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypeManager.Index(Shader).InstanceUnique();
        _shader.SetParameter("CircleMinDist", 0.0f);
        _shader.SetParameter("CirclePow", 0.5f);
        _shader.SetParameter("CircleMax", 4.0f);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (!_entityManager.TryGetComponent(_playerManager.LocalEntity, out EyeComponent? eye) ||
            args.Viewport.Eye != eye.Eye ||
            !_entityManager.TryGetComponent(_playerManager.LocalEntity, out PainConcussionComponent? concussion) ||
            concussion.Darkness <= 0)
            return false;

        var now = _timing.CurTime;
        var total = (concussion.EndTime - concussion.StartTime).TotalSeconds;
        if (total <= 0 || now >= concussion.EndTime)
            return false;

        // Slowly darkens, holds, and clears up at the end.
        var passed = (now - concussion.StartTime).TotalSeconds;
        var left = (concussion.EndTime - now).TotalSeconds;
        var envelope = Math.Min(1.0, Math.Min(passed / 1.5, left / (total * 0.3)));
        _darkness = (float) Math.Clamp(envelope, 0, 1) * Math.Clamp(concussion.Darkness, 0f, 1f);
        _zoom = eye.Zoom.X;
        return _darkness > 0.01f;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _shader.SetParameter("Zoom", _zoom);
        _shader.SetParameter("CircleRadius", WideRadius + (NarrowRadius - WideRadius) * _darkness);
        _shader.SetParameter("CircleMult", 0.3f + 0.7f * _darkness);
        _shader.SetParameter("MaxAlpha", MinAlpha + AlphaPerDarkness * _darkness);

        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }
}

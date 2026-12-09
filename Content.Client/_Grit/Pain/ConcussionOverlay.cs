// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Pain;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._Grit.Pain;

/// <summary>
/// Corvinella - short screen distortion when head pain causes a concussion (or a pain state episode),
/// plus the constant dizziness of the pain states. Reuses the drunk shader.
/// </summary>
public sealed class ConcussionOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> Shader = "Drunk";

    /// <summary>
    /// Shader power at the concussion strength 1.
    /// </summary>
    private const float MaxPower = 0.4f;

    [Dependency] private readonly IEntityManager _entityManager = default!;
    [Dependency] private readonly IPrototypeManager _prototypeManager = default!;
    [Dependency] private readonly IPlayerManager _playerManager = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IConfigurationManager _cfg = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    private readonly ShaderInstance _shader;
    private float _power;

    public ConcussionOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypeManager.Index(Shader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (!_entityManager.TryGetComponent(_playerManager.LocalEntity, out EyeComponent? eye) ||
            args.Viewport.Eye != eye.Eye)
            return false;

        _power = 0f;
        var player = _playerManager.LocalEntity;

        // Constant dizziness of the pain state (not drawn with the reduced motion option).
        if (_entityManager.TryGetComponent(player, out PainStateComponent? state) &&
            state.State < PainStateSystem.Dizziness.Length &&
            !_cfg.GetCVar(CCVars.ReducedMotion))
            _power = PainStateSystem.Dizziness[state.State] * MaxPower;

        if (_entityManager.TryGetComponent(player, out PainConcussionComponent? concussion))
        {
            var now = _timing.CurTime;
            var total = (concussion.EndTime - concussion.StartTime).TotalSeconds;
            if (total > 0 && now < concussion.EndTime)
            {
                var passed = (now - concussion.StartTime).TotalSeconds;
                var left = (concussion.EndTime - now).TotalSeconds;
                var envelope = Math.Min(1.0, Math.Min(passed / 0.3, left / (total * 0.4)));
                _power = Math.Max(_power, (float) Math.Clamp(envelope, 0, 1) * concussion.Strength * MaxPower);
            }
        }

        return _power > 0.005f;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var handle = args.WorldHandle;
        _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _shader.SetParameter("boozePower", _power);
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }
}

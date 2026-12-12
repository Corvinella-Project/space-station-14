// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.MartialArts.DragonRage;
using Robust.Shared.Enums;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// «Молниеносная скорость»: the grey field of stopped time, 20 tiles around him, in the look of the wizard's time stop
/// (the chronofield's pale grey-white): everything in it loses its colour behind a pale wavering edge. He is drawn
/// again over it in full colour; the lightning (drawn after, <see cref="DragonRageLightningOverlay"/>) and his blue
/// afterimages keep their colour. Below FOV, so walls still hide him.
/// </summary>
public sealed class DragonRageTimeStopOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> TimeStopShader = "DragonRageTimeStop";

    private readonly IEntityManager _entMan;
    private readonly IGameTiming _timing;
    private readonly SharedTransformSystem _transform;
    private readonly SpriteSystem _sprite;
    private readonly ShaderInstance _shader;

    private readonly List<(EntityUid Uid, Vector2 Pos, float Radius, float Strength)> _fields = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public override bool RequestScreenTexture => true;

    public DragonRageTimeStopOverlay(IEntityManager entMan)
    {
        _entMan = entMan;
        _timing = IoCManager.Resolve<IGameTiming>();
        _transform = entMan.System<SharedTransformSystem>();
        _sprite = entMan.System<SpriteSystem>();
        _shader = IoCManager.Resolve<IPrototypeManager>().Index(TimeStopShader).InstanceUnique();
        ZIndex = 0;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _fields.Clear();
        var now = _timing.CurTime;
        var view = args.WorldAABB;
        var query = _entMan.EntityQueryEnumerator<DragonRageLightningSpeedComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var speed, out var xform))
        {
            if (xform.MapID != args.MapId || now >= speed.End)
                continue;

            var pos = _transform.GetWorldPosition(xform);
            if (!view.Enlarged(speed.Radius + 1f).Contains(pos))
                continue;

            // Spreads out in 0.4 s, gives way over the last 0.5 s.
            var since = (float) (now - speed.Start).TotalSeconds;
            var left = (float) (speed.End - now).TotalSeconds;
            var strength = Math.Clamp(since / 0.4f, 0f, 1f) * Math.Clamp(left / 0.5f, 0f, 1f);
            var radius = speed.Radius * (0.35f + 0.65f * Math.Clamp(since / 0.4f, 0f, 1f));
            _fields.Add((uid, pos, radius, strength));
        }

        return _fields.Count > 0;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var handle = args.WorldHandle;
        var viewport = args.Viewport;
        var zoom = viewport.Eye?.Zoom.X ?? 1f;
        var eyeRot = viewport.Eye?.Rotation ?? Angle.Zero;
        var pixelsPerTile = viewport.RenderScale.X * EyeManager.PixelsPerMeter / MathF.Max(0.01f, zoom);

        foreach (var (uid, pos, radius, strength) in _fields)
        {
            var local = viewport.WorldToLocal(pos);
            local.Y = viewport.Size.Y - local.Y;
            _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
            _shader.SetParameter("positionInput", local);
            _shader.SetParameter("pixelsPerTile", pixelsPerTile);
            _shader.SetParameter("range", radius);
            _shader.SetParameter("strength", strength);
            _shader.SetParameter("t", (float) (_timing.RealTime.TotalSeconds % 1000.0));
            handle.UseShader(_shader);
            handle.DrawRect(Box2.CenteredAround(pos, new Vector2(radius + 1.5f) * 2f), Color.White);
        }

        handle.UseShader(null);

        // Time runs for him alone: he is not grey.
        foreach (var (uid, pos, _, _) in _fields)
        {
            if (!_entMan.TryGetComponent<SpriteComponent>(uid, out var sprite) || !sprite.Visible)
                continue;

            _sprite.RenderSprite((uid, sprite), handle, eyeRot, _transform.GetWorldRotation(uid), pos);
        }

        handle.SetTransform(Matrix3x2.Identity);
    }
}

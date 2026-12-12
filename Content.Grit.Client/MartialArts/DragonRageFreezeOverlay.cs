// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Enums;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// What someone caught in «Молниеносная скорость» sees: the world stands still (the frame from the moment it
/// caught him), while every quarter second a small copy of the real (live) view is stored. When it lets him go the
/// stored frames play back four times faster with a fast-forward look, then the live view is back.
/// </summary>
public sealed class DragonRageFreezeOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> CopyShader = "DragonRageScreenCopy";
    private static readonly ProtoId<ShaderPrototype> FrozenShader = "DragonRageFrozen";

    public static readonly TimeSpan CaptureInterval = TimeSpan.FromSeconds(0.25);
    public const float ReplaySpeed = 4f;
    public const int MaxFrames = 60;
    /// <summary>The stored frames are this much smaller than the view.</summary>
    private const int FrameDownscale = 3;

    private enum Mode : byte
    {
        None,
        Frozen,
        Replay,
    }

    private readonly IClyde _clyde;
    private readonly IGameTiming _timing;
    private readonly ShaderInstance _copy;
    private readonly ShaderInstance _frozen;

    private Mode _mode;
    private IRenderTexture? _still;
    private readonly List<IRenderTexture> _frames = new();
    private TimeSpan _nextCapture;
    private TimeSpan _replayStart;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    public bool Frozen => _mode == Mode.Frozen;
    public bool Replaying => _mode == Mode.Replay;

    public DragonRageFreezeOverlay()
    {
        _clyde = IoCManager.Resolve<IClyde>();
        _timing = IoCManager.Resolve<IGameTiming>();
        var protos = IoCManager.Resolve<IPrototypeManager>();
        _copy = protos.Index(CopyShader).InstanceUnique();
        _frozen = protos.Index(FrozenShader).InstanceUnique();
        // Over every other world overlay: the whole world view is frozen.
        ZIndex = 10000;
    }

    public void Freeze()
    {
        Clear();
        _mode = Mode.Frozen;
        _nextCapture = _timing.RealTime;
    }

    /// <summary>Starts the catch-up; returns how long it will take.</summary>
    public TimeSpan Release()
    {
        if (_mode != Mode.Frozen)
            return TimeSpan.Zero;

        _mode = _frames.Count > 0 ? Mode.Replay : Mode.None;
        _replayStart = _timing.RealTime;
        if (_mode == Mode.None)
            Clear();
        return CaptureInterval * _frames.Count / ReplaySpeed;
    }

    public void Stop()
    {
        _mode = Mode.None;
        Clear();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _mode != Mode.None;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var handle = args.WorldHandle;
        var size = args.Viewport.Size;

        if (_mode == Mode.Frozen)
        {
            if (_still == null || _still.Size != size)
            {
                _still?.Dispose();
                _still = _clyde.CreateRenderTarget(size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "dragon-rage-still");
                Capture(args, _still);
            }

            // The real view, kept for the catch-up.
            if (_timing.RealTime >= _nextCapture && _frames.Count < MaxFrames)
            {
                _nextCapture = _timing.RealTime + CaptureInterval;
                var small = new Vector2i(Math.Max(1, size.X / FrameDownscale), Math.Max(1, size.Y / FrameDownscale));
                var frame = _clyde.CreateRenderTarget(small, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "dragon-rage-frame");
                Capture(args, frame);
                _frames.Add(frame);
            }

            Show(args, _still.Texture, false, 0.15f);
            return;
        }

        var played = (float) (_timing.RealTime - _replayStart).TotalSeconds * ReplaySpeed / (float) CaptureInterval.TotalSeconds;
        var index = (int) played;
        if (index >= _frames.Count)
        {
            Stop();
            return;
        }

        Show(args, _frames[index].Texture, true, 0.35f * (1f - played / _frames.Count));
    }

    private void Capture(in OverlayDrawArgs args, IRenderTexture target)
    {
        var handle = args.WorldHandle;
        var localBox = args.Viewport.GetWorldToLocalMatrix().TransformBox(args.WorldAABB);
        _copy.SetParameter("SCREEN_TEXTURE", ScreenTexture!);
        _copy.SetParameter("targetSize", (Vector2) target.Size);
        handle.RenderInRenderTarget(target, () =>
        {
            handle.UseShader(_copy);
            handle.DrawRect(localBox, Color.White);
        }, Color.Black);
        handle.UseShader(null);
    }

    private void Show(in OverlayDrawArgs args, Texture frame, bool replay, float grey)
    {
        var handle = args.WorldHandle;
        _frozen.SetParameter("FRAME", frame);
        _frozen.SetParameter("viewSize", (Vector2) args.Viewport.Size);
        _frozen.SetParameter("replay", replay ? 1f : 0f);
        _frozen.SetParameter("grey", grey);
        _frozen.SetParameter("t", (float) (_timing.RealTime.TotalSeconds % 1000.0));
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(_frozen);
        handle.DrawRect(args.WorldAABB.Enlarged(2f), Color.White);
        handle.UseShader(null);
    }

    private void Clear()
    {
        _still?.Dispose();
        _still = null;
        foreach (var frame in _frames)
            frame.Dispose();
        _frames.Clear();
    }

    protected override void DisposeBehavior()
    {
        Clear();
        base.DisposeBehavior();
    }
}

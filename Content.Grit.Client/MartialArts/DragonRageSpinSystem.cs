// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.MartialArts.DragonRage;
using Content.Shared.Rotation;
using Robust.Client.Animations;
using Robust.Client.GameObjects;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// The victim of «Головоруб» spins clockwise around itself while it flies; inside «Перегрузка» the fallen lie in
/// random poses. Runs after the animations so the lying-down rotation doesn't overwrite it; at the end the sprite
/// goes back to whatever its standing / lying rotation is.
/// </summary>
public sealed partial class DragonRageSpinSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private AppearanceSystem _appearance = default!;
    [Dependency] private AnimationPlayerSystem _animation = default!;

    public override void Initialize()
    {
        base.Initialize();

        UpdatesAfter.Add(typeof(AnimationPlayerSystem));
        SubscribeLocalEvent<DragonRageSpinComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnShutdown(Entity<DragonRageSpinComponent> ent, ref ComponentShutdown args)
    {
        if (TerminatingOrDeleted(ent) || !TryComp<SpriteComponent>(ent, out var sprite))
            return;

        _sprite.SetRotation((ent, sprite), RestingRotation(ent));
    }

    /// <summary>The rotation the sprite has without the spin: lying or standing.</summary>
    private Angle RestingRotation(EntityUid uid)
    {
        if (!TryComp<RotationVisualsComponent>(uid, out var visuals))
            return Angle.Zero;

        if (!_appearance.TryGetData<RotationState>(uid, RotationVisuals.RotationState, out var state))
            state = RotationState.Vertical;

        return state == RotationState.Horizontal ? visuals.HorizontalRotation : visuals.VerticalRotation;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<DragonRageSpinComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out var spin, out var sprite))
        {
            var resting = RestingRotation(uid);
            if (now >= spin.End || now < spin.Start)
            {
                _sprite.SetRotation((uid, sprite), resting);
                continue;
            }

            // The lying-down animation would fight the spin.
            if (TryComp<AnimationPlayerComponent>(uid, out var player) && _animation.HasRunningAnimation(player, "rotate"))
                _animation.Stop((uid, player), "rotate");

            // Clockwise is the negative direction of an Angle.
            var turns = (float) (now - spin.Start).TotalSeconds * spin.Speed;
            _sprite.SetRotation((uid, sprite), resting + spin.Pose - Angle.FromDegrees(turns * 360f));
        }
    }
}

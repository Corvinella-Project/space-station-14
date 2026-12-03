// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Robust.Client.Animations;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Animations;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Grit.Client.Combat;

/// <summary>
/// Client side of the combat foundation: the head icons (wind-up fist / boot, guard shield) and the pull-back of
/// the attacker's sprite while a strike winds up, so defenders can read it and react.
/// </summary>
public sealed partial class CombatVisualsSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private AnimationPlayerSystem _animation = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ISharedPlayerManager _player = default!;

    public const string WindupAnimationKey = "combat-windup";

    /// <summary>weapon -> (user, wind-up start, sprite offset before the pull-back)</summary>
    private readonly Dictionary<EntityUid, (EntityUid User, TimeSpan Start, Vector2 BaseOffset)> _playing = new();
    private readonly List<EntityUid> _finished = new();

    /// <summary>
    /// A remote wind-up is shown at least this long, even if its state reached us when, by our clock, it had already
    /// (almost) ended.
    /// </summary>
    public static readonly TimeSpan MinShownWindup = TimeSpan.FromSeconds(0.12);

    /// <summary>
    /// weapon -> how the wind-up is shown on this client: from <c>From</c> (local time) to <c>Until</c>.
    /// </summary>
    /// <remarks>
    /// Someone else's wind-up reaches us a round trip (plus the state buffer) after it started on the server, while
    /// our own clock runs ahead of the server so that our inputs (a raised guard) arrive on time. Measuring its progress
    /// as <c>CurTime - WindupStart</c> made observers see it from the middle or the very end. Instead, it is shown
    /// from its start the moment we see it and ends exactly at <see cref="MeleeWindupComponent.WindupEnd"/> on our
    /// clock: the last moment a block pressed here still reaches the server before the hit.
    /// The server's timing is unchanged.
    /// </remarks>
    private readonly Dictionary<EntityUid, (TimeSpan Start, TimeSpan From, TimeSpan Until)> _shown = new();
    private readonly List<EntityUid> _stale = new();

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(new CombatHeadIconOverlay(EntityManager, _timing, _prototype));
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay<CombatHeadIconOverlay>();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var now = _timing.CurTime;
        _stale.Clear();
        foreach (var (weapon, shown) in _shown)
        {
            if (!TryComp<MeleeWindupComponent>(weapon, out var windup)
                || windup.PendingKind == MeleeWindupKind.None
                || windup.WindupStart != shown.Start)
            {
                _stale.Add(weapon);
            }
        }

        foreach (var weapon in _stale)
        {
            _shown.Remove(weapon);
        }

        var query = EntityQueryEnumerator<MeleeWindupComponent>();
        while (query.MoveNext(out var uid, out var windup))
        {
            if (windup.PendingKind == MeleeWindupKind.None || windup.PendingUser is not { } user)
                continue;

            if (!_shown.ContainsKey(uid))
                _shown[uid] = GetShownWindow(windup, user == _player.LocalEntity, now);

            if (_playing.TryGetValue(uid, out var playing) && playing.Start == windup.WindupStart)
                continue;

            StartPullback(uid, user, windup);
        }

        _finished.Clear();
        foreach (var (weapon, playing) in _playing)
        {
            if (TryComp<MeleeWindupComponent>(weapon, out var windup)
                && windup.PendingKind != MeleeWindupKind.None
                && windup.WindupStart == playing.Start)
            {
                continue;
            }

            _finished.Add(weapon);
        }

        foreach (var weapon in _finished)
        {
            var playing = _playing[weapon];
            _playing.Remove(weapon);

            // Interrupted (block, stagger...) before the end: snap the sprite back.
            if (_animation.HasRunningAnimation(playing.User, WindupAnimationKey))
            {
                _animation.Stop(playing.User, WindupAnimationKey);
                if (TryComp<SpriteComponent>(playing.User, out var sprite))
                    _sprite.SetOffset((playing.User, sprite), playing.BaseOffset);
            }
        }
    }

    /// <summary>
    /// When this client shows a wind-up: our own one exactly as predicted; someone else's from the moment it is first
    /// seen to <see cref="MeleeWindupComponent.WindupEnd"/> on our clock (at least <see cref="MinShownWindup"/>).
    /// </summary>
    public static (TimeSpan Start, TimeSpan From, TimeSpan Until) GetShownWindow(MeleeWindupComponent windup, bool own, TimeSpan now)
    {
        if (own || now <= windup.WindupStart)
            return (windup.WindupStart, windup.WindupStart, windup.WindupEnd);

        var until = windup.WindupEnd - now < MinShownWindup ? now + MinShownWindup : windup.WindupEnd;
        return (windup.WindupStart, now, until);
    }

    /// <summary>Progress (0..1) of a pending wind-up as shown on this client.</summary>
    public float GetShownProgress(EntityUid weapon, MeleeWindupComponent windup, TimeSpan now)
    {
        var (_, from, until) = _shown.TryGetValue(weapon, out var shown) && shown.Start == windup.WindupStart
            ? shown
            : GetShownWindow(windup, windup.PendingUser == _player.LocalEntity, now);

        var total = (until - from).TotalSeconds;
        return total <= 0 ? 1f : (float) Math.Clamp((now - from).TotalSeconds / total, 0, 1);
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private void StartPullback(EntityUid weapon, EntityUid user, MeleeWindupComponent windup)
    {
        if (!TryComp<SpriteComponent>(user, out var sprite) || !TryComp(user, out TransformComponent? xform))
            return;

        var baseOffset = sprite.Offset;
        _playing[weapon] = (user, windup.WindupStart, baseOffset);

        // A remote wind-up plays from its beginning, compressed to end when the hit lands (see _shown).
        var (_, from, until) = _shown.TryGetValue(weapon, out var shown)
            ? shown
            : GetShownWindow(windup, user == _player.LocalEntity, _timing.CurTime);
        var remaining = (float) (until - Max(from, _timing.CurTime)).TotalSeconds;
        if (remaining <= 0.02f || windup.PullbackDistance <= 0f)
            return;

        // Same frame as the melee lunge offset.
        Vector2 targetWorld;
        if (windup.PendingTarget is { } target && TryComp(target, out TransformComponent? targetXform))
            targetWorld = _transform.GetWorldPosition(targetXform);
        else
            targetWorld = _transform.ToMapCoordinates(windup.PendingCoordinates).Position;

        var local = Vector2.Transform(targetWorld, _transform.GetInvWorldMatrix(xform));
        local = xform.LocalRotation.RotateVec(local);
        if (local.LengthSquared() < 0.0001f)
            return;

        var back = baseOffset - Vector2.Normalize(local) * windup.PullbackDistance;

        var anim = new Robust.Client.Animations.Animation
        {
            Length = TimeSpan.FromSeconds(remaining),
            AnimationTracks =
            {
                new AnimationTrackComponentProperty
                {
                    ComponentType = typeof(SpriteComponent),
                    Property = nameof(SpriteComponent.Offset),
                    InterpolationMode = AnimationInterpolationMode.Linear,
                    KeyFrames =
                    {
                        new AnimationTrackProperty.KeyFrame(baseOffset, 0f),
                        new AnimationTrackProperty.KeyFrame(back, remaining * 0.75f),
                        new AnimationTrackProperty.KeyFrame(back, remaining * 0.2f),
                        new AnimationTrackProperty.KeyFrame(baseOffset, remaining * 0.05f),
                    },
                },
            },
        };

        _animation.Stop(user, WindupAnimationKey);
        _animation.Play(user, anim, WindupAnimationKey);
    }
}

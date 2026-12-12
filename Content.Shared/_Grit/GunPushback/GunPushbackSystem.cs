// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared.Buckle;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Timing;

namespace Content.Shared._Grit.GunPushback;

/// <summary>
/// Corvinella - pushes the shooter of a <see cref="GunPushbackComponent"/> gun back with a short, gentle throw.
/// A throw is used (and not a physics impulse like the combat module's kicks and shoves) so the shooter
/// glides away over <c>Distance / Speed</c> seconds and stops on their own. It is predicted for the shooter
/// (the throw is only predicted for its thrower, who is the shooter here), so there is no jitter.
/// In weightless space the throw simply leaves the shooter drifting.
/// </summary>
public sealed class GunPushbackSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly SharedBuckleSystem _buckle = default!;
    [Dependency] private readonly SharedContainerSystem _container = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly ThrowingSystem _throwing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GunPushbackComponent, GunShotEvent>(OnGunShot);
    }

    private void OnGunShot(Entity<GunPushbackComponent> ent, ref GunShotEvent args)
    {
        if (!_timing.IsFirstTimePredicted)
            return;

        var user = args.User;
        if (ent.Comp.Distance <= 0f || ent.Comp.Speed <= 0f ||
            _buckle.IsBuckled(user) ||
            _container.IsEntityInContainer(user))
            return;

        // Opposite to the way the shooter faces, which is the way they aim.
        var back = -_transform.GetWorldRotation(user).ToWorldVec();
        if (back.LengthSquared() < 0.0001f)
            return;

        _throwing.TryThrow(user,
            Vector2.Normalize(back) * ent.Comp.Distance,
            ent.Comp.Speed,
            user,
            pushbackRatio: 0f,
            compensateFriction: true,
            recoil: false,
            animated: false,
            playSound: false,
            doSpin: false);
    }
}

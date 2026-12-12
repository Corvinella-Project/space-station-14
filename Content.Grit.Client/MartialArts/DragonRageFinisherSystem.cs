// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.MartialArts.DragonRage;
using Robust.Client.GameObjects;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// Client side of the grasp finisher: a glow that builds on the victim during the charge,
/// and a dark scorched tint after the bake. Server-spawned arcs / the pop / smoke are already
/// visible to every PVS client; this layer adds the body overlay.
/// </summary>
public sealed partial class DragonRageFinisherSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;

    private readonly Dictionary<EntityUid, Color> _savedSprite = new();
    private readonly Dictionary<EntityUid, EntityUid> _lightsOn = new();

    private static readonly Color ScorchTint = new(0.42f, 0.36f, 0.32f, 1f);

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DragonRageFinisherChargeComponent, ComponentStartup>(OnChargeStartup);
        SubscribeLocalEvent<DragonRageFinisherChargeComponent, ComponentShutdown>(OnChargeShutdown);
        SubscribeLocalEvent<DragonRageScorchedComponent, ComponentStartup>(OnScorchStartup);
        SubscribeLocalEvent<DragonRageScorchedComponent, ComponentShutdown>(OnScorchShutdown);
    }

    private void OnChargeStartup(Entity<DragonRageFinisherChargeComponent> ent, ref ComponentStartup args)
    {
        EnsureLight(ent);
    }

    private void OnChargeShutdown(Entity<DragonRageFinisherChargeComponent> ent, ref ComponentShutdown args)
    {
        if (_lightsOn.Remove(ent.Owner, out var light) && !TerminatingOrDeleted(light))
            QueueDel(light);
    }

    private void OnScorchStartup(Entity<DragonRageScorchedComponent> ent, ref ComponentStartup args)
    {
        if (!TryComp<SpriteComponent>(ent.Owner, out var sprite))
            return;
        if (!_savedSprite.ContainsKey(ent.Owner))
            _savedSprite[ent.Owner] = sprite.Color;
        _sprite.SetColor((ent.Owner, sprite), ScorchTint);
    }

    private void OnScorchShutdown(Entity<DragonRageScorchedComponent> ent, ref ComponentShutdown args)
    {
        if (_savedSprite.Remove(ent.Owner, out var original) && TryComp<SpriteComponent>(ent.Owner, out var sprite))
            _sprite.SetColor((ent.Owner, sprite), original);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<DragonRageFinisherChargeComponent>();
        while (query.MoveNext(out var uid, out var charge))
        {
            if (TerminatingOrDeleted(uid))
                continue;

            var u = DragonRageFinisherTimeline.Progress(now, charge.Start, charge.Bake);
            var energy = 0.8f + 2.4f * u * u;
            var radius = 1.2f + 1.6f * u;
            EnsureLight(uid);
            if (_lightsOn.TryGetValue(uid, out var light) && !TerminatingOrDeleted(light))
            {
                _lights.SetEnergy(light, energy);
                _lights.SetRadius(light, radius);
            }
        }
    }

    private void EnsureLight(EntityUid victim)
    {
        if (_lightsOn.TryGetValue(victim, out var existing) && !TerminatingOrDeleted(existing))
            return;
        if (TerminatingOrDeleted(victim))
            return;

        var light = SpawnAttachedTo("DragonRageFinisherGlow", Transform(victim).Coordinates);
        var xform = TransformSystem();
        xform.SetParent(light, victim);
        xform.SetLocalPosition(light, Vector2.Zero);
        _lightsOn[victim] = light;
    }

    private SharedTransformSystem TransformSystem() => _xform ??= EntityManager.System<SharedTransformSystem>();
    private SharedTransformSystem? _xform;
}

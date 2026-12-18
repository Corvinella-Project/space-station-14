// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - server side of <see cref="PlayerEyesComponent"/>: tracks whether a player is in the body.
/// </summary>
public sealed class PlayerEyesSystem : EntitySystem
{
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly SharedMindSystem _mind = default!;
    [Dependency] private readonly INetManager _net = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerEyesComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PlayerEyesComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PlayerEyesComponent, MindAddedMessage>(OnMindAdded);
        SubscribeLocalEvent<PlayerEyesComponent, MindRemovedMessage>(OnMindRemoved);
    }

    private void OnStartup(Entity<PlayerEyesComponent> ent, ref ComponentStartup args)
    {
        UpdateEyes(ent);
    }

    private void OnMapInit(Entity<PlayerEyesComponent> ent, ref MapInitEvent args)
    {
        UpdateEyes(ent);
    }

    private void OnMindAdded(Entity<PlayerEyesComponent> ent, ref MindAddedMessage args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, args.Mind.Comp.UserId != null);
    }

    private void OnMindRemoved(Entity<PlayerEyesComponent> ent, ref MindRemovedMessage args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, false);
    }

    private void UpdateEyes(Entity<PlayerEyesComponent> ent)
    {
        if (!_net.IsServer)
            return;

        // A player is in this body when its mind belongs to someone (same rule as the _Grit soft crit).
        var hasPlayer = _mind.TryGetMind(ent.Owner, out _, out var mind) && mind.UserId != null;
        SetHasPlayer(ent, hasPlayer);
    }

    private void SetHasPlayer(Entity<PlayerEyesComponent> ent, bool hasPlayer)
    {
        var appearance = EnsureComp<AppearanceComponent>(ent.Owner);
        _appearance.SetData(ent.Owner, PlayerEyesVisuals.HasPlayer, hasPlayer, appearance);
    }
}

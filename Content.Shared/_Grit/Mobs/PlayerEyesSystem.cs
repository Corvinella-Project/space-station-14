// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Access.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Content.Shared._Grit.Mobs;

/// <summary>
/// Corvinella - server side of <see cref="PlayerEyesComponent"/>: tracks whether a player is currently
/// attached to the body (reacting to attach/detach so disconnect and aghost turn eyes and access off immediately).
/// </summary>
public sealed class PlayerEyesSystem : EntitySystem
{
    [Dependency] private readonly SharedAccessSystem _access = default!;
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly INetManager _net = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerEyesComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PlayerEyesComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PlayerEyesComponent, PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<PlayerEyesComponent, PlayerDetachedEvent>(OnPlayerDetached);
    }

    private void OnStartup(Entity<PlayerEyesComponent> ent, ref ComponentStartup args)
    {
        UpdatePresence(ent);
    }

    private void OnMapInit(Entity<PlayerEyesComponent> ent, ref MapInitEvent args)
    {
        UpdatePresence(ent);
    }

    private void OnPlayerAttached(Entity<PlayerEyesComponent> ent, ref PlayerAttachedEvent args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, true);
    }

    private void OnPlayerDetached(Entity<PlayerEyesComponent> ent, ref PlayerDetachedEvent args)
    {
        if (_net.IsServer)
            SetHasPlayer(ent, false);
    }

    private void UpdatePresence(Entity<PlayerEyesComponent> ent)
    {
        if (!_net.IsServer)
            return;

        SetHasPlayer(ent, HasComp<ActorComponent>(ent.Owner));
    }

    private void SetHasPlayer(Entity<PlayerEyesComponent> ent, bool hasPlayer)
    {
        var appearance = EnsureComp<AppearanceComponent>(ent.Owner);
        _appearance.SetData(ent.Owner, PlayerEyesVisuals.HasPlayer, hasPlayer, appearance);

        if (ent.Comp.ToggleAccess)
            _access.SetAccessEnabled(ent.Owner, hasPlayer);
    }
}

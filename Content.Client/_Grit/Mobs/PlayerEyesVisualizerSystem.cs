// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.DamageState;
using Content.Shared._Grit.Mobs;
using Content.Shared.Mobs;
using Robust.Client.GameObjects;
using Robust.Shared.Reflection;

namespace Content.Client._Grit.Mobs;

/// <summary>
/// Corvinella - client side of <see cref="PlayerEyesComponent"/>: hides the eye layers when no player is inside
/// or when the mob is not alive. Runs after <see cref="DamageStateVisualizerSystem"/>, which otherwise shows the
/// unshaded layer again whenever the mob is alive.
/// </summary>
public sealed class PlayerEyesVisualizerSystem : EntitySystem
{
    [Dependency] private readonly SharedAppearanceSystem _appearance = default!;
    [Dependency] private readonly SpriteSystem _sprite = default!;
    [Dependency] private readonly IReflectionManager _reflection = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerEyesComponent, AppearanceChangeEvent>(OnAppearanceChange,
            after: [typeof(DamageStateVisualizerSystem)]);
    }

    private void OnAppearanceChange(Entity<PlayerEyesComponent> ent, ref AppearanceChangeEvent args)
    {
        if (args.Sprite == null)
            return;

        if (!_appearance.TryGetData<bool>(ent.Owner, PlayerEyesVisuals.HasPlayer, out var hasPlayer, args.Component))
            hasPlayer = false;

        var alive = !_appearance.TryGetData<MobState>(ent.Owner, MobStateVisuals.State, out var state, args.Component)
                    || state == MobState.Alive;

        if (hasPlayer && alive)
            return; // the damage state visuals already decided whether the eyes are shown

        foreach (var layer in ent.Comp.Layers)
        {
            if (TryGetLayer((ent.Owner, args.Sprite), layer, out var index))
                _sprite.LayerSetVisible((ent.Owner, args.Sprite), index, false);
        }
    }

    /// <summary>
    /// Resolves a layer map key: a plain string key, or an "enum.Type.Value" key as written in YAML
    /// (enum keys are stored as the enum value, not as the string).
    /// </summary>
    private bool TryGetLayer(Entity<SpriteComponent?> sprite, string layer, out int index)
    {
        if (_sprite.LayerMapTryGet(sprite, layer, out index, false))
            return true;

        if (!layer.StartsWith("enum."))
            return false;

        var lastDot = layer.LastIndexOf('.');
        if (lastDot <= 5 || lastDot == layer.Length - 1)
            return false;

        var type = _reflection.LooseGetType(layer[5..lastDot]);
        if (type == null || !type.IsEnum || !Enum.TryParse(type, layer[(lastDot + 1)..], out var value) || value is not Enum enumKey)
            return false;

        return _sprite.LayerMapTryGet(sprite, enumKey, out index, false);
    }
}

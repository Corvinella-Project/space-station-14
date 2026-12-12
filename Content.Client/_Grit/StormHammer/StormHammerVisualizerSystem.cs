// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.Items.Systems;
using Content.Shared._Grit.StormHammer;
using Content.Shared.Hands;
using Content.Shared.Item;
using Robust.Client.GameObjects;

namespace Content.Client._Grit.StormHammer;

/// <summary>
/// Corvinella - the glowing veins and jumping electric crackle (full bar only) of an active «штормовой молот»:
/// icon layers <see cref="VeinsLayer"/> / <see cref="CrackleLayer"/> and unshaded
/// "[prefix-]inhand-{hand}-veins" / "-crackle" in-hand overlays (the "wielded" prefix
/// picks the wielded overlays).
/// </summary>
public sealed class StormHammerVisualizerSystem : VisualizerSystem<StormHammerComponent>
{
    public const string VeinsLayer = "veins";
    public const string CrackleLayer = "crackle";

    [Dependency] private readonly SharedItemSystem _item = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<StormHammerComponent, GetInhandVisualsEvent>(OnGetHeldVisuals, after: [typeof(ItemSystem)]);
    }

    protected override void OnAppearanceChange(EntityUid uid, StormHammerComponent component, ref AppearanceChangeEvent args)
    {
        AppearanceSystem.TryGetData<bool>(uid, StormHammerVisuals.Active, out var active, args.Component);
        AppearanceSystem.TryGetData<bool>(uid, StormHammerVisuals.Full, out var full, args.Component);

        if (args.Sprite != null)
        {
            if (SpriteSystem.LayerMapTryGet((uid, args.Sprite), VeinsLayer, out var veins, false))
                SpriteSystem.LayerSetVisible((uid, args.Sprite), veins, active);
            if (SpriteSystem.LayerMapTryGet((uid, args.Sprite), CrackleLayer, out var crackle, false))
                SpriteSystem.LayerSetVisible((uid, args.Sprite), crackle, active && full);
        }

        _item.VisualsChanged(uid);
    }

    private void OnGetHeldVisuals(EntityUid ent, StormHammerComponent component, GetInhandVisualsEvent args)
    {
        if (!AppearanceSystem.TryGetData<bool>(ent, StormHammerVisuals.Active, out var active) || !active)
            return;

        var prefix = CompOrNull<ItemComponent>(ent)?.HeldPrefix;
        var state = $"inhand-{args.Location.ToString().ToLowerInvariant()}-veins";
        if (prefix != null)
            state = $"{prefix}-{state}";

        var loc = args.Location.ToString().ToLowerInvariant();
        args.Layers.Add(($"inhand-{loc}-storm-veins", new PrototypeLayerData
        {
            State = state,
            Shader = "unshaded",
        }));

        // The crackle belongs to a brimming store only; with one strike left the veins glow alone.
        if (!AppearanceSystem.TryGetData<bool>(ent, StormHammerVisuals.Full, out var full) || !full)
            return;

        var crackle = $"inhand-{loc}-crackle";
        if (prefix != null)
            crackle = $"{prefix}-{crackle}";
        args.Layers.Add(($"inhand-{loc}-storm-crackle", new PrototypeLayerData
        {
            State = crackle,
            Shader = "unshaded",
        }));
    }
}

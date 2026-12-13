// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.Movement.Systems;
using Content.Grit.Shared.MartialArts.KravMaga;
using Content.Shared.Camera;
using Content.Client.Movement.Components;

namespace Content.Grit.Client.MartialArts;

/// <summary>«Прицельный выстрел»: the eye follows the cursor far out, like binoculars, while the gun still fires.</summary>
public sealed partial class KravMagaAimSystem : EntitySystem
{
    [Dependency] private EyeCursorOffsetSystem _cursorOffset = default!;

    private readonly Dictionary<EntityUid, EyeCursorOffsetComponent> _offsets = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<KravMagaAimingComponent, GetEyeOffsetEvent>(OnGetEyeOffset);
        SubscribeLocalEvent<KravMagaAimingComponent, ComponentShutdown>((uid, _, _) => _offsets.Remove(uid));
    }

    private void OnGetEyeOffset(Entity<KravMagaAimingComponent> ent, ref GetEyeOffsetEvent args)
    {
        if (!_offsets.TryGetValue(ent, out var offset))
        {
            offset = new EyeCursorOffsetComponent();
            _offsets[ent] = offset;
        }

        offset.MaxOffset = ent.Comp.MaxOffset;
        offset.OffsetSpeed = ent.Comp.MaxOffset / 10f;

        if (_cursorOffset.OffsetAfterMouse(ent, offset) is { } extra)
            args.Offset += extra;
    }
}

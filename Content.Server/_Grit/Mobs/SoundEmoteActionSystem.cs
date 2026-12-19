// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Grit.Mobs;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;

namespace Content.Server._Grit.Mobs;

/// <summary>
/// Corvinella - handles <see cref="SoundEmoteActionEvent"/>.
/// </summary>
public sealed class SoundEmoteActionSystem : EntitySystem
{
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SoundEmoteActionEvent>(OnSoundEmoteAction);
    }

    private void OnSoundEmoteAction(SoundEmoteActionEvent args)
    {
        if (args.Handled)
            return;

        var performer = args.Performer;
        _audio.PlayPvs(args.Sound, performer);

        if (args.Popup is { } popup)
            _popup.PopupEntity(Loc.GetString(popup), performer);

        args.Handled = true;
    }
}

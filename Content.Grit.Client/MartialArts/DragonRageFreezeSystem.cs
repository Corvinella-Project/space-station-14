// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.MartialArts.DragonRage;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// For a player caught in someone's «Молниеносная скорость» time stops: the view freezes and every sound goes quiet
/// for as long as it holds him. Meanwhile the real view is recorded (a small frame every 0.25 s) and so are the sounds
/// that played. When it lets him go he sees and hears what happened, played back four times faster, then the game
/// goes on live. (A catch-up, not a true replay: the game itself kept running, only the picture and sound were held.)
/// </summary>
public sealed partial class DragonRageFreezeSystem : EntitySystem
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IAudioManager _audioManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const int MaxSounds = 80;

    private DragonRageFreezeOverlay _overlay = default!;
    private bool _frozen;
    private TimeSpan _frozenAt;
    private TimeSpan _replayAt;
    private readonly HashSet<EntityUid> _heard = new();
    private readonly List<HeldSound> _sounds = new();
    private int _nextSound;

    private record struct HeldSound(TimeSpan At, string File, AudioParams Params, float Distance);

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new DragonRageFreezeOverlay();
        _overlays.AddOverlay(_overlay);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        if (_frozen)
            RestoreVolume();
        _overlays.RemoveOverlay(_overlay);
    }

    /// <summary>Is the local player held by someone else's «Молниеносная скорость»?</summary>
    public bool IsLocalCaught()
    {
        return _player.LocalEntity is { } local
               && TryComp<DragonRageSlowedComponent>(local, out var slowed)
               && slowed.Source is { } source
               && source != local;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var caught = IsLocalCaught();
        if (caught && !_frozen)
            Freeze();
        else if (!caught && _frozen)
            Release();

        if (_frozen)
            HoldSounds();
        else if (_nextSound < _sounds.Count)
            PlayBack();
    }

    private void Freeze()
    {
        _frozen = true;
        _frozenAt = _timing.RealTime;
        _sounds.Clear();
        _nextSound = 0;
        _heard.Clear();

        // Whatever already plays is not part of what he will hear again.
        var query = EntityQueryEnumerator<AudioComponent>();
        while (query.MoveNext(out var uid, out _))
            _heard.Add(uid);

        _overlay.Freeze();
        _audioManager.SetMasterGain(0f);
    }

    private void Release()
    {
        _frozen = false;
        _heard.Clear();
        RestoreVolume();
        _overlay.Release();
        _replayAt = _timing.RealTime;
    }

    private void RestoreVolume()
    {
        _audioManager.SetMasterGain(_cfg.GetCVar(CVars.AudioMasterVolume));
    }

    /// <summary>Every new sound while time stands: muted (master gain 0) and written down to be heard later.</summary>
    private void HoldSounds()
    {
        var localPos = _player.LocalEntity is { } local ? _transform.GetMapCoordinates(local) : default;
        var query = EntityQueryEnumerator<AudioComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var audio, out var xform))
        {
            if (!_heard.Add(uid) || _sounds.Count >= MaxSounds || string.IsNullOrEmpty(audio.FileName))
                continue;

            var distance = 0f;
            if (!audio.Global)
            {
                var pos = _transform.GetMapCoordinates(uid, xform);
                if (pos.MapId != localPos.MapId)
                    continue;
                distance = (pos.Position - localPos.Position).Length();
                if (distance > audio.Params.MaxDistance)
                    continue;
            }

            _sounds.Add(new HeldSound(_timing.RealTime - _frozenAt, audio.FileName, audio.Params, distance));
        }
    }

    /// <summary>The held sounds at four times the speed, a bit higher, quieter with distance.</summary>
    private void PlayBack()
    {
        var elapsed = (_timing.RealTime - _replayAt) * DragonRageFreezeOverlay.ReplaySpeed;
        while (_nextSound < _sounds.Count && _sounds[_nextSound].At <= elapsed)
        {
            var sound = _sounds[_nextSound++];
            var volume = sound.Params.Volume - 2f - MathF.Min(14f, sound.Distance * 0.9f);
            var param = sound.Params
                .WithVolume(volume)
                .WithPitchScale(MathF.Min(2f, sound.Params.Pitch * 1.35f))
                .WithLoop(false);
            _audio.PlayGlobal(new ResolvedPathSpecifier(sound.File), Filter.Local(), false, param);
        }

        if (_nextSound >= _sounds.Count)
        {
            _sounds.Clear();
            _nextSound = 0;
        }
    }
}

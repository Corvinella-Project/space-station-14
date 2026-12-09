// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Weapons.Melee;
using System.Numerics;
using Content.Goobstation.Common.Weapons;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Grit.Shared.Combat.Systems;

// Everything a client sends to the combat module is untrusted: the wind-up aim, the kick and the «Тяжёлая атака» requests.
// Here it is checked or sanitized, silently (no popups, no chat). The melee events (punch, swing, shove) are validated by
// SharedMeleeWeaponSystem.AttemptAttack, and the wind-up itself is resolved by the server clock, never by a client message.
public sealed partial class CombatWindupSystem
{
    /// <summary>A target may be this far (tiles) beyond the weapon's reach when it is picked: the lag tolerance.</summary>
    public const float AimLagTolerance = 1f;

    /// <summary>The aim point is clamped to the weapon's reach plus this much (tiles): the swing still turns where the mouse is.</summary>
    public const float AimExtraDistance = 2f;

    /// <summary>One kick / «Тяжёлая атака» request per user within this time is accepted (the server drops the rest).</summary>
    public static readonly TimeSpan RequestMinInterval = TimeSpan.FromMilliseconds(100);

    private readonly Dictionary<EntityUid, TimeSpan> _nextRequest = new();

    private float GetReach(EntityUid weaponUid)
    {
        return TryComp<MeleeWeaponComponent>(weaponUid, out var melee) ? melee.Range : new MeleeWeaponComponent().Range;
    }

    /// <summary>
    /// Server only: lets one request per user through per <see cref="RequestMinInterval"/>.
    /// Never on the client: its prediction replays the same request.
    /// </summary>
    private bool TryAcceptRequest(EntityUid user)
    {
        if (!_net.IsServer)
            return true;

        var now = _timing.CurTime;
        if (_nextRequest.TryGetValue(user, out var next) && now < next)
            return false;

        if (_nextRequest.Count > 256)
        {
            _stale.Clear();
            foreach (var (uid, time) in _nextRequest)
            {
                if (time <= now || TerminatingOrDeleted(uid))
                    _stale.Add(uid);
            }

            foreach (var uid in _stale)
            {
                _nextRequest.Remove(uid);
            }
        }

        _nextRequest[user] = now + RequestMinInterval;
        return true;
    }

    /// <summary>
    /// The aim point must exist, be finite, lie on the user's map and not too far from the user:
    /// a farther point is pulled back along the same line.
    /// </summary>
    public bool TrySanitizeAim(EntityUid user, float reach, EntityCoordinates aim, out EntityCoordinates sanitized)
    {
        sanitized = default;

        if (!float.IsFinite(aim.X) || !float.IsFinite(aim.Y)
            || !float.IsFinite(reach)
            || !aim.IsValid(EntityManager)
            || TerminatingOrDeleted(aim.EntityId)
            || TerminatingOrDeleted(user)
            || !TryComp(user, out TransformComponent? userXform))
        {
            return false;
        }

        var map = _transform.ToMapCoordinates(aim);
        if (map.MapId != userXform.MapID || !float.IsFinite(map.X) || !float.IsFinite(map.Y))
            return false;

        var userPos = _transform.GetWorldPosition(userXform);
        var delta = map.Position - userPos;
        if (!float.IsFinite(delta.X) || !float.IsFinite(delta.Y))
            return false;

        var max = MathF.Max(0f, reach) + AimExtraDistance;
        var scale = MathF.Max(MathF.Abs(delta.X), MathF.Abs(delta.Y));
        Vector2 direction;
        if (scale < 1e15f)
        {
            var length = delta.Length();
            if (length <= max)
            {
                sanitized = aim;
                return true;
            }

            direction = delta / length;
        }
        else
        {
            // Absurdly far (but finite): the square of the length would overflow, so scale first. Always clamped.
            direction = delta / scale;
            direction /= direction.Length();
        }

        sanitized = _transform.ToCoordinates(new MapCoordinates(userPos + direction * max, map.MapId));
        return sanitized.IsValid(EntityManager);
    }

    /// <summary>One tile in front of the user: where a swing goes when the aim it was given is garbage.</summary>
    private EntityCoordinates GetDefaultAim(EntityUid user)
    {
        var xform = Transform(user);
        if (xform.MapID == MapId.Nullspace)
            return xform.Coordinates;

        var (position, rotation) = _transform.GetWorldPositionRotation(xform);
        return _transform.ToCoordinates(new MapCoordinates(position + rotation.ToWorldVec(), xform.MapID));
    }

    /// <summary>The aim the wind-up is started with: the one given, if it is sane, otherwise the default.</summary>
    private EntityCoordinates SanitizeAimOrDefault(EntityUid user, EntityUid weaponUid, EntityCoordinates aim)
    {
        return TrySanitizeAim(user, GetReach(weaponUid), aim, out var sanitized) ? sanitized : GetDefaultAim(user);
    }

    /// <summary>
    /// A target a client named: it must exist, not be deleted, not be the weapon, be the user only when
    /// <paramref name="selfAllowed"/>, share the user's map and be in reach (plus the lag tolerance) and in line of sight.
    /// Anything else is dropped (null), so the swing falls back to the aim.
    /// </summary>
    public EntityUid? SanitizeTarget(EntityUid user, EntityUid weaponUid, EntityUid? target, bool selfAllowed, ICommonSession? session = null)
    {
        if (target is not { } t || TerminatingOrDeleted(t))
            return null;

        if (t == user)
            return selfAllowed ? t : null;

        if (t == weaponUid
            || !TryComp(t, out TransformComponent? targetXform)
            || !TryComp(user, out TransformComponent? userXform)
            || targetXform.MapID != userXform.MapID)
        {
            return null;
        }

        var reach = GetReach(weaponUid);
        if (TryComp<MeleeWeaponComponent>(weaponUid, out var melee))
        {
            var rangeEv = new GetLightAttackRangeEvent(t, user, melee.Range);
            RaiseLocalEvent(weaponUid, ref rangeEv);
            if (!rangeEv.Cancel)
                reach = rangeEv.Range;
        }

        // Range and line of sight, the way the melee system itself asks (on the server it uses the lag compensation of the session).
        return _melee.InRange(user, t, reach + AimLagTolerance, session) ? t : null;
    }

    /// <summary>The mob is in a state where it can start any attack at all (alive, not in crit, not deleted).</summary>
    private bool CanSendCombatRequest(EntityUid user)
    {
        return !TerminatingOrDeleted(user) && !_mobState.IsIncapacitated(user);
    }
}

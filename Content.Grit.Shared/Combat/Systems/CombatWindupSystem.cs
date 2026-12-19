// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Grit.Common.CCVar;
using Content.Grit.Common.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Goobstation.Common.Weapons;
using Content.Shared._Grit.Combat;
using Content.Shared.ActionBlocker;
using Content.Shared.Administration.Logs;
using Content.Shared.CombatMode;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Item;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// Wind-up of melee attacks: a punch, a swing, a kick or a «Тяжёлая атака» is telegraphed first and lands
/// only when the wind-up ends, at whatever is under the aim by then. Raising the guard or dodging cancels it (a feint).
/// Also the shared attack cooldown, «Контратака», momentum and knockback.
/// </summary>
public sealed partial class CombatWindupSystem : CommonCombatSystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private ISharedAdminLogManager _adminLog = default!;
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedCombatModeSystem _combatMode = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMeleeWeaponSystem _melee = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private CombatPopupSystem _combatPopup = default!;
    [Dependency] private SharedStaminaSystem _stamina = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private Content.Shared.StatusEffectNew.StatusEffectsSystem _statusEffects = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ThrowingSystem _throwing = default!; // Corvinella - knockback is a throw
    [Dependency] private StandingStateSystem _standing = default!;
    [Dependency] private CombatBlockSystem _block = default!;
    [Dependency] private CombatShieldSystem _shield = default!;
    [Dependency] private Content.Shared._Grit.Exoskeleton.ExoskeletonSystem _exo = default!; // Corvinella - «шкуродёр»

    private const float HeavyWindupPitch = 0.9f;

    /// <summary>NPCs start a wound-up swing with this share of their reach, so it still lands.</summary>
    public const float NpcWindupRangeFactor = 0.8f;

    private readonly List<EntityUid> _resolveQueue = new();
    private readonly HashSet<EntityUid> _pendingWindups = new();
    private readonly List<EntityUid> _stale = new();

    /// <summary>Added to every wind-up: see <see cref="CombatCVars.CombatWindupLatencyAllowance"/>.</summary>
    private TimeSpan _latencyAllowance;

    /// <summary>When the wind-up being resolved started (a counter armed after it started still counts).</summary>
    private TimeSpan? _resolvingWindupStart;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, CombatCVars.CombatWindupLatencyAllowance,
            value => _latencyAllowance = TimeSpan.FromSeconds(MathF.Max(0f, value)), true);

        SubscribeLocalEvent<ItemComponent, MapInitEvent>(OnItemMapInit);
        SubscribeLocalEvent<MobStateComponent, MapInitEvent>(OnMobMapInit);

        // A mob that goes critical or dies drops its wind-up on the spot (soft crit is caught in Update).
        SubscribeLocalEvent<MobStateChangedEvent>(OnWindupUserStateChanged); // broadcast: the directed one is taken by others

        SubscribeLocalEvent<CombatAttackGateEvent>(OnAttackGate);
        SubscribeLocalEvent<CombatAttackSwingEvent>(OnAttackSwing);
        SubscribeLocalEvent<CombatMeleeDefenseCheckEvent>(OnDefenseCheck);
        SubscribeLocalEvent<CombatMeleeDamageEvent>(OnMeleeDamage);
        SubscribeLocalEvent<CombatMeleeLandedEvent>(OnMeleeLanded);
        SubscribeLocalEvent<CombatShoveCheckEvent>(OnShoveCheck);
        SubscribeLocalEvent<CombatLightAttackClickEvent>(OnLightAttackClick);

        SubscribeAllEvent<MeleeWindupAimEvent>(OnWindupAim);

        InitializeKick();
        InitializePower();
    }

    /// <summary>
    /// Every melee item gets the default wind-up, except mobs that are also items (mice, hamsters, cockroaches...):
    /// they bite instantly, as in vanilla.
    /// </summary>
    private void OnItemMapInit(Entity<ItemComponent> ent, ref MapInitEvent args)
    {
        if (_net.IsClient || !HasComp<MeleeWeaponComponent>(ent) || HasComp<MobStateComponent>(ent))
            return;

        EnsureComp<MeleeWindupComponent>(ent);
    }

    /// <summary>
    /// Every mob with a melee weapon winds up its attacks (bears, carps, spiders, slimes, borgs...), unless it is small
    /// enough to be picked up (has <see cref="ItemComponent"/>: mice and the like), which bites instantly, as in vanilla.
    /// Species mobs already carry <see cref="MeleeWindupComponent"/> from the CombatSpecies entityPatch; EnsureComp keeps it.
    /// </summary>
    private void OnMobMapInit(Entity<MobStateComponent> ent, ref MapInitEvent args)
    {
        if (_net.IsClient || !HasComp<MeleeWeaponComponent>(ent) || HasComp<ItemComponent>(ent))
            return;

        EnsureComp<MeleeWindupComponent>(ent);
    }

    #region CommonCombatSystem

    public override bool IsWindingUp(EntityUid user)
    {
        return TryGetPendingWindup(user, out _, out _);
    }

    public override float GetNpcAttackRangeFactor(EntityUid user, EntityUid weapon)
    {
        return HasComp<MeleeWindupComponent>(weapon) && !HasComp<MeleeWindupExemptComponent>(user)
            ? NpcWindupRangeFactor
            : 1f;
    }

    #endregion

    #region Shared attack cooldown

    public TimeSpan GetSharedAttackReady(EntityUid user)
    {
        return TryComp<CombatAttackCooldownComponent>(user, out var cooldown) ? cooldown.NextAttack : TimeSpan.Zero;
    }

    /// <summary>One cooldown for punches, swings, shoves, kicks and the «Тяжёлая атака».</summary>
    public void StartSharedAttackCooldown(EntityUid user, TimeSpan until)
    {
        var cooldown = EnsureComp<CombatAttackCooldownComponent>(user);
        if (cooldown.NextAttack >= until)
            return;

        cooldown.NextAttack = until;
        Dirty(user, cooldown);
    }

    private static bool UsesSharedCooldown(AttackEvent attack)
    {
        return attack is LightAttackEvent or HeavyAttackEvent or DisarmAttackEvent;
    }

    #endregion

    #region Melee hooks: starting

    /// <summary>A wound-up punch / swing may be started by a click anywhere, like the kick and the heavy attack.</summary>
    private void OnLightAttackClick(ref CombatLightAttackClickEvent args)
    {
        if (TryComp<MeleeWindupComponent>(args.Weapon, out var windup)
            && windup.LightWindup > TimeSpan.Zero
            && !HasComp<MeleeWindupExemptComponent>(args.User))
        {
            args.Unlimited = true;
        }
    }

    /// <summary>Critical, dead or in soft crit: no wind-up starts, and one under way is dropped.</summary>
    private bool IsIncapacitatedForCombat(EntityUid user)
    {
        return _mobState.IsIncapacitated(user) || HasComp<SoftCritStateComponent>(user);
    }

    private void OnWindupUserStateChanged(MobStateChangedEvent args)
    {
        if (args.NewMobState is MobState.Critical or MobState.Dead)
            CancelAllWindups(args.Target);
    }

    /// <summary>
    /// Drops every wind-up this mob has going, whatever it is held in (fists, a held item) and even an item it dropped
    /// meanwhile: the fist icon over its head goes at once and the swing never lands.
    /// </summary>
    private void CancelAllWindups(EntityUid user)
    {
        CancelWindup(user);

        // A weapon that left the hands during the wind-up is not found through the hands any more.
        if (_net.IsClient)
            return;

        foreach (var uid in _pendingWindups.ToArray())
        {
            if (!TryComp<MeleeWindupComponent>(uid, out var windup)
                || windup.PendingKind == MeleeWindupKind.None
                || windup.PendingUser != user)
            {
                continue;
            }

            var kind = windup.PendingKind;
            if (kind == MeleeWindupKind.Power)
                StartPowerCooldown(user, uid, windup);

            ClearWindup(uid, windup);

            var ev = new CombatWindupResolvedEvent(user, uid, true);
            RaiseLocalEvent(user, ref ev);
        }
    }

    private void OnAttackGate(ref CombatAttackGateEvent args)
    {
        if (args.Cancelled)
            return;

        // Corvinella - never a wind-up (or any swing) from a mob in crit, dead or in soft crit.
        if (IsIncapacitatedForCombat(args.User))
        {
            args.Cancelled = true;
            return;
        }

        if (UsesSharedCooldown(args.Attack) && _timing.CurTime < GetSharedAttackReady(args.User))
        {
            args.Cancelled = true;
            return;
        }

        // Nothing else while a swing is being wound up.
        if (IsWindingUp(args.User))
            args.Cancelled = true;
    }

    private void OnAttackSwing(ref CombatAttackSwingEvent args)
    {
        // Corvinella - a new attack closes a lazy counter swing left open by a target that took no damage.
        if (_lazyCounter)
            EndCounterSwing();

        var shared = UsesSharedCooldown(args.Attack);
        if (shared)
            StartSharedAttackCooldown(args.User, args.Component.NextAttack);

        if (!TryStartWindup(args.User, args.Weapon, args.Component, args.Attack))
            return;

        // Never before the wound-up swing lands.
        if (shared)
            StartSharedAttackCooldown(args.User, args.Component.NextAttack);

        args.Deferred = true;
    }

    #endregion

    #region Wind-up

    private void OnWindupAim(MeleeWindupAimEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { Valid: true } user || !CanSendCombatRequest(user))
            return;

        // Only a weapon the sender really holds (or its own fists / legs) can be re-aimed, and only while its wind-up runs.
        if (!TryGetEntity(msg.Weapon, out var weaponUid)
            || TerminatingOrDeleted(weaponUid)
            || (weaponUid != user && !_hands.IsHolding(user, weaponUid.Value))
            || !TryComp<MeleeWindupComponent>(weaponUid, out var windup))
        {
            return;
        }

        if (windup.PendingKind == MeleeWindupKind.None || windup.PendingUser != user)
            return;

        // Garbage coordinates (not finite, other map, deleted parent) keep the previous aim.
        if (!TrySanitizeAim(user, GetReach(weaponUid.Value), GetCoordinates(msg.Coordinates), out var coordinates))
            return;

        TryGetEntity(msg.Target, out var target);
        var selfAllowed = windup.PendingKind is MeleeWindupKind.Light or MeleeWindupKind.Power;
        target = SanitizeTarget(user, weaponUid.Value, target, selfAllowed, args.SenderSession);
        SetWindupAim(weaponUid.Value, windup, coordinates, target);
    }

    /// <summary>Re-aims a pending wind-up (the client follows the mouse while winding up).</summary>
    public void SetWindupAim(EntityUid weaponUid, MeleeWindupComponent windup, EntityCoordinates coordinates, EntityUid? target)
    {
        if (windup.PendingKind == MeleeWindupKind.None)
            return;

        // A punch / «Тяжёлая атака» may stay on yourself (a deliberate self-hit); a kick never.
        var selfAllowed = windup.PendingKind is MeleeWindupKind.Light or MeleeWindupKind.Power;
        if (target == windup.PendingUser ? !selfAllowed : target == weaponUid)
            target = null;

        if (windup.PendingTarget == target && windup.PendingCoordinates.Equals(coordinates))
            return;

        windup.PendingTarget = target;
        windup.PendingCoordinates = coordinates;
        Dirty(weaponUid, windup);
    }

    /// <summary>The wind-up this mob is doing right now: with its fists / legs or with something it holds.</summary>
    public bool TryGetPendingWindup(EntityUid user, out EntityUid weaponUid, [NotNullWhen(true)] out MeleeWindupComponent? windup)
    {
        if (TryComp(user, out windup) && windup.PendingKind != MeleeWindupKind.None && windup.PendingUser == user)
        {
            weaponUid = user;
            return true;
        }

        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (TryComp(held, out windup) && windup.PendingKind != MeleeWindupKind.None && windup.PendingUser == user)
            {
                weaponUid = held;
                return true;
            }
        }

        weaponUid = default;
        windup = null;
        return false;
    }

    /// <summary>Wind-up time multiplier from body mass: lighter bodies wind up sooner.</summary>
    public float GetWindupModifier(EntityUid user, EntityUid weaponUid, MeleeWindupKind kind)
    {
        var ev = new CombatGetWindupMultiplierEvent(user, weaponUid, kind);
        RaiseLocalEvent(user, ref ev);
        return GetWindupMassMultiplier(user) * MathF.Max(0.05f, ev.Multiplier);
    }

    private bool TryStartWindup(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, AttackEvent attack)
    {
        if (!TryComp<MeleeWindupComponent>(weaponUid, out var windup) || HasComp<MeleeWindupExemptComponent>(user))
            return false;

        TimeSpan duration;
        MeleeWindupKind kind;
        EntityUid? target = null;
        switch (attack)
        {
            case LightAttackEvent light:
                duration = windup.LightWindup;
                kind = MeleeWindupKind.Light;
                TryGetEntity(light.Target, out target);
                break;
            case HeavyAttackEvent:
                duration = windup.HeavyWindup;
                kind = MeleeWindupKind.Heavy;
                break;
            case DisarmAttackEvent disarm:
                TryGetEntity(disarm.Target, out target);
                // Shoving yourself (martial arts combos) stays instant.
                if (target == user)
                    return false;
                duration = windup.ShoveWindup;
                kind = MeleeWindupKind.Shove;
                break;
            default:
                return false;
        }

        if (duration <= TimeSpan.Zero)
            return false;

        // The parry window is not affected by this.
        duration *= GetWindupModifier(user, weaponUid, kind);

        BeginWindup(user, weaponUid, windup, kind, target, GetCoordinates(attack.Coordinates), duration);

        // No new swing before this one lands. The wind-up counts towards the normal attack interval,
        // so it delays the hit without lowering the attack rate.
        if (weapon.NextAttack < windup.WindupEnd)
        {
            weapon.NextAttack = windup.WindupEnd;
            DirtyField(weaponUid, weapon, nameof(MeleeWeaponComponent.NextAttack));
        }

        PlayWindupSound(user, windup, kind == MeleeWindupKind.Heavy ? HeavyWindupPitch : 1f);
        return true;
    }

    private void BeginWindup(EntityUid user,
        EntityUid weaponUid,
        MeleeWindupComponent windup,
        MeleeWindupKind kind,
        EntityUid? target,
        EntityCoordinates coordinates,
        TimeSpan duration)
    {
        // Whatever started this (a client event included), the aim a wind-up keeps is finite, on the user's map and in reach.
        coordinates = SanitizeAimOrDefault(user, weaponUid, coordinates);

        var now = _timing.CurTime;
        // The latency allowance: the others see the wind-up late, this gives them the time back.
        // Server and the attacker's client get the same end, so the attacker's prediction doesn't land early.
        duration += _latencyAllowance;
        windup.PendingKind = kind;
        windup.PendingUser = user;
        windup.PendingTarget = target;
        windup.PendingCoordinates = coordinates;
        windup.WindupStart = now;
        windup.WindupEnd = now + duration;
        Dirty(weaponUid, windup);
        // Corvinella - only the server walks this set; the client never cleaned it, so it grew with every predicted wind-up.
        if (_net.IsServer)
            _pendingWindups.Add(weaponUid);

        var ev = new CombatWindupStartedEvent(user, weaponUid, duration);
        RaiseLocalEvent(user, ref ev);
    }

    private void PlayWindupSound(EntityUid user, MeleeWindupComponent windup, float pitch)
    {
        if (windup.WindupSound == null)
            return;

        var audioParams = windup.WindupSound.Params;
        if (pitch != 1f)
            audioParams = audioParams.WithPitchScale(audioParams.Pitch * pitch);

        _audio.PlayPredicted(windup.WindupSound, user, user, audioParams);
    }

    /// <summary>Interrupts this mob's wind-up (a feint, a stagger, a stun...).</summary>
    /// <param name="feint">
    /// The mob cancelled its own swing on purpose (raised the guard, dodged): its attack cooldowns are reset,
    /// so it may attack again right away.
    /// </param>
    public void CancelWindup(EntityUid user, bool feint = false)
    {
        while (TryGetPendingWindup(user, out var uid, out var windup))
        {
            var kind = windup.PendingKind;
            if (kind == MeleeWindupKind.Power && !feint)
                StartPowerCooldown(user, uid, windup);

            ClearWindup(uid, windup);

            if (feint)
                ResetAttackCooldowns(user, uid, kind);

            var ev = new CombatWindupResolvedEvent(user, uid, true);
            RaiseLocalEvent(user, ref ev);
        }
    }

    private void ResetAttackCooldowns(EntityUid user, EntityUid weaponUid, MeleeWindupKind kind)
    {
        var now = _timing.CurTime;
        if (TryComp<MeleeWeaponComponent>(weaponUid, out var melee) && melee.NextAttack > now)
        {
            melee.NextAttack = now;
            DirtyField(weaponUid, melee, nameof(MeleeWeaponComponent.NextAttack));
        }

        if (TryComp<CombatAttackCooldownComponent>(user, out var cooldown) && cooldown.NextAttack > now)
        {
            cooldown.NextAttack = now;
            Dirty(user, cooldown);
        }

        if (kind == MeleeWindupKind.Kick && TryComp<CombatKickComponent>(user, out var kick) && kick.NextKick > now)
        {
            kick.NextKick = now;
            Dirty(user, kick);
        }
    }

    private void ClearWindup(EntityUid uid, MeleeWindupComponent windup)
    {
        windup.PendingKind = MeleeWindupKind.None;
        windup.PendingUser = null;
        windup.PendingTarget = null;
        Dirty(uid, windup);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        _resolveQueue.Clear();

        if (_net.IsClient)
        {
            // The client only predicts its own swings; it gets pending wind-ups of others from the server state.
            if (_player.LocalEntity is { } local)
            {
                // Corvinella - a predicted wind-up of a mob in crit, dead or in soft crit goes away at once too.
                if (IsIncapacitatedForCombat(local))
                    CancelAllWindups(local);
                else if (TryGetPendingWindup(local, out var uid, out var windup) && now >= windup.WindupEnd)
                    _resolveQueue.Add(uid);
            }
        }
        else
        {
            _stale.Clear();
            var incapacitatedUsers = new HashSet<EntityUid>();
            foreach (var uid in _pendingWindups)
            {
                if (!TryComp<MeleeWindupComponent>(uid, out var windup) || windup.PendingKind == MeleeWindupKind.None)
                {
                    _stale.Add(uid);
                    continue;
                }

                // Corvinella - a wind-up whose user went into crit, died or is in soft crit (no event for soft crit) is dropped.
                if (windup.PendingUser is { } pendingUser && IsIncapacitatedForCombat(pendingUser))
                {
                    incapacitatedUsers.Add(pendingUser);
                    continue;
                }

                if (now >= windup.WindupEnd)
                    _resolveQueue.Add(uid);
            }

            foreach (var uid in _stale)
            {
                _pendingWindups.Remove(uid);
            }

            foreach (var user in incapacitatedUsers)
            {
                CancelAllWindups(user);
            }
        }

        foreach (var uid in _resolveQueue)
        {
            if (TryComp<MeleeWindupComponent>(uid, out var windup) && TryComp<MeleeWeaponComponent>(uid, out var melee))
                ResolveWindup(uid, windup, melee);
        }
    }

    private void ResolveWindup(EntityUid weaponUid, MeleeWindupComponent windup, MeleeWeaponComponent weapon)
    {
        var kind = windup.PendingKind;
        var target = windup.PendingTarget;
        var coordinates = windup.PendingCoordinates;

        if (windup.PendingUser is not { } user)
        {
            ClearWindup(weaponUid, windup);
            return;
        }

        // The server never lands a swing before its wind-up has run out (nothing the client sends can shorten it).
        if (_net.IsServer && _timing.CurTime < windup.WindupEnd)
            return;

        ClearWindup(weaponUid, windup);

        // «Тяжёлая атака»: the cooldown starts when it ends, whatever happens to it.
        if (kind == MeleeWindupKind.Power)
            StartPowerCooldown(user, weaponUid, windup);

        var cancelled = !CanResolveWindup(user, weaponUid, weapon, kind == MeleeWindupKind.Kick);
        _resolvingWindupStart = windup.WindupStart;
        try
        {
            if (!cancelled)
            {
                switch (kind)
                {
                    case MeleeWindupKind.Light:
                        ResolveLightWindup(user, weaponUid, weapon, target, coordinates);
                        break;
                    case MeleeWindupKind.Heavy:
                        cancelled = !ResolveHeavyWindup(user, weaponUid, weapon, coordinates);
                        break;
                    case MeleeWindupKind.Kick:
                        ResolveKick(user, weapon, target, coordinates, windup.NarrowPickDegrees);
                        break;
                    case MeleeWindupKind.Power:
                        ResolvePowerWindup(user, weaponUid, weapon, windup, target, coordinates);
                        break;
                    case MeleeWindupKind.Shove:
                        ResolveShoveWindup(user, weaponUid, weapon, target, coordinates, windup.NarrowPickDegrees);
                        break;
                }
            }
        }
        finally
        {
            _resolvingWindupStart = null;
        }

        var ev = new CombatWindupResolvedEvent(user, weaponUid, cancelled);
        RaiseLocalEvent(user, ref ev);
    }

    private bool CanResolveWindup(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, bool kick = false)
    {
        if (TerminatingOrDeleted(user) || TerminatingOrDeleted(weaponUid))
            return false;

        // Swapped weapons or dropped it mid-swing. A kick doesn't care what is in the hands.
        if (!kick && (!_melee.TryGetWeapon(user, out var current, out _) || current != weaponUid))
            return false;

        if (!_combatMode.IsInCombatMode(user) || _mobState.IsIncapacitated(user))
            return false;

        // Blocking, staggered, stunned, pacified...
        return _blocker.CanAttack(user, weapon: (weaponUid, weapon));
    }

    private void ResolveLightWindup(EntityUid user,
        EntityUid weaponUid,
        MeleeWeaponComponent weapon,
        EntityUid? target,
        EntityCoordinates coordinates)
    {
        // A deliberate click on yourself: the swing lands on your own body (the selected zone).
        if (target == user)
        {
            var self = new LightAttackEvent(GetNetEntity(user), GetNetEntity(weaponUid), GetNetCoordinates(Transform(user).Coordinates));
            CombatSwing(user, weaponUid, weapon, self);
            return;
        }

        // Only what was actually aimed at (clicked / under the cursor) and is still in reach; nothing is picked for the player.
        if (target != null && !CanHitWindupTarget(user, weaponUid, weapon, target.Value))
            target = null;

        if (target != null)
            coordinates = Transform(target.Value).Coordinates;

        // No target: the swing whiffs towards the aim point.
        var light = new LightAttackEvent(GetNetEntity(target), GetNetEntity(weaponUid), GetNetCoordinates(coordinates));
        CombatSwing(user, weaponUid, weapon, light);
    }

    private void ResolveShoveWindup(EntityUid user,
        EntityUid weaponUid,
        MeleeWeaponComponent weapon,
        EntityUid? target,
        EntityCoordinates coordinates,
        float coneDegrees)
    {
        // Whoever was aimed at and is still in reach; with nothing under the cursor, the nearest single mob in a narrow cone.
        if (target != null && !CanShoveWindupTarget(user, weaponUid, weapon, target.Value))
            target = null;

        target ??= FindNarrowTarget(user, weaponUid, weapon, coordinates, coneDegrees, shove: true);

        if (target != null)
            coordinates = Transform(target.Value).Coordinates;

        // Not through CombatSwing: a shove doesn't spend the «Контратака» bonus, it reads it (counter shove).
        var disarm = new DisarmAttackEvent(GetNetEntity(target), GetNetCoordinates(coordinates));
        _melee.PerformCombatSwing(user, weaponUid, weapon, disarm);
    }

    private bool CanShoveWindupTarget(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, EntityUid target)
    {
        if (TerminatingOrDeleted(target) || target == user || target == weaponUid)
            return false;

        return _melee.InRange(user, target, weapon.Range, null) && _blocker.CanAttack(user, target, (weaponUid, weapon), true);
    }

    private bool ResolveHeavyWindup(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, EntityCoordinates coordinates)
    {
        if (!TryComp(user, out TransformComponent? userXform))
            return false;

        var targetMap = _transform.ToMapCoordinates(coordinates);
        if (targetMap.MapId != userXform.MapID)
            return false;

        var userPos = _transform.GetWorldPosition(userXform);
        var direction = targetMap.Position - userPos;
        var distance = MathF.Min(weapon.Range, direction.Length());

        // Whatever is in the arc now, not when the swing started.
        var entities = _melee.ArcRayCast(userPos, direction.ToWorldAngle(), weapon.Angle, distance, userXform.MapID, user)
            .Take(SharedMeleeWeaponSystem.MaxTargets)
            .ToList();

        var heavy = new HeavyAttackEvent(GetNetEntity(weaponUid), GetNetEntityList(entities), GetNetCoordinates(coordinates));
        return CombatSwing(user, weaponUid, weapon, heavy);
    }

    /// <summary>Performs a resolved swing, carrying (and using up) the «Контратака».</summary>
    private bool CombatSwing(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, AttackEvent attack)
    {
        BeginCounterSwing(user);
        try
        {
            return _melee.PerformCombatSwing(user, weaponUid, weapon, attack);
        }
        finally
        {
            EndCounterSwing();
        }
    }

    private bool CanHitWindupTarget(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, EntityUid target)
    {
        // Never the attacker itself (self-hits are handled before this, only on a direct click).
        if (TerminatingOrDeleted(target) || target == user || target == weaponUid)
            return false;

        var rangeEv = new GetLightAttackRangeEvent(target, user, weapon.Range);
        RaiseLocalEvent(weaponUid, ref rangeEv);
        var range = rangeEv.Cancel ? weapon.Range : rangeEv.Range;

        return _melee.InRange(user, target, range, null) && _blocker.CanAttack(user, target, (weaponUid, weapon));
    }

    /// <summary>
    /// The one mob a kick or a shove lands on when nothing (reachable) is under the cursor: the nearest valid one in a narrow cone
    /// towards the aim, within the weapon's reach and in line of sight (the same range / line-of-sight check a single-target
    /// click uses, <see cref="CanHitWindupTarget"/>). Never more than one mob, never through walls.
    /// </summary>
    private EntityUid? FindNarrowTarget(EntityUid user, EntityUid weaponUid, MeleeWeaponComponent weapon, EntityCoordinates aim, float coneDegrees, bool shove)
    {
        if (coneDegrees <= 0f || !TryComp(user, out TransformComponent? userXform))
            return null;

        var aimMap = _transform.ToMapCoordinates(aim);
        if (aimMap.MapId != userXform.MapID)
            return null;

        var userPos = _transform.GetWorldPosition(userXform);
        var direction = aimMap.Position - userPos;
        if (direction.LengthSquared() < 0.0001f)
            return null;

        EntityUid? best = null;
        var bestDistance = float.MaxValue;
        foreach (var candidate in _melee.ArcRayCast(userPos, direction.ToWorldAngle(), Angle.FromDegrees(coneDegrees), weapon.Range, userXform.MapID, user))
        {
            if (!HasComp<MobStateComponent>(candidate) || !HasComp<DamageableComponent>(candidate))
                continue;

            if (shove ? !CanShoveWindupTarget(user, weaponUid, weapon, candidate) : !CanHitWindupTarget(user, weaponUid, weapon, candidate))
                continue;

            var distance = (_transform.GetWorldPosition(candidate) - userPos).LengthSquared();
            if (distance >= bestDistance)
                continue;

            best = candidate;
            bestDistance = distance;
        }

        return best;
    }

    #endregion

    public bool IsUnarmedAttack(EntityUid user, EntityUid weapon)
    {
        if (weapon == user)
            return true;

        return _inventory.TryGetSlotEntity(user, "gloves", out var gloves) && gloves == weapon;
    }

    public void CombatKnockdown(EntityUid target, TimeSpan time, bool drop = false)
    {
        if (_net.IsServer)
            _stun.TryKnockdown(target, time, refresh: true, autoStand: true, drop: drop);
    }

    private void CombatStun(EntityUid target, TimeSpan time)
    {
        if (_net.IsServer)
            _stun.TryUpdateStunDuration(target, time);
    }

    /// <summary>
    /// A stun that does not throw the held items out (<see cref="SharedStunSystem.TryUpdateStunDuration"/> drops them):
    /// the same stun status effect, still refused by the stun immunities.
    /// </summary>
    public void CombatStunKeepHands(EntityUid target, TimeSpan time)
    {
        if (!_net.IsServer)
            return;

        var before = new Content.Goobstation.Common.Stunnable.BeforeStunEvent();
        RaiseLocalEvent(target, ref before);
        if (before.Cancelled)
            return;

        if (!_statusEffects.TryUpdateStatusEffectDuration(target, SharedStunSystem.StunId, time))
            return;

        var stunned = new StunnedEvent();
        RaiseLocalEvent(target, ref stunned);
    }
}

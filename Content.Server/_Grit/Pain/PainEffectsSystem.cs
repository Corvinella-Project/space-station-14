// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Chat.Managers;
using Content.Server.Chat.Systems;
using Content.Shared._Grit.Pain;
using Content.Shared._Grit.SoftCrit;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Systems;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Actions;
using Content.Shared.Bed.Sleep;
using Content.Shared.Chat;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Inventory.VirtualItem;
using Content.Shared.Jittering;
using Content.Shared.Medical;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared._Shitmed.Weapons.Ranged.Events;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._Grit.Pain;

/// <summary>
/// Corvinella - server side effects of limb pain thresholds and of general pain reflexes.
/// </summary>
public sealed class PainEffectsSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly IChatManager _chatManager = default!;
    [Dependency] private readonly ChatSystem _chat = default!;
    [Dependency] private readonly BodyPainSystem _pain = default!;
    [Dependency] private readonly PainSystem _shitmedPain = default!;
    [Dependency] private readonly ConsciousnessSystem _consciousness = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly SharedWieldableSystem _wieldable = default!;
    [Dependency] private readonly SharedStunSystem _stun = default!;
    [Dependency] private readonly SharedJitteringSystem _jitter = default!;
    [Dependency] private readonly StandingStateSystem _standing = default!;
    [Dependency] private readonly VomitSystem _vomit = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly ThrowingSystem _throwing = default!;
    [Dependency] private readonly SharedTransformSystem _transform = default!;
    [Dependency] private readonly StatusEffectsSystem _statusEffects = default!;
    [Dependency] private readonly SharedActionsSystem _actions = default!;
    [Dependency] private readonly SoftCritSystem _softCrit = default!;

    // Arms
    public const float MeleeDropChance = 0.5f;
    public const float GunDropChance = 0.15f;
    // Hands
    public static readonly TimeSpan HandDropInterval = TimeSpan.FromMinutes(2);
    public const float HandDropChance = 0.25f;
    // Chest
    public static readonly TimeSpan ApneaInterval = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan ApneaDuration = TimeSpan.FromSeconds(10);
    public const int Coughs = 3;
    // Groin
    public static readonly TimeSpan VomitInterval = TimeSpan.FromMinutes(5);
    public const float VomitChance = 0.25f;
    // Head
    public const float HeadVomitChance = 0.5f;
    // Legs
    public const float LegSlow = 0.75f;
    public static readonly TimeSpan LegSlowTime = TimeSpan.FromSeconds(3);
    public const float LegFallChance = 0.2f;
    public const float LegFallChanceStrong = 0.3f;
    public static readonly TimeSpan LegFallInterval = TimeSpan.FromMinutes(1);
    public const float StandFailChance = 0.4f;
    public static readonly TimeSpan FallTime = TimeSpan.FromSeconds(2);
    // Feet
    public const float FootSlow = 0.8f;
    public static readonly TimeSpan FootSlowTime = TimeSpan.FromSeconds(2);
    public const float FootSlowChance = 0.2f;
    public const float FootSlowChanceMedium = 0.3f;
    // Messages / fresh pain
    /// <summary>
    /// The same threshold message of the same limb is never repeated more often than this.
    /// </summary>
    public static readonly TimeSpan LevelMessageCooldown = TimeSpan.FromSeconds(60);
    /// <summary>
    /// Pain growth of a limb that counts as a new hit ("fresh pain"); slow creeping growth does not.
    /// </summary>
    public static readonly FixedPoint2 FreshPainMin = 1;

    /// <summary>
    /// A body whose general pain reaches the cap falls into a coma (forced sleep) for this long.
    /// </summary>
    public static readonly TimeSpan ComaTime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The blackout roll of a big pain increase waits this long for the reflex roll of the same increase.
    /// </summary>
    public static readonly TimeSpan SpikeRollDelay = TimeSpan.FromSeconds(0.5);

    /// <summary>
    /// Forces every blackout roll: below the chance blacks out, otherwise not (tests). Null - real random.
    /// </summary>
    public float? ForcedRoll;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainComponent, LimbPainChangedEvent>(OnLimbPainChanged);
        SubscribeLocalEvent<PainComponent, PainMessageEvent>(OnPainMessage);
        SubscribeLocalEvent<PainComponent, PainThresholdEffected>(OnReflex);
        SubscribeLocalEvent<PainComponent, MeleeAttackEvent>(OnMeleeAttack);
        SubscribeLocalEvent<PainComponent, GunShotBodyEvent>(OnGunShot);
        SubscribeLocalEvent<PainComponent, StoodEvent>(OnStood);
    }

    /// <summary>
    /// Bodies whose leg gave way while standing up. The knockdown is applied on the next tick:
    /// knocking down from inside StoodEvent re-adds KnockedDown while it is still shutting down
    /// and trips an engine assert.
    /// </summary>
    private readonly HashSet<EntityUid> _pendingStandFail = new();

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_pendingStandFail.Count > 0)
        {
            // Copied: the knockdown raises events that may queue another stand failure.
            var pending = _pendingStandFail.ToArray();
            _pendingStandFail.Clear();
            foreach (var uid in pending)
            {
                if (TerminatingOrDeleted(uid) || _standing.IsDown(uid))
                    continue;

                // The leg gives way right after standing up.
                if (_stun.TryKnockdown(uid, FallTime, refresh: true, autoStand: true, drop: false))
                    _pain.SendMessage(uid, Loc.GetString("pain-legs-give-way"));
            }
        }

        var now = _timing.CurTime;

        var apnea = EntityQueryEnumerator<PainApneaComponent>();
        while (apnea.MoveNext(out var uid, out var comp))
        {
            if (now >= comp.EndTime)
                RemCompDeferred<PainApneaComponent>(uid);
        }

        var concussion = EntityQueryEnumerator<PainConcussionComponent>();
        while (concussion.MoveNext(out var uid, out var comp))
        {
            if (now >= comp.EndTime)
                RemCompDeferred<PainConcussionComponent>(uid);
        }

        var query = EntityQueryEnumerator<PainComponent>();
        while (query.MoveNext(out var uid, out var pain))
        {
            if (pain.SpikeBonus > 0f && now >= pain.SpikeDue)
                RollSpikeBlackout((uid, pain));

            if (pain.PendingCoughs > 0 && now >= pain.NextCough)
            {
                pain.PendingCoughs--;
                pain.NextCough = now + TimeSpan.FromSeconds(1.2);
                // Unconscious and dead bodies do not cough.
                if (_mobState.IsIncapacitated(uid))
                    pain.PendingCoughs = 0;
                else
                    _chat.TryEmoteWithChat(uid, "Cough", ignoreActionBlocker: true);
            }

            if (pain.Ignored || pain.NextPeriodic.Count == 0)
                continue;

            foreach (var limb in LimbPainThresholds.Limbs)
            {
                if (!pain.NextPeriodic.TryGetValue(limb, out var next) || now < next)
                    continue;

                if (pain.Levels.GetValueOrDefault(limb) < 3 || _mobState.IsDead(uid))
                {
                    pain.NextPeriodic.Remove(limb);
                    continue;
                }

                pain.NextPeriodic[limb] = now + PeriodicInterval(limb);
                PeriodicEffect((uid, pain), limb);
            }
        }
    }

    private static TimeSpan PeriodicInterval(TargetBodyPart limb)
    {
        return limb switch
        {
            TargetBodyPart.LeftHand or TargetBodyPart.RightHand => HandDropInterval,
            TargetBodyPart.Chest => ApneaInterval,
            TargetBodyPart.Groin => VomitInterval,
            TargetBodyPart.LeftLeg or TargetBodyPart.RightLeg => LegFallInterval,
            _ => TimeSpan.Zero,
        };
    }

    #region Limb thresholds

    private void OnLimbPainChanged(Entity<PainComponent> ent, ref LimbPainChangedEvent args)
    {
        if (ent.Comp.Ignored || _mobState.IsDead(ent))
            return;

        var limb = args.Limb;

        if (args.NewLevel > args.OldLevel)
        {
            SendLevelMessage(ent, limb, args.NewLevel);
            for (var level = (byte) (args.OldLevel + 1); level <= args.NewLevel; level++)
                OnLevelReached(ent, limb, level, args.NewLevel);

            if (args.NewLevel >= 3 && PeriodicInterval(limb) > TimeSpan.Zero)
                ent.Comp.NextPeriodic[limb] = _timing.CurTime + PeriodicInterval(limb);
        }
        else if (args.NewLevel < 3)
        {
            ent.Comp.NextPeriodic.Remove(limb);
        }

        // Fresh pain (a new hit) in an already hurting leg or foot.
        if (args.NewPain - args.OldPain >= FreshPainMin && args.NewLevel > 0 && args.NewLevel == args.OldLevel)
            OnFreshPain(ent, limb, args.NewLevel);
    }

    private void SendLevelMessage(Entity<PainComponent> ent, TargetBodyPart limb, byte level)
    {
        string message;
        if (limb == TargetBodyPart.Groin && level >= 3)
            message = Loc.GetString("pain-groin-strong");
        else
        {
            var part = Loc.GetString($"pain-part-{LimbPainThresholds.LocName(limb)}");
            message = Loc.GetString($"pain-level-{level}", ("part", part));
        }

        // Safety net: the same message of the same limb at most once per cooldown, whatever makes the level flap.
        var now = _timing.CurTime;
        if (ent.Comp.LevelMessageTimes.TryGetValue((limb, level), out var last) && now < last + LevelMessageCooldown)
            return;

        ent.Comp.LevelMessageTimes[(limb, level)] = now;
        _pain.SendMessage(ent, message);
    }

    private void OnLevelReached(Entity<PainComponent> ent, TargetBodyPart limb, byte level, byte finalLevel)
    {
        switch (limb)
        {
            case TargetBodyPart.LeftArm:
            case TargetBodyPart.RightArm:
                if (level == 2)
                    DropFromArm(ent, limb == TargetBodyPart.LeftArm ? HandLocation.Left : HandLocation.Right);
                break;

            case TargetBodyPart.LeftHand:
            case TargetBodyPart.RightHand:
                if (level == 3)
                    DropFromHand(ent, limb == TargetBodyPart.LeftHand ? HandLocation.Left : HandLocation.Right);
                break;

            case TargetBodyPart.Chest:
                if (level == 2)
                {
                    ent.Comp.PendingCoughs = Coughs;
                    ent.Comp.NextCough = _timing.CurTime;
                }
                else if (level == 3)
                    StartApnea(ent);
                break;

            case TargetBodyPart.Groin:
                if (level == 2 || level == 3)
                    _vomit.Vomit(ent);
                break;

            case TargetBodyPart.Head:
                // Only the strongest reached concussion is shown.
                if (level != finalLevel)
                    break;

                switch (level)
                {
                    case 1:
                        Concuss(ent, 0.25f, TimeSpan.FromSeconds(2));
                        break;
                    case 2:
                        Concuss(ent, 0.55f, TimeSpan.FromSeconds(5));
                        if (_random.Prob(HeadVomitChance))
                            _vomit.Vomit(ent);
                        break;
                    case 3:
                        Concuss(ent, 0.9f, TimeSpan.FromSeconds(3));
                        _vomit.Vomit(ent);
                        break;
                }
                break;

            case TargetBodyPart.LeftLeg:
            case TargetBodyPart.RightLeg:
                if (level == 1)
                    _pain.ApplySlowdown(ent, LegSlow, LegSlowTime);
                else if (level == finalLevel)
                    TryFall(ent, level >= 3 ? LegFallChanceStrong : LegFallChance);
                break;

            case TargetBodyPart.LeftFoot:
            case TargetBodyPart.RightFoot:
                if (level == finalLevel && level < 3)
                    TryFootSlow(ent, level);
                break;
        }
    }

    private void OnFreshPain(Entity<PainComponent> ent, TargetBodyPart limb, byte level)
    {
        switch (limb)
        {
            case TargetBodyPart.LeftLeg:
            case TargetBodyPart.RightLeg:
                _pain.ApplySlowdown(ent, LegSlow, LegSlowTime);
                if (level >= 2)
                    TryFall(ent, level >= 3 ? LegFallChanceStrong : LegFallChance);
                break;
            case TargetBodyPart.LeftFoot:
            case TargetBodyPart.RightFoot:
                if (level < 3)
                    TryFootSlow(ent, level);
                break;
        }
    }

    private void PeriodicEffect(Entity<PainComponent> ent, TargetBodyPart limb)
    {
        switch (limb)
        {
            case TargetBodyPart.LeftHand:
            case TargetBodyPart.RightHand:
                if (_random.Prob(HandDropChance) &&
                    DropFromHand(ent, limb == TargetBodyPart.LeftHand ? HandLocation.Left : HandLocation.Right))
                    _pain.SendMessage(ent, Loc.GetString("pain-cant-hold"));
                break;
            case TargetBodyPart.Chest:
                StartApnea(ent);
                break;
            case TargetBodyPart.Groin:
                if (_random.Prob(VomitChance))
                    _vomit.Vomit(ent);
                break;
            case TargetBodyPart.LeftLeg:
            case TargetBodyPart.RightLeg:
                // Both legs share one roll per minute.
                if (limb == TargetBodyPart.RightLeg && ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.LeftLeg) >= 3)
                    break;
                TryFall(ent, LegFallChanceStrong);
                break;
        }
    }

    #endregion

    #region Effects

    private bool TryGetHand(EntityUid uid, HandLocation location, out string handId)
    {
        handId = string.Empty;
        foreach (var hand in _hands.EnumerateHands(uid))
        {
            if (!_hands.TryGetHand(uid, hand, out var data) || data.Value.Location != location)
                continue;

            handId = hand;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Arm at 50: drops what the hand holds; a wielded item is taken by the other (healthy) hand.
    /// </summary>
    public bool DropFromArm(EntityUid uid, HandLocation location)
    {
        if (!TryGetHand(uid, location, out var handId) || _hands.GetHeldItem(uid, handId) is not { } held)
            return false;

        if (TryComp<VirtualItemComponent>(held, out var virtualItem))
        {
            // The hurt hand only supported a wielded item: let go, the healthy hand keeps it.
            if (TryComp<WieldableComponent>(virtualItem.BlockingEntity, out var blockingWield) && blockingWield.Wielded)
                _wieldable.TryUnwield(virtualItem.BlockingEntity, blockingWield, uid, force: true);
            return true;
        }

        var wielded = TryComp<WieldableComponent>(held, out var wield) && wield.Wielded;
        if (wielded)
            _wieldable.TryUnwield(held, wield!, uid, force: true);

        if (!_hands.TryDrop(uid, handId, checkActionBlocker: false))
            return false;

        // A two-handed item is taken over by the other hand.
        if (wielded &&
            TryGetHand(uid, location == HandLocation.Left ? HandLocation.Right : HandLocation.Left, out var other) &&
            _hands.GetHeldItem(uid, other) == null)
        {
            _hands.TryPickup(uid, held, other, checkActionBlocker: false, animate: false);
        }

        return true;
    }

    /// <summary>
    /// Hand (kist') at 55: drops what it holds.
    /// </summary>
    public bool DropFromHand(EntityUid uid, HandLocation location)
    {
        if (!TryGetHand(uid, location, out var handId) || _hands.GetHeldItem(uid, handId) is not { } held)
            return false;

        if (HasComp<VirtualItemComponent>(held))
            return DropFromArm(uid, location);

        if (TryComp<WieldableComponent>(held, out var wield) && wield.Wielded)
            _wieldable.TryUnwield(held, wield, uid, force: true);

        return _hands.TryDrop(uid, handId, checkActionBlocker: false);
    }

    private void StartApnea(EntityUid uid)
    {
        var apnea = EnsureComp<PainApneaComponent>(uid);
        apnea.EndTime = _timing.CurTime + ApneaDuration;
        Dirty(uid, apnea);
        _pain.SendMessage(uid, Loc.GetString("pain-cant-breathe"));
    }

    private void Concuss(EntityUid uid, float strength, TimeSpan duration)
    {
        var comp = EnsureComp<PainConcussionComponent>(uid);
        var now = _timing.CurTime;
        if (comp.EndTime > now && comp.Strength > strength)
            strength = comp.Strength;
        // Corvinella pain states - darkening belongs only to a running pain episode.
        if (comp.EndTime <= now)
            comp.Darkness = 0;

        comp.StartTime = now;
        comp.Strength = strength;
        if (now + duration > comp.EndTime)
            comp.EndTime = now + duration;
        Dirty(uid, comp);
    }

    private void TryFall(EntityUid uid, float chance)
    {
        if (_standing.IsDown(uid) || !_random.Prob(chance))
            return;

        if (_stun.TryKnockdown(uid, FallTime, refresh: true, autoStand: true, drop: false))
            _pain.SendMessage(uid, Loc.GetString("pain-legs-give-way"));
    }

    private void TryFootSlow(Entity<PainComponent> ent, byte level)
    {
        if (_random.Prob(level >= 2 ? FootSlowChanceMedium : FootSlowChance))
            _pain.ApplySlowdown(ent, FootSlow, FootSlowTime);
    }

    private void OnStood(Entity<PainComponent> ent, ref StoodEvent args)
    {
        if (ent.Comp.Ignored ||
            ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.LeftLeg) < 3 &&
            ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.RightLeg) < 3)
            return;

        if (!_random.Prob(StandFailChance))
            return;

        // Deferred to the next tick, see _pendingStandFail.
        _pendingStandFail.Add(ent.Owner);
    }

    private void OnMeleeAttack(Entity<PainComponent> ent, ref MeleeAttackEvent args)
    {
        if (ent.Comp.Ignored || args.Weapon == ent.Owner)
            return;

        if (!_pain.TryGetHoldingHand(ent, args.Weapon, out var handId, out var location) ||
            ent.Comp.Levels.GetValueOrDefault(BodyPainSystem.ArmLimb(location)) < 3 ||
            !_random.Prob(MeleeDropChance))
            return;

        if (TryComp<WieldableComponent>(args.Weapon, out var wield) && wield.Wielded)
            _wieldable.TryUnwield(args.Weapon, wield, ent, force: true);

        if (_hands.TryDrop(ent.Owner, handId, checkActionBlocker: false))
            _pain.SendMessage(ent, Loc.GetString("pain-weapon-slips"));
    }

    private void OnGunShot(Entity<PainComponent> ent, ref GunShotBodyEvent args)
    {
        var gun = args.GunUid;
        if (ent.Comp.Ignored || gun == ent.Owner)
            return;

        if (!_pain.TryGetHoldingHand(ent, gun, out var handId, out var location) ||
            ent.Comp.Levels.GetValueOrDefault(BodyPainSystem.ArmLimb(location)) < 3 ||
            !_random.Prob(GunDropChance))
            return;

        if (TryComp<WieldableComponent>(gun, out var wield) && wield.Wielded)
            _wieldable.TryUnwield(gun, wield, ent, force: true);

        if (!_hands.TryDrop(ent.Owner, handId, checkActionBlocker: false))
            return;

        // The recoil throws it out of the hand.
        var direction = _random.NextAngle().ToVec() * 1.5f;
        _throwing.TryThrow(gun, direction, 4f, ent, doSpin: true);
        _pain.SendMessage(ent, Loc.GetString("pain-gun-flies"));
    }

    #endregion

    #region Reflexes (general pain)

    private void OnReflex(Entity<PainComponent> ent, ref PainThresholdEffected args)
    {
        var body = ent.Owner;
        if (ent.Comp.Ignored || _mobState.IsDead(body))
            return;

        var nerveSys = args.NerveSystem;
        var sex = CompOrNull<HumanoidAppearanceComponent>(body)?.Sex ?? Sex.Unsexed;
        var stun = nerveSys.Comp.PainShockStunTime;

        switch (args.ThresholdType)
        {
            case PainThresholdTypes.PainFlinch:
                Emote(body, nerveSys, Loc.GetString("screams-and-flinches-pain", ("entity", body)), nerveSys.Comp.PainScreams.GetValueOrDefault(sex));
                _jitter.DoJitter(body, TimeSpan.FromSeconds(0.9f), true, 24f, 1f);
                break;

            case PainThresholdTypes.Agony:
                Emote(body, nerveSys, Loc.GetString("screams-in-agony", ("entity", body)), nerveSys.Comp.AgonyScreams.GetValueOrDefault(sex), 12f);
                _jitter.DoJitter(body, stun / 1.4, true, 30f, 12f);
                _audio.PlayPvs(nerveSys.Comp.PainRattles, body, AudioParams.Default.WithVolume(-12f));
                break;

            case PainThresholdTypes.PainShock:
                Emote(body, nerveSys, ShockString(body), nerveSys.Comp.PainShockScreams.GetValueOrDefault(sex), 12f);
                // Corvinella - no Shitmed "adrenaline" here (it cut the wound pain by 30% for 30 s after a pain shock): pain persists while its source exists.
                _stun.TryUpdateParalyzeDuration(body, stun);
                _jitter.DoJitter(body, stun, true, 20f, 7f);
                break;

            case PainThresholdTypes.PainShockAndAgony:
                Emote(body, nerveSys, ShockString(body), nerveSys.Comp.AgonyScreams.GetValueOrDefault(sex), 12f);
                _stun.TryUpdateParalyzeDuration(body, stun * 1.4);
                _jitter.DoJitter(body, stun * 1.4, true, 20f, 7f);
                break;
        }

        // The crossing roll takes the bonus of the pain increase that caused it: one roll, not two.
        // (A flinch has no blackout: it leaves the bonus to the roll of its own.)
        var bonus = ent.Comp.Blackouts.ContainsKey(args.ThresholdType) ? TakeSpikeBonus(ent) : 0f;
        TryBlackout(ent, args.ThresholdType, bonus: bonus);
    }

    /// <summary>
    /// A big single increase of the general pain, with the general pain at 80 or more: the blackout of the current
    /// level gets a chance bonus. Remembered here and rolled a moment later, unless the reflex roll of the same increase
    /// takes the bonus first (see <see cref="OnReflex"/>). Called by the one <see cref="PainSpikeEvent"/> handler
    /// (a directed event may have only one subscriber per component).
    /// </summary>
    public void OnPainSpike(Entity<PainComponent> ent, FixedPoint2 amount)
    {
        var bonus = PainStateSystem.BlackoutBonus(amount);
        var level = BlackoutLevelOf(ent.Comp.GeneralPain);
        if (bonus <= 0f || level == PainThresholdTypes.None)
            return;

        ent.Comp.SpikeBonus = bonus;
        ent.Comp.SpikeLevel = level;
        ent.Comp.SpikeDue = _timing.CurTime + SpikeRollDelay;
    }

    /// <summary>
    /// The blackout level (the reflex type with a blackout) of the general pain, None below 80.
    /// </summary>
    public static PainThresholdTypes BlackoutLevelOf(FixedPoint2 pain)
    {
        foreach (var (type, threshold) in BodyPainSystem.ReflexThresholds)
        {
            if (type != PainThresholdTypes.PainFlinch && pain >= threshold)
                return type;
        }

        return PainThresholdTypes.None;
    }

    /// <summary>
    /// Takes (and clears) the pending bonus of a big pain increase.
    /// </summary>
    public float TakeSpikeBonus(Entity<PainComponent> ent)
    {
        var bonus = ent.Comp.SpikeBonus;
        ent.Comp.SpikeBonus = 0f;
        return bonus;
    }

    private void RollSpikeBlackout(Entity<PainComponent> ent)
    {
        var bonus = TakeSpikeBonus(ent);
        if (ent.Comp.Ignored
            || _pain.IsPainIgnored(ent)
            || !_mobState.IsAlive(ent)
            || _softCrit.IsSoftCrit(ent))
            return;

        TryBlackout(ent, ent.Comp.SpikeLevel, bonus: bonus);
    }

    /// <summary>
    /// Corvinella pain blackouts - a strong reflex may knock the body out: forced sleep for the blackout time, and the
    /// «Проснуться» action stays on cooldown until it ends; after that the body wakes up by pressing it.
    /// </summary>
    /// <param name="bonus">Added to the chance of the level (a big single pain increase), the total is capped at 100%.</param>
    public bool TryBlackout(Entity<PainComponent> ent, PainThresholdTypes threshold, bool force = false, float bonus = 0f)
    {
        var body = ent.Owner;
        if (!ent.Comp.Blackouts.TryGetValue(threshold, out var blackout) || blackout.Duration <= TimeSpan.Zero)
            return false;

        // In crit or dead nobody sleeps; an already forced sleep is not rolled again.
        if (!_mobState.IsAlive(body) || _statusEffects.HasEffectComp<ForcedSleepingStatusEffectComponent>(body))
            return false;

        if (!force)
        {
            ent.Comp.BlackoutRolls++;
            var chance = Math.Clamp(blackout.Chance + bonus, 0f, 1f);
            if (!(ForcedRoll is { } forced ? forced < chance : _random.Prob(chance)))
                return false;
        }

        if (!ForceSleep(body, blackout.Duration))
            return false;

        ent.Comp.BlackoutCount++;
        _popup.PopupEntity(Loc.GetString("pain-blackout-self"), body, body, PopupType.LargeCaution);
        _popup.PopupEntity(Loc.GetString("pain-blackout-others", ("entity", body)), body, Filter.PvsExcept(body), true, PopupType.MediumCaution);
        return true;
    }

    /// <summary>
    /// Forced sleep for <paramref name="duration"/> (it can't be ended early: waking is refused while the forced part
    /// lasts), the «Проснуться» action on cooldown until it ends. A longer forced sleep already there is kept.
    /// </summary>
    private bool ForceSleep(EntityUid body, TimeSpan duration)
    {
        var now = _timing.CurTime;
        if (_statusEffects.HasEffectComp<ForcedSleepingStatusEffectComponent>(body)
            && _statusEffects.TryGetTime(body, SleepingSystem.StatusEffectForcedSleeping, out var existing)
            && existing.EndEffectTime is { } existingEnd && existingEnd - now > duration)
            duration = existingEnd - now;

        if (!_statusEffects.TryUpdateStatusEffectDuration(body, SleepingSystem.StatusEffectForcedSleeping, duration)
            || !TryComp<SleepingComponent>(body, out var sleeping))
            return false;

        var end = now + duration;
        if (_statusEffects.TryGetTime(body, SleepingSystem.StatusEffectForcedSleeping, out var time) && time.EndEffectTime is { } effectEnd)
            end = effectEnd;

        if (sleeping.WakeAction is { } wake)
            _actions.SetCooldown(wake, now, end);

        return true;
    }

    /// <summary>
    /// The general pain reached the cap: a coma for <see cref="ComaTime"/>, replacing a shorter blackout. Not for the
    /// dead, the pain-ignoring and those in crit (nobody sleeps there). Returns false if nothing was started.
    /// </summary>
    public bool TryComa(Entity<PainComponent> ent)
    {
        var body = ent.Owner;
        if (ent.Comp.Ignored || _pain.IsPainIgnored(body) || !_mobState.IsAlive(body) || !ForceSleep(body, ComaTime))
            return false;

        ent.Comp.ComaCount++;
        ent.Comp.ComaEnd = _timing.CurTime + ComaTime;
        _popup.PopupEntity(Loc.GetString("pain-coma-self"), body, body, PopupType.LargeCaution);
        _popup.PopupEntity(Loc.GetString("pain-coma-others", ("entity", body)), body, Filter.PvsExcept(body), true, PopupType.MediumCaution);
        return true;
    }

    private string ShockString(EntityUid body)
    {
        return _standing.IsDown(body)
            ? Loc.GetString("screams-in-pain", ("entity", body))
            : Loc.GetString("screams-and-falls-pain", ("entity", body));
    }

    private void Emote(EntityUid body, Entity<Content.Shared._Shitmed.Medical.Surgery.Pain.Components.NerveSystemComponent> nerveSys, string text, SoundSpecifier? sound, float volume = 0f)
    {
        _popup.PopupEntity(text, body, PopupType.MediumCaution);
        if (sound != null)
            _shitmedPain.PlayPainSound(body, nerveSys.Comp, sound, AudioParams.Default.WithVolume(volume));
    }

    #endregion

    private void OnPainMessage(Entity<PainComponent> ent, ref PainMessageEvent args)
    {
        if (!TryComp<ActorComponent>(ent, out var actor))
            return;

        var wrapped = $"[color=red]{FormattedMessage.EscapeText(args.Message)}[/color]";
        _chatManager.ChatMessageToOne(ChatChannel.Local, args.Message, wrapped, EntityUid.Invalid, false,
            actor.PlayerSession.Channel, Color.Red);
    }
}

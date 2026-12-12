// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Shitmed.Medical.Surgery.Consciousness.Systems;
using Content.Shared._Shitmed.Medical.Surgery.Pain;
using Content.Shared._Shitmed.Medical.Surgery.Pain.Components;
using Content.Shared._Shitmed.Medical.Surgery.Wounds.Components;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Random.Helpers;
using Content.Shared.StatusEffectNew;
using Content.Shared.Traits.Assorted;
using Content.Shared.Wieldable;
using Robust.Shared.Random;
using Robust.Shared.Network;
using Robust.Shared.Timing;

using Content.Shared.Rejuvenate;

namespace Content.Shared._Grit.Pain;

/// <summary>
/// Corvinella - splits the Shitmed pain into per-limb pain and general pain.
/// The Shitmed <c>PainSystem</c> hands its pain modifiers over to <see cref="CalculateNerveSystemPain"/>; every
/// limb gets its own pain (capped by its integrity cap), painkillers lower every limb, and the general pain is half
/// of the limbs' sum (capped at 300). Limb thresholds drive the effects (server), the general pain drives reflexes.
/// </summary>
public sealed partial class BodyPainSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly SharedBodySystem _body = default!;
    [Dependency] private readonly ConsciousnessSystem _consciousness = default!;
    [Dependency] private readonly StatusEffectsSystem _status = default!;
    [Dependency] private readonly SharedHandsSystem _hands = default!;
    [Dependency] private readonly MovementSpeedModifierSystem _movement = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Reflex thresholds of the general pain spike, highest first.
    /// </summary>
    public static readonly KeyValuePair<PainThresholdTypes, FixedPoint2>[] ReflexThresholds =
    {
        new(PainThresholdTypes.PainShockAndAgony, 220),
        new(PainThresholdTypes.PainShock, 160),
        new(PainThresholdTypes.Agony, 80),
        new(PainThresholdTypes.PainFlinch, 40),
    };

    public const float FootSlowPerFoot = 0.1f;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PainComponent, RefreshMovementSpeedModifiersEvent>(OnRefreshSpeed);
        SubscribeLocalEvent<PainComponent, WieldAttemptEvent>(OnWieldAttempt);
        SubscribeLocalEvent<PainComponent, AfterAutoHandleStateEvent>(OnAfterState);
        SubscribeLocalEvent<PainComponent, RejuvenateEvent>(OnRejuvenate);
    }

    private void OnRejuvenate(Entity<PainComponent> ent, ref RejuvenateEvent args)
    {
        // Corvinella - a full heal also takes away the fading pain bumps (traumas, bites) and the pain slowdown.
        ent.Comp.TimedPain.Clear();
        if (ent.Comp.SlowUntil != TimeSpan.Zero)
        {
            ent.Comp.SlowUntil = TimeSpan.Zero;
            ent.Comp.SlowModifier = 1f;
            if (_net.IsServer)
                Dirty(ent);
            _movement.RefreshMovementSpeedModifiers(ent);
        }

        if (_net.IsServer)
            Recalculate(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<PainComponent>();
        while (query.MoveNext(out var uid, out var pain))
        {
            if (pain.SlowUntil != TimeSpan.Zero && now >= pain.SlowUntil)
            {
                pain.SlowUntil = TimeSpan.Zero;
                pain.SlowModifier = 1f;
                if (_net.IsServer)
                    Dirty(uid, pain);
                _movement.RefreshMovementSpeedModifiers(uid);
            }

            if (_net.IsClient || now < pain.NextRefresh)
                continue;

            pain.NextRefresh = now + RefreshInterval;
            Recalculate((uid, pain));
        }
    }

    #region Calculation

    /// <summary>
    /// Called by the Shitmed pain system instead of its own sum. Returns the general pain.
    /// </summary>
    /// <param name="parts">Pain of every nerve entity (body part), only positive modifiers.</param>
    /// <param name="suppression">Sum of the negative modifiers (painkillers), applied to every limb.</param>
    /// <param name="other">Positive pain not tied to a body part of this body.</param>
    public FixedPoint2 CalculateNerveSystemPain(EntityUid body,
        NerveSystemComponent nerveSys,
        Dictionary<EntityUid, FixedPoint2> parts,
        FixedPoint2 suppression,
        FixedPoint2 other)
    {
        // The client does not know the modifiers; the server state is authoritative.
        if (_net.IsClient)
            return nerveSys.Pain;

        // A body being deleted (gibbed) loses its parts one by one: nothing to feel anymore.
        if (TerminatingOrDeleted(body))
            return nerveSys.Pain;

        var comp = EnsureComp<PainComponent>(body);
        comp.RawPain.Clear();
        foreach (var (part, value) in parts)
            comp.RawPain[part] = value;

        comp.Suppression = suppression;
        comp.OtherPain = other;
        return Recalculate((body, comp), false);
    }

    /// <summary>
    /// Called by the Shitmed pain decay (started by a full heal). The decay progress grows the relief of every limb
    /// (see <see cref="PainComponent.Relief"/>) and our general pain stays the authoritative one: the
    /// Shitmed curve must not fight with the limb pain, or every pain modifier update would bring the whole decayed
    /// pain back for a tick and re-send every threshold message.
    /// </summary>
    public void OnPainDecayed(EntityUid body, NerveSystemComponent nerveSys, FixedPoint2 initialPain)
    {
        if (_net.IsClient || !TryComp<PainComponent>(body, out var comp))
            return;

        nerveSys.Pain = Recalculate((body, comp), false);
    }

    /// <summary>
    /// Corvinella organs - sets the general pain coming straight from damaged organs (not halved, does not decay).
    /// </summary>
    public void SetOrganPain(EntityUid body, FixedPoint2 pain)
    {
        if (_net.IsClient || !UsesLimbPain(body))
            return;

        if (!TryComp<PainComponent>(body, out var comp))
        {
            if (pain <= 0 || !_consciousness.TryGetNerveSystem(body, out _))
                return;

            comp = EnsureComp<PainComponent>(body);
        }

        if (comp.OrganPain == pain)
            return;

        comp.OrganPain = pain;
        Recalculate((body, comp), allowSpike: false);
    }

    /// <summary>
    /// Corvinella bone traumas - sets the constant general pain of the special traumas (server only).
    /// </summary>
    public void SetTraumaPain(EntityUid body, FixedPoint2 pain)
    {
        if (_net.IsClient || !UsesLimbPain(body))
            return;

        if (!TryComp<PainComponent>(body, out var comp))
        {
            if (pain <= 0 || !_consciousness.TryGetNerveSystem(body, out _))
                return;

            comp = EnsureComp<PainComponent>(body);
        }

        if (comp.TraumaPain == pain)
            return;

        comp.TraumaPain = pain;
        Recalculate((body, comp), allowSpike: false);
    }

    /// <summary>
    /// Corvinella special traumas - adds a general pain bump of <paramref name="amount"/> that fades linearly over
    /// <paramref name="duration"/> (server only).
    /// </summary>
    public void AddTimedPain(EntityUid body, FixedPoint2 amount, TimeSpan duration)
    {
        if (_net.IsClient || amount <= 0 || !UsesLimbPain(body))
            return;

        if (!TryComp<PainComponent>(body, out var comp))
        {
            if (!_consciousness.TryGetNerveSystem(body, out _))
                return;

            comp = EnsureComp<PainComponent>(body);
        }

        var now = _timing.CurTime;
        comp.TimedPain.Add(new TimedPainEntry(amount, now, now + duration));
        Recalculate((body, comp));
    }

    /// <summary>
    /// Corvinella - general pain that fades slowly, <paramref name="secondsPerPoint"/> seconds for each point (the rate
    /// of the pain left after healing is 12). Unlike <see cref="AddTimedPain"/> the pain is added to one pool: what is
    /// left of the pool plus the new pain fades together, so stacking many hits doesn't make the whole fall faster
    /// (server only).
    /// </summary>
    public void AddSlowFadingPain(EntityUid body, FixedPoint2 amount, float secondsPerPoint)
    {
        if (_net.IsClient || amount <= 0 || secondsPerPoint <= 0 || !UsesLimbPain(body))
            return;

        if (!TryComp<PainComponent>(body, out var comp))
        {
            if (!_consciousness.TryGetNerveSystem(body, out _))
                return;

            comp = EnsureComp<PainComponent>(body);
        }

        var now = _timing.CurTime;
        var total = amount.Float();
        for (var i = comp.TimedPain.Count - 1; i >= 0; i--)
        {
            var entry = comp.TimedPain[i];
            if (!entry.Pooled)
                continue;

            comp.TimedPain.RemoveAt(i);
            var length = (entry.End - entry.Start).TotalSeconds;
            if (now < entry.End && length > 0)
                total += entry.Amount.Float() * (float) Math.Clamp((entry.End - now).TotalSeconds / length, 0, 1);
        }

        comp.TimedPain.Add(new TimedPainEntry(total, now, now + TimeSpan.FromSeconds(total * secondsPerPoint), true));
        Recalculate((body, comp));
    }

    /// <summary>
    /// Current sum of the fading pain bumps, drops the finished ones.
    /// </summary>
    private FixedPoint2 GetTimedPain(PainComponent comp)
    {
        if (comp.TimedPain.Count == 0)
            return FixedPoint2.Zero;

        var now = _timing.CurTime;
        var total = 0f;
        for (var i = comp.TimedPain.Count - 1; i >= 0; i--)
        {
            var bump = comp.TimedPain[i];
            if (now >= bump.End)
            {
                comp.TimedPain.RemoveAt(i);
                continue;
            }

            var length = (bump.End - bump.Start).TotalSeconds;
            var left = length <= 0 ? 1.0 : (bump.End - now).TotalSeconds / length;
            total += bump.Amount.Float() * (float) Math.Clamp(left, 0, 1);
        }

        return total;
    }

    public bool UsesLimbPain(EntityUid body)
    {
        return HasComp<Content.Shared.Body.Components.BodyComponent>(body);
    }

    public bool IsPainIgnored(EntityUid body)
    {
        return HasComp<PainImmuneComponent>(body)
               || _status.HasEffectComp<PainNumbnessStatusEffectComponent>(body);
    }

    /// <summary>
    /// Recomputes limb pain, thresholds and the general pain from the stored raw input.
    /// </summary>
    /// <param name="writeNerveSystem">Write the general pain into the nerve system (periodic refresh).</param>
    /// <param name="allowSpike">
    /// Raise <see cref="PainSpikeEvent"/> when the general pain rose a lot. Off for the constant pain of organs and
    /// traumas (a state, not a blow) and for gain changes (the painkiller implant).
    /// </param>
    public FixedPoint2 Recalculate(Entity<PainComponent> ent, bool writeNerveSystem = true, bool allowSpike = true)
    {
        var comp = ent.Comp;
        var wasIgnored = comp.Ignored; // Corvinella light shock
        var wasGeneral = comp.GeneralPain;
        var suppressionDropped = comp.PreviousSuppression > comp.Suppression;
        comp.PreviousSuppression = comp.Suppression;
        var ignored = IsPainIgnored(ent);
        var limbs = new Dictionary<TargetBodyPart, FixedPoint2>();
        UpdateRelief(ent);
        // Painkiller implant: incoming pain is multiplied, painkillers (suppression) are not.
        var gain = GetPainGainMultiplier(ent);
        var other = FixedPoint2.Max(0, comp.OtherPain - comp.Relief.GetValueOrDefault(EntityUid.Invalid)) * gain;

        if (!ignored)
        {
            foreach (var (part, raw) in comp.RawPain)
            {
                if (!TryComp<BodyPartComponent>(part, out var bodyPart) || bodyPart.Body != ent.Owner)
                {
                    // Removed part or a nerve that is not a body part of this body.
                    continue;
                }

                var limb = _body.GetTargetBodyPart(bodyPart);
                var cap = TryComp<WoundableComponent>(part, out var woundable) ? woundable.IntegrityCap : (FixedPoint2) 100;
                var value = FixedPoint2.Clamp(FixedPoint2.Max(0, raw - comp.Relief.GetValueOrDefault(part)) * gain - comp.Suppression, 0, cap);
                if (value <= 0)
                    continue;

                limbs[limb] = FixedPoint2.Min(cap, limbs.GetValueOrDefault(limb) + value);
            }
        }

        var sum = FixedPoint2.Zero;
        foreach (var value in limbs.Values)
            sum += value;

        var timed = GetTimedPain(comp); // Corvinella special traumas
        var general = ignored
            ? FixedPoint2.Zero
            : FixedPoint2.Clamp(sum * comp.LimbToGeneral + FixedPoint2.Max(0, other - comp.Suppression) * comp.LimbToGeneral
                                + FixedPoint2.Max(0, (comp.OrganPain + comp.TraumaPain + timed) * gain - comp.Suppression), 0, comp.GeneralPainCap);

        var changed = comp.Ignored != ignored || comp.GeneralPain != general;
        var events = new List<LimbPainChangedEvent>();
        foreach (var limb in LimbPainThresholds.Limbs)
        {
            var oldPain = comp.LimbPain.GetValueOrDefault(limb);
            var newPain = limbs.GetValueOrDefault(limb);
            var oldLevel = comp.Levels.GetValueOrDefault(limb);
            var newLevel = LimbPainThresholds.LevelOf(limb, newPain);
            if (oldPain == newPain && oldLevel == newLevel)
                continue;

            changed = true;
            events.Add(new LimbPainChangedEvent(limb, oldLevel, newLevel, oldPain, newPain));
        }

        comp.Ignored = ignored;
        comp.GeneralPain = general;
        comp.LimbPain = limbs;
        comp.Levels = limbs.Select(kv => (kv.Key, Level: LimbPainThresholds.LevelOf(kv.Key, kv.Value)))
            .Where(kv => kv.Level > 0)
            .ToDictionary(kv => kv.Key, kv => kv.Level);

        if (changed)
        {
            Dirty(ent);
            _movement.RefreshMovementSpeedModifiers(ent);
        }

        if (writeNerveSystem && _consciousness.TryGetNerveSystem(ent, out var nerveSys) && nerveSys.Value.Comp.Pain != general)
        {
            nerveSys.Value.Comp.Pain = general;
            Dirty(nerveSys.Value);
        }

        foreach (var ev in events)
        {
            var copy = ev;
            RaiseLocalEvent(ent, ref copy);
        }

        // Light shock and the blackout bonus: a big single increase of the general pain.
        if (_net.IsServer && allowSpike && !wasIgnored && !ignored && !suppressionDropped
            && general - wasGeneral >= PainStateSystem.BlackoutSpikeMin)
        {
            var spike = new PainSpikeEvent(general - wasGeneral);
            RaiseLocalEvent(ent, ref spike);
        }

        return general;
    }

    /// <summary>
    /// Grows the decay relief of every nerve entity with the progress of the active Shitmed pain decay.
    /// Only the pain present when the decay started decays; newer pain (fresh hits) stays. The relief is clamped
    /// to the raw pain, so healed wounds free it and later hits are felt in full.
    /// </summary>
    private void UpdateRelief(Entity<PainComponent> ent)
    {
        var comp = ent.Comp;
        PainDecayComponent? decay = null;
        if (_consciousness.TryGetNerveSystem(ent, out var nerveSys))
            TryComp(nerveSys.Value, out decay);

        if (decay == null && comp.Relief.Count == 0)
            return;

        // Every nerve entity with pain, the other pain under EntityUid.Invalid.
        var raws = new Dictionary<EntityUid, FixedPoint2>(comp.RawPain) { [EntityUid.Invalid] = comp.OtherPain };

        foreach (var key in comp.Relief.Keys.ToArray())
        {
            if (!raws.TryGetValue(key, out var raw) || raw <= 0)
                comp.Relief.Remove(key);
            else if (comp.Relief[key] > raw)
                comp.Relief[key] = raw;
        }

        if (decay == null || decay.DecayDuration <= TimeSpan.Zero)
        {
            comp.DecayBase.Clear();
            comp.DecayReliefStart.Clear();
            comp.DecayStart = TimeSpan.Zero;
            return;
        }

        if (comp.DecayStart != decay.StartTime)
        {
            // A new decay: remember what hurts now, only that will fade.
            comp.DecayStart = decay.StartTime;
            comp.DecayBase.Clear();
            comp.DecayReliefStart.Clear();
            foreach (var (key, raw) in raws)
            {
                if (raw <= 0)
                    continue;

                comp.DecayBase[key] = raw;
                comp.DecayReliefStart[key] = comp.Relief.GetValueOrDefault(key);
            }
        }

        var progress = Math.Clamp((float) ((_timing.CurTime - decay.StartTime).TotalSeconds / decay.DecayDuration.TotalSeconds), 0f, 1f);
        foreach (var (key, raw) in raws)
        {
            if (raw <= 0 || !comp.DecayBase.TryGetValue(key, out var baseRaw))
                continue;

            var start = FixedPoint2.Min(comp.DecayReliefStart.GetValueOrDefault(key), raw);
            var decaying = FixedPoint2.Min(raw, baseRaw);
            if (decaying <= start)
                continue;

            var target = start + (decaying - start) * progress;
            if (target > comp.Relief.GetValueOrDefault(key))
                comp.Relief[key] = target;
        }
    }

    #endregion

    #region Queries

    /// <summary>
    /// Multiplier of all pain the body receives (painkiller implant), 1 without one.
    /// </summary>
    public float GetPainGainMultiplier(EntityUid body)
    {
        return TryComp<PainResistanceComponent>(body, out var resistance)
            ? Math.Clamp(resistance.Multiplier, 0f, 1f)
            : 1f;
    }

    public byte GetLevel(EntityUid body, TargetBodyPart limb)
    {
        if (!TryComp<PainComponent>(body, out var comp) || comp.Ignored)
            return 0;

        return comp.Levels.GetValueOrDefault(limb);
    }

    public FixedPoint2 GetLimbPain(EntityUid body, TargetBodyPart limb)
    {
        if (!TryComp<PainComponent>(body, out var comp) || comp.Ignored)
            return 0;

        return comp.LimbPain.GetValueOrDefault(limb);
    }

    public static TargetBodyPart HandLimb(HandLocation location)
    {
        return location == HandLocation.Left ? TargetBodyPart.LeftHand : TargetBodyPart.RightHand;
    }

    public static TargetBodyPart ArmLimb(HandLocation location)
    {
        return location == HandLocation.Left ? TargetBodyPart.LeftArm : TargetBodyPart.RightArm;
    }

    /// <summary>
    /// Finds the hand holding <paramref name="item"/> and its location.
    /// </summary>
    public bool TryGetHoldingHand(EntityUid user, EntityUid item, [NotNullWhen(true)] out string? handId, out HandLocation location)
    {
        location = HandLocation.Middle;
        if (!_hands.IsHolding(user, item, out handId) || !_hands.TryGetHand(user, handId, out var hand))
            return false;

        location = hand.Value.Location;
        return location != HandLocation.Middle;
    }

    /// <summary>
    /// Pain level of the hand (kist') the user works with: the active hand.
    /// </summary>
    public byte GetActiveHandLevel(EntityUid user)
    {
        if (_hands.GetActiveHand(user) is not { } handId || !_hands.TryGetHand(user, handId, out var hand) ||
            hand.Value.Location == HandLocation.Middle)
            return 0;

        return GetLevel(user, HandLimb(hand.Value.Location));
    }

    #endregion

    #region Hand fumbles (hands >= 40)

    public const float FumbleChance = 0.3f;
    public const float SurgeryFailChance = 0.5f;

    /// <summary>
    /// Surgery step duration multiplier: twice as long with the working hand in pain.
    /// </summary>
    public float GetSurgeryDurationMultiplier(EntityUid user)
    {
        return GetActiveHandLevel(user) >= 2 ? 2f : 1f;
    }

    /// <summary>
    /// Rolls the 50% surgery step failure for a surgeon with a painful working hand. Predicted.
    /// </summary>
    public bool TrySurgeryPainFail(EntityUid user)
    {
        if (GetActiveHandLevel(user) < 2)
            return false;

        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(user));
        if (!random.Prob(SurgeryFailChance))
            return false;

        SendMessage(user, Loc.GetString("pain-cant-focus"));
        return true;
    }

    /// <summary>
    /// Rolls the 30% chance that <paramref name="item"/> slips out of a painful hand (loading a cartridge, taking a pill).
    /// Drops the item and returns true if it slipped. Predicted.
    /// </summary>
    public bool TryFumble(EntityUid user, EntityUid item)
    {
        if (!TryGetHoldingHand(user, item, out var handId, out var location) ||
            GetLevel(user, HandLimb(location)) < 2)
            return false;

        var random = SharedRandomExtensions.PredictedRandom(_timing, GetNetEntity(user), GetNetEntity(item));
        if (!random.Prob(FumbleChance))
            return false;

        _hands.TryDrop(user, handId, checkActionBlocker: false);
        SendMessage(user, Loc.GetString("pain-cant-focus"));
        return true;
    }

    #endregion

    #region Movement / wielding

    private void OnRefreshSpeed(Entity<PainComponent> ent, ref RefreshMovementSpeedModifiersEvent args)
    {
        if (ent.Comp.Ignored)
            return;

        var modifier = 1f;
        var feet = 0;
        if (ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.LeftFoot) >= 3)
            feet++;
        if (ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.RightFoot) >= 3)
            feet++;
        modifier *= MathF.Pow(1f - FootSlowPerFoot, feet); // Corvinella - every foot multiplies the speed

        if (ent.Comp.SlowUntil > _timing.CurTime)
            modifier *= ent.Comp.SlowModifier;

        if (modifier < 1f)
            args.ModifySpeed(modifier, modifier);
    }

    /// <summary>
    /// Applies a timed slowdown; a stronger or longer one replaces a weaker one.
    /// </summary>
    public void ApplySlowdown(Entity<PainComponent> ent, float modifier, TimeSpan duration)
    {
        var until = _timing.CurTime + duration;
        if (ent.Comp.SlowUntil > _timing.CurTime)
            modifier = Math.Min(modifier, ent.Comp.SlowModifier);

        ent.Comp.SlowModifier = modifier;
        if (until > ent.Comp.SlowUntil)
            ent.Comp.SlowUntil = until;

        Dirty(ent);
        _movement.RefreshMovementSpeedModifiers(ent);
    }

    private void OnWieldAttempt(Entity<PainComponent> ent, ref WieldAttemptEvent args)
    {
        if (args.Cancelled || ent.Comp.Ignored)
            return;

        if (ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.LeftArm) < 3 &&
            ent.Comp.Levels.GetValueOrDefault(TargetBodyPart.RightArm) < 3)
            return;

        args.Message = Loc.GetString("pain-cant-wield");
        args.Cancel();
    }

    private void OnAfterState(Entity<PainComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        _movement.RefreshMovementSpeedModifiers(ent);
        RaiseLocalEvent(new LocalPainUpdatedEvent());
    }

    #endregion

    /// <summary>
    /// Personal red chat message to the body's player (server only).
    /// </summary>
    public void SendMessage(EntityUid body, string message)
    {
        if (_net.IsClient)
            return;

        // Unconscious and dead bodies do not feel anything.
        if (_mobState.IsIncapacitated(body))
            return;

        if (TryComp<PainComponent>(body, out var comp))
            comp.MessagesSent++;

        var ev = new PainMessageEvent(message);
        RaiseLocalEvent(body, ref ev);
    }
}

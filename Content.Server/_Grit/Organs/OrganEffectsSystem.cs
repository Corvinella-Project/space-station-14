// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Server.Chat.Systems;
using Content.Shared._Grit.Organs;
using Content.Shared._Grit.Pain;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.Fluids;
using Content.Shared.Forensics.Systems;
using Content.Shared.IdentityManagement;
using Content.Shared.Jittering;
using Content.Shared.Medical;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._Grit.Organs;

/// <summary>
/// Corvinella - active effects of damaged organs (coughing, blood vomiting, short apnea, heart shake, nausea).
/// No message ever tells the player about the organ itself: only in-character emotes and visible actions.
/// </summary>
public sealed class OrganEffectsSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IRobustRandom _random = default!;
    [Dependency] private readonly ChatSystem _chat = default!;
    [Dependency] private readonly MobStateSystem _mobState = default!;
    [Dependency] private readonly SharedSolutionContainerSystem _solution = default!;
    [Dependency] private readonly SharedPuddleSystem _puddle = default!;
    [Dependency] private readonly SharedForensicsSystem _forensics = default!;
    [Dependency] private readonly SharedAudioSystem _audio = default!;
    [Dependency] private readonly SharedPopupSystem _popup = default!;
    [Dependency] private readonly SharedJitteringSystem _jitter = default!;
    [Dependency] private readonly SharedStaminaSystem _stamina = default!;
    [Dependency] private readonly VomitSystem _vomit = default!;
    [Dependency] private readonly MovementModStatusSystem _movementMod = default!;

    // Lungs
    public static readonly TimeSpan CoughInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan CoughSpread = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LungApneaInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan LungAttackInterval = TimeSpan.FromMinutes(1);
    public const float ApneaMinSeconds = 2f;
    public const float ApneaMaxSeconds = 3f;
    public static readonly FixedPoint2 LungBloodVomit = 30;
    public static readonly FixedPoint2 LungBloodSpit = 10;
    // Heart
    public static readonly TimeSpan HeartShakeTime = TimeSpan.FromSeconds(3);
    public const float HeartStaminaDamage = 25f;
    // Stomach
    public static readonly TimeSpan NauseaInterval = TimeSpan.FromMinutes(2);
    public const float NauseaVomitChance = 0.5f;
    public static readonly TimeSpan BloodVomitInterval = TimeSpan.FromMinutes(3);
    public static readonly FixedPoint2 StomachBloodVomit = 50;
    // One-off stage entry effects
    public static readonly TimeSpan EntryEffectCooldown = TimeSpan.FromSeconds(60);

    private static readonly SoundSpecifier VomitSound = new SoundCollectionSpecifier("Vomit",
        AudioParams.Default.WithVariation(0.2f).WithVolume(-4f));

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<OrganStateComponent, OrganStageChangedEvent>(OnStageChanged);
    }

    private TimeSpan CoughDelay()
    {
        return CoughInterval + _random.Next(-CoughSpread, CoughSpread);
    }

    /// <summary>
    /// True if the one-off effect of entering <paramref name="stage"/> may play now: the body is alive and the
    /// effect did not play within <see cref="EntryEffectCooldown"/> (an organ healed and re-damaged around a
    /// threshold does not repeat it).
    /// </summary>
    private bool TryEntryEffect(Entity<OrganStateComponent> ent, OrganType organ, byte stage)
    {
        if (_mobState.IsDead(ent))
            return false;

        var now = _timing.CurTime;
        if (ent.Comp.LastEntryEffect.TryGetValue((organ, stage), out var last) && now < last + EntryEffectCooldown)
            return false;

        ent.Comp.LastEntryEffect[(organ, stage)] = now;
        return true;
    }

    private void OnStageChanged(Entity<OrganStateComponent> ent, ref OrganStageChangedEvent args)
    {
        var now = _timing.CurTime;
        var worse = args.NewStage > args.OldStage;

        switch (args.Organ)
        {
            case OrganType.Lungs:
                if (args.NewStage is 1 or 2 && (args.OldStage is 0 or 3))
                    ent.Comp.NextCough = now + CoughDelay();

                if (args.NewStage == 2)
                    ent.Comp.NextApnea = now + LungApneaInterval;
                else if (args.NewStage == 3)
                    ent.Comp.NextApnea = now + LungAttackInterval;

                // Crossing 50% coughs up a mouthful of blood once.
                if (worse && args.OldStage < 2 && args.NewStage >= 2 && TryEntryEffect(ent, args.Organ, 2))
                    SpillBlood(ent, LungBloodVomit, true);
                break;

            case OrganType.Heart:
                // Crossing 70%: the heart skips, the body shakes.
                if (worse && args.OldStage < 1 && args.NewStage >= 1 && TryEntryEffect(ent, args.Organ, 1))
                    HeartShake(ent);
                break;

            case OrganType.Stomach:
                // Crossing 70%: vomits once, no periodic nausea.
                if (worse && args.OldStage == 0 && args.NewStage is > 0 and < 3 && TryEntryEffect(ent, args.Organ, 1))
                    _vomit.Vomit(ent);

                if (worse && args.OldStage < 3 && args.NewStage >= 3)
                {
                    ent.Comp.NextBloodVomit = now + BloodVomitInterval;
                    if (TryEntryEffect(ent, args.Organ, 3))
                        SpillBlood(ent, StomachBloodVomit, true);
                }
                break;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<OrganStateComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Lungs == 0 && comp.Stomach == 0 && comp.PendingCoughs == 0)
                continue;

            if (_mobState.IsDead(uid))
            {
                comp.PendingCoughs = 0;
                continue;
            }

            if (comp.PendingCoughs > 0 && now >= comp.NextPendingCough)
            {
                comp.PendingCoughs--;
                comp.NextPendingCough = now + TimeSpan.FromSeconds(1.2);
                Cough(uid);
            }

            // Lungs
            switch (comp.Lungs)
            {
                case 1:
                case 2:
                    if (now >= comp.NextCough)
                    {
                        comp.NextCough = now + CoughDelay();
                        Cough(uid);
                    }

                    if (comp.Lungs == 2 && now >= comp.NextApnea)
                    {
                        comp.NextApnea = now + LungApneaInterval;
                        StartApnea(uid);
                    }
                    break;
                case 3:
                    if (now >= comp.NextApnea)
                    {
                        // Blood, coughing and choking all at once.
                        comp.NextApnea = now + LungAttackInterval;
                        SpillBlood(uid, LungBloodSpit, false);
                        Cough(uid);
                        comp.PendingCoughs = 1;
                        comp.NextPendingCough = now + TimeSpan.FromSeconds(1.2);
                        StartApnea(uid);
                    }
                    break;
            }

            // Stomach
            switch (comp.Stomach)
            {
                case 3:
                    if (now >= comp.NextBloodVomit)
                    {
                        comp.NextBloodVomit = now + BloodVomitInterval;
                        SpillBlood(uid, StomachBloodVomit, true);
                    }
                    break;
            }
        }
    }

    private void Cough(EntityUid uid)
    {
        // An unconscious body does not emote.
        if (_mobState.IsIncapacitated(uid))
            return;

        _chat.TryEmoteWithChat(uid, "Cough", ignoreActionBlocker: true);
    }

    public void HeartShake(EntityUid uid)
    {
        _jitter.DoJitter(uid, HeartShakeTime, true, 10f, 4f);
        _stamina.TakeStaminaDamage(uid, HeartStaminaDamage, visual: false, logDamage: false);
    }

    /// <summary>
    /// The lungs stop working for 2-3 seconds (reuses the pain apnea, checked by the respirator).
    /// </summary>
    public void StartApnea(EntityUid uid)
    {
        var until = _timing.CurTime + TimeSpan.FromSeconds(_random.NextFloat(ApneaMinSeconds, ApneaMaxSeconds));
        var apnea = EnsureComp<PainApneaComponent>(uid);
        if (apnea.EndTime >= until)
            return;

        apnea.EndTime = until;
        Dirty(uid, apnea);
    }

    /// <summary>
    /// Takes <paramref name="amount"/> of the body's own blood out of the bloodstream and spills it on the floor:
    /// vomited (sound, short slowdown) or coughed / spat out.
    /// </summary>
    public FixedPoint2 SpillBlood(EntityUid uid, FixedPoint2 amount, bool vomit)
    {
        if (!TryComp<BloodstreamComponent>(uid, out var bloodstream) ||
            !_solution.ResolveSolution(uid, bloodstream.BloodSolutionName, ref bloodstream.BloodSolution))
            return 0;

        var blood = _solution.SplitSolution(bloodstream.BloodSolution.Value, amount);
        var spilled = blood.Volume;
        if (spilled <= 0)
            return 0;

        if (_puddle.TrySpillAt(uid, blood, out var puddle, false))
            _forensics.TransferDna(puddle, uid, false);

        var person = Identity.Entity(uid, EntityManager);
        if (vomit)
        {
            _audio.PlayPvs(VomitSound, uid);
            _movementMod.TryUpdateMovementSpeedModDuration(uid, MovementModStatusSystem.VomitingSlowdown, TimeSpan.FromSeconds(3), 0.5f);
            _popup.PopupEntity(Loc.GetString("organ-vomit-blood", ("person", person)), uid, PopupType.MediumCaution);
        }
        else
        {
            _popup.PopupEntity(Loc.GetString("organ-spit-blood", ("person", person)), uid, PopupType.SmallCaution);
        }

        return spilled;
    }
}

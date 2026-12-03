// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Maths.FixedPoint;
using Content.Shared._Grit.Pain;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

using Content.Shared.Rejuvenate;

namespace Content.Shared._Grit.Organs;

/// <summary>
/// Corvinella - organ damage stages. Every second the server finds the best organ of every tracked kind
/// (lungs, heart, stomach, kidneys, liver) in every body, turns its integrity fraction into a stage and stores it in
/// <see cref="OrganStateComponent"/>. The stages drive passive modifiers (queried by the vanilla / Shitmed
/// systems through this class) and the active effects of the server <c>OrganEffectsSystem</c>.
/// </summary>
public sealed class OrganSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly INetManager _net = default!;
    [Dependency] private readonly IPrototypeManager _proto = default!;
    [Dependency] private readonly DamageableSystem _damageable = default!;
    [Dependency] private readonly BodyPainSystem _pain = default!;

    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(1);
    private TimeSpan _nextScan;

    private static readonly ProtoId<DamageGroupPrototype> BruteGroup = "Brute";
    private static readonly ProtoId<DamageGroupPrototype> BurnGroup = "Burn";
    private static readonly ProtoId<DamageGroupPrototype> ToxinGroup = "Toxin";
    private static readonly ProtoId<DamageTypePrototype> PoisonType = "Poison";

    public const int OrganTypeCount = 5;

    /// <summary>
    /// Stage thresholds (integrity / cap, inclusive) of every organ kind, stage 1 first.
    /// </summary>
    public static readonly float[][] Thresholds =
    {
        new[] { 0.7f, 0.5f, 0.3f }, // Lungs
        new[] { 0.7f, 0.5f, 0.3f }, // Heart
        new[] { 0.7f, 0.5f, 0.3f }, // Stomach
        new[] { 0.7f, 0.4f },       // Kidneys
        new[] { 0.7f, 0.5f, 0.3f }, // Liver
    };

    // Heart
    public static readonly float[] HeartMetabolismInterval = { 1f, 1f, 2f, 3f };
    public static readonly float[] HeartChemWasteChance = { 0f, 0f, 0.25f, 0.5f };
    public static readonly float[] HeartBloodRegen = { 1f, 1f, 1f / 3f, 0f };
    // Stomach
    public const float DamagedStomachDigestion = 0.5f;
    // Kidneys
    // (the old kidney-only pain of 30 / 70 is gone: kidneys hurt like every other organ, 25 per stage)

    /// <summary>
    /// General pain of every damage stage of every tracked organ (stage 1 = 25, 2 = 50, 3 = 75; kidneys 25 / 50).
    /// </summary>
    public static readonly FixedPoint2 StagePain = 25;

    /// <summary>
    /// Organ kinds that every body prototype normally has (missing ones count as the worst stage).
    /// </summary>
    private readonly Dictionary<string, bool[]> _expectedKinds = new();
    public static readonly float[] KidneyBruteBurnHeal = { 1f, 0.9f, 0.6f };
    // Liver
    public static readonly float[] LiverToxinHeal = { 1f, 0.7f, 0.5f, 0f };
    public static readonly float[] LiverPoisonPerUnit = { 0f, 0f, 0.1f, 0.5f };

    private readonly Dictionary<EntityUid, float[]> _scan = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<OrganStateComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<OrganStateComponent, RejuvenateEvent>(OnRejuvenate);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(_ => _expectedKinds.Clear());
    }

    /// <summary>
    /// Worst stage of an organ kind (lungs, heart, stomach, liver 3; kidneys 2).
    /// </summary>
    public static byte WorstStage(OrganType type)
    {
        return (byte) Thresholds[(int) type].Length;
    }

    /// <summary>
    /// True if bodies of this body's prototype (species) normally have an organ of the kind.
    /// </summary>
    public bool ExpectsOrgan(EntityUid body, OrganType type)
    {
        if (!TryComp<BodyComponent>(body, out var bodyComp) || bodyComp.Prototype is not { } protoId)
            return false;

        if (!_expectedKinds.TryGetValue(protoId, out var kinds))
        {
            kinds = new bool[OrganTypeCount];
            if (_proto.TryIndex(protoId, out var proto))
            {
                foreach (var slot in proto.Slots.Values)
                {
                    foreach (var organSlot in slot.Organs.Keys)
                    {
                        if (TryGetOrganType(organSlot, out var kind))
                            kinds[(int) kind] = true;
                    }
                }
            }

            _expectedKinds[protoId] = kinds;
        }

        return kinds[(int) type];
    }

    /// <summary>
    /// General pain of the organ stages: <see cref="StagePain"/> per stage of every organ kind.
    /// </summary>
    public static FixedPoint2 OrganPainOf(OrganStateComponent comp)
    {
        var pain = FixedPoint2.Zero;
        for (var i = 0; i < OrganTypeCount; i++)
            pain += StagePain * GetStage(comp, (OrganType) i);

        return pain;
    }

    private void OnRejuvenate(Entity<OrganStateComponent> ent, ref RejuvenateEvent args)
    {
        // Corvinella - the organs are healed by the rejuvenation: rescan on the next tick instead of waiting for the
        // scan interval, so the stages (and the organ pain) don't linger on a healthy body.
        _nextScan = TimeSpan.Zero;
    }

    private void OnShutdown(Entity<OrganStateComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent))
            _pain.SetOrganPain(ent, 0);
    }

    #region Stages

    public static bool TryGetOrganType(string slotId, out OrganType type)
    {
        switch (slotId)
        {
            case "lungs":
                type = OrganType.Lungs;
                return true;
            case "heart":
                type = OrganType.Heart;
                return true;
            case "stomach":
                type = OrganType.Stomach;
                return true;
            case "kidneys":
                type = OrganType.Kidneys;
                return true;
            case "liver":
                type = OrganType.Liver;
                return true;
            default:
                type = default;
                return false;
        }
    }

    /// <summary>
    /// Stage of an organ kind for the given integrity fraction.
    /// </summary>
    public static byte StageOf(OrganType type, float fraction)
    {
        byte stage = 0;
        foreach (var threshold in Thresholds[(int) type])
        {
            if (fraction > threshold + 0.0001f)
                break;

            stage++;
        }

        return stage;
    }

    public byte GetStage(EntityUid body, OrganType type)
    {
        return TryComp<OrganStateComponent>(body, out var comp) ? GetStage(comp, type) : (byte) 0;
    }

    public static byte GetStage(OrganStateComponent comp, OrganType type)
    {
        return type switch
        {
            OrganType.Lungs => comp.Lungs,
            OrganType.Heart => comp.Heart,
            OrganType.Stomach => comp.Stomach,
            OrganType.Kidneys => comp.Kidneys,
            OrganType.Liver => comp.Liver,
            _ => 0,
        };
    }

    private static void SetStage(OrganStateComponent comp, OrganType type, byte stage)
    {
        switch (type)
        {
            case OrganType.Lungs:
                comp.Lungs = stage;
                break;
            case OrganType.Heart:
                comp.Heart = stage;
                break;
            case OrganType.Stomach:
                comp.Stomach = stage;
                break;
            case OrganType.Kidneys:
                comp.Kidneys = stage;
                break;
            case OrganType.Liver:
                comp.Liver = stage;
                break;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient || _timing.CurTime < _nextScan)
            return;

        _nextScan = _timing.CurTime + ScanInterval;
        Scan();
    }

    /// <summary>
    /// Recomputes the stages of every body now (server).
    /// </summary>
    public void Scan()
    {
        foreach (var arr in _scan.Values)
            Array.Fill(arr, -1f);

        var organs = EntityQueryEnumerator<OrganComponent>();
        while (organs.MoveNext(out _, out var organ))
        {
            if (organ.Body is not { } body || !TryGetOrganType(organ.SlotId, out var type) || organ.IntegrityCap <= 0)
                continue;

            if (!_scan.TryGetValue(body, out var best))
            {
                best = new float[OrganTypeCount];
                Array.Fill(best, -1f);
                _scan[body] = best;
            }

            var fraction = (organ.OrganIntegrity / organ.IntegrityCap).Float();
            if (fraction > best[(int) type])
                best[(int) type] = fraction;
        }

        // Bodies that lost every tracked organ go back to stage 0.
        var states = EntityQueryEnumerator<OrganStateComponent>();
        while (states.MoveNext(out var uid, out _))
        {
            if (_scan.ContainsKey(uid))
                continue;

            var empty = new float[OrganTypeCount];
            Array.Fill(empty, -1f);
            _scan[uid] = empty;
        }

        var stale = new List<EntityUid>();
        foreach (var (body, best) in _scan)
        {
            if (TerminatingOrDeleted(body))
            {
                stale.Add(body);
                continue;
            }

            var any = false;
            foreach (var value in best)
                any |= value >= 0;

            if (!any)
                stale.Add(body);

            UpdateBody(body, best);
        }

        foreach (var body in stale)
            _scan.Remove(body);
    }

    /// <summary>
    /// Applies the integrity fractions of a body (-1 = no organ of that kind, stage 0).
    /// </summary>
    public void UpdateBody(EntityUid body, float[] fractions)
    {
        // Inorganic bodies (IPC, synths, silicons) have no organic organs to suffer.
        var immune = HasComp<PainImmuneComponent>(body);

        // Plain array: stackalloc is unverifiable IL and the client sandbox rejects it.
        var stages = new byte[OrganTypeCount];
        var anyStage = false;
        for (var i = 0; i < OrganTypeCount; i++)
        {
            var type = (OrganType) i;
            if (immune)
                stages[i] = 0;
            else if (fractions[i] >= 0)
                stages[i] = StageOf(type, fractions[i]);
            else
                // A destroyed / removed organ the species should have is the worst stage, not a healthy one.
                stages[i] = ExpectsOrgan(body, type) ? WorstStage(type) : (byte) 0;
            anyStage |= stages[i] > 0;
        }

        if (!TryComp<OrganStateComponent>(body, out var comp))
        {
            if (!anyStage)
                return;

            comp = AddComp<OrganStateComponent>(body);
        }

        var changed = false;
        for (var i = 0; i < OrganTypeCount; i++)
        {
            var type = (OrganType) i;
            var old = GetStage(comp, type);
            if (old == stages[i])
                continue;

            SetStage(comp, type, stages[i]);
            changed = true;

            var ev = new OrganStageChangedEvent(type, old, stages[i]);
            RaiseLocalEvent(body, ref ev);
        }

        if (changed)
        {
            Dirty(body, comp);
            _pain.SetOrganPain(body, OrganPainOf(comp));
        }
    }

    #endregion

    #region Modifiers

    /// <summary>
    /// Multiplier of the metabolizer update interval for chemicals in the blood (heart).
    /// </summary>
    public float GetBloodMetabolismIntervalMultiplier(EntityUid body)
    {
        return HeartMetabolismInterval[GetStage(body, OrganType.Heart)];
    }

    /// <summary>
    /// Chance that a metabolized portion of a blood chemical is spent without any effect (heart).
    /// </summary>
    public float GetChemWasteChance(EntityUid body)
    {
        return HeartChemWasteChance[GetStage(body, OrganType.Heart)];
    }

    /// <summary>
    /// Multiplier of the natural blood regeneration (heart).
    /// </summary>
    public float GetBloodRegenMultiplier(EntityUid body)
    {
        return HeartBloodRegen[GetStage(body, OrganType.Heart)];
    }

    /// <summary>
    /// Multiplier of the stomach digestion speed.
    /// </summary>
    public float GetDigestionMultiplier(EntityUid body)
    {
        return GetStage(body, OrganType.Stomach) >= 2 ? DamagedStomachDigestion : 1f;
    }

    /// <summary>
    /// Multiplier of the natural (wound self-healing) healing of the given damage group: kidneys for Brute and Burn,
    /// liver for Toxin.
    /// </summary>
    public float GetNaturalHealMultiplier(EntityUid body, ProtoId<DamageGroupPrototype>? group)
    {
        if (group == null || !TryComp<OrganStateComponent>(body, out var comp))
            return 1f;

        if (group == BruteGroup || group == BurnGroup)
            return KidneyBruteBurnHeal[comp.Kidneys];

        if (group == ToxinGroup)
            return LiverToxinHeal[comp.Liver];

        return 1f;
    }

    /// <summary>
    /// Poison damage per unit digested in the stomach (liver).
    /// </summary>
    public float GetLiverPoisonPerUnit(EntityUid body)
    {
        return LiverPoisonPerUnit[GetStage(body, OrganType.Liver)];
    }

    /// <summary>
    /// Called by the stomach after it moved <paramref name="digested"/> units into the body (server).
    /// A damaged liver turns them into poison.
    /// </summary>
    public void OnDigested(EntityUid body, FixedPoint2 digested)
    {
        if (_net.IsClient || digested <= 0)
            return;

        var perUnit = GetLiverPoisonPerUnit(body);
        if (perUnit <= 0)
            return;

        // Rounded to the FixedPoint2 precision so 10 u x 0.1 is exactly 1 and not 0.99.
        var amount = FixedPoint2.New(MathF.Round(digested.Float() * perUnit, 2));
        if (amount <= 0)
            return;

        var damage = new DamageSpecifier(_proto.Index(PoisonType), amount);
        _damageable.TryChangeDamage(body, damage, ignoreResistances: true, interruptsDoAfters: false, targetPart: TargetBodyPart.Groin, canMiss: false);
    }

    #endregion
}

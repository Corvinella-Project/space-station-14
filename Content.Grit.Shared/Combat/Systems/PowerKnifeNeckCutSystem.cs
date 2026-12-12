// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared._Grit.NeckCut;
using Content.Grit.Shared.Combat.Components;
using Content.Shared._Grit.Combat;
using Content.Shared._Grit.Traumas;
using Content.Shared._Shitmed.Targeting;
using Content.Shared.Body.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Tag;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Grit.Shared.Combat.Systems;

/// <summary>
/// Corvinella - a cut throat from two «Тяжёлая атака» in a row with a knife. When the second heavy hit of the series
/// lands on the head of the same body, the throat is cut with <see cref="NeckCutChance"/>
/// (40%). Whatever the roll says, the pair is used up.
/// <list type="bullet">
/// <item>a knife is an item with the <c>Knife</c> tag, like the one of the knife grab (<see cref="NeckCutGrabSystem"/>);</item>
/// <item>a hit counts if it was dealt: not parried, dodged or absorbed by a guard;</item>
/// <item>the series starts over on: any other melee hit of the mob (a light attack, a wide swing, a heavy attack with
/// another item or without a knife), a kick, a disarm, a grab, a different target or knife, a heavy attack that didn't
/// land, and when <see cref="NeckCutWindow"/> runs out;</item>
/// <item>the first heavy hit can land anywhere, the second one has to be aimed at the head;</item>
/// <item>a helmet with enough Slash protection still saves the neck (<see cref="NeckCutGrabSystem.IsNeckProtected"/>).</item>
/// </list>
/// </summary>
public sealed partial class PowerKnifeNeckCutSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private CombatWindupSystem _windup = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NeckCutGrabSystem _neckCut = default!;
    [Dependency] private SpecialTraumaSystem _traumas = default!;
    [Dependency] private TagSystem _tag = default!;

    /// <summary>The chance of a cut throat when the second «Тяжёлая атака» in a row with a knife lands on the head.</summary>
    public const float NeckCutChance = 0.4f;

    /// <summary>The second «Тяжёлая атака» has to land within this time after the first one, or the series starts over.</summary>
    public static readonly TimeSpan NeckCutWindow = TimeSpan.FromSeconds(8);

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CombatMeleeLandedEvent>(OnMeleeLanded);
        SubscribeLocalEvent<PowerKnifeSeriesComponent, ComboAttackPerformedEvent>(OnComboAttack);
    }

    private void OnMeleeLanded(ref CombatMeleeLandedEvent args)
    {
        if (_net.IsClient)
            return;

        var user = args.User;
        var power = _windup.IsResolvingPowerAttack(user);
        var counts = power
                     && args.Dealt
                     && !args.Blocked
                     && user != args.Target
                     && HasComp<BodyComponent>(args.Target)
                     && !_mobState.IsDead(args.Target)
                     && _tag.HasTag(args.Weapon, NeckCutGrabSystem.KnifeTag);

        if (!counts)
        {
            // Any other hit (or a heavy one that didn't land) ends the series.
            RemComp<PowerKnifeSeriesComponent>(user);
            return;
        }

        var now = _timing.CurTime;

        if (TryComp<PowerKnifeSeriesComponent>(user, out var series)
            && series.Target == args.Target
            && series.Weapon == args.Weapon
            && now <= series.Expires
            && CompOrNull<TargetingComponent>(user)?.Target == TargetBodyPart.Head)
        {
            // The pair is used up, whatever happens next.
            RemComp<PowerKnifeSeriesComponent>(user);
            if (_traumas.Roll(NeckCutChance))
                _neckCut.TryCutThroat(user, args.Target, args.Weapon, endGrab: false);

            return;
        }

        // The first heavy hit of a series (or one that doesn't continue the old series).
        series = EnsureComp<PowerKnifeSeriesComponent>(user);
        series.Target = args.Target;
        series.Weapon = args.Weapon;
        series.Expires = now + NeckCutWindow;
    }

    /// <summary>
    /// A disarm, a grab or a hug between the two heavy attacks ends the series. (A harm hit is judged by
    /// <see cref="OnMeleeLanded"/>, the heavy hit itself raises a harm combo event right after it.)
    /// <see cref="ComboAttackPerformedEvent"/> is a class event, raised without <c>ref</c>, so the handler uses the
    /// same non-ref signature as <c>SharedMartialArtsSystem.OnAttackPerformed</c>.
    /// </summary>
    private void OnComboAttack(EntityUid uid, PowerKnifeSeriesComponent component, ComboAttackPerformedEvent args)
    {
        if (args.Type is ComboAttackType.Disarm or ComboAttackType.Grab or ComboAttackType.Hug)
            RemComp<PowerKnifeSeriesComponent>(uid);
    }
}

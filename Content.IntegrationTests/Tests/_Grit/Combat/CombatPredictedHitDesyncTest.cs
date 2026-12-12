// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Generic;
using System.Numerics;
using Content.Grit.Shared.Combat.Systems;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Server.NPC.HTN;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Standing;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Melee.Events;
using Robust.Client.GameObjects;
using Content.Client.DamageState;
using Content.Shared.Rotation;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

#nullable enable

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// A wound-up punch that the attacker's client predicts as a hit, while the server counts a miss (the target moved
/// out of reach in the meantime: ping), must not leave the target damaged, critical or lying on the attacker's screen.
/// </summary>
public sealed class CombatPredictedHitDesyncTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private static float Damage(IEntityManager entMan, EntityUid uid)
    {
        return entMan.GetComponent<DamageableComponent>(uid).TotalDamage.Float();
    }

    /// <param name="running">The mouse keeps running away on the server (a state for it every tick), not one jump.</param>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ServerMissIsNotShownAsHitOnAttackerClient(bool running)
    {
        // A few ticks of ping: the attacker's client runs that far ahead of the server.
        await Client.WaitPost(() => Client.CfgMan.SetCVar(CVars.NetPredictTickBias, 6));

        EntityUid sMouse = default;
        NetEntity nMouse = default;
        await Server.WaitPost(() =>
        {
            sMouse = SEntMan.SpawnEntity("MobMouse", SEntMan.GetCoordinates(TargetCoords));
            SEntMan.RemoveComponent<HTNComponent>(sMouse);
            SEntMan.RemoveComponent<BarotraumaComponent>(sMouse);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            nMouse = SEntMan.GetNetEntity(sMouse);
            // One punch away from crit (crit at 10).
            var blunt = Server.ProtoMan.Index<DamageTypePrototype>("Blunt");
            SEntMan.System<DamageableSystem>().TryChangeDamage(sMouse, new DamageSpecifier(blunt, 8), true, canMiss: false);
            SCombatMode.SetInCombatMode(SPlayer, true);
        });
        await RunTicks(20);

        var cMouse = CEntMan.GetEntity(nMouse);
        float before = 0;
        await Client.WaitAssertion(() =>
        {
            before = Damage(CEntMan, cMouse);
            Assert.That(CEntMan.GetComponent<MobStateComponent>(cMouse).CurrentState, Is.EqualTo(MobState.Alive));
        });

        // The attacker's client punches the mouse (the same predictive event a click sends).
        await Client.WaitPost(() =>
        {
            var weapon = CEntMan.GetNetEntity(CPlayer);
            var coords = CEntMan.GetNetCoordinates(CEntMan.GetComponent<TransformComponent>(cMouse).Coordinates);
            ((IClientEntityManager) CEntMan).RaisePredictiveEvent(new LightAttackEvent(nMouse, weapon, coords));
        });

        var windup = SEntMan.System<CombatWindupSystem>();
        var sTiming = Server.ResolveDependency<IGameTiming>();
        var cTiming = Client.ResolveDependency<IGameTiming>();
        var mispredicted = false;
        var moved = false;
        var log = new List<string>();
        var cWindup = CEntMan.System<CombatWindupSystem>();
        var clientWoundUp = false;
        for (var i = 0; i < 120 && !moved; i++)
        {
            await RunTicks(1);
            var serverPending = false;
            await Server.WaitPost(() => serverPending = windup.IsWindingUp(SPlayer));
            var clientPending = false;
            var clientDamage = 0f;
            await Client.WaitPost(() =>
            {
                clientPending = cWindup.IsWindingUp(CPlayer);
                clientDamage = Damage(CEntMan, cMouse);
            });
            log.Add($"s{sTiming.CurTick} c{cTiming.CurTick} server wind-up={serverPending} client wind-up={clientPending} client damage={clientDamage}");
            clientWoundUp |= clientPending;

            // The client's own swing is over (ahead of the server by the ping) while the server's still winds up:
            // the client has resolved its guess; the server then finds the target gone and misses.
            if (clientWoundUp && !clientPending && serverPending)
            {
                mispredicted = true;
                await Server.WaitPost(() =>
                {
                    var xform = SEntMan.System<SharedTransformSystem>();
                    xform.SetCoordinates(sMouse, SEntMan.GetCoordinates(TargetCoords).Offset(new Vector2(running ? 1.5f : 4f, 0f)));
                });
                moved = true;
            }
        }

        // Running: a step every tick for a while.
        for (var i = 0; running && i < 30; i++)
        {
            var step = i;
            await Server.WaitPost(() =>
            {
                var xform = SEntMan.System<SharedTransformSystem>();
                xform.SetCoordinates(sMouse, SEntMan.GetCoordinates(TargetCoords).Offset(new Vector2(1.5f + 0.1f * step, 0.1f * (step % 3))));
            });
            await RunTicks(1);
        }

        TestContext.Out.WriteLine(string.Join("\n", log));
        Assert.That(mispredicted, Is.True, "the client's swing never ended ahead of the server's (test setup)");

        await RunTicks(60);
        await Server.WaitAssertion(() =>
        {
            Assert.That(Damage(SEntMan, sMouse), Is.EqualTo(8f).Within(0.01f), "the server's swing should have missed");
            Assert.That(SEntMan.GetComponent<MobStateComponent>(sMouse).CurrentState, Is.EqualTo(MobState.Alive));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(Damage(CEntMan, cMouse), Is.EqualTo(8f).Within(0.01f), "client still shows the missed hit's damage");
                Assert.That(CEntMan.GetComponent<MobStateComponent>(cMouse).CurrentState, Is.EqualTo(MobState.Alive), "client shows the mouse critical");
                Assert.That(CEntMan.GetComponent<StandingStateComponent>(cMouse).Standing, Is.True, "client shows the mouse lying");
                Assert.That(CEntMan.HasComponent<SoftCritStateComponent>(cMouse), Is.False, "client shows the mouse in soft crit");
                var appearance = CEntMan.System<SharedAppearanceSystem>();
                Assert.That(appearance.TryGetData<MobState>(cMouse, MobStateVisuals.State, out var visual), Is.True);
                Assert.That(visual, Is.EqualTo(MobState.Alive), "client draws the mouse critical");
                Assert.That(appearance.TryGetData<RotationState>(cMouse, RotationVisuals.RotationState, out var rot) ? rot : RotationState.Vertical,
                    Is.EqualTo(RotationState.Vertical), "client draws the mouse turned on its side");
                var sprite = CEntMan.GetComponent<SpriteComponent>(cMouse);
                var spriteSys = CEntMan.System<SpriteSystem>();
                Assert.That(spriteSys.LayerMapTryGet((cMouse, sprite), DamageStateVisualLayers.Base, out var layer, false), Is.True);
                Assert.That(sprite[layer].RsiState.Name, Is.EqualTo("mouse-0"), "client sprite shows the crit state");
            });
        });
    }
}

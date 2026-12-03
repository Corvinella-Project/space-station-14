// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Client.Combat;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Atmos.Components;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Melee;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Grit.Combat;

/// <summary>
/// The guard break in a real game flow: the player holds the real block key, a mob punches it through the wind-up
/// until the structure runs out. The player must then really be unable to move or attack for 3 s, and its own
/// client must show the daze.
/// </summary>
public sealed class CombatGuardBreakFlowTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    private async Task PressF(bool down)
    {
        await Client.WaitPost(() =>
        {
            var args = new KeyEventArgs(Keyboard.Key.F, false, false, false, false, false, 0);
            if (down)
                InputManager.KeyDown(args);
            else
                InputManager.KeyUp(args);
        });
        await RunTicks(2);
    }

    private Vector2 SPos() => Transform.GetWorldPosition(SPlayer);

    [Test]
    public async Task GuardBreakReallyStuns()
    {
        var block = SEntMan.System<CombatBlockSystem>();
        var structure = SEntMan.System<CombatStructureSystem>();
        var melee = SEntMan.System<SharedMeleeWeaponSystem>();
        var blocker = SEntMan.System<ActionBlockerSystem>();
        var cBlocker = CEntMan.System<ActionBlockerSystem>();
        EntityUid attacker = default;

        await Server.WaitPost(() =>
        {
            for (var x = -4; x <= 4; x++)
            {
                for (var y = -4; y <= 4; y++)
                {
                    MapSystem.SetTile(MapData.Grid.Owner, MapData.Grid.Comp, new Vector2i(x, y), MapData.Tile.Tile);
                }
            }

            attacker = SEntMan.SpawnEntity("MobHuman", SEntMan.GetCoordinates(TargetCoords));
            SEntMan.RemoveComponent<BarotraumaComponent>(attacker);
            SEntMan.RemoveComponent<BarotraumaComponent>(SPlayer);
            SCombatMode.SetInCombatMode(SPlayer, true);
            SCombatMode.SetInCombatMode(attacker, true);
            Transform.SetLocalRotation(attacker, new Vector2(-1f, 0f).ToWorldAngle());
        });
        await RunTicks(10);

        // Hold the real block key and take punches until the guard breaks.
        await PressF(true);
        var broken = false;
        for (var i = 0; i < 40 && !broken; i++)
        {
            await Server.WaitPost(() =>
            {
                Transform.SetLocalRotation(SPlayer, new Vector2(1f, 0f).ToWorldAngle());
                var weapon = SEntMan.GetComponent<MeleeWeaponComponent>(attacker);
                weapon.NextAttack = TimeSpan.Zero;
                SEntMan.RemoveComponent<CombatAttackCooldownComponent>(attacker);
                melee.AttemptLightAttack(attacker, attacker, weapon, SPlayer);
            });
            await RunSeconds(0.4f);
            await Server.WaitPost(() => broken = SEntMan.GetComponent<CombatStructureComponent>(SPlayer).Broken);
        }

        Assert.That(broken, Is.True, "the guard never broke");
        await PressF(false);

        Vector2 start = default;
        await Server.WaitAssertion(() =>
        {
            Assert.That(structure.GetStructure(SPlayer), Is.LessThan(1f));
            Assert.That(SEntMan.HasComponent<StunnedComponent>(SPlayer), Is.True, "server: no stun after the break");
            Assert.That(blocker.CanMove(SPlayer), Is.False, "server: can move after the break");
            Assert.That(blocker.CanAttack(SPlayer), Is.False, "server: can attack after the break");
            Assert.That(SEntMan.HasComponent<CombatDazedComponent>(SPlayer), Is.True, "server: no daze");
            start = SPos();
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.HasComponent<StunnedComponent>(CPlayer), Is.True, "client: no stun after the break");
            Assert.That(cBlocker.CanMove(CPlayer), Is.False, "client: predicts movement while stunned");
            Assert.That(CEntMan.HasComponent<CombatDazedComponent>(CPlayer), Is.True, "client: no daze");
            Assert.That(Client.ResolveDependency<IOverlayManager>().HasOverlay<CombatDazeOverlay>(), Is.True, "client: daze overlay not shown");
        });

        // Walking does nothing for the rest of the stun.
        await Move(DirectionFlag.South, 1.5f);
        await Server.WaitAssertion(() =>
            Assert.That((SPos() - start).Length(), Is.LessThan(0.05f), "walked while the guard was broken"));

        // ~3 s after the break: free again.
        await RunSeconds(1.9f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<StunnedComponent>(SPlayer), Is.False, "stun far longer than 3 s");
            Assert.That(blocker.CanMove(SPlayer), Is.True);
            start = SPos();
        });
        await Move(DirectionFlag.South, 0.5f);
        await Server.WaitAssertion(() =>
            Assert.That((SPos() - start).Length(), Is.GreaterThan(0.2f), "can't walk after the stun"));
    }
}

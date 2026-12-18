using Robust.Shared.Maths;
using Robust.Shared.Map.Components;
using Content.Shared.Maps;
using System.Numerics;
// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.DamageState;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Server.Ghost.Roles.Components;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Server.Body.Components;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Medical.Healing;
using Content.Shared.Nutrition.Components;
using Content.Shared.Repairable;
using Content.Shared.Stacks;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.Silicons.Borgs.Components;
using Content.Shared.Weapons.Melee;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Server.Player;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Mobs;

[TestFixture]
public sealed class FmekaMobTest
{
    private static readonly EntProtoId FmekaProto = "MobFmeka";
    private static readonly EntProtoId SpawnerProto = "SpawnMobFmeka";
    private static readonly EntProtoId GlassProto = "DrinkGlass";
    private static readonly ProtoId<DamageTypePrototype> BluntDamage = "Blunt";

    [Test]
    public async Task SpawnHandsAccessCombatAndDamageVisuals()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();

        EntityUid fmeka = default;
        EntityUid glass = default;

        await server.WaitAssertion(() =>
        {
            var entMan = server.EntMan;
            var protoMan = server.ProtoMan;
            var handsSys = server.System<SharedHandsSystem>();
            var accessReader = server.System<AccessReaderSystem>();
            var structureSys = server.System<CombatStructureSystem>();
            var dodgeSys = server.System<CombatDodgeSystem>();

            // Both mob and spawner prototypes exist and are tagged with GUardantivoid in suffix
            Assert.That(protoMan.TryIndex(FmekaProto, out var fmekaProto), Is.True);
            Assert.That(fmekaProto!.EditorSuffix, Is.EqualTo("GUardantivoid"));
            Assert.That(protoMan.TryIndex(SpawnerProto, out var spawnerProto), Is.True);
            Assert.That(spawnerProto!.EditorSuffix, Is.EqualTo("GUardantivoid"));

            // Spawning the spawner works without error
            var spawner = entMan.SpawnEntity(SpawnerProto, map.MapCoords);
            Assert.That(entMan.EntityExists(spawner), Is.True);

            // Spawn fmeka directly
            fmeka = entMan.SpawnEntity(FmekaProto, map.MapCoords);
            Assert.That(entMan.EntityExists(fmeka), Is.True);

            // Standalone mob: no inventory slots, not a borg
            Assert.That(entMan.HasComponent<InventoryComponent>(fmeka), Is.False);
            Assert.That(entMan.HasComponent<BorgChassisComponent>(fmeka), Is.False);

            // Two hands that can hold items
            Assert.That(entMan.TryGetComponent<HandsComponent>(fmeka, out var hands), Is.True);
            Assert.That(hands!.Hands.Count, Is.EqualTo(2));
            glass = entMan.SpawnEntity(GlassProto, map.MapCoords);
            Assert.That(handsSys.TryPickupAnyHand(fmeka, glass, checkActionBlocker: false), Is.True);
            Assert.That(handsSys.IsHolding(fmeka, glass, out _), Is.True);

            // Station borg access (AllAccess + Borg)
            Assert.That(entMan.HasComponent<AccessComponent>(fmeka), Is.True);
            var tags = accessReader.FindAccessTags(fmeka);
            Assert.That(tags, Does.Contain(new ProtoId<Content.Shared.Access.AccessLevelPrototype>("Borg")));
            Assert.That(tags, Does.Contain(new ProtoId<Content.Shared.Access.AccessLevelPrototype>("Bar")));
            Assert.That(tags, Does.Contain(new ProtoId<Content.Shared.Access.AccessLevelPrototype>("Command")));

            // Role setup mirroring Pun Pun (GhostRole + GhostTakeoverAvailable), but no NPC AI:
            // with no player inside she stands inactive.
            Assert.That(entMan.TryGetComponent<GhostRoleComponent>(fmeka, out var ghostRole), Is.True);
            Assert.That(ghostRole!.JobProto?.Id, Is.EqualTo("Bartender"));
            Assert.That(entMan.HasComponent<GhostTakeoverAvailableComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<HTNComponent>(fmeka), Is.False, "no HTN AI");
            Assert.That(entMan.HasComponent<NPCRetaliationComponent>(fmeka), Is.False, "no NPC retaliation");

            // IPC-like body
            Assert.That(entMan.TryGetComponent<DamageableComponent>(fmeka, out var dmgable), Is.True);
            Assert.That(dmgable!.DamageContainerID?.Id, Is.EqualTo("SiliconRadiation"));
            Assert.That(entMan.HasComponent<RepairableComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<BloodstreamComponent>(fmeka), Is.False, "no blood");
            Assert.That(entMan.HasComponent<RespiratorComponent>(fmeka), Is.False, "no breathing");
            Assert.That(entMan.HasComponent<HungerComponent>(fmeka), Is.False, "no hunger");
            Assert.That(entMan.HasComponent<ThirstComponent>(fmeka), Is.False, "no thirst");

            // Human-like combat stats & Grit combat components
            Assert.That(entMan.TryGetComponent<PhysicsComponent>(fmeka, out var physics), Is.True);
            Assert.That(physics!.Mass, Is.EqualTo(71.2f).Within(0.1f));
            Assert.That(entMan.HasComponent<MeleeWeaponComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<StaminaComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<DamageableComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<CombatBlockComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<CombatKickComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<CombatMomentumComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<MeleeWindupComponent>(fmeka), Is.True);
            Assert.That(entMan.TryGetComponent<CombatStructureComponent>(fmeka, out var structure), Is.True);
            Assert.That(structureSys.GetMax(fmeka, structure!), Is.EqualTo(100f).Within(0.1f));
            Assert.That(entMan.TryGetComponent<CombatDodgeComponent>(fmeka, out var dodge), Is.True);
            Assert.That(dodgeSys.GetCooldown(fmeka, dodge!).TotalSeconds, Is.EqualTo(1.0).Within(0.01));
        });

        await server.WaitPost(() =>
        {
            // Corvinella - a real player mind (with a user id): only then are fmeka's eyes lit.
            var minds = server.System<Content.Shared.Mind.SharedMindSystem>();
            var mind = minds.CreateMind(pair.Player!.UserId, "fmeka test");
            minds.TransferTo(mind, fmeka);
            var playerMan = server.ResolveDependency<IPlayerManager>();
            playerMan.SetAttachedEntity(pair.Player!, fmeka);
        });

        await pair.RunTicksSync(10);

        // Verify client RSI states & Alive visual layers
        var netFmeka = server.EntMan.GetNetEntity(fmeka);
        await client.WaitAssertion(() =>
        {
            var resCache = client.ResolveDependency<IResourceCache>();
            var rsiRes = resCache.GetResource<RSIResource>("/Textures/_Grit/Mobs/fmeka.rsi");
            foreach (var state in new[] { "alive", "alive-alt", "rest", "crit", "dead", "alive_e", "alive_e_r", "light" })
            {
                Assert.That(rsiRes.RSI.TryGetState(state, out _), Is.True, $"Missing RSI state '{state}'");
            }

            var cEnt = client.EntMan.GetEntity(netFmeka);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(cEnt);
            var baseLayer = sprite.LayerMapGet(DamageStateVisualLayers.Base);
            var eyesLayer = sprite.LayerMapGet(DamageStateVisualLayers.BaseUnshaded);
            Assert.That(sprite[baseLayer].RsiState.Name, Is.EqualTo("alive"));
            Assert.That(sprite[eyesLayer].RsiState.Name, Is.EqualTo("alive_e"));
            Assert.That(sprite[eyesLayer].Visible, Is.True);
        });

        // Damage into Critical -> crit state, unshaded eyes hidden
        await server.WaitAssertion(() =>
        {
            var dmgSys = server.System<DamageableSystem>();
            // With a player inside, the soft crit band (100-150) keeps her alive, so go past 150 into the full crit.
            dmgSys.TryChangeDamage(fmeka, new DamageSpecifier(server.ProtoMan.Index(BluntDamage), 160), ignoreResistances: true);
            Assert.That(server.EntMan.GetComponent<MobStateComponent>(fmeka).CurrentState, Is.EqualTo(MobState.Critical));
        });

        await pair.RunTicksSync(5);

        await client.WaitAssertion(() =>
        {
            var cEnt = client.EntMan.GetEntity(netFmeka);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(cEnt);
            var baseLayer = sprite.LayerMapGet(DamageStateVisualLayers.Base);
            var eyesLayer = sprite.LayerMapGet(DamageStateVisualLayers.BaseUnshaded);
            Assert.That(sprite[baseLayer].RsiState.Name, Is.EqualTo("crit"));
            Assert.That(sprite[eyesLayer].Visible, Is.False);
        });

        // Damage into Dead -> dead state, unshaded eyes hidden
        await server.WaitAssertion(() =>
        {
            var dmgSys = server.System<DamageableSystem>();
            dmgSys.TryChangeDamage(fmeka, new DamageSpecifier(server.ProtoMan.Index(BluntDamage), 110), ignoreResistances: true);
            Assert.That(server.EntMan.GetComponent<MobStateComponent>(fmeka).CurrentState, Is.EqualTo(MobState.Dead));
        });

        await pair.RunTicksSync(5);

        await client.WaitAssertion(() =>
        {
            var cEnt = client.EntMan.GetEntity(netFmeka);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(cEnt);
            var baseLayer = sprite.LayerMapGet(DamageStateVisualLayers.Base);
            var eyesLayer = sprite.LayerMapGet(DamageStateVisualLayers.BaseUnshaded);
            Assert.That(sprite[baseLayer].RsiState.Name, Is.EqualTo("dead"));
            Assert.That(sprite[eyesLayer].Visible, Is.False);
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task IpcRepairWelderAndCableButNotMedkits()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        // Station floor (not subfloor): on plating a cable coil places a cable under the clicked tile
        // instead of repairing, which is normal cable behaviour, not specific to fmeka.
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        await server.WaitPost(() =>
        {
            var tileDef = (ContentTileDefinition) server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"];
            var mapSys = server.System<SharedMapSystem>();
            for (var x = -3; x <= 3; x++)
            for (var y = -3; y <= 3; y++)
                mapSys.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), new Tile(tileDef.TileId));
        });

        EntityUid fmeka = default;
        EntityUid user = default;
        var damageable = server.System<DamageableSystem>();
        var mobState = server.System<MobStateSystem>();

        FixedPoint2 Total() => entMan.GetComponent<DamageableComponent>(fmeka).TotalDamage;
        FixedPoint2 Of(string type) => entMan.GetComponent<DamageableComponent>(fmeka).Damage.DamageDict.TryGetValue(type, out var v) ? v : 0;

        async Task UseOn(string itemProto)
        {
            EntityUid item = default;
            await server.WaitPost(() =>
            {
                item = entMan.SpawnEntity(itemProto, entMan.GetComponent<TransformComponent>(user).Coordinates);
                Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(user, item, checkActionBlocker: false), Is.True, $"user picks up {itemProto}");
                if (itemProto == "Welder")
                    server.System<ItemToggleSystem>().TryActivate(item, user);
            });
            await pair.RunTicksSync(2);

            await server.WaitPost(() =>
            {
                var coords = entMan.GetComponent<TransformComponent>(fmeka).Coordinates;
                // Real interaction path (InteractUsing -> BeforeRangedInteract -> AfterInteract on the used item).
                server.System<SharedInteractionSystem>().InteractUsing(user, item, fmeka, coords);
            });
            // Repairs/heals use do-afters (welder 3 s); let them finish.
            await pair.RunTicksSync(30 * 8);
            await server.WaitPost(() =>
            {
                entMan.DeleteEntity(item);
            });
        }

        await server.WaitPost(() =>
        {
            fmeka = entMan.SpawnEntity(FmekaProto, map.GridCoords);
            user = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(1f, 0f)));
        });
        await pair.RunTicksSync(5);

        // Brute damage: medkit (brutepack, Biological only) does nothing, welder repairs.
        await server.WaitPost(() =>
        {
            damageable.TryChangeDamage(fmeka, new DamageSpecifier(server.ProtoMan.Index(BluntDamage), 40), ignoreResistances: true);
        });
        FixedPoint2 bruteBefore = FixedPoint2.Zero;
        await server.WaitPost(() => { bruteBefore = Of("Blunt"); });
        Assert.That(bruteBefore, Is.GreaterThan(FixedPoint2.Zero));

        await UseOn("Brutepack");
        FixedPoint2 bruteAfterMedkit = FixedPoint2.Zero;
        await server.WaitPost(() => { bruteAfterMedkit = Of("Blunt"); });
        Assert.That(bruteAfterMedkit, Is.EqualTo(bruteBefore), "brutepack must not repair an IPC-like body");

        await UseOn("Welder");
        FixedPoint2 bruteAfterWelder = FixedPoint2.Zero;
        await server.WaitPost(() => { bruteAfterWelder = Of("Blunt"); });
        Assert.That(bruteAfterWelder, Is.LessThan(bruteAfterMedkit), "lit welder repairs Brute");

        // Burn damage: ointment does nothing, cable coil repairs.
        await server.WaitPost(() =>
        {
            damageable.TryChangeDamage(fmeka, new DamageSpecifier(server.ProtoMan.Index<DamageTypePrototype>("Heat"), 20), ignoreResistances: true);
        });
        FixedPoint2 burnBefore = FixedPoint2.Zero;
        await server.WaitPost(() => { burnBefore = Of("Heat"); });
        Assert.That(burnBefore, Is.GreaterThan(FixedPoint2.Zero));

        await UseOn("Ointment");
        FixedPoint2 burnAfterOintment = FixedPoint2.Zero;
        await server.WaitPost(() => { burnAfterOintment = Of("Heat"); });
        Assert.That(burnAfterOintment, Is.EqualTo(burnBefore), "ointment must not repair an IPC-like body");

        await UseOn("CableApcStack10");
        FixedPoint2 burnAfterCable = FixedPoint2.Zero;
        await server.WaitPost(() => { burnAfterCable = Of("Heat"); });
        Assert.That(burnAfterCable, Is.LessThan(burnAfterOintment), "cable coil repairs Heat");

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EyesFollowPlayerEmpStunsAndSoundActionsGranted()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var entMan = server.EntMan;
        // The generated test grid has no gravity, and knockdowns are cancelled while weightless.
        await server.WaitPost(() =>
        {
            var gravity = entMan.EnsureComponent<Content.Shared.Gravity.GravityComponent>(map.Grid.Owner);
            server.System<Content.Server.Gravity.GravitySystem>().EnableGravity(map.Grid.Owner, gravity);
        });
        await pair.RunTicksSync(5);

        EntityUid fmeka = default;
        await server.WaitPost(() =>
        {
            fmeka = entMan.SpawnEntity(FmekaProto, map.MapCoords);
        });
        await pair.RunTicksSync(10);
        var netFmeka = entMan.GetNetEntity(fmeka);

        bool EyesVisible()
        {
            var cEnt = client.EntMan.GetEntity(netFmeka);
            var sprite = client.EntMan.GetComponent<SpriteComponent>(cEnt);
            return sprite[sprite.LayerMapGet(DamageStateVisualLayers.BaseUnshaded)].Visible;
        }

        // Freshly spawned, nobody inside: eyes off.
        await client.WaitAssertion(() =>
        {
            Assert.That(EyesVisible(), Is.False, "eyes are off when fmeka has no player");
        });

        // A player takes over (mind with a user id): eyes on.
        EntityUid mind = default;
        await server.WaitPost(() =>
        {
            var minds = server.System<Content.Shared.Mind.SharedMindSystem>();
            var m = minds.CreateMind(pair.Player!.UserId, "fmeka test");
            mind = m.Owner;
            minds.TransferTo(mind, fmeka);
            server.ResolveDependency<IPlayerManager>().SetAttachedEntity(pair.Player!, fmeka);
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<Content.Shared.Mind.SharedMindSystem>().TryGetMind(fmeka, out _, out var mc) && mc!.UserId != null,
                Is.True, "fmeka has a player mind");
        });
        await client.WaitAssertion(() =>
        {
            Assert.That(EyesVisible(), Is.True, "eyes light up when a player takes control");
        });

        // Both sound actions are granted.
        EntityUid meow = default;
        EntityUid nyaa = default;
        await server.WaitAssertion(() =>
        {
            var actions = server.System<Content.Shared.Actions.SharedActionsSystem>();
            Assert.That(actions.TryGetActionById(fmeka, "ActionFmekaMeow", out var meowAction), Is.True, "Meow action granted");
            Assert.That(actions.TryGetActionById(fmeka, "ActionFmekaNyaa", out var nyaaAction), Is.True, "Nyaa action granted");
            meow = meowAction!.Value.Owner;
            nyaa = nyaaAction!.Value.Owner;
            Assert.That(entMan.GetComponent<Content.Shared.Actions.Components.ActionComponent>(meow).UseDelay,
                Is.EqualTo(TimeSpan.FromSeconds(2.5)));
        });

        // Using the actions works (sound + popup) and does not throw.
        await server.WaitPost(() =>
        {
            var actions = server.System<Content.Shared.Actions.SharedActionsSystem>();
            actions.PerformAction(fmeka, (meow, entMan.GetComponent<Content.Shared.Actions.Components.ActionComponent>(meow)));
            actions.PerformAction(fmeka, (nyaa, entMan.GetComponent<Content.Shared.Actions.Components.ActionComponent>(nyaa)));
        });
        await pair.RunTicksSync(5);

        // EMP: knocked down and stunned for about 5 s.
        var timing = server.ResolveDependency<Robust.Shared.Timing.IGameTiming>();
        await server.WaitAssertion(() =>
        {
            var standing = server.System<Content.Shared.Standing.StandingStateSystem>();
            Assert.That(standing.IsDown(fmeka), Is.False, "standing before EMP");
            server.System<Content.Server.Emp.EmpSystem>().DoEmpEffects(fmeka, 1000f, TimeSpan.FromSeconds(10));
        });
        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            var standing = server.System<Content.Shared.Standing.StandingStateSystem>();
            var status = server.System<Content.Shared.StatusEffectNew.StatusEffectsSystem>();
            Assert.That(standing.IsDown(fmeka), Is.True, "EMP knocks fmeka down");
            Assert.That(entMan.HasComponent<Content.Shared.Stunnable.KnockedDownComponent>(fmeka), Is.True);
            Assert.That(status.HasStatusEffect(fmeka, Content.Shared.Stunnable.SharedStunSystem.StunId), Is.True, "EMP stuns fmeka");
            Assert.That(status.TryGetTime(fmeka, Content.Shared.Stunnable.SharedStunSystem.StunId, out var stunTime), Is.True);
            var stunLeft = (stunTime.EndEffectTime!.Value - timing.CurTime).TotalSeconds;
            Assert.That(stunLeft, Is.EqualTo(5.0).Within(0.5), "stun lasts about 5 s");
            var knocked = entMan.GetComponent<Content.Shared.Stunnable.KnockedDownComponent>(fmeka);
            var downLeft = (knocked.NextUpdate - timing.CurTime).TotalSeconds;
            Assert.That(downLeft, Is.EqualTo(5.0).Within(0.5), "knockdown lasts about 5 s");
        });

        // After ~5 s she is up and no longer stunned.
        await pair.RunTicksSync(30 * 6);
        await server.WaitAssertion(() =>
        {
            var status = server.System<Content.Shared.StatusEffectNew.StatusEffectsSystem>();
            Assert.That(status.HasStatusEffect(fmeka, Content.Shared.Stunnable.SharedStunSystem.StunId), Is.False, "stun over after 5 s");
            var kd = entMan.GetComponentOrNull<Content.Shared.Stunnable.KnockedDownComponent>(fmeka);
            Assert.That(kd == null || kd.NextUpdate <= timing.CurTime, Is.True,
                "knockdown timer is over after about 5 s");
        });

        // The player leaves: eyes off again.
        await server.WaitPost(() =>
        {
            server.System<Content.Shared.Mind.SharedMindSystem>().TransferTo(mind, null, createGhost: false);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            Assert.That(EyesVisible(), Is.False, "eyes go off when the player leaves");
        });

        await pair.CleanReturnAsync();
    }

}

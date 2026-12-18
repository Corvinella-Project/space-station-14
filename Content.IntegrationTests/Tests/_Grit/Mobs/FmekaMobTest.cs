// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Client.DamageState;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Server.Ghost.Roles.Components;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Silicons.Borgs.Components;
using Content.Shared.Weapons.Melee;
using Robust.Client.GameObjects;
using Robust.Client.ResourceManagement;
using Robust.Shared.GameObjects;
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

            // Role setup mirroring Pun Pun (GhostRole + GhostTakeoverAvailable + HTN + Retaliation)
            Assert.That(entMan.TryGetComponent<GhostRoleComponent>(fmeka, out var ghostRole), Is.True);
            Assert.That(ghostRole!.JobProto?.Id, Is.EqualTo("Bartender"));
            Assert.That(entMan.HasComponent<GhostTakeoverAvailableComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<HTNComponent>(fmeka), Is.True);
            Assert.That(entMan.HasComponent<NPCRetaliationComponent>(fmeka), Is.True);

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
            dmgSys.TryChangeDamage(fmeka, new DamageSpecifier(server.ProtoMan.Index(BluntDamage), 110), ignoreResistances: true);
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
}

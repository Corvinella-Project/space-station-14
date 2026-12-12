// SPDX-License-Identifier: AGPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Gravity;
using Content.Shared._Grit.GunPushback;
using Content.Shared._Grit.Weapons;
using Content.Shared.Damage.Components;
using Content.Shared.Lathe;
using Content.Shared.Materials;
using Content.Shared.Research.Prototypes;
using Content.Goobstation.Maths.FixedPoint;
using Content.Shared.Gravity;
using Content.Shared.Projectiles;
using Content.Shared.Standing;
using Content.Client.Popups;
using Content.Client.Verbs;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Input;
using Robust.Shared.Input;
using Content.Shared.Verbs;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Containers;
using Robust.Shared.Localization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Grit.Weapons;

/// <summary>
/// The Dominator («доминатор»): a 6 gauge break-action sawn-off with its own break action (<see cref="BreakActionComponent"/>).
/// Fires only while wielded, holds two shells and takes 6 gauge shells only. Fire rate 0.4.
/// The 6 gauge buckshot is 30 pellets of 1.85 Piercing + 1.85 Slash + 1.85 Blunt + 5 Structural,
/// every pellet in its own independent random direction inside a 34 degree cone (not an even fan).
/// Every shot pushes the shooter about a tile back, smoothly and without a knockdown.
/// </summary>
public sealed class HeavySawnOffTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman"; // two hands, needed to wield

    private const string Gun = "GritWeaponShotgunDominator";
    private const string GunEmpty = "GritWeaponShotgunDominatorEmpty";
    private const string Shell6 = "GritShellShotgun6Gauge";
    private const string Shell12 = "ShellShotgun";
    private const string Shell8 = "ShellShotgunHighCaliber";

    [Test]
    public async Task FiresOnlyWhenWielded()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();

        await AddAtmosphere();
        var urist = await SpawnTarget("MobHuman");
        var damage = Comp<DamageableComponent>(urist);

        var gunNet = await PlaceInHands(Gun);
        var gunEnt = ToServer(gunNet);
        await Pair.RunSeconds(2f); // pick-up cooldown

        Assert.That(HasComp<GunRequiresWieldComponent>(gunNet));
        var wield = Comp<WieldableComponent>(gunNet);
        Assert.That(wield.Wielded, Is.False);
        Assert.That(gunSystem.GetAmmoCount(gunEnt), Is.EqualTo(2));

        await AttemptShoot(urist, false);
        Assert.That(gunSystem.GetAmmoCount(gunEnt), Is.EqualTo(2), "fired one-handed");
        Assert.That(damage.TotalDamage.Value, Is.EqualTo(0), "fired one-handed");

        await Wield(gunNet);
        await Pair.RunSeconds(3f); // fire rate 0.4: one shot per 2.5 s, let the cooldown from picking up and wielding pass

        await AttemptShoot(urist);
        Assert.That(gunSystem.GetAmmoCount(gunEnt), Is.EqualTo(1), "a wielded shot must spend one shell");
        Assert.That(damage.TotalDamage.Value, Is.GreaterThan(0), "the wielded shot did no damage");
    }

    private async Task Wield(NetEntity gunNet)
    {
        await Server.WaitPost(() =>
            Server.System<SharedWieldableSystem>().TryWield(ToServer(gunNet), Comp<WieldableComponent>(gunNet), SPlayer));
        Assert.That(Comp<WieldableComponent>(gunNet).Wielded, Is.True, "failed to wield");
    }

    private bool IsOpen(NetEntity gunNet) => Comp<BreakActionComponent>(gunNet).Open;

    private ILocalizationManager Loc => Server.ResolveDependency<ILocalizationManager>();

    private string L(string key) => Loc.GetString(key);

    /// <summary>The context menu entries of the gun for the player, by their visible text.</summary>
    private Dictionary<string, Verb> MenuVerbs(NetEntity gunNet)
    {
        var verbs = new Dictionary<string, Verb>();
        Server.WaitPost(() =>
        {
            var verbsSystem = Server.System<SharedVerbSystem>();
            var all = verbsSystem.GetLocalVerbs(ToServer(gunNet), SPlayer, new List<Type> { typeof(InteractionVerb), typeof(AlternativeVerb) });
            foreach (var verb in all)
            {
                if (verb.Text != null)
                    verbs[verb.Text] = verb;
            }
        }).Wait();
        return verbs;
    }

    /// <summary>Alt-click on the gun: runs the highest priority alternative verb, like the game does.</summary>
    private async Task AltClick(NetEntity gunNet)
    {
        await Server.WaitPost(() =>
        {
            var gun = ToServer(gunNet);
            Assert.That(InteractSys.AltInteract(SPlayer, gun), Is.True, "alt-use found no alternative verb");
        });
        await RunTicks(2);
    }

    private async Task RunVerb(NetEntity gunNet, string key)
    {
        var text = Loc.GetString(key);
        var menu = MenuVerbs(gunNet);
        Assert.That(menu, Does.ContainKey(text), $"the context menu has no «{text}»");
        await Server.WaitPost(() => Server.System<SharedVerbSystem>().ExecuteVerb(menu[text], SPlayer, ToServer(gunNet)));
        await RunTicks(2);
    }

    private const string VerbBreak = "grit-break-action-verb-open";
    private const string VerbClose = "grit-break-action-verb-close";
    private const string VerbUnload = "grit-break-action-verb-unload";

    private int Popups()
    {
        var popups = Client.System<PopupSystem>();
        return popups.WorldLabels.Sum(l => l.Repeats) + popups.CursorLabels.Sum(l => l.Repeats);
    }

    /// <summary>The context menu breaks the gun open and closes it again, and has only the entry that fits the state.</summary>
    [Test]
    public async Task ContextMenuBreaksTheGunOpenAndClosesIt()
    {
        var gunNet = await PlaceInHands(Gun);
        Assert.That(IsOpen(gunNet), Is.False, "the loaded Dominator must spawn closed");

        var menu = MenuVerbs(gunNet);
        Assert.That(menu.Keys, Does.Contain(L(VerbBreak)));
        Assert.That(menu.Keys, Does.Not.Contain(L(VerbClose)));
        Assert.That(menu.Keys, Does.Not.Contain(L(VerbUnload)), "taking shells out is for an open gun");

        await RunVerb(gunNet, VerbBreak);
        Assert.That(IsOpen(gunNet), Is.True);
        menu = MenuVerbs(gunNet);
        Assert.That(menu.Keys, Does.Contain(L(VerbClose)));
        Assert.That(menu.Keys, Does.Not.Contain(L(VerbBreak)));
        Assert.That(menu.Keys, Does.Contain(L(VerbUnload)));

        // the open breech sprite follows the state
        Assert.That(SEntMan.System<SharedAppearanceSystem>().TryGetData<bool>(ToServer(gunNet), BreakActionVisuals.Open, out var open) && open,
            "the appearance must say the gun is open");

        await RunVerb(gunNet, VerbClose);
        Assert.That(IsOpen(gunNet), Is.False);
        Assert.That(SEntMan.System<SharedAppearanceSystem>().TryGetData<bool>(ToServer(gunNet), BreakActionVisuals.Open, out open) && !open,
            "the appearance must say the gun is closed");

        // the verbs are short, in both languages (read from the .ftl files: switching the localisation culture breaks other tests)
        var expected = new Dictionary<string, string[]>
        {
            ["en-US"] = ["Break open", "Close barrels", "Take out shells"],
            ["ru-RU"] = ["Переломить ствол", "Закрыть ствол", "Достать патроны"],
        };
        var keys = new[] { VerbBreak, VerbClose, VerbUnload };
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Resources", "Locale")))
            dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "repository root not found");
        foreach (var (lang, words) in expected)
        {
            var lines = File.ReadAllLines(Path.Combine(dir!.FullName, "Resources", "Locale", lang, "_Grit", "weapons", "heavy-sawnoff.ftl"));
            for (var i = 0; i < keys.Length; i++)
            {
                var line = lines.FirstOrDefault(l => l.StartsWith(keys[i] + " ="));
                Assert.That(line?.Split("=", 2)[1].Trim(), Is.EqualTo(words[i]), $"{lang}: {keys[i]}");
            }
        }
    }

    /// <summary>Closed: Z wields the gun as usual. Open: Z closes the barrels.</summary>
    [Test]
    public async Task UsingTheGunInHandWieldsItWhenClosedAndClosesItWhenOpen()
    {
        var gunNet = await PlaceInHands(Gun);
        var wield = Comp<WieldableComponent>(gunNet);
        await Pair.RunSeconds(2f); // pick-up cooldown

        Assert.That(IsOpen(gunNet), Is.False);
        Assert.That(wield.Wielded, Is.False);
        await UseInHand();
        Assert.That(wield.Wielded, Is.True, "Z on the closed gun must wield it");
        Assert.That(IsOpen(gunNet), Is.False, "Z on the closed gun broke it open");

        // open: Z closes, and the gun stays wielded
        await RunVerb(gunNet, VerbBreak);
        Assert.That(IsOpen(gunNet), Is.True);
        await UseInHand();
        Assert.That(IsOpen(gunNet), Is.False, "Z on the open gun must close it");
        Assert.That(wield.Wielded, Is.True, "Z unwielded the gun");

        // open and not wielded: Z still only closes it
        await Server.WaitPost(() => Server.System<SharedWieldableSystem>().TryUnwield(ToServer(gunNet), wield, SPlayer));
        Assert.That(wield.Wielded, Is.False);
        await RunVerb(gunNet, VerbBreak);
        await UseInHand();
        Assert.That(IsOpen(gunNet), Is.False, "Z on the open gun must close it");
        Assert.That(wield.Wielded, Is.False, "Z on the open gun wielded it");
    }

    /// <summary>Alt-click (alternative use) toggles the barrels open and closed.</summary>
    [Test]
    public async Task AltClickTogglesTheBarrels()
    {
        var gunNet = await PlaceInHands(Gun);
        await Pair.RunSeconds(2f);

        Assert.That(IsOpen(gunNet), Is.False);
        await AltClick(gunNet);
        Assert.That(IsOpen(gunNet), Is.True, "alt-click did not break the gun open");
        await AltClick(gunNet);
        Assert.That(IsOpen(gunNet), Is.False, "the second alt-click did not close it");
    }

    /// <summary>Capacity 2, 6 gauge only, and shells go in only while the gun is broken open; a closed gun silently takes nothing.</summary>
    [Test]
    public async Task TakesTwoSixGaugeShellsOnlyWhileBrokenOpen()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();

        var gunNet = await SpawnTarget(GunEmpty);
        var gun = ToServer(gunNet);
        Assert.That(IsOpen(gunNet), Is.True, "the empty gun starts broken open");
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0));

        // wrong calibers never go in, even while open
        await InteractUsing(Shell12);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "a 12 gauge shell went in");
        await InteractUsing(Shell8);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "an 8 gauge shell went in");

        // closed: nothing goes in
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((gun, Comp<BreakActionComponent>(gunNet)), false));
        await InteractUsing(Shell6);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "a shell went into a closed gun");

        // open: two go in, a third does not
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((gun, Comp<BreakActionComponent>(gunNet)), true));
        await InteractUsing(Shell6);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(1), "the first shell did not go into the open gun");
        await InteractUsing(Shell6);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "the second shell did not go into the open gun");
        await InteractUsing(Shell6);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "a third shell fits");

        // a full gun closed on top of that still takes nothing
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((gun, Comp<BreakActionComponent>(gunNet)), false));
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2));

        // and 6 gauge does not fit a 12 gauge gun
        await Server.WaitAssertion(() =>
        {
            var dbl = SEntMan.SpawnEntity("WeaponShotgunSawnEmpty", MapCoordinates.Nullspace);
            var dblBallistic = SEntMan.GetComponent<BallisticAmmoProviderComponent>(dbl);
            var shell = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            Assert.That(gunSystem.CanInsertBallistic((dbl, dblBallistic), shell), Is.False, "6 gauge fits a 12 gauge gun");
            SEntMan.DeleteEntity(dbl);
            SEntMan.DeleteEntity(shell);
        });
    }

    /// <summary>Loaded and closed from the start; fires wielded and closed, and not at all while broken open.</summary>
    [Test]
    public async Task CantFireWhileBrokenOpenAndFiresBothShellsOnceClosed()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();

        await AddAtmosphere();
        var urist = await SpawnTarget("MobHuman");
        var gunNet = await PlaceInHands(Gun);
        var gun = ToServer(gunNet);
        Assert.That(IsOpen(gunNet), Is.False, "the loaded Dominator must spawn closed");
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "the Dominator must spawn with two shells");

        await Pair.RunSeconds(2f); // pick-up cooldown
        await Wield(gunNet);
        await Pair.RunSeconds(3f);

        // broken open: no shot, the shells stay
        await RunVerb(gunNet, VerbBreak);
        await Pair.RunSeconds(3f);
        await AttemptShoot(urist, false);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "fired with the barrels broken open");

        // closed again: both shells fire, one after the other
        await RunVerb(gunNet, VerbClose);
        await Pair.RunSeconds(3f);
        await AttemptShoot(urist);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(1), "the first shot must spend one shell");
        await Pair.RunSeconds(3f);
        await AttemptShoot(urist);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "the second shot must spend the other shell");
    }

    /// <summary>Opening and closing never drops a live shell; a fired casing left in the barrels is thrown out.</summary>
    [Test]
    public async Task BreakingOpenKeepsLiveShellsAndThrowsOutSpentOnes()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();
        var container = SEntMan.System<SharedContainerSystem>();

        var gunNet = await PlaceInHands(Gun);
        var gun = ToServer(gunNet);
        var ballistic = SEntMan.GetComponent<BallisticAmmoProviderComponent>(gun);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2));

        // two live shells survive opening and closing, again and again
        for (var i = 0; i < 3; i++)
        {
            await RunVerb(gunNet, VerbBreak);
            Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "breaking the gun open lost a live shell");
            await RunVerb(gunNet, VerbClose);
            Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "closing the gun lost a live shell");
        }
        await AltClick(gunNet);
        Assert.That(IsOpen(gunNet), Is.True);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "alt-click lost a live shell");
        await UseInHand(); // closes the open gun
        Assert.That(IsOpen(gunNet), Is.False);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(2), "Z lost a live shell");

        // an empty open gun with one live shell and one fired casing in it
        var emptyNet = await SpawnTarget(GunEmpty);
        var empty = ToServer(emptyNet);
        var emptyBallistic = SEntMan.GetComponent<BallisticAmmoProviderComponent>(empty);
        EntityUid live = default, spent = default;
        await Server.WaitPost(() =>
        {
            live = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            spent = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            var spentComp = SEntMan.GetComponent<CartridgeAmmoComponent>(spent);
            spentComp.Spent = true;
            SEntMan.Dirty(spent, spentComp); // the client must know it is a fired casing
            Assert.That(gunSystem.TryBallisticInsert((empty, emptyBallistic), live, null), Is.True);
            Assert.That(gunSystem.TryBallisticInsert((empty, emptyBallistic), spent, null), Is.True);
        });
        Assert.That(emptyBallistic.Entities, Has.Count.EqualTo(2));

        // closing it throws the casing out and keeps the live shell
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((empty, Comp<BreakActionComponent>(emptyNet)), false));
        await Server.WaitAssertion(() =>
        {
            Assert.That(emptyBallistic.Entities, Is.EqualTo(new[] { live }), "only the live shell stays in the gun");
            Assert.That(container.IsEntityInContainer(spent), Is.False, "the fired casing stayed in the gun");
            Assert.That(SEntMan.Deleted(spent), Is.False);
        });

        // breaking it open again keeps the live shell
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((empty, Comp<BreakActionComponent>(emptyNet)), true));
        await Server.WaitAssertion(() =>
        {
            Assert.That(emptyBallistic.Entities, Is.EqualTo(new[] { live }));
            Assert.That(container.IsEntityInContainer(live), Is.True, "breaking the gun open dropped the live shell");
        });

        // a fired casing in the barrels of an open gun comes out when the gun is opened from closed
        EntityUid spent2 = default;
        await Server.WaitPost(() =>
        {
            Server.System<BreakActionSystem>().SetOpen((empty, Comp<BreakActionComponent>(emptyNet)), false);
            Server.System<BreakActionSystem>().SetOpen((empty, Comp<BreakActionComponent>(emptyNet)), true);
            spent2 = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            SEntMan.GetComponent<CartridgeAmmoComponent>(spent2).Spent = true;
            Assert.That(gunSystem.TryBallisticInsert((empty, emptyBallistic), spent2, null), Is.True);
        });
        await Server.WaitPost(() => Server.System<BreakActionSystem>().SetOpen((empty, Comp<BreakActionComponent>(emptyNet)), false));
        Assert.That(container.IsEntityInContainer(spent2), Is.False);
        Assert.That(emptyBallistic.Entities, Is.EqualTo(new[] { live }));
    }

    /// <summary>The take-out verb: only while open, gives the live shells (into the hand, the rest on the floor).</summary>
    [Test]
    public async Task TakeOutVerbGivesTheShellsBack()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();

        var gunNet = await PlaceInHands(Gun);
        var gun = ToServer(gunNet);
        Assert.That(MenuVerbs(gunNet).Keys, Does.Not.Contain(L(VerbUnload)), "closed: no take-out entry");

        await RunVerb(gunNet, VerbBreak);
        var unload = MenuVerbs(gunNet)[L(VerbUnload)];
        Assert.That(unload.Disabled, Is.False);

        await RunVerb(gunNet, VerbUnload);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "the shells stayed in the gun");
        Assert.That(IsOpen(gunNet), Is.True, "taking the shells out closed the gun");

        var held = 0;
        var loose = 0;
        await Server.WaitAssertion(() =>
        {
            var query = SEntMan.EntityQueryEnumerator<CartridgeAmmoComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out _, out var meta))
            {
                if (meta.EntityPrototype?.ID != Shell6)
                    continue;
                if (Server.System<SharedContainerSystem>().TryGetContainingContainer(uid, out var holder) && holder.Owner == SPlayer)
                    held++;
                else if (!Server.System<SharedContainerSystem>().IsEntityInContainer(uid))
                    loose++;
            }
        });
        Assert.That(held + loose, Is.EqualTo(2), $"two shells must come out (in hand {held}, on the floor {loose})");
        Assert.That(held, Is.GreaterThanOrEqualTo(1), "a shell must go into the free hand");

        // nothing left: the entry is there but greyed out
        Assert.That(MenuVerbs(gunNet)[L(VerbUnload)].Disabled, Is.True);
    }

    /// <summary>Nothing the gun does with its barrels is ever said to the player: no popup on the client.</summary>
    [Test]
    public async Task BreakingAndFiringSayNothing()
    {
        await AddAtmosphere();
        var urist = await SpawnTarget("MobHuman");
        var gunNet = await PlaceInHands(Gun);
        await Pair.RunSeconds(2f);
        await Wield(gunNet);
        await Pair.RunSeconds(3f);
        await RunTicks(5);
        var before = Popups();

        await RunVerb(gunNet, VerbBreak);
        await AttemptShoot(urist, false); // no generic «bolt not closed» or the like
        await UseInHand(); // closes the open gun
        await AltClick(gunNet); // opens
        await RunVerb(gunNet, VerbUnload);
        await RunVerb(gunNet, VerbClose);

        await RunTicks(10);
        Assert.That(Popups(), Is.EqualTo(before), "the break action put a popup on the screen");
    }

    [Test]
    public async Task LoadingSaysNothing()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();

        var gunNet = await SpawnTarget(GunEmpty);
        var gun = ToServer(gunNet);
        await RunTicks(5);
        var before = Popups();

        var breakAction = Server.System<BreakActionSystem>();
        await Server.WaitPost(() => breakAction.SetOpen((gun, Comp<BreakActionComponent>(gunNet)), false));
        await InteractUsing(Shell6); // closed: silently nothing
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0));

        await Server.WaitPost(() => breakAction.SetOpen((gun, Comp<BreakActionComponent>(gunNet)), true));
        await InteractUsing(Shell6); // open: in, with only the insert sound
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(1));

        await RunTicks(10);
        Assert.That(Popups(), Is.EqualTo(before), "loading the break action put a popup on the screen");
    }

    private static readonly System.Reflection.FieldInfo FileNameField =
        typeof(Robust.Shared.Audio.Components.AudioComponent).GetField(nameof(Robust.Shared.Audio.Components.AudioComponent.FileName))!;

    /// <summary>Client-side sounds whose file name contains one of <paramref name="parts"/>.</summary>
    private int Sounds(params string[] parts)
    {
        var count = 0;
        var query = CEntMan.EntityQueryEnumerator<Robust.Shared.Audio.Components.AudioComponent>();
        while (query.MoveNext(out _, out var audio))
        {
            // FileName is closed to other assemblies by the access analyser, so it is read by reflection.
            var file = (string?) FileNameField.GetValue(audio) ?? "";
            if (parts.Any(file.Contains))
                count++;
        }
        return count;
    }

    private int BoltSounds() => Sounds("rifle_bolt_open", "rifle_bolt_closed");

    /// <summary>Fired casings thrown out when the barrels are broken open play their eject sound, once, and the take-out
    /// verb plays its own sound once.</summary>
    [Test]
    public async Task SpentCasingEjectAndTakeOutPlayOneSoundEach()
    {
        var gunSystem = SEntMan.System<SharedGunSystem>();
        // the empty gun starts broken open: put one live shell and one fired casing in it, then close it
        var gunNet = await PlaceInHands(GunEmpty);
        var gun = ToServer(gunNet);
        var ballistic = SEntMan.GetComponent<BallisticAmmoProviderComponent>(gun);
        var breakAction = Server.System<BreakActionSystem>();
        await Pair.RunSeconds(2f);
        await Server.WaitPost(() =>
        {
            var live = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            var spent = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            var spentComp = SEntMan.GetComponent<CartridgeAmmoComponent>(spent);
            spentComp.Spent = true;
            SEntMan.Dirty(spent, spentComp); // the client must know it is a fired casing
            Assert.That(gunSystem.TryBallisticInsert((gun, ballistic), live, null), Is.True);
            Assert.That(gunSystem.TryBallisticInsert((gun, ballistic), spent, null), Is.True);
            breakAction.SetOpen((gun, Comp<BreakActionComponent>(gunNet)), false);
        });
        await RunTicks(20);
        // closing threw the casing out; slip a new fired casing into the closed barrels, as a shot would leave it there
        await Server.WaitPost(() =>
        {
            var spent = SEntMan.SpawnEntity(Shell6, MapCoordinates.Nullspace);
            var spentComp = SEntMan.GetComponent<CartridgeAmmoComponent>(spent);
            spentComp.Spent = true;
            SEntMan.Dirty(spent, spentComp); // the client must know it is a fired casing
            Assert.That(gunSystem.TryBallisticInsert((gun, ballistic), spent, null), Is.True);
        });
        Assert.That(IsOpen(gunNet), Is.False);
        await RunTicks(20);

        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(gun).Coordinates);
        var beforeBolt = BoltSounds();
        var beforeCasing = Sounds("shotgun_fall", "casing_fall");
        await SetKey(ContentKeyFunctions.AltActivateItemInWorld, BoundKeyState.Down, coords, gunNet);
        await SetKey(ContentKeyFunctions.AltActivateItemInWorld, BoundKeyState.Up, coords, gunNet);
        await RunTicks(3);
        Assert.That(IsOpen(gunNet), Is.True, "the alt-click did not break the gun open");
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(1), "the fired casing was not thrown out");
        var casing = Sounds("shotgun_fall", "casing_fall") - beforeCasing;
        var bolt = BoltSounds() - beforeBolt;
        TestContext.Out.WriteLine($"SPENT EJECT casing sounds {casing}, bolt sounds {bolt}");
        Assert.That(casing, Is.EqualTo(1), "the fired casing did not play its eject sound exactly once");
        Assert.That(bolt, Is.EqualTo(1), "breaking open did not play the bolt sound exactly once");

        // take-out verb: one sound
        var text = L(VerbUnload);
        Verb? verb = null;
        await Client.WaitPost(() =>
        {
            foreach (var v in CEntMan.System<SharedVerbSystem>().GetLocalVerbs(CEntMan.GetEntity(gunNet), CPlayer, typeof(InteractionVerb)))
            {
                if (v.Text == text)
                    verb = v;
            }
        });
        Assert.That(verb, Is.Not.Null);
        var beforeTake = Sounds("shotgun_insert");
        await Client.WaitPost(() => CEntMan.System<VerbSystem>().ExecuteVerb(CEntMan.GetEntity(gunNet), verb!));
        await RunTicks(3);
        Assert.That(gunSystem.GetAmmoCount(gun), Is.EqualTo(0), "the shell was not taken out");
        var take = Sounds("shotgun_insert") - beforeTake;
        TestContext.Out.WriteLine($"TAKE OUT sounds {take}");
        Assert.That(take, Is.EqualTo(1), "taking the shells out did not play its sound exactly once");
    }

    /// <summary>Alt-click and Z are real client inputs, so the client predicts them and the server confirms. One bolt
    /// sound per action, even though the predicted action is re-run on later ticks.</summary>
    [Test]
    public async Task PredictedAltClickAndZPlayOneSoundPerAction()
    {
        var gunNet = await PlaceInHands(Gun);
        await Pair.RunSeconds(2f);
        await RunTicks(10);
        var clientGun = CEntMan.GetEntity(gunNet);
        var coords = SEntMan.GetNetCoordinates(SEntMan.GetComponent<TransformComponent>(ToServer(gunNet)).Coordinates);

        // alt-click: opens
        var before = BoltSounds();
        await SetKey(ContentKeyFunctions.AltActivateItemInWorld, BoundKeyState.Down, coords, gunNet);
        Assert.That(CEntMan.GetComponent<BreakActionComponent>(clientGun).Open, Is.True, "the client did not predict alt-click");
        await SetKey(ContentKeyFunctions.AltActivateItemInWorld, BoundKeyState.Up, coords, gunNet);
        await RunTicks(15);
        Assert.That(IsOpen(gunNet), Is.True, "the server did not break the gun open");
        Assert.That(CEntMan.GetComponent<BreakActionComponent>(clientGun).Open, Is.True);
        var played = BoltSounds() - before;
        TestContext.Out.WriteLine($"ALTCLICK sounds {played}");
        Assert.That(played, Is.EqualTo(1), "alt-click played the bolt sound more than once");

        // Z with the gun in hand: closes the open gun
        before = BoltSounds();
        await SetKey(ContentKeyFunctions.UseItemInHand, BoundKeyState.Down, coords, gunNet);
        await SetKey(ContentKeyFunctions.UseItemInHand, BoundKeyState.Up, coords, gunNet);
        await RunTicks(15);
        Assert.That(IsOpen(gunNet), Is.False, "Z did not close the open gun");
        played = BoltSounds() - before;
        TestContext.Out.WriteLine($"Z sounds {played}");
        Assert.That(played, Is.EqualTo(1), "Z played the bolt sound more than once");

        // the alternative verb, run the way the client context menu runs it
        var text = L(VerbBreak);
        Verb? verb = null;
        await Client.WaitPost(() =>
        {
            foreach (var v in CEntMan.System<SharedVerbSystem>().GetLocalVerbs(clientGun, CPlayer, typeof(AlternativeVerb)))
            {
                if (v.Text == text)
                    verb = v;
            }
        });
        Assert.That(verb, Is.Not.Null, "the client has no «break open» alternative verb");
        before = BoltSounds();
        await Client.WaitPost(() => CEntMan.System<VerbSystem>().ExecuteVerb(clientGun, verb!));
        await RunTicks(15);
        Assert.That(IsOpen(gunNet), Is.True, "the verb did not open the gun on the server");
        played = BoltSounds() - before;
        TestContext.Out.WriteLine($"VERB sounds {played}");
        Assert.That(played, Is.EqualTo(1), "the verb played the bolt sound more than once");
    }

    [Test]
    public async Task ShellIsThirtyPelletsAndFireRateIsSlow()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = MapCoordinates.Nullspace;

            var shell = SEntMan.SpawnEntity(Shell6, coords);
            var cartridge = SEntMan.GetComponent<CartridgeAmmoComponent>(shell);
            var spreadProto = cartridge.Prototype;
            Assert.That(spreadProto.Id, Is.EqualTo("GritPelletShotgun6GaugeSpread"));

            var spread = SEntMan.SpawnEntity(spreadProto, coords);
            var spreadComp = SEntMan.GetComponent<ProjectileSpreadComponent>(spread);
            Assert.That(spreadComp.Count, Is.EqualTo(30));
            Assert.That(spreadComp.Spread.Degrees, Is.EqualTo(34).Within(0.001));

            var pellet = SEntMan.SpawnEntity(spreadComp.Proto, coords);
            var damage = SEntMan.GetComponent<ProjectileComponent>(pellet).Damage.DamageDict;
            Assert.That(damage["Piercing"], Is.EqualTo(FixedPoint2.New(1.85)));
            Assert.That(damage["Slash"], Is.EqualTo(FixedPoint2.New(1.85)));
            Assert.That(damage["Blunt"], Is.EqualTo(FixedPoint2.New(1.85)));
            Assert.That(damage["Structural"], Is.EqualTo(FixedPoint2.New(5)));
            Assert.That(damage.Count, Is.EqualTo(4));

            // A full hit: 30 x 1.85 = 55.5 Piercing and Slash, 30 x 5 = 150 Structural.
            Assert.That(damage["Piercing"] * spreadComp.Count, Is.EqualTo(FixedPoint2.New(55.5)));
            Assert.That(damage["Structural"] * spreadComp.Count, Is.EqualTo(FixedPoint2.New(150)));

            var gun = SEntMan.SpawnEntity(GunEmpty, coords);
            Assert.That(SEntMan.GetComponent<GunComponent>(gun).FireRate, Is.EqualTo(0.4f));
            Assert.That(SEntMan.HasComponent<GunPushbackComponent>(gun));

            foreach (var ent in new[] { shell, spread, pellet, gun })
                SEntMan.DeleteEntity(ent);
        });
    }

    [Test]
    public async Task PelletsScatterRandomlyInsideTheCone()
    {
        await Server.WaitAssertion(() =>
        {
            var spread = SEntMan.SpawnEntity("GritPelletShotgun6GaugeSpread", MapCoordinates.Nullspace);
            Assert.That(SEntMan.TryGetComponent<RandomPelletSpreadComponent>(spread, out var random), Is.True,
                "the 6 gauge spread must be random, not the even fan");
            Assert.That(random!.Samples, Is.EqualTo(1), "every pellet must be a flat uniform roll over the whole cone");
            var spreadComp = SEntMan.GetComponent<ProjectileSpreadComponent>(spread);

            var half = spreadComp.Spread.Theta / 2;
            var center = 1.0;
            const int gun = 4242, user = 777;
            const uint tick = 100000;

            var a = RandomPelletSpreadComponent.Roll(new Angle(center), spreadComp.Spread, 30, random.Samples, tick, gun, user);
            Assert.That(a, Has.Length.EqualTo(30));

            // The client predicts a shot with the same inputs as the server: it must draw the very same pellets.
            var again = RandomPelletSpreadComponent.Roll(new Angle(center), spreadComp.Spread, 30, random.Samples, tick, gun, user);
            for (var i = 0; i < a.Length; i++)
                Assert.That(again[i].Theta, Is.EqualTo(a[i].Theta), "prediction and server drew different pellets");

            // Shots on neighbouring ticks differ in every single pellet.
            var b = RandomPelletSpreadComponent.Roll(new Angle(center), spreadComp.Spread, 30, random.Samples, tick + 1, gun, user);
            for (var i = 0; i < a.Length; i++)
                Assert.That(Math.Abs(a[i].Theta - b[i].Theta), Is.GreaterThan(1e-9), $"pellet {i} flew the same way on two shots");

            // A flat roll over many shots: uniform over the cone, inside it, with no link between pellets or between shots.
            const int shots = 400;
            var inner = 0;
            var total = 0;
            var outerThirds = new int[3]; // fraction of the half-width: 0-1/3, 1/3-2/3, 2/3-1
            var sameTickCorr = new List<(double, double)>(); // pellet i vs pellet i + 1 of the same shot
            var nextTickCorr = new List<(double, double)>(); // pellet i of tick t vs tick t + 1
            Angle[]? prev = null;
            for (var shot = 0; shot < shots; shot++)
            {
                var angles = RandomPelletSpreadComponent.Roll(new Angle(center), spreadComp.Spread, 30, random.Samples, tick + (uint) shot, gun, user);
                for (var i = 0; i < angles.Length; i++)
                {
                    var off = angles[i].Theta - center;
                    Assert.That(Math.Abs(off), Is.LessThanOrEqualTo(half + 1e-9), "pellet left the cone");
                    total++;
                    if (Math.Abs(off) < half / 2)
                        inner++;
                    outerThirds[Math.Min(2, (int) (Math.Abs(off) / half * 3))]++;
                    if (i + 1 < angles.Length)
                        sameTickCorr.Add((off, angles[i + 1].Theta - center));
                    if (prev != null)
                        nextTickCorr.Add((off, prev[i].Theta - center));
                }
                prev = angles;
            }

            // Uniform: half of the pellets in the inner half of the cone (12000 pellets, sd ~55) and a third in every third.
            Assert.That(inner, Is.EqualTo(total / 2).Within(330), "not a flat roll over the cone");
            foreach (var count in outerThirds)
                Assert.That(count, Is.EqualTo(total / 3).Within(330), "pellets pile up in one part of the cone");

            // Independence: the correlation between pellets (same shot) and between shots (same pellet, next tick) is ~0.
            Assert.That(Math.Abs(Correlation(sameTickCorr)), Is.LessThan(0.03), "neighbouring pellets of a shot are linked");
            Assert.That(Math.Abs(Correlation(nextTickCorr)), Is.LessThan(0.03), "shots on neighbouring ticks are linked");

            SEntMan.DeleteEntity(spread);
        });
    }

    private static double Correlation(List<(double X, double Y)> pairs)
    {
        double mx = 0, my = 0;
        foreach (var (x, y) in pairs)
        {
            mx += x;
            my += y;
        }
        mx /= pairs.Count;
        my /= pairs.Count;
        double sxy = 0, sxx = 0, syy = 0;
        foreach (var (x, y) in pairs)
        {
            sxy += (x - mx) * (y - my);
            sxx += (x - mx) * (x - mx);
            syy += (y - my) * (y - my);
        }
        return sxy / Math.Sqrt(sxx * syy);
    }

    [Test]
    public async Task TwoRealShotsFlyDifferentPelletPatterns()
    {
        await AddAtmosphere();
        var gunNet = await PlaceInHands(Gun);
        var gunEnt = ToServer(gunNet);
        await Pair.RunSeconds(2f);
        await Wield(gunNet);
        await Pair.RunSeconds(3f); // fire rate 0.4

        await Server.WaitPost(() => Transform.SetWorldRotation(SPlayer, Vector2.UnitX.ToWorldAngle()));
        await RunTicks(2);
        var target = SEntMan.GetNetCoordinates(new EntityCoordinates(MapData.Grid, 6.5f, 0.5f));

        var shots = new List<List<double>>();
        for (var n = 0; n < 2; n++)
        {
            await AttemptShoot(target);
            var angles = new List<double>();
            await Server.WaitPost(() =>
            {
                var query = SEntMan.EntityQueryEnumerator<ProjectileComponent, Robust.Shared.Physics.Components.PhysicsComponent>();
                while (query.MoveNext(out var uid, out var proj, out var physics))
                {
                    if (proj.Weapon != gunEnt)
                        continue;
                    angles.Add(physics.LinearVelocity.ToAngle().Degrees);
                    SEntMan.DeleteEntity(uid);
                }
            });
            shots.Add(angles);
            await Pair.RunSeconds(3f);
        }

        foreach (var angles in shots)
        {
            Assert.That(angles, Has.Count.EqualTo(30), "a 6 gauge shell is 30 pellets");
            foreach (var angle in angles)
                Assert.That(Math.Abs(angle), Is.LessThanOrEqualTo(17 + 3), $"pellet at {angle:0.0} left the 34 degree cone");
            Assert.That(angles.Max() - angles.Min(), Is.GreaterThan(15), "the pellets are not spread over the cone");
            Assert.That(angles.Distinct().Count(), Is.EqualTo(30), "two pellets flew exactly the same way");
        }

        var first = shots[0].OrderBy(x => x).ToList();
        var second = shots[1].OrderBy(x => x).ToList();
        Assert.That(first.Zip(second).Count(p => Math.Abs(p.First - p.Second) < 0.01), Is.LessThan(3),
            "two consecutive shots flew the same pattern");
        TestContext.Out.WriteLine("SHOT1 " + string.Join(" ", first.Select(x => x.ToString("0.0"))));
        TestContext.Out.WriteLine("SHOT2 " + string.Join(" ", second.Select(x => x.ToString("0.0"))));
    }

    [Test]
    public async Task ShotPushesTheShooterBackOverTime()
    {
        await AddAtmosphere();

        // The push is a throw: it needs gravity and floor behind the shooter.
        await Server.WaitAssertion(() =>
        {
            var gravity = SEntMan.EnsureComponent<GravityComponent>(MapData.Grid);
            Server.System<GravitySystem>().EnableGravity(MapData.Grid, gravity);
        });
        for (var x = -4; x <= 4; x++)
        {
            for (var y = -2; y <= 2; y++)
            {
                await SetTile(Plating, SEntMan.GetNetCoordinates(new EntityCoordinates(MapData.Grid, x + 0.5f, y + 0.5f)), MapData.Grid);
            }
        }

        var gunNet = await PlaceInHands(Gun);
        var gunEnt = ToServer(gunNet);
        await Pair.RunSeconds(2f);
        await Wield(gunNet);
        await Pair.RunSeconds(3f); // fire rate 0.4: let the cooldown from picking up and wielding pass

        // face east, the way the shot goes
        await Server.WaitPost(() => Transform.SetWorldRotation(SPlayer, Vector2.UnitX.ToWorldAngle()));
        await RunTicks(2);

        var start = Transform.GetWorldPosition(SPlayer);

        await AttemptShoot(SEntMan.GetNetCoordinates(new EntityCoordinates(MapData.Grid, 3.5f, 0.5f)));
        // AttemptShoot already ran one tick after the shot.
        var afterOneTick = Transform.GetWorldPosition(SPlayer);
        var oneTick = (afterOneTick - start).Length();
        Assert.That(oneTick, Is.LessThan(0.35f), "the push must not be an instant jump");

        await Pair.RunSeconds(0.12f);
        var midway = (Transform.GetWorldPosition(SPlayer) - start).Length();
        Assert.That(midway, Is.GreaterThan(oneTick), "the shooter must keep gliding for a while");
        Assert.That(midway, Is.LessThan(0.95f), "the push should not be over within 0.15 s");

        await Pair.RunSeconds(2f);
        var end = Transform.GetWorldPosition(SPlayer);
        var moved = end - start;
        Assert.That(moved.Length(), Is.EqualTo(1f).Within(0.25f), $"pushed {moved.Length():0.00} tiles, wanted about 1");
        Assert.That(moved.X, Is.LessThan(-0.6f), "must be pushed away from the aim (west)");
        Assert.That(Math.Abs(moved.Y), Is.LessThan(0.3f), "pushed sideways");

        TestContext.Out.WriteLine($"PUSHDATA first tick {oneTick:0.000}, +0.12 s {midway:0.000}, end {moved.Length():0.000} ({moved.X:0.00}, {moved.Y:0.00})");

        var standing = SEntMan.System<StandingStateSystem>();
        Assert.That(standing.IsDown(SPlayer), Is.False, "the shot must not knock the shooter down");
    }

    [Test]
    public async Task SixGaugeShellIsPrintedAtSecurityTechFabForFourSheetsOfSteel()
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(ProtoMan.TryIndex<LatheRecipePrototype>("GritShellShotgun6Gauge", out var recipe), Is.True);
            Assert.That(recipe!.Result, Is.EqualTo(new EntProtoId("GritShellShotgun6Gauge")));
            Assert.That(recipe.Materials, Does.ContainKey(new ProtoId<MaterialPrototype>("Steel")));
            Assert.That(recipe.Materials[new ProtoId<MaterialPrototype>("Steel")], Is.EqualTo(400), "4 sheets of steel (100 units each)");

            Assert.That(ProtoMan.TryIndex<EntityPrototype>("SecurityTechFab", out var techfab), Is.True);
            Assert.That(techfab!.TryGetComponent<LatheComponent>(out var lathe, Factory), Is.True);

            var recipes = new HashSet<ProtoId<LatheRecipePrototype>>();
            Server.System<SharedLatheSystem>().AddRecipesFromPacks(recipes, lathe!.StaticPacks);
            Assert.That(recipes, Does.Contain(new ProtoId<LatheRecipePrototype>("GritShellShotgun6Gauge")),
                "the 6 gauge shell must be a static (always available) SecurityTechFab recipe");
        });
    }
}

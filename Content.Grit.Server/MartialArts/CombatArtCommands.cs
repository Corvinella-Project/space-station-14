// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Content.Grit.Shared.MartialArts.DragonRage;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Server.Player;
using Robust.Shared.Console;

namespace Content.Grit.Server.MartialArts;

/// <summary>Shared argument handling of <c>addcombat</c> / <c>rmcombat</c>.</summary>
internal static class CombatArtCommandHelpers
{
    /// <summary>Entity id, player name, or (nothing / "_") the caller's own body.</summary>
    public static bool TryGetTarget(IConsoleShell shell, IEntityManager entMan, IPlayerManager players, string? arg,
        out EntityUid target)
    {
        target = default;
        if (string.IsNullOrEmpty(arg) || arg == "_")
        {
            if (shell.Player?.AttachedEntity is { } own)
            {
                target = own;
                return true;
            }

            shell.WriteError(Loc.GetString("cmd-addcombat-no-target"));
            return false;
        }

        if (NetEntity.TryParse(arg, out var net) && entMan.TryGetEntity(net, out var uid) && entMan.EntityExists(uid))
        {
            target = uid.Value;
            return true;
        }

        if (players.TryGetSessionByUsername(arg, out var session) && session.AttachedEntity is { } body)
        {
            target = body;
            return true;
        }

        shell.WriteError(Loc.GetString("cmd-addcombat-bad-target", ("target", arg)));
        return false;
    }
}

/// <summary><c>addcombat &lt;art&gt; [entity|player]</c>: teaches a martial art, e.g. <c>addcombat dragonrage</c>.</summary>
[AdminCommand(AdminFlags.Fun)]
public sealed partial class AddCombatCommand : LocalizedEntityCommands
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private DragonRageSystem _dragonRage = default!;
    [Dependency] private SharedMartialArtsSystem _martialArts = default!;

    public override string Command => "addcombat";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            shell.WriteError(Loc.GetString("shell-wrong-arguments-number"));
            return;
        }

        var art = _proto.EnumeratePrototypes<MartialArtPrototype>()
            .FirstOrDefault(p => string.Equals(p.ID, args[0], StringComparison.OrdinalIgnoreCase));
        if (art == null)
        {
            shell.WriteError(Loc.GetString("cmd-addcombat-unknown-art", ("art", args[0])));
            return;
        }

        if (!CombatArtCommandHelpers.TryGetTarget(shell, EntityManager, _players, args.Length > 1 ? args[1] : null, out var target))
            return;

        var granted = art.MartialArtsForm == MartialArtsForms.DragonRage
            ? _dragonRage.TryGrant(target)
            : _martialArts.TryGrantMartialArtFrom(target, new GrantCqcComponent { MartialArtsForm = art.MartialArtsForm, LearnMessage = null });

        if (!granted)
        {
            shell.WriteError(Loc.GetString("cmd-addcombat-failed", ("target", EntityManager.ToPrettyString(target)), ("art", art.ID)));
            return;
        }

        shell.WriteLine(Loc.GetString("cmd-addcombat-success", ("target", EntityManager.ToPrettyString(target)), ("art", art.ID)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        if (args.Length == 1)
        {
            var arts = _proto.EnumeratePrototypes<MartialArtPrototype>().Select(p => p.ID.ToLowerInvariant()).Order();
            return CompletionResult.FromHintOptions(arts, Loc.GetString("cmd-addcombat-art-hint"));
        }

        if (args.Length == 2)
            return CompletionResult.FromHintOptions(CompletionHelper.SessionNames(players: _players), Loc.GetString("cmd-addcombat-target-hint"));

        return CompletionResult.Empty;
    }
}

/// <summary><c>rmcombat [entity|player]</c>: forgets the known martial art («Драконий раж» puts everything back).</summary>
[AdminCommand(AdminFlags.Fun)]
public sealed partial class RemoveCombatCommand : LocalizedEntityCommands
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private DragonRageSystem _dragonRage = default!;

    public override string Command => "rmcombat";

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length > 1)
        {
            shell.WriteError(Loc.GetString("shell-wrong-arguments-number"));
            return;
        }

        if (!CombatArtCommandHelpers.TryGetTarget(shell, EntityManager, _players, args.Length > 0 ? args[0] : null, out var target))
            return;

        if (!_dragonRage.Remove(target))
        {
            if (!EntityManager.HasComponent<MartialArtsKnowledgeComponent>(target))
            {
                shell.WriteError(Loc.GetString("cmd-rmcombat-none", ("target", EntityManager.ToPrettyString(target))));
                return;
            }

            EntityManager.RemoveComponent<MartialArtsKnowledgeComponent>(target);
            EntityManager.RemoveComponent<CanPerformComboComponent>(target);
        }

        shell.WriteLine(Loc.GetString("cmd-rmcombat-success", ("target", EntityManager.ToPrettyString(target))));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1
            ? CompletionResult.FromHintOptions(CompletionHelper.SessionNames(players: _players), Loc.GetString("cmd-addcombat-target-hint"))
            : CompletionResult.Empty;
    }
}

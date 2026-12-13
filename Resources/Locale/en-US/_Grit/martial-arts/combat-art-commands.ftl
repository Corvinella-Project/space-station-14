# SPDX-License-Identifier: AGPL-3.0-or-later

cmd-addcombat-desc = Teaches a creature a martial art.
cmd-addcombat-help = Usage: addcombat <art> [entity|player]. Example: addcombat CloseQuartersCombat
cmd-addcombat-art-hint = <art>
cmd-addcombat-target-hint = [entity|player]
cmd-addcombat-no-target = Give an entity or a player: you have no body.
cmd-addcombat-bad-target = No entity or player "{ $target }".
cmd-addcombat-unknown-art = Unknown martial art "{ $art }".
cmd-addcombat-failed = { $target } can't learn { $art } (already knows another art or can't fight).
cmd-addcombat-success = { $target } now knows { $art }.

cmd-rmcombat-desc = Takes a creature's martial art away.
cmd-rmcombat-help = Usage: rmcombat [entity|player]
cmd-rmcombat-none = { $target } knows no martial art.
cmd-rmcombat-success = { $target } no longer knows a martial art.

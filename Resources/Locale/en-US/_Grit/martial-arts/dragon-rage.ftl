# SPDX-License-Identifier: AGPL-3.0-or-later

dragon-rage-learned = A dragon's rage awakens in you. You have mastered Dragon Rage.

dragon-rage-move-rage = Dragon Rage
dragon-rage-move-flow = Chaotic Flow
dragon-rage-move-headcutter = Headcutter
dragon-rage-move-grasp = Dragon's Grip

dragon-rage-combo-user = { $move }! You crash down on { $target }.
dragon-rage-combo-target = { $move }! { CAPITALIZE($user) } crashes down on you.

cmd-addcombat-desc = Teaches a creature a martial art.
cmd-addcombat-help = Usage: addcombat <art> [entity|player]. Example: addcombat dragonrage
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

dragon-rage-dash-hit = Lightning tears through you! You shake with the shocks.
dragon-rage-dash-blocked = Lightning hits your guard! The guard is broken, your arms are burnt.
dragon-rage-lightning-speed-start = Time around you nearly stops. Lightning Speed!

dragon-rage-shock-wave-hit = A shock wave washes over you! Your body seizes, your legs go heavy.
dragon-rage-shield-hit = The electric wall hurls you away!
dragon-rage-reaction-arm = The air around you tightens. Instant Reaction!
dragon-rage-reaction-shot = A bolt of lightning answers you! The weapon flies from your hands.
dragon-rage-reaction-strike = Instant Reaction! { CAPITALIZE($user) } strikes you in the head with a discharge.
dragon-rage-reaction-strike-self = Instant Reaction! You strike { $target } in the head.

ent-ActionDragonRageShift = Shift
    .desc = Teleport to the clicked point within 8 tiles, if you can see it and it isn't a wall or space.
ent-ActionDragonRageShockWave = Shock Wave
    .desc = A 10-tile cone of lightning toward the cursor. It does not go through walls. Everyone it hits takes 10 shock to every part and is slowed by 50% for 5 seconds.
ent-ActionDragonRageElectricShield = Electric Shield
    .desc = A 4-tile-wide electric wall facing the cursor, 150 HP, 10 seconds. Anyone but you who touches or melee-hits it is thrown 5 tiles, knocked down and shocked. It blocks bullets, which still damage it. It is not placed on tiles that already have a wall.
ent-ActionDragonRageInstantReaction = Instant Reaction
    .desc = For 5 seconds a charged shield hangs over you, the same shape as a block shield. The first melee hit is answered by a vanishing circle of afterimages that dissolve into energy streams, then you reappear in front of their face and strike the head for 50 shock, launching them 8 tiles. Shots are answered by a 20-shock lightning bolt that disarms and knocks the shooter down, without spending the counter.

dragon-rage-move-grasp-spin = Dragon's Grip

dragon-rage-variation-prime-dash = The charge still holds him. Your hands pull toward his body.
dragon-rage-variation-prime-headcutter = The air between you tightens. You could step through it.
dragon-rage-variation-prime-flow = A spark still tethers him. A wave would pull him back.
dragon-rage-variation-prime-rage = His blow still rings in you. Overload will not let him go.

dragon-rage-variation-spin-self = You walk toward the cursor, holding { $target } in front of you, then jump after and come down on him!
dragon-rage-variation-spin = { CAPITALIZE($user) } holds you in front, walks forward and comes down from above!
dragon-rage-variation-slam = You are slammed into the floor by a discharge to the head!
dragon-rage-variation-splash = The landing shock hurls you away!

dragon-rage-variation-shift-self = You appear in front of { $target } and lift him into a hard grab!
dragon-rage-variation-shift = { CAPITALIZE($user) } appears in front of you, lifts you off the floor and locks you in a hard grab!

dragon-rage-variation-chains-self = You pull { $target } in and chain him to the floor!
dragon-rage-variation-chains = You are pulled to { $user } and chained to the floor by electric bonds! Current runs through you.

dragon-rage-variation-barrage-self = You catch { $target } and rain a barrage of blows on him!
dragon-rage-variation-barrage = { CAPITALIZE($user) } catches you and rains a barrage of blows on you!

dragon-rage-move-grasp-finisher = Dragon's Grip
dragon-rage-finisher-charge-self = Electric discharges race through { $target }!
dragon-rage-finisher-charge = Electric discharges race through you; your body starts to bake!

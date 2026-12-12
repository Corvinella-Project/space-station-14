# SPDX-License-Identifier: AGPL-3.0-or-later

dragon-rage-learned = В вас пробуждается ярость дракона. Вы постигли «Драконий раж».

dragon-rage-move-rage = Драконий раж
dragon-rage-move-flow = Хаотичный поток
dragon-rage-move-headcutter = Головоруб
dragon-rage-move-grasp = Драконья хватка

dragon-rage-combo-user = «{ $move }»! Вы обрушиваетесь на { $target }.
dragon-rage-combo-target = «{ $move }»! { CAPITALIZE($user) } обрушивается на вас.

cmd-addcombat-desc = Обучает существо боевому искусству.
cmd-addcombat-help = Использование: addcombat <искусство> [сущность|игрок]. Пример: addcombat dragonrage
cmd-addcombat-art-hint = <искусство>
cmd-addcombat-target-hint = [сущность|игрок]
cmd-addcombat-no-target = Укажите сущность или игрока: у вас нет тела.
cmd-addcombat-bad-target = Не найдена сущность или игрок «{ $target }».
cmd-addcombat-unknown-art = Неизвестное боевое искусство «{ $art }».
cmd-addcombat-failed = { $target } не может изучить { $art } (уже знает другое искусство или не может сражаться).
cmd-addcombat-success = { $target } теперь владеет { $art }.

cmd-rmcombat-desc = Забирает у существа боевое искусство.
cmd-rmcombat-help = Использование: rmcombat [сущность|игрок]
cmd-rmcombat-none = { $target } не владеет боевым искусством.
cmd-rmcombat-success = { $target } больше не владеет боевым искусством.

dragon-rage-dash-hit = Через вас проносится молния! Вас трясёт от разрядов.
dragon-rage-dash-blocked = Молния бьёт в ваш блок! Блок сбит, руки обожжены.
dragon-rage-lightning-speed-start = Время вокруг почти замирает. Молниеносная скорость!

ent-ActionDragonRageDash = Молниеносный рывок
    .desc = Рывок на 5 тайлов к курсору молнией: всех в 2 тайлах от пути оглушает и бьёт током. Блок сбивается, но спасает грудь.
ent-ActionDragonRageOverload = Перегрузка
    .desc = Вы растворяетесь в хаосе разрядов радиусом 4 тайла на 4 секунды. Всех внутри бьёт током и мечет туда-сюда, в конце разбрасывает.
ent-ActionDragonRageLightningSpeed = Молниеносная скорость
    .desc = На 10 секунд время в радиусе 20 тайлов почти замирает: всё остальное, даже пули и брошенное, движется и действует в 25 раз медленнее.

dragon-rage-shock-wave-hit = Вас накрывает шоковая волна! Тело сводит судорогой, ноги тяжелеют.
dragon-rage-shield-hit = Электрическая стена швыряет вас прочь!
dragon-rage-reaction-arm = Воздух вокруг вас сгущается. Мгновенная реакция!
dragon-rage-reaction-shot = В вас бьёт ответная молния! Оружие выпадает из рук.
dragon-rage-reaction-strike = «Мгновенная реакция»! { CAPITALIZE($user) } с разряда бьёт вас в голову.
dragon-rage-reaction-strike-self = «Мгновенная реакция»! Вы бьёте { $target } в голову.

ent-ActionDragonRageShift = Сдвиг
    .desc = Телепорт в указанную точку в пределах 8 тайлов, если её видно и там нет стены или космоса.
ent-ActionDragonRageShockWave = Шоковая волна
    .desc = Конус молнии на 10 тайлов к курсору. Сквозь стены не проходит. Всем, кого задело: 10 урона током в каждую часть тела и замедление на 50% на 5 секунд.
ent-ActionDragonRageElectricShield = Электро щит
    .desc = Направленная электрическая стена шириной 4 тайла, 150 прочности, на 10 секунд. Все, кроме вас, кто коснётся её или ударит в ближнем бою, отлетают на 5 тайлов, падают и получают 10 урона током во всё тело; касание снимает со стены 10 прочности. Пулями не пройти, но они наносят урон. На клетки со стеной не ставится.
ent-ActionDragonRageInstantReaction = Мгновенная реакция
    .desc = На 5 секунд над вами висит заряженный щит, как при блоке. Первый удар в ближнем бою: вы исчезаете, быстрые силуэты кружат вокруг оглушённого врага, растворяясь в потоки энергии, затем вы возникаете перед его лицом и бьёте в голову на 50 урона током, отбрасывая на 8 тайлов и опрокидывая. На выстрелы — мгновенная молния: 20 урона током во всё тело, оружие выбивается, атакующий падает; контратака на пули не тратится.

dragon-rage-move-grasp-spin = Драконья хватка

dragon-rage-variation-prime-dash = Разряд ещё держит его. Руки сами тянутся к телу.
dragon-rage-variation-prime-headcutter = Воздух между вами сжимается. Можно шагнуть сквозь него.
dragon-rage-variation-prime-flow = Искра ещё тянется к нему. Волна позовёт его обратно.
dragon-rage-variation-prime-rage = Его удар ещё звенит в вас. Перегрузка не отпустит его.

dragon-rage-variation-spin-self = Вы идёте к курсору, удерживая { $target } перед собой, затем прыгаете следом и обрушиваетесь сверху!
dragon-rage-variation-spin = { CAPITALIZE($user) } удерживает вас перед собой, идёт вперёд и обрушивается сверху!
dragon-rage-variation-slam = Вас вбивают в пол разрядом в голову!
dragon-rage-variation-splash = Удар о землю бьёт током и швыряет вас прочь!

dragon-rage-variation-shift-self = Вы возникаете перед { $target } и поднимаете его в хард граб!
dragon-rage-variation-shift = { CAPITALIZE($user) } возникает перед вами, поднимает с пола и сжимает в хард грабе!

dragon-rage-variation-chains-self = Вы притягиваете { $target } и приковываете его цепями к полу!
dragon-rage-variation-chains = Вас притягивает к { $user } и приковывает к полу электроцепями! Тело сводит током.

dragon-rage-variation-barrage-self = Вы ловите { $target } и обрушиваете на него град ударов!
dragon-rage-variation-barrage = { CAPITALIZE($user) } ловит вас и осыпает градом ударов!

dragon-rage-move-grasp-finisher = Драконья хватка
dragon-rage-finisher-charge-self = Разряды энергии пронизывают { $target }!
dragon-rage-finisher-charge = Разряды энергии пронизывают вас, тело спекается!

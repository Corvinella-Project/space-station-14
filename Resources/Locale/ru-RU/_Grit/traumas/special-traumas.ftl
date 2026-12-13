# Corvinella - особые травмы (вывихи, перерезанное горло, внутреннее кровотечение)

trauma-jaw-dislocated = Челюсть с хрустом уходит в сторону — вы не можете нормально сомкнуть рот!
trauma-dislocated-arm = Плечо выскакивает из сустава — рука повисает плетью!
trauma-dislocated-hand = Запястье выворачивается — кисть почти не слушается!
trauma-dislocated-leg = Бедро выходит из сустава — нога подгибается при каждом шаге!
trauma-dislocated-foot = Лодыжка выворачивается — ступать больно!
trauma-neck-cut = Горло перерезано! Кровь хлещет, вы не можете произнести ни звука!
trauma-neck-cut-speak = Из перерезанного горла вырывается лишь хрип.
trauma-neck-cut-others = { $user } перерезает горло { $target }!
trauma-neck-protected = Шлем { $target } защищает шею — горло не перерезать!

trauma-verb-text = Неотложная помощь
trauma-verb-message = Вправить вывих или прижечь рану без хирургических инструментов.
trauma-need-heat = Нужен раскалённый предмет: прижигатель, зажжённая горелка, энергетический клинок...
trauma-relocate-failed-self = Вы тянете и давите, но сустав не встаёт на место — всё это лишь причиняет боль. Нужно пробовать ещё раз.
trauma-relocate-failed-user = Сустав { $target } не встаёт на место — вы только причинили боль. Нужно пробовать ещё раз.
trauma-relocate-failed-target = { $user } тянет сустав, но он не встаёт на место — вам лишь больно.

# Анализатор здоровья
condition-body-trauma-JawDislocation = • Вывих челюсти.
condition-body-trauma-Dislocation = • Вывих: { $woundable }.
condition-body-trauma-NeckCut = • Перерезано горло! Сильнейшее кровотечение.
condition-body-trauma-InternalBleeding = • Внутреннее кровотечение: { $woundable }.

# Хирургия
surgery-popup-step-SurgeryStepResetJaw = { $user } вправляет челюсть { $target }.
surgery-popup-step-SurgeryStepResetDislocation = { $user } вправляет сустав на { $part } у { $target }.
surgery-popup-step-SurgeryStepCauterizeNeck = { $user } прижигает перерезанное горло { $target }.
surgery-popup-step-SurgeryStepClampNeckVessels = { $user } зажимает сосуды шеи у { $target }.
surgery-popup-step-SurgeryStepSutureNeck = { $user } зашивает перерезанное горло { $target }.
surgery-popup-step-SurgeryStepExposeVessel = { $user } раскрывает кровоточащий сосуд на { $part } у { $target }.
surgery-popup-step-SurgeryStepClampVessel = { $user } пережимает кровоточащий сосуд на { $part } у { $target }.
surgery-popup-step-SurgeryStepSutureVessel = { $user } восстанавливает сосуд на { $part } у { $target }.
surgery-popup-step-SurgeryStepSealVessel = { $user } запаивает сосуд на { $part } у { $target }.

ent-SurgeryResetJaw = Вправить челюсть
ent-SurgeryResetDislocation = Вправить вывих
ent-SurgeryCauterizeNeck = Прижечь перерезанное горло
ent-SurgerySutureNeck = Зашить перерезанное горло
ent-SurgeryInternalBleeding = Остановить внутреннее кровотечение
ent-SurgeryStepResetJaw = Вправить челюсть
ent-SurgeryStepResetDislocation = Вправить сустав
ent-SurgeryStepCauterizeNeck = Прижечь рану раскалённым предметом
ent-SurgeryStepClampNeckVessels = Зажать сосуды шеи
ent-SurgeryStepSutureNeck = Зашить горло
ent-SurgeryStepExposeVessel = Раскрыть кровоточащий сосуд
ent-SurgeryStepClampVessel = Пережать кровоточащий сосуд
ent-SurgeryStepSutureVessel = Восстановить сосуд
ent-SurgeryStepSealVessel = Запаять сосуд

# Corvinella - переломанные рёбра (инструкция по пересчёту костей)
trauma-broken-ribs = Рёбра с хрустом ломаются — каждый вдох отдаётся острой болью!
condition-body-trauma-BrokenRibs = • Переломанные рёбра: { $woundable }.
surgery-popup-step-GritSurgeryStepMendRibs = { $user } сращивает переломанные рёбра { $target }.
ent-GritSurgeryMendRibs = Вправить переломанные рёбра
ent-GritSurgeryStepMendRibs = Срастить рёбра

# Corvinella - раздробленный сустав (инструкция по пересчёту костей)
trauma-shattered-arm = Плечевой сустав раздроблен — рука совсем не двигается!
trauma-shattered-hand = Запястье раздроблено — кисть совсем не слушается!
trauma-shattered-leg = Колено раздроблено — нога едва держит!
trauma-shattered-foot = Лодыжка раздроблена — каждый шаг даётся мучительно!
trauma-shattered-legs-cant-stand = Раздробленные ноги не держат вас.
condition-body-trauma-ShatteredJoint = • Раздробленный сустав: { $woundable }.
surgery-popup-step-GritSurgeryStepMendJoint = { $user } сращивает раздробленный сустав на { $part } у { $target }.
ent-GritSurgeryMendJoint = Вправить раздробленный сустав
ent-GritSurgeryStepMendJoint = Срастить сустав

# Corvinella - раскрошенные кости (инструкция по пересчёту костей)
trauma-crumbled-arm = Кости руки раскрошены — она висит плетью!
trauma-crumbled-hand = Кости кисти раскрошены — пальцы не шевелятся!
trauma-crumbled-leg = Кости ноги раскрошены — она едва держит!
trauma-crumbled-foot = Кости стопы раскрошены — каждый шаг даётся мучительно!
trauma-crumbled-groin = Таз раскрошен — ноги подкашиваются!
trauma-crumbled-head = Череп раскрошен — в глазах темнеет...
trauma-crumbled-chest = Грудная клетка раскрошена — осколки впиваются во внутренности при каждом движении!
condition-body-trauma-CrumbledBones = • Раскрошенные кости: { $woundable }.
surgery-popup-step-GritSurgeryStepGlueCrumbled = { $user } склеивает осколки костей на { $part } у { $target }.
surgery-popup-step-GritSurgeryStepClampCrumbled = { $user } зажимает кровотечение на { $part } у { $target }.
surgery-popup-step-GritSurgeryStepSewCrumbled = { $user } сшивает кости на { $part } у { $target }.
surgery-popup-step-GritSurgeryStepRegluedCrumbled = { $user } снова склеивает кости на { $part } у { $target }.
surgery-popup-step-GritSurgeryStepSetCrumbled = { $user } ставит на место кости на { $part } у { $target }.
ent-GritSurgeryMendCrumbled = Восстановить раскрошенные кости
ent-GritSurgeryStepGlueCrumbled = Склеить осколки костей
ent-GritSurgeryStepClampCrumbled = Зажать внутреннее кровотечение
ent-GritSurgeryStepSewCrumbled = Сшить кости
ent-GritSurgeryStepRegluedCrumbled = Снова склеить кости
ent-GritSurgeryStepSetCrumbled = Поставить кости на место

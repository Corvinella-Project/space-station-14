// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Goobstation.Shared.MartialArts.Components;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;
using Robust.Shared.Timing;

namespace Content.Goobstation.Shared._Grit.MartialArts;

/// <summary>
/// Corvinella - the captain's book «Основы абордажного боя»: teaches <see cref="MartialArtsForms.GritBoardingCombat"/>.
/// </summary>
[RegisterComponent]
public sealed partial class GrantGritBoardingCombatComponent : GrantMartialArtKnowledgeComponent
{
    [DataField]
    public override MartialArtsForms MartialArtsForm { get; set; } = MartialArtsForms.GritBoardingCombat;

    public override LocId? LearnMessage { get; set; } = "grit-boarding-combat-success-learned";
}

/// <summary>
/// Corvinella - «Основы абордажного боя»: the fighter's state (passives, follow-up windows, the burst).
/// Added when the art is learned; everything is also gated on the known art itself.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class GritBoardingCombatComponent : Component
{
    /// <summary>How long the combo series waits for the next hit before it resets (the upstream default is five seconds).</summary>
    [DataField]
    public TimeSpan ComboResetDelay = TimeSpan.FromSeconds(8);

    /// <summary>«Кровавая жатва»: blood a sabre counterattack spills.</summary>
    [DataField]
    public float HarvestBlood = 30f;

    /// <summary>«Игра ног»: the dash length, tiles.</summary>
    [DataField]
    public float DashDistance = 1.5f; // Corvinella - was 1, over in a tenth of a second

    /// <summary>
    /// Flight speed, tiles per second. The throw covers the distance in about distance / speed (80% of it in the air, the rest sliding),
    /// so this sets how long the lunge lasts: about a fifth of a second, a visible rush instead of a blink.
    /// </summary>
    [DataField]
    public float DashSpeed = 6f; // Corvinella - was 10

    /// <summary>Friction of the dash flight, so it stops after the dash distance instead of sliding on.</summary>
    [DataField]
    public float DashFriction = 30f;

    [DataField]
    public float DashStamina = 10f;

    [DataField]
    public TimeSpan DashCooldown = TimeSpan.FromSeconds(0.5);

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan NextDash;

    /// <summary>«Обезоруживание»: the victim a pistol shot knocks down, and until when.</summary>
    [DataField]
    public EntityUid? DisarmFollowupTarget;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan DisarmFollowupUntil;

    [DataField]
    public TimeSpan DisarmKnockdown = TimeSpan.FromSeconds(2);

    /// <summary>«Натиск»: the next antique laser hit before this deals more damage.</summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan AssaultBuffUntil;

    [DataField]
    public float AssaultBuffMultiplier = 1.5f;

    /// <summary>«Потрошение»: who the grab step of the series took.</summary>
    [DataField]
    public EntityUid? GrabStepTarget;

    /// <summary>«Потрошение»: burst shots left, the gun, and when the next one goes.</summary>
    [DataField]
    public int BurstShotsLeft;

    [DataField]
    public EntityUid? BurstGun;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextBurstShot;

    [DataField]
    public TimeSpan BurstInterval = TimeSpan.FromSeconds(0.33);

    /// <summary>The wide swing counted last (tick, weapon, its first victim): the other victims of it are no new steps.</summary>
    [ViewVariables]
    public GameTick LastWideTick;

    [ViewVariables]
    public EntityUid? LastWideWeapon;

    [ViewVariables]
    public EntityUid? LastWideTarget;
}

/// <summary>
/// Corvinella - the victim of «Обезоруживание» can't pick anything up until <see cref="Until"/>.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, AutoGenerateComponentPause]
public sealed partial class GritBoardingDisarmedComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoNetworkedField, AutoPausedField]
    public TimeSpan Until;
}

/// <summary>«Обезоруживание» (sabre light, wide, heavy): knocks the items out of the hands, no pickup for a while;
/// a pistol shot at the victim soon after knocks it down.</summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritBoardingDisarmPerformedEvent : EntityEventArgs
{
    [DataField]
    public TimeSpan NoPickupTime = TimeSpan.FromSeconds(2);

    [DataField]
    public TimeSpan FollowupWindow = TimeSpan.FromSeconds(2);

    [DataField]
    public TimeSpan FollowupKnockdown = TimeSpan.FromSeconds(2);
}

/// <summary>«Натиск» (sabre light, pistol-whip wide, kick): push, stamina damage, short stun; pistol buff.</summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritBoardingAssaultPerformedEvent : EntityEventArgs
{
    [DataField]
    public float Knockback = 2f;

    [DataField]
    public float Stamina = 30f;

    [DataField]
    public TimeSpan Stun = TimeSpan.FromSeconds(1);

    [DataField]
    public TimeSpan BuffWindow = TimeSpan.FromSeconds(3);
}

/// <summary>«Расчленение» (sabre light, heavy, light): slash to a limb (severs a badly hurt one) or a blood spill.</summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritBoardingDismemberPerformedEvent : EntityEventArgs
{
    [DataField]
    public float LimbSlash = 20f;

    [DataField]
    public float SeverDamage = 60f;

    [DataField]
    public float Blood = 40f;

    [DataField]
    public SoundSpecifier Sound = new SoundPathSpecifier("/Audio/Weapons/bladeslice.ogg");
}

/// <summary>«Потрошение» (shot, kick, shot, grab, shot): a free three-shot burst at the cursor, or the execution
/// shot when the last shot hits the one grabbed in the series.</summary>
[Serializable, NetSerializable, DataDefinition]
public sealed partial class GritBoardingGutPerformedEvent : EntityEventArgs
{
    [DataField]
    public int BurstShots = 3;

    [DataField]
    public float ExecutionDamage = 40f;

    [DataField]
    public float CritExecutionDamage = 100f;

    [DataField]
    public float ExecutionKnockback = 2f;

    [DataField]
    public TimeSpan ExecutionStun = TimeSpan.FromSeconds(2);
}

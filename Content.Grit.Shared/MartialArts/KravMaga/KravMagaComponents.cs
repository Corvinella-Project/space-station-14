// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Common.MartialArts;
using Content.Shared.Actions;
using Content.Shared.Alert;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Grit.Shared.MartialArts.KravMaga;

/// <summary>Numbers of the reworked Krav Maga.</summary>
[Prototype("gritKravMaga")]
public sealed partial class KravMagaPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField]
    public ProtoId<ComboListPrototype> Combos = "GritKravMagaMoves";

    [DataField]
    public ProtoId<AlertPrototype> MasteryAlert = "GritKravMagaCounterMastery";

    /// <summary>«Мастерство контратак»: general pain of the first counter, then ×growth per counter in the chain.</summary>
    [DataField]
    public float MasteryBasePain = 10f;

    [DataField]
    public float MasteryGrowth = 1.5f;

    [DataField]
    public TimeSpan MasteryWindow = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How many seconds every point of general pain added by Krav Maga takes to fade: the same slow rate Shitmed uses
    /// for the pain left after healing (12 s per point, 100 pain - 20 minutes), so it doesn't drop fast.
    /// </summary>
    [DataField]
    public float PainFadeSecondsPerPoint = 12f;

    /// <summary>«Отведение»: the shoved victim's bullets pass through the user this long.</summary>
    [DataField]
    public TimeSpan DeflectionTime = TimeSpan.FromSeconds(1.5);

    [DataField]
    public float KickCounterLegDamage = 5f;

    [DataField]
    public TimeSpan KickCounterKnockdown = TimeSpan.FromSeconds(2);

    [DataField]
    public TimeSpan ShoveCounterExtraStun = TimeSpan.FromSeconds(1);

    [DataField]
    public float HeavyCounterKnockback = 4f;

    [DataField]
    public float HeavyCounterSlow = 0.5f;

    [DataField]
    public TimeSpan HeavyCounterSlowTime = TimeSpan.FromSeconds(1);

    [DataField]
    public float LightCounterPain = 10f;

    /// <summary>An unarmed ability applies on the first hit this long after it was picked.</summary>
    [DataField]
    public TimeSpan AbilityWindow = TimeSpan.FromSeconds(5);

    [DataField]
    public TimeSpan ThroatTime = TimeSpan.FromSeconds(8);

    [DataField]
    public float GroinPain = 20f;

    [DataField]
    public TimeSpan GroinPainTime = TimeSpan.FromSeconds(30);

    [DataField]
    public float GroinBlunt = 5f;

    /// <summary>Blur of one «Тычок в глаза» stack: about one look at a lit welder without protection.</summary>
    [DataField]
    public float EyeBlurPerStack = 1f;

    [DataField]
    public TimeSpan EyeStackTime = TimeSpan.FromSeconds(40);

    [DataField]
    public TimeSpan AimTime = TimeSpan.FromSeconds(10);

    [DataField]
    public float AimMaxOffset = 8f;

    [DataField]
    public float AimPvsIncrease = 0.8f;

    [DataField]
    public TimeSpan AbilityCooldown = TimeSpan.FromSeconds(20);

    /// <summary>«Обезоруживание» waits this long for the first target to be damaged.</summary>
    [DataField]
    public TimeSpan DisarmWindow = TimeSpan.FromSeconds(10);

    [DataField]
    public List<EntProtoId> UnarmedActions = new();

    [DataField]
    public List<EntProtoId> GunActions = new();

    [DataField]
    public EntProtoId CounterSlowEffect = "GritKravMagaCounterSlowEffect";

    [DataField]
    public EntProtoId KneeSlowEffect = "GritKravMagaKneeSlowEffect";
}

public enum KravMagaAbility : byte
{
    None,
    ThroatStrike,
    GroinStrike,
    EyePoke,
    AimedShot,
    Disarm,
    Reload,
}

/// <summary>Given by the «синхронизатор крав-маг» implant: without it Krav Maga gloves are ordinary gloves.</summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class KravMagaSynchronizedComponent : Component;

/// <summary>On a fighter with Krav Maga gloves on and the synchronizer implanted: the reworked art is active.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class KravMagaActiveComponent : Component
{
    [DataField]
    public ProtoId<KravMagaPrototype> Settings = "Default";

    /// <summary>Counters landed in the current «Мастерство контратак» chain.</summary>
    [DataField, AutoNetworkedField]
    public int MasteryStacks;

    [DataField, AutoNetworkedField]
    public TimeSpan MasteryExpires;

    /// <summary>General pain of the last «Мастерство контратак» counter (for tests and admins).</summary>
    [ViewVariables]
    public float LastMasteryPain;

    /// <summary>«Серия боли» performed in the current chain (server only): each one inside the window hurts more.</summary>
    [ViewVariables]
    public int SeriesStacks;

    [ViewVariables]
    public TimeSpan SeriesExpires;

    /// <summary>General pain of the last «Серия боли» (for tests and admins).</summary>
    [ViewVariables]
    public float LastSeriesPain;

    /// <summary>The picked ability: only the last one picked works.</summary>
    [DataField, AutoNetworkedField]
    public KravMagaAbility Armed;

    [DataField, AutoNetworkedField]
    public TimeSpan ArmedUntil;

    /// <summary>The firearm ability set is shown (a gun is in the hands).</summary>
    [DataField, AutoNetworkedField]
    public bool GunSet;

    [ViewVariables]
    public Dictionary<EntProtoId, EntityUid> Actions = new();

    [ViewVariables]
    public bool AddedComboComponent;
}

/// <summary>«Прицельный выстрел»: binocular view while still able to shoot.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class KravMagaAimingComponent : Component
{
    [DataField, AutoNetworkedField]
    public TimeSpan End;

    [DataField, AutoNetworkedField]
    public float MaxOffset = 8f;

    [DataField, AutoNetworkedField]
    public float PvsIncrease = 0.8f;

    [DataField, AutoNetworkedField]
    public EntityUid? Action;
}

/// <summary>«Отведение»: this entity's bullets pass through the Krav Maga fighters that shoved it.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class KravMagaDeflectedComponent : Component
{
    /// <summary>Who deflects this entity's shots, and until when. Networked so hitscan predicts the same on the client.</summary>
    [DataField, AutoNetworkedField]
    public Dictionary<NetEntity, TimeSpan> Deflectors = new();
}

/// <summary>«Тычок в глаза» stacks: each one blurs the vision, all of them share one expiry that every new poke resets.</summary>
[RegisterComponent]
public sealed partial class KravMagaEyePokedComponent : Component
{
    [ViewVariables]
    public int Stacks;

    /// <summary>When every stack fades; each poke moves it to now + the stack time.</summary>
    [ViewVariables]
    public TimeSpan Expires;

    [DataField]
    public float BlurPerStack = 1f;
}

/// <summary>A bullet fired under «Обезоруживание».</summary>
[RegisterComponent]
public sealed partial class KravMagaDisarmProjectileComponent : Component
{
    [ViewVariables]
    public EntityUid User;
}

public sealed partial class KravMagaAbilityActionEvent : InstantActionEvent
{
    [DataField]
    public KravMagaAbility Ability;
}

[Serializable, NetSerializable, ImplicitDataDefinitionForInheritors]
public abstract partial class BaseKravMagaComboEvent : EntityEventArgs
{
    [DataField]
    public LocId Name;
}

/// <summary>«Зона давления»: harm, shove, shove.</summary>
public sealed partial class KravMagaPressureZonePerformedEvent : BaseKravMagaComboEvent
{
    [DataField]
    public float Knockback = 1f;

    [DataField]
    public float StaminaDamage = 40f;
}

/// <summary>«Пинок в колено»: grab, kick.</summary>
public sealed partial class KravMagaKneeKickPerformedEvent : BaseKravMagaComboEvent
{
    [DataField]
    public TimeSpan SlowTime = TimeSpan.FromSeconds(2);

    [DataField]
    public float Slow = 0.5f;
}

/// <summary>«Серия боли»: harm, grab, harm.</summary>
public sealed partial class KravMagaPainSeriesPerformedEvent : BaseKravMagaComboEvent
{
    [DataField]
    public float Pain = 20f;

    /// <summary>Extra pain for every series done before it inside <see cref="PainGrowthWindow"/>, no cap.</summary>
    [DataField]
    public float PainGrowth = 5f;

    /// <summary>The window of the chain: each new series restarts it.</summary>
    [DataField]
    public TimeSpan PainGrowthWindow = TimeSpan.FromSeconds(15);

    [DataField]
    public float Blunt = 5f;
}

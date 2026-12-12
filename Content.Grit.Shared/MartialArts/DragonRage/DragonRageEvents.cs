// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Audio;
using Robust.Shared.Serialization;

namespace Content.Grit.Shared.MartialArts.DragonRage;

/// <summary>Raised on the user by the Goob combo check when a «Драконий раж» combo is completed.</summary>
[Serializable, NetSerializable, ImplicitDataDefinitionForInheritors]
public abstract partial class BaseDragonRageComboEvent : EntityEventArgs
{
    [DataField]
    public SoundSpecifier? Sound;
}

/// <summary>«Драконий раж»: harm, harm, disarm, harm, harm.</summary>
public sealed partial class DragonRageRagePerformedEvent : BaseDragonRageComboEvent;

/// <summary>«Хаотичный поток»: harm, grab, disarm, kick.</summary>
public sealed partial class DragonRageFlowPerformedEvent : BaseDragonRageComboEvent;

/// <summary>«Головоруб»: kick, kick, harm, kick, kick, kick.</summary>
public sealed partial class DragonRageHeadcutterPerformedEvent : BaseDragonRageComboEvent;

/// <summary>«Драконья хватка»: harm, disarm, harm, grab.</summary>
public sealed partial class DragonRageGraspPerformedEvent : BaseDragonRageComboEvent;


// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Grit.Shared.Prototypes;

/// <summary>
/// Corvinella - adds components to existing entity prototypes without editing their YAML (the role partial prototypes play elsewhere).
/// Every listed entity and every entity that inherits from it gets the components; a patch on a child wins over one on its parent.
/// Applied by <see cref="EntityPatchManager"/> after prototypes load and on every reload.
/// </summary>
/// <example>
/// <code>
/// - type: entityPatch
///   id: CombatWeaponClasses
///   entities:
///     BaseKnife:
///     - type: CombatWeaponClass
///       class: Knife
/// </code>
/// </example>
[Prototype]
public sealed partial class EntityPatchPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>Entity prototype -> the components it gets.</summary>
    [DataField(required: true)]
    public Dictionary<EntProtoId, ComponentRegistry> Entities = new();
}

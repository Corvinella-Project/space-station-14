// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization.Manager;

namespace Content.Grit.Shared.Prototypes;

/// <summary>
/// Corvinella - applies <see cref="EntityPatchPrototype"/>s to the loaded entity prototypes, so entities spawn with the
/// patched components exactly as if their YAML listed them (also on the client, also for map saving and prototype tests).
/// </summary>
public sealed partial class EntityPatchManager
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private ISerializationManager _serialization = default!;

    private bool _initialized;

    public void Initialize()
    {
        if (_initialized)
            return;

        _initialized = true;
        _proto.PrototypesReloaded += OnPrototypesReloaded;
        Apply();
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>() || args.WasModified<EntityPatchPrototype>())
            Apply();
    }

    /// <summary>Re-applies every patch. Idempotent: a patched component is simply set again.</summary>
    /// <remarks>
    /// Targets may be abstract (only their concrete descendants exist as prototypes), so every concrete entity
    /// prototype looks for patches on itself and on all its parents, abstract ones included.
    /// </remarks>
    public void Apply()
    {
        var targets = new Dictionary<string, List<(string Patch, ComponentRegistry Components)>>();
        foreach (var patch in _proto.EnumeratePrototypes<EntityPatchPrototype>())
        {
            foreach (var (id, components) in patch.Entities)
            {
                if (!_proto.HasMapping<EntityPrototype>(id))
                    continue;

                if (!targets.TryGetValue(id, out var list))
                    targets[id] = list = new List<(string, ComponentRegistry)>();
                list.Add((patch.ID, components));
            }
        }

        if (targets.Count == 0)
            return;

        var depths = new Dictionary<string, int>();
        var matches = new List<(int Depth, string Patch, string Target, ComponentRegistry Components)>();
        foreach (var proto in _proto.EnumeratePrototypes<EntityPrototype>())
        {
            matches.Clear();
            foreach (var (id, _) in _proto.EnumerateAllParents<EntityPrototype>(proto.ID, includeSelf: true))
            {
                if (!targets.TryGetValue(id, out var list))
                    continue;

                foreach (var (patch, components) in list)
                    matches.Add((GetDepth(id, depths), patch, id, components));
            }

            if (matches.Count == 0)
                continue;

            // Parents first, so a patch on a child overrides what its parent's patch gave it.
            matches.Sort((a, b) =>
            {
                var depth = a.Depth.CompareTo(b.Depth);
                if (depth != 0)
                    return depth;

                var patch = string.CompareOrdinal(a.Patch, b.Patch);
                return patch != 0 ? patch : string.CompareOrdinal(a.Target, b.Target);
            });

            foreach (var (_, _, _, components) in matches)
            {
                foreach (var (name, entry) in components)
                {
                    var copy = _serialization.CreateCopy(entry.Component, notNullableOverride: true);
                    proto.Components[name] = new EntityPrototype.ComponentRegistryEntry(copy);
                }
            }
        }
    }

    /// <summary>The number of ancestors: always larger for a descendant than for any of its parents.</summary>
    private int GetDepth(string id, Dictionary<string, int> cache)
    {
        if (!cache.TryGetValue(id, out var depth))
            cache[id] = depth = _proto.EnumerateAllParents<EntityPrototype>(id).Count();

        return depth;
    }
}

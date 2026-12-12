// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Linq;
using System.Numerics;
using Content.Grit.Shared.MartialArts.DragonRage;
using Content.Shared.Tag;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using DrawDepthEnum = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// «Драконий раж» visuals: electric silhouettes (a copy of his sprite in our own electric shader: blue-white energy
/// with a bright rim, a glow outline, crawling sparks; fading out, or in when he comes back from «Перегрузка»), his
/// disappearance during «Перегрузка», and the lightning / time-stop overlays.
/// </summary>
public sealed partial class DragonRageVisualsSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private IOverlayManager _overlays = default!;

    private DragonRageLightningOverlay _lightning = default!;
    private DragonRageTimeStopOverlay _timeStop = default!;

    private static readonly ProtoId<TagPrototype> HideContextMenuTag = "HideContextMenu";
    private static readonly ProtoId<ShaderPrototype> SilhouetteShader = "DragonRageSilhouette";
    private const string SilhouetteShaderId = "dragon-rage-silhouette";

    private static readonly Color ColorLight = Color.FromHex("#9fe4ff");
    private static readonly Color ColorDeep = Color.FromHex("#2a6dff");

    private readonly Dictionary<EntityUid, ShaderInstance> _shaders = new();
    private readonly HashSet<EntityUid> _hidden = new();
    private readonly List<EntityUid> _toShow = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DragonRageSilhouetteComponent, ComponentStartup>(OnSilhouetteStartup);
        SubscribeLocalEvent<DragonRageSilhouetteComponent, ComponentShutdown>(OnSilhouetteShutdown);

        _lightning = new DragonRageLightningOverlay(EntityManager);
        _timeStop = new DragonRageTimeStopOverlay(EntityManager);
        _overlays.AddOverlay(_lightning);
        _overlays.AddOverlay(_timeStop);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay(_lightning);
        _overlays.RemoveOverlay(_timeStop);
    }

    private static bool IsVanished(EntityUid uid, EntityManager ent)
    {
        return ent.HasComponent<DragonRageOverloadComponent>(uid)
               || ent.HasComponent<DragonRageVanishedComponent>(uid);
    }

    /// <summary>«Перегрузка» and the «Мгновенная реакция» cinematic: he is gone while it runs.</summary>
    private void UpdateHidden()
    {
        var query = EntityQueryEnumerator<SpriteComponent>();
        while (query.MoveNext(out var uid, out var sprite))
        {
            if (!IsVanished(uid, EntityManager))
                continue;
            if (_hidden.Add(uid) || sprite.Visible)
                _sprite.SetVisible((uid, sprite), false);
        }

        _toShow.Clear();
        foreach (var uid in _hidden)
        {
            if (!IsVanished(uid, EntityManager))
                _toShow.Add(uid);
        }

        foreach (var uid in _toShow)
        {
            _hidden.Remove(uid);
            if (!TerminatingOrDeleted(uid) && TryComp<SpriteComponent>(uid, out var sprite))
                _sprite.SetVisible((uid, sprite), true);
        }
    }

    private void OnSilhouetteStartup(Entity<DragonRageSilhouetteComponent> ent, ref ComponentStartup args)
    {
        // Source may not be on the client yet (PVS / state applied after startup). FrameUpdate retries.
        TrySetupSilhouette(ent);
    }

    /// <summary>
    /// Copies the source's sprite and hangs the electric post-shader. Safe to call again if startup ran too early.
    /// </summary>
    private bool TrySetupSilhouette(Entity<DragonRageSilhouetteComponent> ent)
    {
        if (_shaders.ContainsKey(ent))
            return true;

        if (ent.Comp.Source is not { } source || !TryComp<SpriteComponent>(source, out var sourceSprite))
            return false;

        _tag.AddTag(ent, HideContextMenuTag);

        var sprite = EnsureComp<SpriteComponent>(ent);
        _sprite.CopySprite((source, sourceSprite), (ent.Owner, sprite));
        _sprite.SetVisible((ent.Owner, sprite), true);
        _sprite.SetDrawDepth((ent.Owner, sprite), (int) DrawDepthEnum.Mobs);
        _sprite.SetColor((ent.Owner, sprite), Color.White);
        _sprite.ClearPostShaders((ent.Owner, sprite));
        sprite.RenderOrder = 0;
        // No direction override: the silhouette entity is turned like he was (server), so the sprite picks the
        // same direction he showed, for every viewer's eye rotation.
        sprite.EnableDirectionOverride = false;

        for (var i = 0; i < sprite.AllLayers.Count(); i++)
        {
            if (_sprite.TryGetLayer((ent.Owner, sprite), i, out var layer, false) && layer.ShaderPrototype != "DisplacedDraw")
                sprite.LayerSetShader(i, "unshaded");
        }

        var shader = _prototype.Index(SilhouetteShader).InstanceUnique();
        _shaders[ent] = shader;
        UpdateShader(ent, sprite, shader, Alpha(ent.Comp));
        _sprite.SetPostShader((ent.Owner, sprite), new SpriteComponent.PostShaderArgs(SilhouetteShaderId, shader));
        return true;
    }

    private void OnSilhouetteShutdown(Entity<DragonRageSilhouetteComponent> ent, ref ComponentShutdown args)
    {
        if (_shaders.Remove(ent, out var shader))
            shader.Dispose();
    }

    private float Alpha(DragonRageSilhouetteComponent comp)
    {
        var lifetime = Math.Max(0.05f, comp.Lifetime);
        var t = Math.Clamp((float) (_timing.CurTime - comp.Spawned).TotalSeconds / lifetime, 0f, 1f);
        var fade = comp.Reverse ? t : 1f - t;
        // A quick flicker on the way, like a dying arc.
        var flicker = 0.85f + 0.15f * MathF.Sin((float) _timing.CurTime.TotalSeconds * 60f);
        return comp.Alpha * fade * flicker;
    }

    private void UpdateShader(EntityUid uid, SpriteComponent sprite, ShaderInstance shader, float alpha)
    {
        shader.SetParameter("colorLight", new Vector3(ColorLight.R, ColorLight.G, ColorLight.B));
        shader.SetParameter("colorDeep", new Vector3(ColorDeep.R, ColorDeep.G, ColorDeep.B));
        shader.SetParameter("alpha", Math.Clamp(alpha, 0f, 1f));
        shader.SetParameter("t", (float) (_timing.RealTime.TotalSeconds % 1000.0));
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        UpdateHidden();

        var query = EntityQueryEnumerator<DragonRageSilhouetteComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (!_shaders.ContainsKey(uid))
                TrySetupSilhouette((uid, comp));

            if (!_shaders.TryGetValue(uid, out var shader) || !TryComp<SpriteComponent>(uid, out var sprite))
                continue;

            UpdateShader(uid, sprite, shader, Alpha(comp));
        }
    }
}

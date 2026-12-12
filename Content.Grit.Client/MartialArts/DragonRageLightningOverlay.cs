// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Grit.Shared.MartialArts.DragonRage;
using Content.Shared.Mobs.Components;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Grit.Client.MartialArts;

/// <summary>
/// «Драконий раж» lightning, drawn procedurally every frame (added glow, no sprite reuse):
/// <list type="bullet">
/// <item>bolts (<see cref="DragonRageBoltComponent"/>): a jagged branching arc that re-strikes and fades;</item>
/// <item>«Перегрузка»: no bubble, the whole space is full of chaotic discharges, re-struck 20 times a second,
/// with arcs jumping into whoever is inside;</item>
/// <item>the crackle on someone «Молниеносный рывок» went through, and around him during «Молниеносная скорость».</item>
/// </list>
/// </summary>
public sealed class DragonRageLightningOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> AdditiveShader = "DragonRageAdditive";
    private static readonly ResPath GlowRsi = new("/Textures/_Grit/Effects/dragon_rage_glow.rsi");

    private static readonly Color Deep = Color.FromHex("#2a4cff");
    private static readonly Color Blue = Color.FromHex("#4aa6ff");
    private static readonly Color Core = Color.FromHex("#f2fbff");

    private readonly IEntityManager _entMan;
    private readonly IGameTiming _timing;
    private readonly SharedTransformSystem _transform;
    private readonly EntityLookupSystem _lookup;
    private readonly ShaderInstance _shader;
    private readonly Texture _line;
    private readonly Texture _dot;

    private readonly List<Vector2> _points = new();
    private readonly List<Vector2> _branch = new();
    private readonly HashSet<Entity<MobStateComponent>> _mobs = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public DragonRageLightningOverlay(IEntityManager entMan)
    {
        _entMan = entMan;
        _timing = IoCManager.Resolve<IGameTiming>();
        _transform = entMan.System<SharedTransformSystem>();
        _lookup = entMan.System<EntityLookupSystem>();
        var sprite = entMan.System<SpriteSystem>();
        _shader = IoCManager.Resolve<IPrototypeManager>().Index(AdditiveShader).Instance();
        _line = sprite.Frame0(new SpriteSpecifier.Rsi(GlowRsi, "line"));
        _dot = sprite.Frame0(new SpriteSpecifier.Rsi(GlowRsi, "dot"));
        // Over the time-stop field, so the lightning keeps its colour.
        ZIndex = 1;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var bounds = args.WorldAABB.Enlarged(6f);
        var now = _timing.CurTime;
        var real = _timing.RealTime.TotalSeconds;
        handle.UseShader(_shader);

        var bolts = _entMan.EntityQueryEnumerator<DragonRageBoltComponent, TransformComponent>();
        while (bolts.MoveNext(out var uid, out var bolt, out var xform))
        {
            if (xform.MapID != args.MapId || !bounds.Contains(bolt.From) && !bounds.Contains(bolt.To))
                continue;

            // A default Spawned (TimeSpan.Zero) means the networked field has not arrived yet —
            // treat it as "just struck" instead of "expired at the start of the round".
            // A Spawned in the future (clock skew / time-offset) is also drawn at full brightness.
            float life;
            if (bolt.Lifetime <= 0f || bolt.Spawned == default || now <= bolt.Spawned)
                life = 0f;
            else
                life = (float) ((now - bolt.Spawned).TotalSeconds / bolt.Lifetime);
            if (life >= 1f)
                continue;
            // Re-strikes about 25 times a second, dimmer and dimmer.
            var strike = (int) (real * 25.0);
            var fade = (1f - life * life) * (strike % 3 == 0 ? 1f : 0.8f);
            DrawBolt(handle, bolt.From, bolt.To, bolt.Width, bolt.Branches, bolt.Seed * 31 + strike / 2, fade);
        }

        var overloads = _entMan.EntityQueryEnumerator<DragonRageOverloadComponent, TransformComponent>();
        while (overloads.MoveNext(out var uid, out var overload, out var xform))
        {
            if (xform.MapID != args.MapId || now >= overload.End)
                continue;

            var center = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(center))
                continue;

            DrawDischarges(handle, uid, center, xform.MapID, MathF.Max(1f, overload.Radius), real);
        }

        var shocked = _entMan.EntityQueryEnumerator<DragonRageShockedComponent, TransformComponent>();
        while (shocked.MoveNext(out var uid, out var shock, out var xform))
        {
            if (xform.MapID != args.MapId || now >= shock.End)
                continue;

            var pos = _transform.GetWorldPosition(xform);
            if (bounds.Contains(pos))
                DrawCrackle(handle, uid, pos, 0.6f, 2, real, 12.0);
        }

        var speeds = _entMan.EntityQueryEnumerator<DragonRageLightningSpeedComponent, TransformComponent>();
        while (speeds.MoveNext(out var uid, out var speed, out var xform))
        {
            if (xform.MapID != args.MapId || now >= speed.End)
                continue;

            var pos = _transform.GetWorldPosition(xform);
            if (bounds.Contains(pos))
                DrawCrackle(handle, uid, pos, 0.8f, 3, real, 16.0);
        }

        handle.UseShader(null);
    }

    /// <summary>The «Перегрузка» space: dozens of short and long arcs at random, a haze of glow, arcs into people.</summary>
    private void DrawDischarges(DrawingHandleWorld handle, EntityUid uid, Vector2 center, MapId map, float radius, double real)
    {
        var tick = (int) (real * 20.0);
        var rng = new System.Random(unchecked(uid.Id * 7919 + tick * 104729));

        // Faint glowing haze, no edge.
        for (var i = 0; i < 10; i++)
        {
            var p = center + RandomInDisc(rng, radius * 0.9f);
            var size = 1.2f + (float) rng.NextDouble() * 1.6f;
            handle.DrawTextureRect(_dot, Box2.CenteredAround(p, new Vector2(size, size)), Deep.WithAlpha(0.12f));
        }

        // Short crackles all over.
        for (var i = 0; i < 16; i++)
        {
            var a = center + RandomInDisc(rng, radius);
            var dir = RandomDir(rng);
            var b = a + dir * (0.6f + (float) rng.NextDouble() * 1.8f);
            DrawBolt(handle, a, b, 0.25f + (float) rng.NextDouble() * 0.15f, 1, rng.Next(), 0.55f + (float) rng.NextDouble() * 0.45f);
        }

        // Long discharges across the space.
        for (var i = 0; i < 4; i++)
        {
            var a = center + RandomInDisc(rng, radius);
            var b = center + RandomInDisc(rng, radius);
            if ((a - b).LengthSquared() < radius * radius * 0.5f)
                b = center - (a - center);
            DrawBolt(handle, a, b, 0.45f, 3, rng.Next(), 0.7f + (float) rng.NextDouble() * 0.3f);
        }

        // Into whoever is inside.
        _mobs.Clear();
        _lookup.GetEntitiesInRange(new MapCoordinates(center, map), radius, _mobs);
        foreach (var mob in _mobs)
        {
            if (mob.Owner == uid || rng.NextDouble() > 0.6)
                continue;

            var target = _transform.GetWorldPosition(mob.Owner);
            var from = center + RandomInDisc(rng, radius);
            DrawBolt(handle, from, target, 0.4f, 2, rng.Next(), 0.9f);
        }
    }

    private void DrawCrackle(DrawingHandleWorld handle, EntityUid uid, Vector2 pos, float reach, int count, double real, double rate)
    {
        var tick = (int) (real * rate);
        var rng = new System.Random(unchecked(uid.Id * 6151 + tick * 31337));
        for (var i = 0; i < count; i++)
        {
            if (rng.NextDouble() < 0.3)
                continue;

            var dir = RandomDir(rng);
            var a = pos + dir * 0.15f;
            var bend = RandomDir(rng) * 0.3f;
            var b = pos + Vector2.Normalize(dir + bend) * reach * (0.6f + (float) rng.NextDouble() * 0.4f);
            DrawBolt(handle, a, b, 0.22f, 1, rng.Next(), 0.85f);
        }
    }

    private void DrawBolt(DrawingHandleWorld handle, Vector2 from, Vector2 to, float width, int branches, int seed, float intensity)
    {
        var length = (to - from).Length();
        if (length < 0.05f || intensity <= 0.01f)
            return;

        var rng = new System.Random(seed);
        var depth = length > 3f ? 5 : length > 1.2f ? 4 : 3;
        Jag(rng, from, to, 0.22f, depth, _points);
        Stroke(handle, _points, width, intensity);

        for (var i = 0; i < branches && _points.Count > 4; i++)
        {
            var at = rng.Next(1, _points.Count - 2);
            var p = _points[at];
            var dir = Vector2.Normalize(_points[at + 1] - p);
            var turn = (float) ((rng.NextDouble() * 0.7 + 0.35) * (rng.Next(2) == 0 ? -1 : 1));
            var branchDir = new Angle(turn).RotateVec(dir);
            var end = p + branchDir * length * (0.18f + (float) rng.NextDouble() * 0.25f);
            Jag(rng, p, end, 0.3f, Math.Max(2, depth - 2), _branch);
            Stroke(handle, _branch, width * 0.55f, intensity * 0.75f);
        }
    }

    /// <summary>Midpoint displacement: a jagged line from a to b.</summary>
    private static void Jag(System.Random rng, Vector2 a, Vector2 b, float jag, int depth, List<Vector2> points)
    {
        points.Clear();
        points.Add(a);
        points.Add(b);
        var amp = jag;
        for (var d = 0; d < depth; d++)
        {
            for (var i = points.Count - 1; i > 0; i--)
            {
                var p = points[i - 1];
                var q = points[i];
                var seg = q - p;
                var len = seg.Length();
                if (len < 0.0001f)
                    continue;

                var normal = new Vector2(-seg.Y, seg.X) / len;
                var offset = (float) (rng.NextDouble() * 2.0 - 1.0) * amp * len;
                points.Insert(i, (p + q) / 2f + normal * offset);
            }

            amp *= 0.55f;
        }
    }

    /// <summary>Wide deep-blue glow, a blue body and a thin white-hot core.</summary>
    private void Stroke(DrawingHandleWorld handle, List<Vector2> points, float width, float intensity)
    {
        DrawPass(handle, points, width * 1.6f, Deep.WithAlpha(0.45f * intensity), true);
        DrawPass(handle, points, width * 0.6f, Blue.WithAlpha(0.8f * intensity), false);
        DrawPass(handle, points, MathF.Max(0.05f, width * 0.18f), Core.WithAlpha(intensity), false);
    }

    private void DrawPass(DrawingHandleWorld handle, List<Vector2> points, float width, Color color, bool joints)
    {
        for (var i = 0; i < points.Count - 1; i++)
        {
            var a = points[i];
            var b = points[i + 1];
            var seg = b - a;
            var len = seg.Length();
            if (len < 0.0001f)
                continue;

            var mid = (a + b) / 2f;
            var box = Box2.CenteredAround(mid, new Vector2(len + width * 0.3f, width));
            handle.DrawTextureRect(_line, new Box2Rotated(box, new Angle(MathF.Atan2(seg.Y, seg.X)), mid), color);
        }

        if (!joints)
            return;

        var ends = width * 1.4f;
        handle.DrawTextureRect(_dot, Box2.CenteredAround(points[0], new Vector2(ends, ends)), color);
        handle.DrawTextureRect(_dot, Box2.CenteredAround(points[^1], new Vector2(ends, ends)), color);
    }

    private static Vector2 RandomDir(System.Random rng)
    {
        var a = rng.NextDouble() * Math.PI * 2.0;
        return new Vector2((float) Math.Cos(a), (float) Math.Sin(a));
    }

    private static Vector2 RandomInDisc(System.Random rng, float radius)
    {
        return RandomDir(rng) * MathF.Sqrt((float) rng.NextDouble()) * radius;
    }
}

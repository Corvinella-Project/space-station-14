// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Grit.Shared.Combat;
using Content.Grit.Shared.Combat.Components;
using Content.Grit.Shared.Combat.Systems;
using Content.Grit.Shared.MartialArts.DragonRage;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Grit.Client.Combat;

/// <summary>
/// Combat icons over the head: a fist (a boot for a kick) that reddens through the wind-up, and a shield that is
/// blue while blocking and gold for a moment after a parry, a yellow winged foot for «Уворот». Unshaded, so they read in the dark too.
/// Under a wind-up icon a thin red bar fills over the wind-up; a shove winds up blue (icon and bar). There are no arcs or bands on the floor.
/// </summary>
public sealed partial class CombatHeadIconOverlay : Overlay
{
    private readonly IEntityManager _entMan;
    private readonly IGameTiming _timing;
    private readonly SharedTransformSystem _transform;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    private static readonly Color ShieldColor = Color.FromHex("#4fa8ff");
    private static readonly Color ShieldParryColor = Color.FromHex("#ffc928");
    private static readonly Color FistStartColor = Color.White;
    private static readonly Color FistEndColor = Color.FromHex("#ff2a1a");
    /// <summary>A shove winds up blue instead of the strike's red (icon and bar).</summary>
    public static readonly Color ShoveEndColor = Color.FromHex("#3f8cff");

    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded";
    private static readonly ResPath IconsRsi = new("/Textures/_Grit/Interface/Misc/combat_icons.rsi");
    public static readonly SpriteSpecifier FistIcon = new SpriteSpecifier.Rsi(IconsRsi, "fist");
    public static readonly SpriteSpecifier ShieldIcon = new SpriteSpecifier.Rsi(IconsRsi, "shield");
    private static readonly ResPath ChargedShieldRsi = new("/Textures/_Grit/Interface/Misc/dragon_rage_reaction_shield.rsi");
    public static readonly SpriteSpecifier ChargedShieldIcon = new SpriteSpecifier.Rsi(ChargedShieldRsi, "shield");
    private static readonly Color ChargedShieldColorA = Color.FromHex("#4fa8ff");
    private static readonly Color ChargedShieldColorB = Color.FromHex("#e8fbff");
    public static readonly SpriteSpecifier KickIcon = new SpriteSpecifier.Rsi(IconsRsi, "kick");
    public static readonly SpriteSpecifier DodgeIcon = new SpriteSpecifier.Rsi(IconsRsi, "dodge");
    public static readonly Color DodgeColor = Color.FromHex("#ffd21f");
    /// <summary>The held dodge of «Драконий раж».</summary>
    public static readonly Color HeldDodgeColor = Color.FromHex("#3fb4ff");

    // Wind-up bar under the icon, tiles.
    private const float BarWidth = 0.5f;
    private const float BarHeight = 0.05f;
    private const float BarGap = 0.03f;
    private const float BarBorder = 1f / 32f;
    public static readonly Color BarColor = Color.FromHex("#ff2a1a");
    private static readonly Color BarBackColor = Color.FromHex("#1a0d0b");

    /// <summary>Where the icon sits over the mob's centre, tiles (screen-up).</summary>
    private const float IconHeight = 0.62f;

    private readonly ShaderInstance _unshaded;
    private readonly SpriteSystem _sprite;
    /// <summary>Progress &lt; 0: no wind-up bar under the icon.</summary>
    private readonly List<(Vector2 Pos, SpriteSpecifier Icon, Color Color, float Scale, float Progress, Color Bar)> _icons = new();

    public CombatHeadIconOverlay(IEntityManager entMan, IGameTiming timing, IPrototypeManager prototype)
    {
        _entMan = entMan;
        _timing = timing;
        _transform = entMan.System<SharedTransformSystem>();
        _sprite = entMan.System<SpriteSystem>();
        _unshaded = prototype.Index(UnshadedShader).Instance();
        ZIndex = 5;
    }

    /// <summary>Colour of the wind-up fist at <paramref name="progress"/> (0..1).</summary>
    /// <summary>Corvinella - the «Тяжёлая атака» icon and bar are orange.</summary>
    public static readonly Color PowerEndColor = Color.FromHex("#ff8c1a");

    public static Color PowerColor(float progress)
    {
        return Color.InterpolateBetween(FistStartColor, PowerEndColor, Math.Clamp(progress, 0f, 1f));
    }

    public static Color FistColor(float progress, bool shove = false)
    {
        return Color.InterpolateBetween(FistStartColor, shove ? ShoveEndColor : FistEndColor, Math.Clamp(progress, 0f, 1f));
    }

    /// <summary>Colour of the guard shield; null when no shield is shown.</summary>
    public static Color? ShieldIconColor(bool blocking, bool parryFlash)
    {
        if (parryFlash)
            return ShieldParryColor;
        return blocking ? ShieldColor : null;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var bounds = args.WorldAABB.Enlarged(1f);
        var now = _timing.CurTime;
        _icons.Clear();
        handle.UseShader(_unshaded);

        var blockers = _entMan.EntityQueryEnumerator<CombatBlockComponent, TransformComponent>();
        while (blockers.MoveNext(out _, out var block, out var xform))
        {
            var flash = block.LastParry != TimeSpan.Zero && now >= block.LastParry && now < block.LastParry + block.ParryFlashDuration;
            if (ShieldIconColor(block.Blocking, flash) is not { } shieldColor || xform.MapID != args.MapId)
                continue;

            var pos = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(pos))
                continue;

            _icons.Add((pos, ShieldIcon, shieldColor.WithAlpha(flash ? block.ParryIconAlpha : block.ShieldIconAlpha), flash ? 1.15f : 1f, -1f, BarColor));
        }

        // «Мгновенная реакция»: the same shield shape, size and placement as the F-block icon,
        // recolored as a charged heater with a crackling animated RSI.
        var reactions = _entMan.EntityQueryEnumerator<DragonRageReactionComponent, TransformComponent>();
        while (reactions.MoveNext(out _, out var reaction, out var xform))
        {
            if (reaction.Consumed || now >= reaction.End || xform.MapID != args.MapId)
                continue;

            var pos = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(pos))
                continue;

            var pulse = 1f + 0.08f * MathF.Sin((float) now.TotalSeconds * 14f);
            var crackle = 0.82f + 0.18f * MathF.Abs(MathF.Sin((float) now.TotalSeconds * 37f));
            var color = Color.InterpolateBetween(ChargedShieldColorA, ChargedShieldColorB, crackle).WithAlpha(0.95f);
            _icons.Add((pos, ChargedShieldIcon, color, pulse, -1f, BarColor));
        }

        // «Уворот»: a yellow winged foot while the dodge is up and a moment after.
        var dodgers = _entMan.EntityQueryEnumerator<CombatDodgeComponent, TransformComponent>();
        while (dodgers.MoveNext(out var dodgerUid, out var dodge, out var xform))
        {
            // «Драконий раж»: a blue winged foot for as long as the key is held (shots are blinked away from).
            if (dodge.Held && xform.MapID == args.MapId && _entMan.HasComponent<DragonRageComponent>(dodgerUid))
            {
                var heldPos = _transform.GetWorldPosition(xform);
                if (bounds.Contains(heldPos))
                    _icons.Add((heldPos, DodgeIcon, HeldDodgeColor.WithAlpha(Math.Max(dodge.IconAlpha, 0.9f)), 1.1f, -1f, BarColor));
                continue;
            }

            if (dodge.DodgeStart == TimeSpan.Zero
                || now < dodge.DodgeStart
                || now >= dodge.ActiveUntil + dodge.IconLinger
                || xform.MapID != args.MapId)
            {
                continue;
            }

            var pos = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(pos))
                continue;

            var fade = now < dodge.ActiveUntil
                ? 1f
                : 1f - (float) ((now - dodge.ActiveUntil).TotalSeconds / Math.Max(0.01, dodge.IconLinger.TotalSeconds));
            _icons.Add((pos, DodgeIcon, DodgeColor.WithAlpha(dodge.IconAlpha * Math.Clamp(fade, 0f, 1f)), 1.1f, -1f, BarColor));
        }

        var windups = _entMan.EntityQueryEnumerator<MeleeWindupComponent>();
        var visuals = _entMan.System<CombatVisualsSystem>();
        while (windups.MoveNext(out var weapon, out var windup))
        {
            if (windup.PendingKind == MeleeWindupKind.None
                || windup.PendingUser is not { } user
                || !_entMan.TryGetComponent<TransformComponent>(user, out var xform)
                || xform.MapID != args.MapId)
            {
                continue;
            }

            var pos = _transform.GetWorldPosition(xform);
            if (!bounds.Contains(pos))
                continue;

            // Someone else's wind-up starts from the beginning when it reaches us, not half-way through.
            var progress = visuals.GetShownProgress(weapon, windup, now);
            // A shield bash (the kick key with a shield in hand) shows the shield instead of the boot.
            var icon = windup.PendingKind != MeleeWindupKind.Kick
                ? FistIcon
                : _entMan.TryGetComponent<CombatKickComponent>(user, out var kick) && kick.PendingShieldBash ? ShieldIcon : KickIcon;
            // «Тяжёлая атака»: the same fist, but bigger.
            var scale = windup.PendingKind == MeleeWindupKind.Power ? 1.25f + 0.3f * progress : 1f + 0.2f * progress;
            var shove = windup.PendingKind == MeleeWindupKind.Shove;
            // Corvinella - «Тяжёлая атака» turns orange, not red.
            if (windup.PendingKind == MeleeWindupKind.Power)
            {
                _icons.Add((pos, icon, PowerColor(progress).WithAlpha(windup.IconAlpha), scale, progress, PowerEndColor));
                continue;
            }
            _icons.Add((pos, icon, FistColor(progress, shove).WithAlpha(windup.IconAlpha), scale, progress, shove ? ShoveEndColor : BarColor));
        }

        DrawIcons(handle, args, now);
        handle.UseShader(null);
    }

    private void DrawIcons(DrawingHandleWorld handle, in OverlayDrawArgs args, TimeSpan now)
    {
        if (_icons.Count == 0)
            return;

        // Keep the icons upright on screen whatever the eye rotation.
        var eyeRot = args.Viewport.Eye?.Rotation ?? default;
        var rotation = Matrix3Helpers.CreateRotation(-eyeRot);

        foreach (var (pos, icon, color, scale, progress, bar) in _icons)
        {
            var texture = _sprite.GetFrame(icon, now);
            var world = Matrix3Helpers.CreateTranslation(pos);
            var scaled = Matrix3x2.Multiply(Matrix3Helpers.CreateScale(new Vector2(scale, scale)), world);
            handle.SetTransform(Matrix3x2.Multiply(rotation, scaled));

            var size = texture.Size / (float) EyeManager.PixelsPerMeter;
            handle.DrawTexture(texture, new Vector2(-size.X / 2f, IconHeight / scale), color);

            // Wind-up bar: a thin red strip just under the icon, filling left to right (same shown progress
            // and alpha as the icon). Not scaled with the icon.
            if (progress >= 0f)
            {
                handle.SetTransform(Matrix3x2.Multiply(rotation, world));
                var top = IconHeight - BarGap;
                var bottom = top - BarHeight;
                var left = -BarWidth / 2f;
                handle.DrawRect(new Box2(left - BarBorder, bottom - BarBorder, left + BarWidth + BarBorder, top + BarBorder),
                    BarBackColor.WithAlpha(color.A * 0.8f));
                handle.DrawRect(new Box2(left, bottom, left + BarWidth * Math.Clamp(progress, 0f, 1f), top),
                    bar.WithAlpha(color.A));
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }
}

// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared._Grit.Weapons;

/// <summary>
/// Corvinella - put next to <c>ProjectileSpreadComponent</c> on a pellet-spread entity to scatter the pellets randomly
/// inside the spread cone instead of the even fan the gun system draws by default. Every pellet gets its own independent
/// angle, uniform inside the cone, and the pattern is different on every shot.
/// </summary>
/// <remarks>
/// The angles are a pure function of (tick, gun, shooter, pellet number), so the client prediction and the server draw
/// exactly the same pellets. Each pellet is hashed on its own with a 64 bit finalizer (splitmix64): the earlier version fed
/// one <c>System.Random</c> seeded with a djb2 hash of the tick, and the first outputs of <c>System.Random</c> for
/// neighbouring seeds are strongly correlated, so shots fired on neighbouring ticks looked alike and the pellets inside a
/// shot were not independent.
/// </remarks>
[RegisterComponent, NetworkedComponent]
public sealed partial class RandomPelletSpreadComponent : Component
{
    /// <summary>
    /// How many uniform rolls are averaged per pellet. 1 (default) = flat random over the whole cone,
    /// higher = tighter centre. Every roll is independent.
    /// </summary>
    [DataField]
    public int Samples = 1;

    /// <summary>
    /// Independent random pellet angles inside [center - spread/2, center + spread/2].
    /// </summary>
    /// <param name="center">Aim direction.</param>
    /// <param name="spread">Full width of the cone.</param>
    /// <param name="count">Number of pellets.</param>
    /// <param name="samples">Uniform rolls averaged per pellet.</param>
    /// <param name="tick">Game tick of the shot (the same on client and server).</param>
    /// <param name="gunId">Net id of the gun.</param>
    /// <param name="userId">Net id of the shooter, 0 when nobody holds the gun.</param>
    public static Angle[] Roll(Angle center, Angle spread, int count, int samples, uint tick, int gunId, int userId)
    {
        samples = Math.Max(1, samples);
        var shot = Mix(Mix(Mix(tick) ^ (uint) gunId) ^ (uint) userId);
        var angles = new Angle[count];
        for (var i = 0; i < count; i++)
        {
            var sum = 0.0;
            for (var s = 0; s < samples; s++)
                sum += Unit(Mix(shot + (ulong) (i * 64 + s + 1) * 0x9E3779B97F4A7C15UL));
            var t = sum / samples - 0.5; // -0.5 .. 0.5
            angles[i] = new Angle(center.Theta + spread.Theta * t);
        }
        return angles;
    }

    /// <summary>splitmix64 finalizer: every input bit flips about half of the output bits.</summary>
    private static ulong Mix(ulong x)
    {
        x += 0x9E3779B97F4A7C15UL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    /// <summary>Top 53 bits as a double in [0, 1).</summary>
    private static double Unit(ulong x) => (x >> 11) * (1.0 / (1UL << 53));
}

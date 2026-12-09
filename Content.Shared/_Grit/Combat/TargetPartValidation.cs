// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared._Shitmed.Targeting;

namespace Content.Shared._Grit.Combat;

/// <summary>
/// The aimed body part comes from the client («кукла» цели): only one real part is accepted, anything else
/// (zero, a mask like <see cref="TargetBodyPart.All"/>, a value outside the enum) is dropped.
/// </summary>
public static class TargetPartValidation
{
    /// <summary>Is this a single real body part?</summary>
    public static bool IsValid(TargetBodyPart part)
    {
        var bits = (ushort) part;
        return bits != 0 && (bits & (bits - 1)) == 0 && (part & TargetBodyPart.All) == part;
    }

    /// <summary>The part itself when it is valid, otherwise <paramref name="fallback"/>.</summary>
    public static TargetBodyPart Sanitize(TargetBodyPart part, TargetBodyPart fallback = TargetBodyPart.Chest)
    {
        return IsValid(part) ? part : fallback;
    }
}

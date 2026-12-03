// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using Content.Shared._Grit.SoftCrit;
using Content.Shared.Chat;
using Robust.Shared.Random;

namespace Content.Server._Grit.SoftCrit;

/// <summary>
/// Corvinella - soft crit speech: only whispers, letters get swallowed (replaced with ".", ".." or "..."),
/// and radio messages lose even more.
/// </summary>
public sealed class SoftCritSpeechSystem : EntitySystem
{
    [Dependency] private readonly IRobustRandom _random = default!;

    /// <summary>
    /// Chance for every letter to be swallowed when whispering.
    /// </summary>
    public const float WhisperSlur = 0.3f;

    /// <summary>
    /// Extra chance on the radio, applied on top of the whisper slur.
    /// </summary>
    public const float RadioSlur = 0.35f;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SoftCritStateComponent, SpeechTypeEvent>(OnSpeechType);
        SubscribeLocalEvent<SoftCritStateComponent, TransformSpeechEvent>(OnTransformSpeech);
        SubscribeLocalEvent<SoftCritStateComponent, RadioMessageEvent>(OnRadioMessage);
    }

    private void OnSpeechType(Entity<SoftCritStateComponent> ent, ref SpeechTypeEvent args)
    {
        args.Whisper = true;
    }

    private void OnTransformSpeech(EntityUid uid, SoftCritStateComponent comp, TransformSpeechEvent args)
    {
        args.Message = Slur(args.Message, WhisperSlur);
    }

    private void OnRadioMessage(Entity<SoftCritStateComponent> ent, ref RadioMessageEvent args)
    {
        args.Message = Slur(args.Message, RadioSlur);
    }

    /// <summary>
    /// Swallows random letters: a letter (and up to two following letters) becomes ".", ".." or "...".
    /// The first letter of the message is kept so it never turns into dots only.
    /// </summary>
    public string Slur(string message, float chance)
    {
        var builder = new StringBuilder(message.Length);
        var first = true;
        for (var i = 0; i < message.Length; i++)
        {
            var c = message[i];
            if (!char.IsLetter(c) || first || !_random.Prob(chance))
            {
                if (char.IsLetter(c))
                    first = false;
                builder.Append(c);
                continue;
            }

            builder.Append('.', _random.Next(1, 4));
            var skip = _random.Next(0, 3);
            while (skip > 0 && i + 1 < message.Length && char.IsLetter(message[i + 1]))
            {
                i++;
                skip--;
            }
        }

        return builder.ToString();
    }
}

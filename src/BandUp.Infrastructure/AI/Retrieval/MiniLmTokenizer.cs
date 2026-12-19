using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BandUp.Application.Features.Search;

namespace BandUp.Infrastructure.AI.Retrieval;

internal sealed record ModelInput(string Text, string? Pair = null);

internal sealed record TokenBatch(long[] InputIds, long[] AttentionMask, long[] TokenTypeIds, int Rows, int Columns);

/// <summary>Implements the uncased BERT WordPiece tokenization shared by the two pinned bundles.</summary>
internal sealed partial class MiniLmTokenizer(IReadOnlyDictionary<string, int> vocabulary)
{
    private const int Unknown = 100;
    private const int Classification = 101;
    private const int Separator = 102;
    private const int MaxWordRunes = 100;

    internal static MiniLmTokenizer FromVerifiedJson(byte[] json)
    {
        using var tokenizer = JsonDocument.Parse(json);
        var vocab = tokenizer.RootElement.GetProperty("model").GetProperty("vocab");
        return new(vocab.EnumerateObject().ToDictionary(token => token.Name, token => token.Value.GetInt32(),
            StringComparer.Ordinal));
    }

    internal TokenBatch Encode(IReadOnlyList<ModelInput> inputs, int offset, int count, int limit,
        CancellationToken cancellationToken = default)
    {
        var sequences = new List<(List<int> Ids, int SecondSegment)>(count);
        int width = 0;
        for (int row = 0; row < count; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ModelInput input = inputs[offset + row];
            var ids = new List<int> { Classification };
            int specials = input.Pair is null ? 1 : 2;
            Append(input.Text, ids, limit - specials, limit, cancellationToken);
            ids.Add(Separator);
            int secondSegment = ids.Count;
            if (input.Pair is not null)
            {
                Append(input.Pair, ids, limit - 1, limit, cancellationToken);
                ids.Add(Separator);
            }

            sequences.Add((ids, secondSegment));
            width = Math.Max(width, ids.Count);
        }

        // [PAD] and padding segment IDs are zero. A literal [PAD] in the input still has mask 1.
        var inputIds = new long[count * width];
        var attentionMask = new long[inputIds.Length];
        var tokenTypeIds = new long[inputIds.Length];
        for (int row = 0; row < count; row++)
        {
            var (ids, secondSegment) = sequences[row];
            for (int column = 0; column < ids.Count; column++)
            {
                int index = row * width + column;
                inputIds[index] = ids[column];
                attentionMask[index] = 1;
                tokenTypeIds[index] = column >= secondSegment ? 1 : 0;
            }
        }

        return new(inputIds, attentionMask, tokenTypeIds, count, width);
    }

    private void Append(string text, List<int> ids, int maxCount, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        int offset = 0;
        // The reference recognizes literal special tokens before lowercase and punctuation splitting.
        foreach (var match in Specials().EnumerateMatches(text.AsSpan()))
        {
            AppendWords(text.AsSpan(offset, match.Index - offset), ids, maxCount, limit, cancellationToken);
            ids.Add(vocabulary[text.Substring(match.Index, match.Length)]);
            CheckLimit(ids.Count, maxCount, limit);
            offset = match.Index + match.Length;
        }

        AppendWords(text.AsSpan(offset), ids, maxCount, limit, cancellationToken);
    }

    private void AppendWords(ReadOnlySpan<char> text, List<int> ids, int maxCount, int limit,
        CancellationToken cancellationToken)
    {
        var cleaned = new StringBuilder(text.Length);
        Span<char> utf16 = stackalloc char[2];
        int visited = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if ((visited++ & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (rune.Value is '\t' or '\n' or '\r' || Rune.IsWhiteSpace(rune)
                && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Control)
            {
                cleaned.Append(' ');
            }
            // tokenizers 0.19.1 removes controls, format characters and private-use characters.
            // Unassigned scalars survive cleaning and participate in WordPiece.
            else if (rune.Value != 0xfffd && Rune.GetUnicodeCategory(rune) is not
                (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse))
            {
                if (rune.Value is >= 0xfdd0 and <= 0xfdef || (rune.Value & 0xffff) >= 0xfffe)
                {
                    // Windows normalization rejects noncharacters. They survive reference cleaning
                    // and force an unknown word, so use the now-vacant replacement character as a marker.
                    cleaned.Append('\ufffd');
                }
                else if (IsChinese(rune.Value))
                {
                    cleaned.Append(' ').Append(utf16[..rune.EncodeToUtf16(utf16)]).Append(' ');
                }
                else
                {
                    cleaned.Append(utf16[..rune.EncodeToUtf16(utf16)]);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var word = new StringBuilder(MaxWordRunes * 2);
        int wordRunes = 0;
        bool unknownWord = false;
        visited = 0;
        foreach (Rune rune in cleaned.ToString().Normalize(NormalizationForm.FormD).EnumerateRunes())
        {
            if ((visited++ & 127) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            bool punctuation = IsPunctuation(rune);
            if (Rune.IsWhiteSpace(rune) || punctuation)
            {
                FlushWord();
                if (punctuation)
                {
                    AppendWord(rune.ToString(), ids, cancellationToken);
                    CheckLimit(ids.Count, maxCount, limit);
                }
            }
            else if (!unknownWord && Rune.GetUnicodeCategory(rune) != UnicodeCategory.NonSpacingMark)
            {
                if (++wordRunes > MaxWordRunes || rune.Value == 0xfffd)
                {
                    unknownWord = true;
                }
                else
                {
                    word.Append(utf16[..Rune.ToLowerInvariant(rune).EncodeToUtf16(utf16)]);
                }
            }
        }

        FlushWord();

        void FlushWord()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (unknownWord)
            {
                ids.Add(Unknown);
            }
            else if (wordRunes > 0)
            {
                AppendWord(word.ToString(), ids, cancellationToken);
            }

            CheckLimit(ids.Count, maxCount, limit);
            word.Clear();
            wordRunes = 0;
            unknownWord = false;
        }
    }

    private void AppendWord(string word, List<int> ids, CancellationToken cancellationToken)
    {
        int firstPiece = ids.Count;
        int start = 0;
        while (start < word.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int end = word.Length;
            while (end > start)
            {
                string piece = word[start..end];
                if (vocabulary.TryGetValue(start == 0 ? piece : "##" + piece, out int id))
                {
                    ids.Add(id);
                    break;
                }

                end -= char.IsLowSurrogate(word[end - 1]) ? 2 : 1;
            }

            if (end == start)
            {
                ids.RemoveRange(firstPiece, ids.Count - firstPiece);
                ids.Add(Unknown);
                return;
            }

            start = end;
        }
    }

    private static void CheckLimit(int count, int maxCount, int limit)
    {
        if (count > maxCount)
        {
            throw new InferenceInputLimitException(InferenceInputLimit.Tokens, limit,
                $"Input exceeds the model limit of {limit} tokens including special tokens.");
        }
    }

    private static bool IsPunctuation(Rune rune) =>
        rune.Value is >= 33 and <= 47 or >= 58 and <= 64 or >= 91 and <= 96 or >= 123 and <= 126
        || Rune.IsPunctuation(rune);

    private static bool IsChinese(int codePoint) =>
        codePoint is >= 0x4e00 and <= 0x9fff or >= 0x3400 and <= 0x4dbf or >= 0x20000 and <= 0x2a6df
        or >= 0x2a700 and <= 0x2b73f or >= 0x2b740 and <= 0x2b81f or >= 0x2b920 and <= 0x2ceaf
        or >= 0xf900 and <= 0xfaff or >= 0x2f800 and <= 0x2fa1f;

    [GeneratedRegex(@"\[(?:PAD|UNK|CLS|SEP|MASK)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Specials();
}

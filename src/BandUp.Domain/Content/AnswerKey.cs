using BandUp.Domain.Common;

namespace BandUp.Domain.Content;

public sealed class AnswerKey : Entity
{
    private const string NotGiven = "Not Given";

    private readonly List<string> _acceptedVariants = [];

    private AnswerKey()
    {
    }

    internal AnswerKey(
        Guid questionId,
        QuestionType type,
        string correctAnswer,
        IEnumerable<string>? acceptedVariants)
    {
        QuestionId = questionId;
        SetAnswer(type, correctAnswer, acceptedVariants);
    }

    public Guid QuestionId { get; private set; }
    public string CorrectAnswer { get; private set; } = null!;
    public IReadOnlyList<string> AcceptedVariants => _acceptedVariants.AsReadOnly();
    public Guid? VerifiedBy { get; private set; }
    public DateTimeOffset? VerifiedAt { get; private set; }
    public bool IsVerified => VerifiedBy.HasValue && VerifiedAt.HasValue;

    internal bool IsNotGiven(QuestionType type) =>
        type == QuestionType.TrueFalseNotGiven && CorrectAnswer == NotGiven;

    internal void SetAnswer(QuestionType type, string correctAnswer, IEnumerable<string>? acceptedVariants)
    {
        if (string.IsNullOrWhiteSpace(correctAnswer) || correctAnswer.Contains('\0'))
        {
            throw new DomainException("An answer key requires a correct answer.");
        }

        string answer = correctAnswer.Trim();
        string[] variants = acceptedVariants?.ToArray() ?? [];

        if (type == QuestionType.TrueFalseNotGiven)
        {
            if (variants.Length != 0)
            {
                throw new DomainException("Accepted variants are only allowed for text answers.");
            }

            answer = answer.ToUpperInvariant() switch
            {
                "TRUE" => "True",
                "FALSE" => "False",
                "NOT GIVEN" => NotGiven,
                _ => throw new DomainException("A TFNG answer must be True, False or Not Given."),
            };
        }

        if (type.UsesOptionId())
        {
            if (variants.Length != 0 || !Guid.TryParseExact(answer, "D", out Guid optionId) || optionId == Guid.Empty)
            {
                throw new DomainException("A choice-based key requires one option ID and no variants.");
            }

            answer = optionId.ToString("D");
        }

        if (variants.Any(variant => string.IsNullOrWhiteSpace(variant) || variant.Contains('\0')))
        {
            throw new DomainException("Accepted variants require nonblank text without a null character.");
        }

        string[] normalizedVariants = variants.Select(variant => variant.Trim()).ToArray();
        if (CorrectAnswer == answer && _acceptedVariants.SequenceEqual(normalizedVariants, StringComparer.Ordinal))
        {
            return;
        }

        CorrectAnswer = answer;
        _acceptedVariants.Clear();
        _acceptedVariants.AddRange(normalizedVariants);
        InvalidateVerification();
    }

    internal void Verify(Guid verifiedBy, DateTimeOffset verifiedAt)
    {
        if (verifiedBy == Guid.Empty)
        {
            throw new DomainException("An answer key requires a verifier.");
        }

        VerifiedBy = verifiedBy;
        VerifiedAt = verifiedAt;
    }

    internal void InvalidateVerification()
    {
        VerifiedBy = null;
        VerifiedAt = null;
    }
}

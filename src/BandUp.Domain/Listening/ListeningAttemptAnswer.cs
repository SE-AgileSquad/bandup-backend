using BandUp.Domain.Common;

namespace BandUp.Domain.Listening;

public sealed class ListeningAttemptAnswer : Entity
{
    private ListeningAttemptAnswer() { }

    internal ListeningAttemptAnswer(Guid attemptId, Guid recordingVersionId, Guid answerSlotId, Guid? selectedOptionId, string? text)
    {
        AttemptId = attemptId;
        RecordingVersionId = recordingVersionId;
        AnswerSlotId = answerSlotId;
        Change(selectedOptionId, text);
    }

    public Guid AttemptId { get; private set; }
    public Guid RecordingVersionId { get; private set; }
    public Guid AnswerSlotId { get; private set; }
    public Guid? SelectedOptionId { get; private set; }
    public string? Text { get; private set; }
    public ListeningAnswerOutcome? Outcome { get; private set; }

    internal void Change(Guid? selectedOptionId, string? text)
    {
        SelectedOptionId = selectedOptionId;
        Text = text;
    }

    internal void SetOutcome(ListeningAnswerOutcome outcome) => Outcome = outcome;
}

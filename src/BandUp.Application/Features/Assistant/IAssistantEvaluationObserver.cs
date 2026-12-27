using BandUp.Application.Abstractions;

namespace BandUp.Application.Features.Assistant;

/// <summary>Available only to an explicitly instrumented evaluation host. The API registers no observer.</summary>
internal interface IAssistantEvaluationObserver
{
    void RecordRetrieval(AssistantEvidenceResult evidence);
    void RecordProviderRejection(LanguageModelResponseRejection? rejection);
    void RecordDraftRejection(AssistantDraftRejection rejection);
}

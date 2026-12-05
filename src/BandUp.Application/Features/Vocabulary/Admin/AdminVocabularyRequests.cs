using BandUp.Application.Abstractions;
using BandUp.Application.Common;
using BandUp.Domain.Vocabulary;
using FluentValidation;

namespace BandUp.Application.Features.Vocabulary.Admin;

public sealed record CreateVocabularyCommand(VocabularyInput Input) : ICommand<Guid>;
public sealed record EditVocabularyCommand(Guid Id, VocabularyInput Input) : ICommand<bool>;
public sealed record DeleteVocabularyCommand(Guid Id) : ICommand<bool>;
public sealed record GetAdminVocabularyQuery(Guid Id) : IQuery<AdminVocabularyDto>;
public sealed record ListAdminVocabularyQuery(PageRequest Page, string? Search = null, bool IncludeInactive = false)
    : IQuery<PagedResult<AdminVocabularyDto>>;

public sealed class VocabularyInputValidator : AbstractValidator<VocabularyInput>
{
    public VocabularyInputValidator()
    {
        RuleFor(input => input.Word).NotEmpty().OverridePropertyName("word");
        RuleFor(input => input.Paraphrase).NotEmpty().OverridePropertyName("paraphrase");
        RuleFor(input => input.ContextSentence).NotEmpty().OverridePropertyName("contextSentence");
    }
}

public sealed class CreateVocabularyValidator : AbstractValidator<CreateVocabularyCommand>
{
    public CreateVocabularyValidator() => RuleFor(command => command.Input).SetValidator(new VocabularyInputValidator());
}

public sealed class EditVocabularyValidator : AbstractValidator<EditVocabularyCommand>
{
    public EditVocabularyValidator() => RuleFor(command => command.Input).SetValidator(new VocabularyInputValidator());
}

public sealed class CreateVocabularyHandler(IAdminVocabularyStore store, TimeProvider clock)
    : ICommandHandler<CreateVocabularyCommand, Guid>
{
    public Task<Result<Guid>> HandleAsync(CreateVocabularyCommand command, CancellationToken cancellationToken)
    {
        var input = command.Input;
        var word = VocabularyWord.Create(input.Word, input.Paraphrase, input.ContextSentence, clock.GetUtcNow());
        store.Add(word);
        return Task.FromResult(Result<Guid>.Success(word.Id));
    }
}

public sealed class EditVocabularyHandler(IAdminVocabularyStore store, TimeProvider clock)
    : ICommandHandler<EditVocabularyCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(EditVocabularyCommand command, CancellationToken cancellationToken)
    {
        VocabularyWord? word = await store.LoadForUpdateAsync(command.Id, cancellationToken);
        if (word is null)
        {
            return Result<bool>.Failure(Error.NotFound("Vocabulary word not found."));
        }
        var input = command.Input;
        word.Edit(input.Word, input.Paraphrase, input.ContextSentence, clock.GetUtcNow());
        return Result<bool>.Success(true);
    }
}

public sealed class DeleteVocabularyHandler(IAdminVocabularyStore store, TimeProvider clock)
    : ICommandHandler<DeleteVocabularyCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteVocabularyCommand command, CancellationToken cancellationToken)
    {
        VocabularyWord? word = await store.LoadForUpdateAsync(command.Id, cancellationToken);
        if (word is null)
        {
            return Result<bool>.Failure(Error.NotFound("Vocabulary word not found."));
        }
        if (await store.IsReferencedAsync(word.Id, cancellationToken))
        {
            word.Deactivate(clock.GetUtcNow());
        }
        else
        {
            store.Remove(word);
        }
        return Result<bool>.Success(true);
    }
}

public sealed class GetAdminVocabularyHandler(IAdminVocabularyStore store)
    : IQueryHandler<GetAdminVocabularyQuery, AdminVocabularyDto>
{
    public async Task<Result<AdminVocabularyDto>> HandleAsync(GetAdminVocabularyQuery query, CancellationToken cancellationToken)
    {
        var word = await store.GetAsync(query.Id, cancellationToken);
        return word is null ? Result<AdminVocabularyDto>.Failure(Error.NotFound("Vocabulary word not found."))
            : Result<AdminVocabularyDto>.Success(word);
    }
}

public sealed class ListAdminVocabularyHandler(IAdminVocabularyStore store)
    : IQueryHandler<ListAdminVocabularyQuery, PagedResult<AdminVocabularyDto>>
{
    public async Task<Result<PagedResult<AdminVocabularyDto>>> HandleAsync(ListAdminVocabularyQuery query,
        CancellationToken cancellationToken) => Result<PagedResult<AdminVocabularyDto>>.Success(
            await store.ListAsync(query.Page, query.Search, query.IncludeInactive, cancellationToken));
}

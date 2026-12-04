using BandUp.Application.Abstractions;
using BandUp.Application.Common;

namespace BandUp.Application.Features.Vocabulary.ListCards;

public sealed record ListVocabularyCardsQuery(PageRequest Page)
    : IQuery<PagedResult<VocabularyCardDto>>;

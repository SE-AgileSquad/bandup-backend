using BandUp.Domain.Vocabulary;
using BandUp.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
namespace BandUp.IntegrationTests.Infrastructure;
internal static class CatalogTestData
{
    public static async Task<Guid> SeedAsync(string connection, string word, string? paraphrase = null,
        string context = "The birds build nests.")
    {
        await using var db = BandUpTestEnvironment.CreateContext(connection);
        string text = word.Trim();
        var entry = await db.VocabularyWords.SingleOrDefaultAsync(item => item.Word == text);
        string equivalent = string.IsNullOrWhiteSpace(paraphrase) ? "Equivalent expression" : paraphrase.Trim();
        if (entry is null)
        {
            entry = VocabularyWord.Create(text, equivalent, context, TimeProvider.System.GetUtcNow());
            db.VocabularyWords.Add(entry);
        }
        else
        {
            entry.Edit(text, equivalent, context, TimeProvider.System.GetUtcNow());
        }
        await db.SaveChangesAsync();
        return entry.Id;
    }
}

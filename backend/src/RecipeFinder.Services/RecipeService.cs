using RecipeFinder.Domain;
namespace RecipeFinder.Services;

public interface IRecipeRepository
{
    Task<IReadOnlyList<Recipe>> SearchAsync(string? query, int? maxTime, int limit, CancellationToken ct);
    Task<Recipe?> GetAsync(string id, CancellationToken ct);
    Task PingAsync(CancellationToken ct);
    Task SaveAsync(Recipe recipe, int? expectedVersion, CancellationToken ct);
    Task<IReadOnlyList<Recipe>> BrowseAsync(string? query, int? maxTime, string? tag, string? owner, string? viewer, string? cursor, int limit, CancellationToken ct);
    Task<Recipe?> GetVisibleAsync(string id, string? viewer, CancellationToken ct);
    Task DeleteAsync(string id, string owner, CancellationToken ct);
    Task<bool> PhotoIsPublicAsync(string id, CancellationToken ct);
}
public sealed class RecipeService(IRecipeRepository repository)
{
    public Task<IReadOnlyList<Recipe>> SearchAsync(string? query, int? maxTime, int limit, CancellationToken ct)
    {
        if (query?.Length > 120 || limit is < 1 or > 50 || maxTime is <= 0 or > 1440)
            throw new ArgumentException("Invalid search parameters.");
        return repository.SearchAsync(query?.Trim(), maxTime, limit, ct);
    }
    public Task<Recipe?> GetAsync(string id, CancellationToken ct) => repository.GetAsync(id, ct);
}

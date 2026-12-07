namespace RecipeFinder.Domain;

public sealed record Ingredient(string Name, decimal Amount, string Unit);
public sealed record Recipe(string Id, string Title, int CookTimeMin, int Servings,
    IReadOnlyList<string> Tags, IReadOnlyList<Ingredient> Ingredients, IReadOnlyList<string> Steps,
    string? AuthorId = null, string? PhotoId = null, string Difficulty = "easy",
    string Visibility = "public", int Version = 1)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > 160 || CookTimeMin is < 1 or > 1440 || Servings is < 1 or > 100)
            throw new RuleException("Укажите название, время от 1 до 1440 минут и порции от 1 до 100.");
        if (Ingredients.Count is < 1 or > 100 || Ingredients.Any(i => string.IsNullOrWhiteSpace(i.Name) || i.Name.Length > 120 || i.Amount < 0 || i.Amount > 1000000 || !Units.Contains(i.Unit)))
            throw new RuleException("Добавьте от 1 до 100 корректных ингредиентов. Количество не может быть отрицательным.");
        if (Steps.Count is < 1 or > 100 || Steps.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 2000))
            throw new RuleException("Добавьте шаги приготовления: каждый до 2000 символов.");
        if (Tags.Count > 20 || Tags.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 40) || !new[] { "easy", "medium", "hard" }.Contains(Difficulty) || !new[] { "public", "private" }.Contains(Visibility))
            throw new RuleException("Проверьте теги, сложность и видимость рецепта.");
    }
    public static readonly string[] Units = ["g", "kg", "ml", "l", "pc", "tsp", "tbsp", "to_taste"];
}
public sealed class RuleException(string message, int status = 400) : Exception(message)
{ public int Status { get; } = status; }
public static class Ids
{
    public static string New() => Guid.CreateVersion7().ToString();
    public static bool Valid(string? id) => id is { Length: 36 } && Guid.TryParseExact(id, "D", out _) && id[14] == '7' && "89ab".Contains(id[19]) && id == id.ToLowerInvariant();
}
public sealed record User(string Id, string Login, string Email, string DisplayName, string PasswordHash);
public sealed record Session(string Id, string UserId, string AccessHash, string RefreshHash, string ServerJwt, DateTime ExpiresAt, bool Revoked = false);
public sealed record Photo(string Id, string UserId, string FileName, string ContentType);
public sealed record ShoppingItem(string Id, string Name, decimal Amount, string Unit, bool Checked, string? RecipeId = null);
public sealed record ShoppingList(string Id, string UserId, IReadOnlyList<ShoppingItem> Items, int Version);

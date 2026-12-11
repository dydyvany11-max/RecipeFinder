using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using RecipeFinder.Domain;
namespace RecipeFinder.Services;

public interface IIdentityStore
{
    Task<User?> FindUserAsync(string identity, CancellationToken ct);
    Task<User?> GetUserAsync(string id, CancellationToken ct);
    Task CreateUserAsync(User user, CancellationToken ct);
    Task SaveSessionAsync(Session session, CancellationToken ct);
    Task<Session?> AccessSessionAsync(string hash, CancellationToken ct);
    Task<Session?> RefreshSessionAsync(string hash, CancellationToken ct);
    Task<bool> RotateAsync(string oldHash, Session replacement, CancellationToken ct);
    Task RevokeAsync(string sessionId, CancellationToken ct);
    Task RevokeReusedAsync(string hash, CancellationToken ct);
}
public interface IPasswords { string Hash(string password); bool Verify(string hash, string password); }
public interface IServerTickets { string Issue(string userId, string sessionId); Task<bool> ValidAsync(string jwt, string userId, string sessionId); }
public interface IPersonalStore
{
    Task<IReadOnlyList<string>> FavoritesAsync(string userId, CancellationToken ct);
    Task FavoriteAsync(string userId, string recipeId, bool add, CancellationToken ct);
    Task<ShoppingList> ShoppingAsync(string userId, CancellationToken ct);
    Task<bool> SaveShoppingAsync(ShoppingList list, CancellationToken ct);
    Task<Photo?> GetPhotoAsync(string id, CancellationToken ct);
    Task SavePhotoAsync(Photo photo, CancellationToken ct, byte[]? content = null);
    Task<byte[]?> GetPhotoContentAsync(string id, CancellationToken ct);
}
public sealed record Tokens(string AccessToken, string RefreshToken, DateTime AccessExpiresAt, object User);
public sealed class AuthService(IIdentityStore store, IPasswords passwords, IServerTickets tickets)
{
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    public static object Public(User u) => new { u.Id, u.Login, u.Email, u.DisplayName };
    private static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public async Task<Tokens> RegisterAsync(string login, string email, string password, string? displayName, CancellationToken ct)
    {
        login = login.Trim(); email = email.Trim().ToLowerInvariant();
        if (!Regex.IsMatch(login, "^[a-zA-Z0-9_]{3,32}$")) throw new RuleException("Логин: от 3 до 32 латинских букв, цифр или подчёркиваний.");
        if (email.Length > 254 || !MailAddress.TryCreate(email, out var address) || address.Address != email || !email.Contains('.')) throw new RuleException("Укажите корректную почту.");
        if (password.Length is < 8 or > 128 || string.IsNullOrWhiteSpace(password)) throw new RuleException("Пароль должен содержать от 8 до 128 символов.");
        displayName = string.IsNullOrWhiteSpace(displayName) ? login : displayName.Trim();
        if (displayName.Length > 80) throw new RuleException("Имя не должно превышать 80 символов.");
        var user = new User(Ids.New(), login, email, displayName, passwords.Hash(password));
        await store.CreateUserAsync(user, ct);
        return await StartAsync(user, ct);
    }
    public async Task<Tokens> LoginAsync(string identity, string password, CancellationToken ct)
    {
        if (identity.Length > 254 || password.Length > 128) throw new RuleException("Неверный логин или пароль.", 401);
        var user = await store.FindUserAsync(identity.Trim().ToLowerInvariant(), ct);
        // Verify a dummy hash as well to reduce account enumeration through timing.
        if (user is null) { passwords.Verify(DummyHash, password); throw new RuleException("Неверный логин или пароль.", 401); }
        if (!passwords.Verify(user.PasswordHash, password)) throw new RuleException("Неверный логин или пароль.", 401);
        return await StartAsync(user, ct);
    }
    private static readonly string DummyHash = Convert.ToBase64String(new byte[61]);
    private async Task<Tokens> StartAsync(User user, CancellationToken ct)
    {
        var access = Token(); var refresh = Token(); var id = Ids.New();
        await store.SaveSessionAsync(new(id, user.Id, HashToken(access), HashToken(refresh), tickets.Issue(user.Id, id), DateTime.UtcNow.AddDays(30)), ct);
        return new(access, refresh, DateTime.UtcNow.AddMinutes(15), Public(user));
    }
    public async Task<Tokens> RefreshAsync(string refresh, CancellationToken ct)
    {
        if (refresh.Length != 64) throw new RuleException("Войдите в аккаунт заново.", 401);
        var hash = HashToken(refresh); var old = await store.RefreshSessionAsync(hash, ct);
        if (old is null) { await store.RevokeReusedAsync(hash, ct); throw new RuleException("Сессия завершена. Войдите заново.", 401); }
        var user = await store.GetUserAsync(old.UserId, ct) ?? throw new RuleException("Аккаунт не найден.", 401);
        var access = Token(); var next = Token();
        var replacement = old with { AccessHash = HashToken(access), RefreshHash = HashToken(next), ServerJwt = tickets.Issue(old.UserId, old.Id) };
        if (!await store.RotateAsync(hash, replacement, ct)) throw new RuleException("Токен обновления уже использован.", 401);
        return new(access, next, DateTime.UtcNow.AddMinutes(15), Public(user));
    }
}
public sealed class CatalogService(IRecipeRepository recipes, IPersonalStore personal)
{
    public async Task<Recipe> SaveAsync(Recipe value, string actor, string? id, CancellationToken ct)
    {
        if (id is not null)
        {
            var old = await recipes.GetVisibleAsync(id, actor, ct);
            if (old is null || old.AuthorId != actor) throw new RuleException("Рецепт не найден.", 404);
            if (old.Version != value.Version) throw new RuleException("Рецепт уже изменён. Откройте его заново.", 409);
        }
        var recipe = value with { Id = id ?? Ids.New(), AuthorId = actor, Version = id is null ? 1 : value.Version + 1,
            Title = value.Title.Trim(), Ingredients = value.Ingredients.Select(i => i with { Name = i.Name.Trim() }).ToArray(),
            Steps = value.Steps.Select(s => s.Trim()).ToArray(), Tags = value.Tags.Select(t => t.Trim().ToLowerInvariant()).Distinct().ToArray() };
        recipe.Validate();
        if (recipe.PhotoId is not null && (!Ids.Valid(recipe.PhotoId) || (await personal.GetPhotoAsync(recipe.PhotoId, ct))?.UserId != actor))
            throw new RuleException("Загрузите собственную фотографию файлом.");
        await recipes.SaveAsync(recipe, id is null ? null : value.Version, ct);
        return recipe;
    }
}
public sealed class PersonalService(IPersonalStore store, IRecipeRepository recipes)
{
    public async Task<IReadOnlyList<Recipe>> FavoritesAsync(string actor, CancellationToken ct)
    {
        var result = new List<Recipe>();
        foreach (var id in await store.FavoritesAsync(actor, ct))
            if (await recipes.GetVisibleAsync(id, actor, ct) is { } r) result.Add(r);
        return result;
    }
    public async Task FavoriteAsync(string actor, string id, bool add, CancellationToken ct)
    {
        if (add && await recipes.GetVisibleAsync(id, actor, ct) is null) throw new RuleException("Рецепт не найден.", 404);
        await store.FavoriteAsync(actor, id, add, ct);
    }
    public async Task<ShoppingList> ChangeAsync(string actor, Func<ShoppingList, ShoppingList> change, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var list = await store.ShoppingAsync(actor, ct); var next = change(list);
            if (next.Items.Count > 300) throw new RuleException("В списке может быть не более 300 продуктов.");
            if (await store.SaveShoppingAsync(next, ct)) return next with { Version = list.Version + 1 };
        }
        throw new RuleException("Список изменился. Повторите действие.", 409);
    }
    public async Task<ShoppingList> AddRecipeAsync(string actor, string recipeId, CancellationToken ct)
    {
        var r = await recipes.GetVisibleAsync(recipeId, actor, ct) ?? throw new RuleException("Рецепт не найден.", 404);
        return await ChangeAsync(actor, list => {
            var items = list.Items.ToList();
            foreach (var ingredient in r.Ingredients)
            {
                // Merge only compatible, identical units; mass and volume are never mixed.
                var i = items.FindIndex(x => !x.Checked && string.Equals(x.Name, ingredient.Name, StringComparison.OrdinalIgnoreCase) && x.Unit == ingredient.Unit);
                if (i < 0) items.Add(new(Ids.New(), ingredient.Name, ingredient.Amount, ingredient.Unit, false, recipeId));
                else items[i] = items[i] with { Amount = items[i].Amount + ingredient.Amount };
            }
            return list with { Items = items };
        }, ct);
    }
}

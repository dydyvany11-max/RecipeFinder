using MongoDB.Bson;
using MongoDB.Driver;
using RecipeFinder.Domain;
using RecipeFinder.Services;
namespace RecipeFinder.Infrastructure;
public sealed class MongoRecipeRepository(IMongoDatabase db) : IRecipeRepository
{
    private IMongoCollection<BsonDocument> C => db.GetCollection<BsonDocument>("recipes");
    private static readonly FilterDefinitionBuilder<BsonDocument> F = Builders<BsonDocument>.Filter;
    public async Task PingAsync(CancellationToken ct) => _ = await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping",1),cancellationToken:ct);
    private static FilterDefinition<BsonDocument> Visible(string? actor) => actor is null ? F.Eq("visibility","public") : F.Or(F.Eq("visibility","public"), F.And(F.Eq("authorId",actor),F.Eq("visibility","private")));
    public Task<IReadOnlyList<Recipe>> SearchAsync(string? query,int? maxTime,int limit,CancellationToken ct) => BrowseAsync(query,maxTime,null,null,null,null,limit,ct);
    public Task<Recipe?> GetAsync(string id,CancellationToken ct) => GetVisibleAsync(id,null,ct);
    public async Task<IReadOnlyList<Recipe>> BrowseAsync(string? query,int? maxTime,string? tag,string? owner,string? viewer,string? cursor,int limit,CancellationToken ct)
    {
        var f=Visible(viewer);
        if (!string.IsNullOrWhiteSpace(query)) f &= F.Text(query.Trim());
        if (maxTime.HasValue) f &= F.Lte("cookTimeMin",maxTime.Value);
        if (!string.IsNullOrWhiteSpace(tag)) f &= F.Eq("tags",tag.Trim().ToLowerInvariant());
        if (owner is not null) f &= F.Eq("authorId",owner);
        if (cursor is not null) f &= F.Lt("_id",cursor);
        return (await C.Find(f).Sort(Builders<BsonDocument>.Sort.Descending("_id")).Limit(limit).ToListAsync(ct)).Select(Map).ToArray();
    }
    public async Task<Recipe?> GetVisibleAsync(string id,string? viewer,CancellationToken ct)
    { if (!Ids.Valid(id)) return null; var d=await C.Find(F.Eq("_id",id)&Visible(viewer)).FirstOrDefaultAsync(ct); return d is null?null:Map(d); }
    public async Task SaveAsync(Recipe r,int? expectedVersion,CancellationToken ct)
    {
        var d=new BsonDocument { ["_id"]=r.Id,["authorId"]=B(r.AuthorId),["title"]=r.Title,["titleNormalized"]=r.Title.ToLowerInvariant(),["cookTimeMin"]=r.CookTimeMin,["servings"]=r.Servings,
            ["tags"]=new BsonArray(r.Tags),["ingredients"]=new BsonArray(r.Ingredients.Select(i=>new BsonDocument { ["name"]=i.Name,["normalizedName"]=i.Name.ToLowerInvariant(),["amount"]=new Decimal128(i.Amount),["unit"]=i.Unit })),
            ["steps"]=new BsonArray(r.Steps),["difficulty"]=r.Difficulty,["visibility"]=r.Visibility,["photoId"]=B(r.PhotoId),["version"]=r.Version,["schemaVersion"]=3,["updatedAt"]=DateTime.UtcNow };
        if (expectedVersion is null) { d["createdAt"]=DateTime.UtcNow; await C.InsertOneAsync(d,cancellationToken:ct); }
        else { var result=await C.UpdateOneAsync(F.Eq("_id",r.Id)&F.Eq("authorId",r.AuthorId)&F.Eq("version",expectedVersion.Value),new BsonDocument("$set",new BsonDocument(d.Where(e=>e.Name!="_id"))),cancellationToken:ct);
            if (result.MatchedCount==0) throw new RuleException("Рецепт уже изменён. Обновите карточку.",409); }
    }
    public async Task DeleteAsync(string id,string owner,CancellationToken ct)
    { var r=await C.UpdateOneAsync(F.Eq("_id",id)&F.Eq("authorId",owner)&F.Ne("visibility","deleted"),Builders<BsonDocument>.Update.Set("visibility","deleted").Inc("version",1).Set("updatedAt",DateTime.UtcNow),cancellationToken:ct);
      if(r.MatchedCount==0) throw new RuleException("Рецепт не найден.",404); }
    public Task<bool> PhotoIsPublicAsync(string id,CancellationToken ct) => C.Find(F.Eq("photoId",id)&F.Eq("visibility","public")).AnyAsync(ct);
    internal static BsonValue B(string? s) => s is null?BsonNull.Value:new BsonString(s);
    internal static string? Str(BsonDocument d,string key) => d.TryGetValue(key,out var b)&&b.IsString?b.AsString:null;
    private static Recipe Map(BsonDocument d)=>new(d["_id"].AsString,d["title"].AsString,d["cookTimeMin"].AsInt32,d["servings"].AsInt32,d["tags"].AsBsonArray.Select(x=>x.AsString).ToArray(),
        d["ingredients"].AsBsonArray.Select(x=>new Ingredient(x["name"].AsString,Decimal128.ToDecimal(x["amount"].AsDecimal128),x["unit"].AsString)).ToArray(),d["steps"].AsBsonArray.Select(x=>x.AsString).ToArray(),
        Str(d,"authorId"),Str(d,"photoId"),Str(d,"difficulty")??"easy",Str(d,"visibility")??"public",d["version"].AsInt32);
}

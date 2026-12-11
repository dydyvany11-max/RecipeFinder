using MongoDB.Bson;
using MongoDB.Driver;
using RecipeFinder.Domain;
using RecipeFinder.Services;
using static RecipeFinder.Infrastructure.MongoRecipeRepository;
namespace RecipeFinder.Infrastructure;
public sealed class MongoApplicationStore(IMongoDatabase db) : IIdentityStore, IPersonalStore
{
    private IMongoCollection<BsonDocument> C(string name)=>db.GetCollection<BsonDocument>(name);
    private static readonly FilterDefinitionBuilder<BsonDocument> F=Builders<BsonDocument>.Filter;
    private static readonly UpdateDefinitionBuilder<BsonDocument> U=Builders<BsonDocument>.Update;
    private static User UserOf(BsonDocument d)=>new(d["_id"].AsString,Str(d,"login")??d["displayName"].AsString,d["emailNormalized"].AsString,d["displayName"].AsString,d["passwordHash"].AsString);
    public async Task<User?> FindUserAsync(string identity,CancellationToken ct)
    { var d=await C("users").Find(identity.Contains('@')?F.Eq("emailNormalized",identity):F.Eq("loginNormalized",identity)).FirstOrDefaultAsync(ct);return d is null?null:UserOf(d); }
    public async Task<User?> GetUserAsync(string id,CancellationToken ct)
    { var d=await C("users").Find(F.Eq("_id",id)).FirstOrDefaultAsync(ct);return d is null?null:UserOf(d); }
    public async Task CreateUserAsync(User u,CancellationToken ct)
    {
        try { await C("users").InsertOneAsync(new BsonDocument { ["_id"]=u.Id,["login"]=u.Login,["loginNormalized"]=u.Login.ToLowerInvariant(),["emailNormalized"]=u.Email,["displayName"]=u.DisplayName,["passwordHash"]=u.PasswordHash,["createdAt"]=DateTime.UtcNow,["updatedAt"]=DateTime.UtcNow,["schemaVersion"]=3 },cancellationToken:ct); }
        catch(MongoWriteException e) when(e.WriteError.Category==ServerErrorCategory.DuplicateKey) { throw new RuleException("Логин или почта уже используются.",409); }
    }
    private static BsonDocument SessionDoc(Session s)=>new(){["_id"]=s.Id,["userId"]=s.UserId,["accessHash"]=s.AccessHash,["tokenHash"]=s.RefreshHash,["serverJwt"]=s.ServerJwt,["expiresAt"]=s.ExpiresAt,["createdAt"]=DateTime.UtcNow,["revoked"]=s.Revoked,["schemaVersion"]=3,["usedRefreshHashes"]=new BsonArray()};
    private static Session SessionOf(BsonDocument d)=>new(d["_id"].AsString,d["userId"].AsString,d["accessHash"].AsString,d["tokenHash"].AsString,d["serverJwt"].AsString,d["expiresAt"].ToUniversalTime(),d.GetValue("revoked",false).AsBoolean);
    private static FilterDefinition<BsonDocument> Active=>F.Eq("revoked",false)&F.Gt("expiresAt",DateTime.UtcNow);
    public Task SaveSessionAsync(Session s,CancellationToken ct)=>C("refresh_sessions").InsertOneAsync(SessionDoc(s),cancellationToken:ct);
    public async Task<Session?> AccessSessionAsync(string hash,CancellationToken ct)
    { var d=await C("refresh_sessions").Find(F.Eq("accessHash",hash)&Active).FirstOrDefaultAsync(ct);return d is null?null:SessionOf(d); }
    public async Task<Session?> RefreshSessionAsync(string hash,CancellationToken ct)
    { var d=await C("refresh_sessions").Find(F.Eq("tokenHash",hash)&Active).FirstOrDefaultAsync(ct);return d is null?null:SessionOf(d); }
    public async Task<bool> RotateAsync(string oldHash,Session s,CancellationToken ct)
    { var r=await C("refresh_sessions").UpdateOneAsync(F.Eq("_id",s.Id)&F.Eq("tokenHash",oldHash)&Active,U.Set("accessHash",s.AccessHash).Set("tokenHash",s.RefreshHash).Set("serverJwt",s.ServerJwt).PushEach("usedRefreshHashes",new[]{oldHash},slice:-32),cancellationToken:ct);return r.ModifiedCount==1; }
    public async Task RevokeAsync(string id,CancellationToken ct)=>_=await C("refresh_sessions").UpdateOneAsync(F.Eq("_id",id),U.Set("revoked",true),cancellationToken:ct);
    public async Task RevokeReusedAsync(string hash,CancellationToken ct)=>_=await C("refresh_sessions").UpdateManyAsync(F.AnyEq("usedRefreshHashes",hash),U.Set("revoked",true),cancellationToken:ct);
    public async Task<IReadOnlyList<string>> FavoritesAsync(string user,CancellationToken ct)=>(await C("favorites").Find(F.Eq("userId",user)).Sort(Builders<BsonDocument>.Sort.Descending("_id")).Limit(500).ToListAsync(ct)).Select(d=>d["recipeId"].AsString).ToArray();
    public async Task FavoriteAsync(string user,string recipe,bool add,CancellationToken ct)
    {
        var f=F.Eq("userId",user)&F.Eq("recipeId",recipe);
        if(!add){await C("favorites").DeleteOneAsync(f,ct);return;}
        if(await C("favorites").CountDocumentsAsync(F.Eq("userId",user),cancellationToken:ct)>=500&&!await C("favorites").Find(f).AnyAsync(ct))throw new RuleException("В избранном может быть до 500 рецептов.");
        try { await C("favorites").UpdateOneAsync(f,U.SetOnInsert("_id",Ids.New()).SetOnInsert("userId",user).SetOnInsert("recipeId",recipe).SetOnInsert("createdAt",DateTime.UtcNow).SetOnInsert("schemaVersion",3),new UpdateOptions{IsUpsert=true},ct); }
        catch(MongoWriteException e) when(e.WriteError.Category==ServerErrorCategory.DuplicateKey) { }
    }
    public async Task<ShoppingList> ShoppingAsync(string user,CancellationToken ct)
    {
        try { await C("shopping_lists").UpdateOneAsync(F.Eq("userId",user),U.SetOnInsert("_id",Ids.New()).SetOnInsert("userId",user).SetOnInsert("name","Покупки").SetOnInsert("items",new BsonArray()).SetOnInsert("version",1).SetOnInsert("schemaVersion",3).SetOnInsert("createdAt",DateTime.UtcNow).SetOnInsert("updatedAt",DateTime.UtcNow),new UpdateOptions{IsUpsert=true},ct); }
        catch(MongoWriteException e) when(e.WriteError.Category==ServerErrorCategory.DuplicateKey) { }
        var d=await C("shopping_lists").Find(F.Eq("userId",user)).FirstAsync(ct);
        return new(d["_id"].AsString,user,d["items"].AsBsonArray.Select(x=>new ShoppingItem(x["id"].AsString,x["name"].AsString,Decimal128.ToDecimal(x["amount"].AsDecimal128),x["unit"].AsString,x["checked"].AsBoolean,Str(x.AsBsonDocument,"recipeId"))).ToArray(),d["version"].AsInt32);
    }
    public async Task<bool> SaveShoppingAsync(ShoppingList l,CancellationToken ct)
    {
        var r=await C("shopping_lists").UpdateOneAsync(F.Eq("_id",l.Id)&F.Eq("userId",l.UserId)&F.Eq("version",l.Version),U.Set("items",new BsonArray(l.Items.Select(i=>new BsonDocument{["id"]=i.Id,["name"]=i.Name,["amount"]=new Decimal128(i.Amount),["unit"]=i.Unit,["checked"]=i.Checked,["recipeId"]=B(i.RecipeId)}))).Inc("version",1).Set("updatedAt",DateTime.UtcNow),cancellationToken:ct);return r.ModifiedCount==1;
    }
    public async Task<Photo?> GetPhotoAsync(string id,CancellationToken ct)
    {
        var doc = await C("photos").Find(F.Eq("_id", id))
            .Project(Builders<BsonDocument>.Projection.Exclude("content")).FirstOrDefaultAsync(ct);
        return doc is null ? null : new(id, doc["userId"].AsString, doc["fileName"].AsString, doc["contentType"].AsString);
    }

    public async Task<byte[]?> GetPhotoContentAsync(string id, CancellationToken ct)
    {
        var doc = await C("photos").Find(F.Eq("_id", id))
            .Project(Builders<BsonDocument>.Projection.Include("content")).FirstOrDefaultAsync(ct);
        return doc?.GetValue("content", BsonNull.Value) is BsonBinaryData content ? content.Bytes : null;
    }

    public Task SavePhotoAsync(Photo photo, CancellationToken ct, byte[]? content = null)
    {
        var doc = new BsonDocument {
            ["_id"] = photo.Id, ["userId"] = photo.UserId, ["fileName"] = photo.FileName,
            ["contentType"] = photo.ContentType, ["schemaVersion"] = 3, ["createdAt"] = DateTime.UtcNow
        };
        if (content is not null) doc["content"] = new BsonBinaryData(content);
        return C("photos").InsertOneAsync(doc, cancellationToken: ct);
    }
}

using MongoDB.Bson;
using MongoDB.Driver;
using RecipeFinder.Domain;
namespace RecipeFinder.Infrastructure;

public static class SchemaBootstrapper
{
    public static async Task RunAsync(IMongoDatabase db, CancellationToken ct = default)
    {
        var names = new[] { "users", "recipes", "favorites", "shopping_lists", "refresh_sessions", "photos", "orders" };
        var existing = await (await db.ListCollectionNamesAsync(cancellationToken: ct)).ToListAsync(ct);
        foreach (var name in names) if (!existing.Contains(name)) await db.CreateCollectionAsync(name, cancellationToken: ct);
        var mappings = db.GetCollection<BsonDocument>("uuid_mappings_003");
        var map = (await mappings.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync(ct)).ToDictionary(x => x["legacyId"].AsString, x => x["newId"].AsString);
        async Task<string> ConvertId(string old)
        {
            if (map.TryGetValue(old, out var id)) return id;
            id = Ids.New();
            await mappings.InsertOneAsync(new BsonDocument { ["_id"] = Ids.New(), ["legacyId"] = old, ["newId"] = id }, cancellationToken: ct);
            map[old] = id; return id;
        }
        async Task<BsonValue> ConvertValue(BsonValue value)
        {
            if (value.IsObjectId) return await ConvertId(value.AsObjectId.ToString());
            if (value.IsBsonArray) { var a=new BsonArray();foreach(var v in value.AsBsonArray)a.Add(await ConvertValue(v));return a; }
            if (value.IsBsonDocument) { var d=new BsonDocument();foreach(var e in value.AsBsonDocument)d[e.Name]=await ConvertValue(e.Value);return d; }
            return value;
        }
        foreach (var name in names)
        {
            var collection = db.GetCollection<BsonDocument>(name);
            var old = await collection.Find(Builders<BsonDocument>.Filter.Lt("schemaVersion",3)).ToListAsync(ct);
            if (old.Count > 0)
            {
                var backup = db.GetCollection<BsonDocument>("backup_003");
                // Save a complete copy before relaxing validators or touching any source record.
                foreach(var doc in old)
                    await backup.UpdateOneAsync(new BsonDocument { ["collection"] = name,["legacyId"] = doc["_id"].ToString() },
                        new BsonDocument("$setOnInsert",new BsonDocument { ["_id"]=Ids.New(),["collection"]=name,["legacyId"]=doc["_id"].ToString(),["original"]=doc,["createdAt"]=DateTime.UtcNow }),new UpdateOptions {IsUpsert=true},ct);
                await db.RunCommandAsync<BsonDocument>(new BsonDocument { ["collMod"]=name,["validator"]=new BsonDocument() },cancellationToken:ct);
                foreach(var doc in old)
                {
                    var next=(await ConvertValue(doc)).AsBsonDocument;
                    if (!next["_id"].IsString || !Ids.Valid(next["_id"].AsString)) next["_id"]=await ConvertId(doc["_id"].ToString()!);
                    next["schemaVersion"]=3;
                    if(name=="recipes") { next.Remove("photoUrl");next["photoId"]=BsonNull.Value;next["difficulty"]=next.GetValue("difficulty","easy"); }
                    if(name=="users") {next["login"]=next.GetValue("login","user_"+next["_id"].AsString[^8..]);next["loginNormalized"]=next["login"].AsString.ToLowerInvariant();}
                    if(name=="refresh_sessions") {next["revoked"]=true;next["accessHash"]=Ids.New();next["serverJwt"]="";next["usedRefreshHashes"]=new BsonArray();}
                    if(name=="shopping_lists") foreach(var item in next["items"].AsBsonArray) if(!Ids.Valid(item["id"].AsString))item["id"]=Ids.New();
                    // New UUID record is written before removing the old ObjectId record. Restart-safe.
                    await collection.ReplaceOneAsync(new BsonDocument("_id",next["_id"]),next,new ReplaceOptions {IsUpsert=true},ct);
                    if(!doc["_id"].Equals(next["_id"])) await collection.DeleteOneAsync(new BsonDocument("_id",doc["_id"]),ct);
                }
            }
            var schema=Schema(name);
            await db.RunCommandAsync<BsonDocument>(new BsonDocument { ["collMod"]=name,["validator"]=new BsonDocument("$jsonSchema",schema),["validationLevel"]="strict",["validationAction"]="error" },cancellationToken:ct);
        }
        async Task Index(string c, string keys, string name, bool unique=false, string? partial=null, bool ttl=false)
        {
            var options=new CreateIndexOptions { Name=name,Unique=unique };
            if(ttl)options.ExpireAfter=TimeSpan.Zero;
            var opts=new CreateIndexOptions<BsonDocument> {Name=name,Unique=unique,ExpireAfter=options.ExpireAfter};
            if(partial is not null)opts.PartialFilterExpression=BsonDocument.Parse(partial);
            if(name=="ix_recipe_search")opts.DefaultLanguage="russian";
            await db.GetCollection<BsonDocument>(c).Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(BsonDocument.Parse(keys),opts),cancellationToken:ct);
        }
        await Index("users","{emailNormalized:1}","uq_user_email",true);
        await Index("users","{loginNormalized:1}","uq_user_login",true);
        await Index("recipes","{visibility:1,title:'text',tags:'text'}","ix_recipe_search");
        await Index("recipes","{visibility:1,_id:-1}","ix_recipe_cursor");
        await Index("favorites","{userId:1,recipeId:1}","uq_favorite",true);
        await Index("shopping_lists","{userId:1}","uq_shopping_user",true);
        await Index("refresh_sessions","{tokenHash:1}","uq_refresh_hash",true);
        await Index("refresh_sessions","{accessHash:1}","uq_access_hash",true);
        await Index("refresh_sessions","{expiresAt:1}","ttl_session",ttl:true);
        await Index("orders", "{userId:1,requestKey:1}", "uq_order_request", true);
        await Index("orders", "{userId:1,_id:-1}", "ix_order_history");
        var repository=new MongoRecipeRepository(db);
        var demos=new[] {
            new Recipe(Ids.New(),"Паста с томатами",20,2,["обед","вегетарианское"],[new("Паста",200,"g"),new("Томаты",300,"g"),new("Чеснок",2,"pc")],["Отварите пасту по инструкции.","Нарежьте томаты и потушите с чесноком 7 минут.","Соедините пасту с соусом и подавайте."]),
            new Recipe(Ids.New(),"Овсянка с бананом",10,1,["завтрак"],[new("Овсяные хлопья",50,"g"),new("Молоко",200,"ml"),new("Банан",1,"pc")],["Нагрейте молоко, добавьте овсяные хлопья.","Варите 5 минут, помешивая.","Нарежьте банан и добавьте перед подачей."]),
            new Recipe(Ids.New(),"Сырники",25,2,["завтрак"],[new("Творог",300,"g"),new("Яйцо",1,"pc"),new("Мука",40,"g")],["Разомните творог с яйцом и мукой.","Сформируйте небольшие сырники.","Обжарьте с обеих сторон до готовности."]),
            new Recipe(Ids.New(),"Тыквенный суп",35,3,["обед","суп"],[new("Тыква",600,"g"),new("Морковь",1,"pc"),new("Вода",500,"ml")],["Очистите и нарежьте овощи.","Залейте водой и варите до мягкости.","Измельчите блендером, посолите по вкусу."]),
            new Recipe(Ids.New(),"Картофель с розмарином",40,2,["ужин","вегетарианское"],[new("Картофель",500,"g"),new("Масло",2,"tbsp"),new("Розмарин",1,"tsp")],["Нарежьте картофель дольками.","Смешайте с маслом и розмарином.","Запекайте при 200 °C около 30 минут до готовности."])
        };
        foreach(var r in demos)if(!await db.GetCollection<BsonDocument>("recipes").Find(new BsonDocument("titleNormalized",r.Title.ToLowerInvariant())).AnyAsync(ct))await repository.SaveAsync(r,null,ct);
    }
    private static BsonDocument Schema(string name)
    {
        var uuid=new BsonDocument { ["bsonType"]="string",["pattern"]="^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$" };
        var nullableUuid=uuid.DeepClone().AsBsonDocument;nullableUuid["bsonType"]=new BsonArray {"string","null"};
        var s=BsonDocument.Parse("{bsonType:'object',required:['_id','schemaVersion'],properties:{schemaVersion:{bsonType:'int',minimum:3}}}");
        var p=s["properties"].AsBsonDocument;p["_id"]=uuid;
        void Field(string key,BsonValue spec,bool required=true){p[key]=spec;if(required)s["required"].AsBsonArray.Add(key);}
        BsonDocument Str(int max=200)=>new(){["bsonType"]="string",["minLength"]=1,["maxLength"]=max};
        BsonDocument Arr(BsonValue item,int max=100)=>new(){["bsonType"]="array",["maxItems"]=max,["items"]=item};
        var date=new BsonDocument("bsonType","date");
        if(name=="users"){Field("login",Str(32));Field("loginNormalized",Str(32));Field("emailNormalized",Str(254));Field("passwordHash",Str(1024));Field("displayName",Str(80));}
        if(name=="recipes")
        {
            Field("title",Str(160));Field("titleNormalized",Str(160));Field("authorId",nullableUuid);
            Field("cookTimeMin",BsonDocument.Parse("{bsonType:'int',minimum:1,maximum:1440}"));Field("servings",BsonDocument.Parse("{bsonType:'int',minimum:1,maximum:100}"));
            var ingredient=BsonDocument.Parse("{bsonType:'object',required:['name','amount','unit'],properties:{name:{bsonType:'string',minLength:1,maxLength:120},amount:{bsonType:'decimal',minimum:0},unit:{enum:['g','kg','ml','l','pc','tsp','tbsp','to_taste']}}}");
            var a=Arr(ingredient);a["minItems"]=1;Field("ingredients",a);a=Arr(Str(2000));a["minItems"]=1;Field("steps",a);Field("tags",Arr(Str(40),20));
            Field("visibility",BsonDocument.Parse("{enum:['public','private','deleted']}"));Field("difficulty",BsonDocument.Parse("{enum:['easy','medium','hard']}"));
            Field("photoId",nullableUuid,false);Field("version",BsonDocument.Parse("{bsonType:'int',minimum:1}"));
        }
        if(name is "favorites" or "shopping_lists" or "refresh_sessions" or "photos")Field("userId",uuid);
        if(name=="favorites")Field("recipeId",uuid);
        if(name=="shopping_lists")
        {Field("name",Str(120));var item=BsonDocument.Parse("{bsonType:'object',required:['id','name','amount','unit','checked'],properties:{name:{bsonType:'string',minLength:1,maxLength:120},amount:{bsonType:'decimal',minimum:0},unit:{enum:['g','kg','ml','l','pc','tsp','tbsp','to_taste']},checked:{bsonType:'bool'}}}");
         item["properties"]["id"]=uuid;item["properties"]["recipeId"]=nullableUuid;Field("items",Arr(item,300));Field("version",new BsonDocument("bsonType","int"));}
        if(name=="refresh_sessions"){Field("tokenHash",Str(128));Field("accessHash",Str(128));Field("serverJwt",new BsonDocument("bsonType","string"));Field("expiresAt",date);Field("revoked",new BsonDocument("bsonType","bool"));}
        if(name=="photos"){Field("fileName",Str());Field("contentType",Str(80));}
        if(name=="orders"){Field("userId",uuid);Field("requestKey",Str(80));Field("revision",new BsonDocument("bsonType","int"));Field("order",new BsonDocument("bsonType","object"));}
        return s;
    }
}

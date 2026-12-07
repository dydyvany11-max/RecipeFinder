using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using RecipeFinder.Domain;
using RecipeFinder.Services;
namespace RecipeFinder.Infrastructure;

public sealed class MongoOrderStore(IMongoDatabase database) : IOrderStore
{
    private IMongoCollection<BsonDocument> Orders => database.GetCollection<BsonDocument>("orders");
    private static readonly FilterDefinitionBuilder<BsonDocument> Filter = Builders<BsonDocument>.Filter;
    private static DeliveryOrder Read(BsonDocument doc) => BsonSerializer.Deserialize<DeliveryOrder>(doc["order"].AsBsonDocument);
    private static BsonDocument Write(DeliveryOrder order) => new()
    {
        ["_id"] = order.Id, ["userId"] = order.UserId, ["requestKey"] = order.RequestKey,
        ["revision"] = order.Revision, ["schemaVersion"] = 3, ["order"] = order.ToBsonDocument()
    };

    public async Task<DeliveryOrder?> GetAsync(string owner, string id, CancellationToken ct)
    {
        var doc = await Orders.Find(Filter.Eq("userId", owner) & Filter.Eq("_id", id)).FirstOrDefaultAsync(ct);
        return doc is null ? null : Read(doc);
    }

    public async Task<DeliveryOrder?> FindRequestAsync(string owner, string key, CancellationToken ct)
    {
        var doc = await Orders.Find(Filter.Eq("userId", owner) & Filter.Eq("requestKey", key)).FirstOrDefaultAsync(ct);
        return doc is null ? null : Read(doc);
    }

    public async Task<IReadOnlyList<DeliveryOrder>> ListAsync(string owner, CancellationToken ct) =>
        (await Orders.Find(Filter.Eq("userId", owner)).SortByDescending(doc => doc["_id"]).Limit(50).ToListAsync(ct))
            .Select(Read).ToArray();

    public async Task<DeliveryOrder> InsertAsync(DeliveryOrder order, CancellationToken ct)
    {
        try { await Orders.InsertOneAsync(Write(order), cancellationToken: ct); return order; }
        catch (MongoWriteException e) when (e.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await FindRequestAsync(order.UserId, order.RequestKey, ct) ?? throw new RuleException("Повторите оформление заказа.", 409);
        }
    }

    public async Task<bool> ReplaceAsync(DeliveryOrder order, CancellationToken ct)
    {
        var filter = Filter.Eq("_id", order.Id) & Filter.Eq("userId", order.UserId) & Filter.Eq("revision", order.Revision);
        var result = await Orders.ReplaceOneAsync(filter, Write(order with { Revision = order.Revision + 1 }), cancellationToken: ct);
        return result.ModifiedCount == 1;
    }
}

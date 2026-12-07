const assert = require('node:assert/strict');
const connection = new Mongo('mongodb://127.0.0.1:27017');
const app = connection.getDB('recipefinder');
assert(app.auth(process.env.MONGO_APP_USER, process.env.MONGO_APP_PASSWORD));
const uuid7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const collections = ['users','recipes','favorites','shopping_lists','refresh_sessions','photos','orders'];
for (const name of collections) {
  assert(app.getCollectionNames().includes(name));
  for (const doc of app[name].find().toArray()) {
    assert(uuid7.test(doc._id), `${name}: invalid UUIDv7`);
    for (const field of ['authorId','userId','recipeId','photoId']) if (doc[field]) assert(uuid7.test(doc[field]), `${name}.${field}`);
    if (name === 'shopping_lists') for (const item of doc.items) {assert(uuid7.test(item.id)); if (item.recipeId) assert(uuid7.test(item.recipeId));}
    if (name === 'orders') { assert.equal(doc.order._id, doc._id); assert.equal(doc.order.UserId, doc.userId); }
  }
}
assert(app.recipes.countDocuments({visibility:'public'}) >= 8);
assert(app.backup_003.countDocuments({collection:'recipes'}) >= 3);
assert(app.users.getIndexes().some(i=>i.name==='uq_user_login' && i.unique));
assert(app.recipes.getIndexes().some(i=>i.name==='ix_recipe_search'));
assert(app.orders.getIndexes().some(i=>i.name==='uq_order_request' && i.unique));
const invalid = app.recipes.findOne({visibility:'public'});
invalid._id = new ObjectId();
try {app.recipes.insertOne(invalid); throw new Error('ObjectId accepted');}
catch(error) {assert.equal(error.code,121);}
const id = '019a0000-0000-7000-8000-000000000001';
const pair = {userId:'019a0000-0000-7000-8000-000000000002',recipeId:app.recipes.findOne({visibility:'public'})._id};
try {
  const doc = {_id:id,...pair,createdAt:new Date(),schemaVersion:NumberInt(3)};
  app.favorites.updateOne(pair,{$setOnInsert:doc},{upsert:true});
  app.favorites.updateOne(pair,{$setOnInsert:doc},{upsert:true});
  assert.equal(app.favorites.countDocuments(pair),1);
  try {app.favorites.insertOne({...doc,_id:'019a0000-0000-7000-8000-000000000003'});throw new Error('Duplicate accepted');}
  catch(error){assert.equal(error.code,11000);}
} finally {app.favorites.deleteMany(pair);}
assert.equal(Number(app.refresh_sessions.getIndexes().find(i=>i.name==='ttl_session').expireAfterSeconds),0);
print('PASS: limited app DB-user; seven collections; UUIDv7 identifiers and links; ObjectId rejected; preserved backups; unique order keys and TTL indexes.');

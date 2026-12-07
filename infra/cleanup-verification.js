// Remove only accounts created by infra/test-app.ps1 and their dependent test data.
db.getSiblingDB('admin').auth(process.env.MONGO_INITDB_ROOT_USERNAME, process.env.MONGO_INITDB_ROOT_PASSWORD);
const app = db.getSiblingDB('recipefinder');
const ids = app.users.find({login: /^verify_[0-9a-f]{10}(_b)?$/}, {_id: 1}).toArray().map(x => x._id);
const recipes = app.recipes.find({authorId: {$in: ids}}, {_id: 1}).toArray().map(x => x._id);
const photos = app.photos.find({userId: {$in: ids}}, {fileName: 1}).toArray().map(x => x.fileName);
app.favorites.deleteMany({$or: [{userId: {$in: ids}}, {recipeId: {$in: recipes}}]});
for (const name of ['shopping_lists', 'refresh_sessions', 'photos']) app[name].deleteMany({userId: {$in: ids}});
app.orders.deleteMany({userId: {$in: ids}, 'order.Mode': 'demo'});
app.recipes.deleteMany({authorId: {$in: ids}});
app.users.deleteMany({_id: {$in: ids}});
print(JSON.stringify({removedTestAccounts: ids.length, photoFiles: photos}));

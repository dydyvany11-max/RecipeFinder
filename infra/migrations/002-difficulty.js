// Compatible expand migration. Safe to re-run on an existing lab database.
const connection = new Mongo('mongodb://127.0.0.1:27017');
const admin = connection.getDB('admin');
if (!admin.auth(process.env.MONGO_INITDB_ROOT_USERNAME,process.env.MONGO_INITDB_ROOT_PASSWORD)) throw new Error('Migration authentication failed');
const app = connection.getDB('recipefinder');
const schema = app.getCollectionInfos({name:'recipes'})[0].options.validator.$jsonSchema;
schema.properties.difficulty = {enum:['easy','medium','hard']};
const result = app.runCommand({collMod:'recipes',validator:{$jsonSchema:schema},validationLevel:'strict',validationAction:'error'});
if (!result.ok) throw new Error('Schema update failed');
const updated = app.recipes.updateMany({difficulty:{$exists:false}},{$set:{difficulty:'easy'}});
print('Migration 002 applied; recipes updated: '+updated.modifiedCount);

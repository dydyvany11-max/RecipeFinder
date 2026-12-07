/* First boot only; future changes require versioned migrations. */
const app = db.getSiblingDB('recipefinder');
app.createUser({user: process.env.MONGO_APP_USER, pwd: process.env.MONGO_APP_PASSWORD,
  roles: [{role: 'readWrite', db: 'recipefinder'}]});
const date = {bsonType: 'date'};
const oid = {bsonType: 'objectId'};
const str = {bsonType: 'string'};
function collection(name, required, properties) {
  app.createCollection(name, {validator: {$jsonSchema: {bsonType: 'object', required,
    properties: {_id: oid, schemaVersion: {bsonType: 'int', minimum: 1}, ...properties}}},
    validationLevel: 'strict', validationAction: 'error'});
}
collection('users', ['emailNormalized','passwordHash','displayName','createdAt','updatedAt','schemaVersion'], {
  emailNormalized: {bsonType:'string', maxLength:254}, passwordHash:str,
  displayName:{bsonType:'string', minLength:1,maxLength:80},
  preferences:{bsonType:'object', properties:{excludedIngredients:{bsonType:'array',items:str},dietTags:{bsonType:'array',items:str}}},
  createdAt:date,updatedAt:date
});
collection('recipes', ['title','titleNormalized','cookTimeMin','servings','ingredients','steps','tags','visibility','version','schemaVersion','createdAt','updatedAt'], {
  authorId:{bsonType:['objectId','null']},title:{bsonType:'string',minLength:1,maxLength:160},titleNormalized:str,
  cookTimeMin:{bsonType:'int',minimum:1,maximum:1440},servings:{bsonType:'int',minimum:1,maximum:100},
  ingredients:{bsonType:'array',minItems:1,maxItems:100,items:{bsonType:'object',required:['name','normalizedName','amount','unit'],properties:{name:str,normalizedName:str,amount:{bsonType:'decimal',minimum:0},unit:{enum:['g','kg','ml','l','pc','tsp','tbsp','to_taste']}}}},
  steps:{bsonType:'array',minItems:1,maxItems:100,items:{bsonType:'string',minLength:1,maxLength:2000}},
  tags:{bsonType:'array',maxItems:20,items:str},visibility:{enum:['private','public','deleted']},
  difficulty:{enum:['easy','medium','hard']},
  photoUrl:{bsonType:['string','null']},source:{bsonType:'object',required:['provider','externalId'],properties:{provider:str,externalId:str}},
  version:{bsonType:'int',minimum:1},createdAt:date,updatedAt:date
});
collection('favorites',['userId','recipeId','createdAt','schemaVersion'],{userId:oid,recipeId:oid,createdAt:date});
collection('shopping_lists',['userId','name','items','version','schemaVersion','createdAt','updatedAt'],{
  userId:oid,name:{bsonType:'string',minLength:1,maxLength:120},
  items:{bsonType:'array',maxItems:300,items:{bsonType:'object',required:['id','name','amount','unit','checked'],properties:{id:str,name:str,amount:{bsonType:'decimal',minimum:0},unit:str,checked:{bsonType:'bool'},recipeId:oid}}},
  version:{bsonType:'int',minimum:1},createdAt:date,updatedAt:date
});
collection('refresh_sessions',['userId','tokenHash','expiresAt','createdAt','schemaVersion'],{
  userId:oid,tokenHash:str,familyId:str,expiresAt:date,createdAt:date,revokedAt:{bsonType:['date','null']}
});
app.users.createIndex({emailNormalized:1},{unique:true,name:'uq_user_email'});
app.recipes.createIndex({visibility:1,title:'text',tags:'text'},{default_language:'russian',name:'ix_recipe_search'});
app.recipes.createIndex({visibility:1,'ingredients.normalizedName':1,cookTimeMin:1},{name:'ix_recipe_ingredients_time'});
app.recipes.createIndex({visibility:1,createdAt:-1,_id:-1},{name:'ix_recipe_feed'});
app.recipes.createIndex({authorId:1,updatedAt:-1},{name:'ix_recipe_author'});
app.recipes.createIndex({'source.provider':1,'source.externalId':1},{unique:true,partialFilterExpression:{'source.provider':{$type:'string'},'source.externalId':{$type:'string'}},name:'uq_recipe_source'});
app.favorites.createIndex({userId:1,recipeId:1},{unique:true,name:'uq_favorite'});
app.shopping_lists.createIndex({userId:1,updatedAt:-1},{name:'ix_shopping_owner'});
app.refresh_sessions.createIndex({tokenHash:1},{unique:true,name:'uq_refresh_hash'});
app.refresh_sessions.createIndex({expiresAt:1},{expireAfterSeconds:0,name:'ttl_session'});
app.refresh_sessions.createIndex({userId:1,familyId:1},{name:'ix_session_family'});
const now = new Date();
const recipes = [
  ['Курица с рисом',25,2,['ужин'],[['Рис','рис','150','g'],['Курица','курица','250','g']],['Промыть рис и отварить до готовности.','Нарезать курицу и обжарить до полной готовности.','Смешать курицу с рисом и подать.']],
  ['Омлет с помидорами',10,1,['завтрак'],[['Яйцо','яйцо','2','pc'],['Помидор','помидор','1','pc']],['Взбить яйца.','Нарезать помидор и прогреть на сковороде.','Добавить яйца и готовить под крышкой до готовности.']],
  ['Овощной салат',10,2,['салат','вегетарианское'],[['Огурец','огурец','200','g'],['Помидор','помидор','200','g']],['Вымыть и нарезать овощи.','Смешать и заправить по вкусу.']]
];
app.recipes.insertMany(recipes.map(([title,cookTimeMin,servings,tags,ingredients,steps])=>({
  title,titleNormalized:title.toLowerCase(),authorId:null,cookTimeMin:NumberInt(cookTimeMin),servings:NumberInt(servings),tags,
  ingredients:ingredients.map(([name,normalizedName,amount,unit])=>({name,normalizedName,amount:NumberDecimal(amount),unit})),
  steps,difficulty:'easy',visibility:'public',photoUrl:null,version:NumberInt(1),schemaVersion:NumberInt(1),createdAt:now,updatedAt:now
})));
print('RecipeFinder: five validated collections, indexes and three demo recipes created.');

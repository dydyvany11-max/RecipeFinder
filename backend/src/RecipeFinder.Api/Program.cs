using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using MongoDB.Driver;
using RecipeFinder.Api;
using RecipeFinder.Domain;
using RecipeFinder.Infrastructure;
using RecipeFinder.Services;

var builder=WebApplication.CreateBuilder(args);
if (!args.Contains("--migrate")) builder.AddCommerce();
builder.WebHost.ConfigureKestrel(o=>o.Limits.MaxRequestBodySize=6*1024*1024);
builder.Services.AddProblemDetails();builder.Services.AddExceptionHandler<DatabaseExceptionHandler>();
builder.Services.AddSingleton<IMongoClient>(_=> {
    var s=MongoClientSettings.FromConnectionString(builder.Configuration["Mongo:ConnectionString"]??throw new InvalidOperationException("Mongo configuration required."));
    s.ServerSelectionTimeout=TimeSpan.FromSeconds(3);s.ConnectTimeout=TimeSpan.FromSeconds(5);s.SocketTimeout=TimeSpan.FromSeconds(5);return new MongoClient(s); });
builder.Services.AddSingleton(sp=>sp.GetRequiredService<IMongoClient>().GetDatabase(builder.Configuration["Mongo:Database"]??"recipefinder"));
builder.Services.AddScoped<IRecipeRepository,MongoRecipeRepository>();builder.Services.AddScoped<MongoApplicationStore>();
builder.Services.AddScoped<IIdentityStore>(sp=>sp.GetRequiredService<MongoApplicationStore>());builder.Services.AddScoped<IPersonalStore>(sp=>sp.GetRequiredService<MongoApplicationStore>());
builder.Services.AddScoped<AuthService>();builder.Services.AddScoped<CatalogService>();builder.Services.AddScoped<PersonalService>();builder.Services.AddScoped<PhotoFiles>();
builder.Services.AddSingleton<IPasswords,Passwords>();builder.Services.AddSingleton<IServerTickets,ServerTickets>();
builder.Services.AddAuthentication("Session").AddScheme<AuthenticationSchemeOptions,SessionAuthentication>("Session",_=>{});
builder.Services.AddAuthorization();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(SwaggerDocumentation.Configure);
builder.Services.AddRateLimiter(o=> {
    o.RejectionStatusCode=429;
    o.AddPolicy("auth",context=>RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString()??"local",_=>new FixedWindowRateLimiterOptions {PermitLimit=25,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));
    o.AddPolicy("checkout", c => RateLimitPartition.GetFixedWindowLimiter(c.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "guest",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 45, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
var app=builder.Build();
var migrateOnly = args.Contains("--migrate");
if (migrateOnly || app.Configuration.GetValue<bool>("Mongo:InitializeOnStartup"))
{
    await SchemaBootstrapper.RunAsync(app.Services.GetRequiredService<IMongoDatabase>());
    if (migrateOnly) return;
}
app.UseExceptionHandler();
app.UseSwagger();
app.UseSwaggerUI(o=> { o.SwaggerEndpoint("/swagger/v1/swagger.json","RecipeFinder v1"); o.DocumentTitle="RecipeFinder · Swagger"; o.EnableTryItOutByDefault(); });
app.Use(async(context,next)=>{
    context.Response.Headers.XContentTypeOptions="nosniff";
    if(context.Request.Path.StartsWithSegments("/api/v1/auth")||context.Request.Path.StartsWithSegments("/api/v1/me")||context.Request.Path.StartsWithSegments("/api/v1/orders"))context.Response.Headers.CacheControl="no-store";
    try{await next();}
    catch(RuleException e){await Results.Problem(title:e.Message,statusCode:e.Status).ExecuteAsync(context);}
    catch(BadHttpRequestException){await Results.Problem(title:"Проверьте формат запроса.",statusCode:400).ExecuteAsync(context);}
});
app.UseAuthentication();app.UseAuthorization();app.UseRateLimiter();
app.MapCommerce();
static string Actor(HttpContext c)=>c.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
static string? Viewer(HttpContext c)=>c.User.FindFirstValue(ClaimTypes.NameIdentifier);
app.MapGet("/",()=>Results.Redirect("/swagger"));
app.MapGet("/task-flow",()=>Results.Content(TaskFlowPage.Html,"text/html; charset=utf-8")).ExcludeFromDescription();
app.MapGet("/health/live",()=>Results.Ok(new{status="ok",service="RecipeFinder.Api"}));
app.MapGet("/health/ready",async(IRecipeRepository r,CancellationToken ct)=>{
    try{await r.PingAsync(ct);return Results.Ok(new{status="ready"});}catch(Exception e)when(e is MongoException or TimeoutException){return Results.Problem(statusCode:503,title:"База данных недоступна.");}});
app.MapPost("/api/v1/auth/register",async(RegisterInput i,AuthService s,CancellationToken ct)=>
    Results.Ok(await s.RegisterAsync(i.Login??"",i.Email??"",i.Password??"",i.DisplayName,ct))).RequireRateLimiting("auth");
app.MapPost("/api/v1/auth/login",async(LoginInput i,AuthService s,CancellationToken ct)=>Results.Ok(await s.LoginAsync(i.Identity??"",i.Password??"",ct))).RequireRateLimiting("auth");
app.MapPost("/api/v1/auth/refresh",async(RefreshInput i,AuthService s,CancellationToken ct)=>Results.Ok(await s.RefreshAsync(i.RefreshToken??"",ct))).RequireRateLimiting("auth");
app.MapPost("/api/v1/auth/logout",async(HttpContext c,IIdentityStore s,CancellationToken ct)=>{await s.RevokeAsync(c.User.FindFirstValue("sid")!,ct);return Results.NoContent();}).RequireAuthorization();
app.MapGet("/api/v1/me",async(HttpContext c,IIdentityStore s,CancellationToken ct)=>AuthService.Public(await s.GetUserAsync(Actor(c),ct)??throw new RuleException("Аккаунт не найден.",401))).RequireAuthorization();
app.MapGet("/api/v1/recipes",async(string? query,int? maxTime,int? limit,string? tag,bool? mine,string? cursor,HttpContext c,IRecipeRepository r,CancellationToken ct)=>{
    var n=limit??20;if(query?.Length>120||tag?.Length>40||n is <1 or >50||maxTime is <=0 or >1440||(cursor is not null&&!Ids.Valid(cursor)))throw new RuleException("Некорректные параметры поиска.");
    if(mine==true&&Viewer(c) is null)throw new RuleException("Войдите в аккаунт.",401);
    var items=await r.BrowseAsync(query,maxTime,tag,mine==true?Actor(c):null,Viewer(c),cursor,n+1,ct);
    return Results.Ok(new{items=items.Take(n),nextCursor=items.Count>n?items[n-1].Id:null});});
app.MapGet("/api/v1/recipes/{id}",async(string id,HttpContext c,IRecipeRepository r,CancellationToken ct)=>
    await r.GetVisibleAsync(id,Viewer(c),ct) is {} recipe?Results.Ok(recipe):Results.NotFound());
app.MapPost("/api/v1/recipes",async(RecipeInput i,HttpContext c,CatalogService s,CancellationToken ct)=>{
    var r=await s.SaveAsync(i.ToRecipe(),Actor(c),null,ct);return Results.Created("/api/v1/recipes/"+r.Id,r);}).RequireAuthorization();
app.MapPut("/api/v1/recipes/{id}",async(string id,RecipeInput i,HttpContext c,CatalogService s,CancellationToken ct)=>Results.Ok(await s.SaveAsync(i.ToRecipe(),Actor(c),id,ct))).RequireAuthorization();
app.MapDelete("/api/v1/recipes/{id}",async(string id,HttpContext c,IRecipeRepository r,CancellationToken ct)=>{await r.DeleteAsync(id,Actor(c),ct);return Results.NoContent();}).RequireAuthorization();
app.MapGet("/api/v1/favorites",async(HttpContext c,PersonalService s,CancellationToken ct)=>new{items=await s.FavoritesAsync(Actor(c),ct)}).RequireAuthorization();
app.MapPut("/api/v1/favorites/{id}",async(string id,HttpContext c,PersonalService s,CancellationToken ct)=>{await s.FavoriteAsync(Actor(c),id,true,ct);return Results.NoContent();}).RequireAuthorization();
app.MapDelete("/api/v1/favorites/{id}",async(string id,HttpContext c,PersonalService s,CancellationToken ct)=>{await s.FavoriteAsync(Actor(c),id,false,ct);return Results.NoContent();}).RequireAuthorization();
app.MapGet("/api/v1/shopping",async(HttpContext c,IPersonalStore s,CancellationToken ct)=>await s.ShoppingAsync(Actor(c),ct)).RequireAuthorization();
app.MapPost("/api/v1/shopping/from-recipe/{id}",async(string id,HttpContext c,PersonalService s,CancellationToken ct)=>await s.AddRecipeAsync(Actor(c),id,ct)).RequireAuthorization();
app.MapPost("/api/v1/shopping/items",async(ItemInput i,HttpContext c,PersonalService s,CancellationToken ct)=>{
    if(string.IsNullOrWhiteSpace(i.Name)||i.Name.Length>120||i.Amount is <0 or >1000000||!Recipe.Units.Contains(i.Unit??""))throw new RuleException("Укажите продукт, количество и единицу.");
    return await s.ChangeAsync(Actor(c),l=>l with{Items=[..l.Items,new ShoppingItem(Ids.New(),i.Name.Trim(),i.Amount,i.Unit!,false)]},ct);}).RequireAuthorization();
app.MapPatch("/api/v1/shopping/items/{id}",async(string id,CheckInput i,HttpContext c,PersonalService s,CancellationToken ct)=>await s.ChangeAsync(Actor(c),l=>{
    if(!l.Items.Any(x=>x.Id==id))throw new RuleException("Продукт не найден.",404);return l with{Items=l.Items.Select(x=>x.Id==id?x with{Checked=i.Checked}:x).ToArray()};},ct)).RequireAuthorization();
app.MapDelete("/api/v1/shopping/items/{id}",async(string id,HttpContext c,PersonalService s,CancellationToken ct)=>await s.ChangeAsync(Actor(c),l=>l with{Items=l.Items.Where(x=>x.Id!=id).ToArray()},ct)).RequireAuthorization();
app.MapDelete("/api/v1/shopping/checked",async(HttpContext c,PersonalService s,CancellationToken ct)=>await s.ChangeAsync(Actor(c),l=>l with{Items=l.Items.Where(x=>!x.Checked).ToArray()},ct)).RequireAuthorization();
app.MapPost("/api/v1/photos",async(HttpContext c,PhotoFiles files,CancellationToken ct)=>{
    if(!c.Request.HasFormContentType)throw new RuleException("Загрузите фото файлом multipart/form-data.");
    var form=await c.Request.ReadFormAsync(ct);
    if(form.Files.Count!=1||form.Count>0)throw new RuleException("Передайте только один файл в поле photo. Ссылки не принимаются.");
    var file=form.Files.GetFile("photo")??throw new RuleException("Выберите фотографию.");
    var p=await files.SaveAsync(Actor(c),file,ct);return Results.Created("/api/v1/photos/"+p.Id,new{id=p.Id});}).RequireAuthorization();
app.MapGet("/api/v1/photos/{id}",async(string id,HttpContext c,IPersonalStore s,IRecipeRepository r,PhotoFiles files,CancellationToken ct)=>{
    if(!Ids.Valid(id))return Results.NotFound();var p=await s.GetPhotoAsync(id,ct);
    if(p is null||(p.UserId!=Viewer(c)&&!await r.PhotoIsPublicAsync(id,ct)))return Results.NotFound();
    var path=files.PathOf(p);
    if (File.Exists(path)) return Results.File(path,p.ContentType,enableRangeProcessing:false);
    var content = await s.GetPhotoContentAsync(id, ct);
    return content is null ? Results.NotFound() : Results.File(content, p.ContentType);});
app.Run();

record RegisterInput(string? Login,string? Email,string? Password,string? DisplayName);
record LoginInput(string? Identity,string? Password);
record RefreshInput(string? RefreshToken);
record ItemInput(string? Name,decimal Amount,string? Unit);
record CheckInput(bool Checked);
record RecipeInput(string? Title,int CookTimeMin,int Servings,string[]? Tags,Ingredient[]? Ingredients,string[]? Steps,string? PhotoId,string? Difficulty,string? Visibility,int Version=1)
{
    public Recipe ToRecipe()
    {
        if(Title is null||Ingredients is null||Steps is null||Ingredients.Any(i=>i is null||i.Name is null||i.Unit is null)||Steps.Any(s=>s is null)||(Tags?.Any(t=>t is null)??false))throw new RuleException("Заполните название, ингредиенты и шаги.");
        return new("",Title,CookTimeMin,Servings,Tags??[],Ingredients,Steps,PhotoId:PhotoId,Difficulty:Difficulty??"easy",Visibility:Visibility??"public",Version:Version);
    }
}

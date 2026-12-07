using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;
using RecipeFinder.Domain;
using RecipeFinder.Services;
using Swashbuckle.AspNetCore.SwaggerGen;
namespace RecipeFinder.Api;
public static class SwaggerDocumentation
{
    public static void Configure(SwaggerGenOptions o)
    {
        o.SwaggerDoc("v1",new OpenApiInfo {Title="RecipeFinder API",Version="v1",Description="Книга рецептов. Создайте аккаунт через POST /auth/register или войдите через POST /auth/login. Скопируйте accessToken из ответа в Authorize (без слова Bearer). JWT остаётся на сервере; клиентский accessToken — непрозрачный токен. Через 15 минут вызовите /auth/refresh и замените токен в Authorize. Task flow: /task-flow."});
        o.AddSecurityDefinition("Session",new OpenApiSecurityScheme {Type=SecuritySchemeType.Http,Scheme="bearer",BearerFormat="Opaque",Description="Вставьте только accessToken из ответа регистрации или входа. Не refreshToken и не JWT."});
        o.TagActionsBy(a=>[a.RelativePath?.Split('/').ElementAtOrDefault(2) switch {"auth"=>"01 · Авторизация","recipes"=>"02 · Рецепты","photos"=>"03 · Фотографии","favorites"=>"04 · Избранное","shopping"=>"05 · Покупки","me"=>"06 · Профиль","orders"=>"08 · Заказы",_=>"07 · Состояние"}]);
        o.OperationFilter<EndpointDocumentation>();
    }
}
public sealed class EndpointDocumentation : IOperationFilter
{
    public void Apply(OpenApiOperation operation,OperationFilterContext context)
    {
        var path=context.ApiDescription.RelativePath??"";var method=context.ApiDescription.HttpMethod??"";
        if(context.ApiDescription.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
        {
            operation.Security=[new OpenApiSecurityRequirement {[new OpenApiSecuritySchemeReference("Session",context.Document)]=[]}];
            operation.Responses??=new OpenApiResponses();operation.Responses.TryAdd("401",new OpenApiResponse{Description="Нужен действующий accessToken. Выполните вход или обновление сессии."});
        }
        operation.Summary=(method+" "+path) switch {
            "POST api/v1/auth/register"=>"Создать аккаунт и получить токены",
            "POST api/v1/auth/login"=>"Войти по логину или почте",
            "POST api/v1/auth/refresh"=>"Обновить access/refresh-токены",
            "POST api/v1/auth/logout"=>"Выйти и отозвать текущую сессию",
            "GET api/v1/me"=>"Посмотреть свой профиль",
            "GET api/v1/recipes"=>"Найти рецепты: query, tag, maxTime, mine, cursor",
            "GET api/v1/recipes/{id}"=>"Открыть карточку рецепта",
            "POST api/v1/recipes"=>"Создать свой рецепт",
            "PUT api/v1/recipes/{id}"=>"Изменить свой рецепт с проверкой version",
            "DELETE api/v1/recipes/{id}"=>"Удалить свой рецепт",
            "POST api/v1/photos"=>"Загрузить фото файлом до 5 МБ",
            "GET api/v1/photos/{id}"=>"Получить фотографию по UUIDv7",
            "GET api/v1/favorites"=>"Открыть своё избранное",
            "PUT api/v1/favorites/{id}"=>"Сохранить рецепт в избранное",
            "DELETE api/v1/favorites/{id}"=>"Убрать рецепт из избранного",
            "GET api/v1/shopping"=>"Открыть свой список покупок",
            "POST api/v1/shopping/from-recipe/{id}"=>"Добавить ингредиенты рецепта в покупки",
            "POST api/v1/shopping/items"=>"Добавить продукт вручную",
            "PATCH api/v1/shopping/items/{id}"=>"Отметить продукт купленным или некупленным",
            "DELETE api/v1/shopping/items/{id}"=>"Удалить продукт из списка",
            "DELETE api/v1/shopping/checked"=>"Убрать купленные продукты",_=>operation.Summary
        };
        if(path=="api/v1/photos"&&method=="POST")
        {
            operation.RequestBody=new OpenApiRequestBody {Required=true,Content=new Dictionary<string,IOpenApiMediaType> {
                ["multipart/form-data"]=new OpenApiMediaType(){Schema=new OpenApiSchema {Type=JsonSchemaType.Object,Required=new HashSet<string>{"photo"},Properties=new Dictionary<string,IOpenApiSchema>{["photo"]=new OpenApiSchema {Type=JsonSchemaType.String,Format="binary",Description="Файл JPEG, PNG или WebP. URL не принимается."}}}}
            }};
        }
        if(path.StartsWith("api/v1/auth/")&&path!="api/v1/auth/logout")
        {
            operation.Responses??=new OpenApiResponses();operation.Responses["200"]=new OpenApiResponse {Description="Вход выполнен. Скопируйте accessToken в Authorize; refreshToken используйте только в /auth/refresh.",Content=new Dictionary<string,IOpenApiMediaType>{["application/json"]=new OpenApiMediaType(){Schema=context.SchemaGenerator.GenerateSchema(typeof(Tokens),context.SchemaRepository)}}};
        }
    }
}

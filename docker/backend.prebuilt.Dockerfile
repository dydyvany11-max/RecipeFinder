FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY backend/publish/ ./
RUN mkdir -p /data/photos && chown -R $APP_UID /data
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "RecipeFinder.Api.dll"]

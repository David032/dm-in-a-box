FROM mcr.microsoft.com/dotnet/sdk:11.0-preview AS build
WORKDIR /workspace
COPY dotnet ./dotnet
COPY src/main/resources/db/migration ./src/main/resources/db/migration
COPY src/main/resources/srd ./src/main/resources/srd
RUN dotnet publish dotnet/src/DmInABox.Web/DmInABox.Web.csproj -c Release -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:11.0-preview
WORKDIR /app
COPY --from=build /publish ./
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
ENV CAMPAIGN_WORKER_ENABLED=true
EXPOSE 8080
ENTRYPOINT ["dotnet", "DmInABox.Web.dll"]

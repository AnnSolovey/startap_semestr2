FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Sostavok.Api/Sostavok.Api.csproj src/Sostavok.Api/
RUN dotnet restore src/Sostavok.Api/Sostavok.Api.csproj
COPY src/Sostavok.Api/ src/Sostavok.Api/
RUN dotnet publish src/Sostavok.Api/Sostavok.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Sostavok.Api.dll"]

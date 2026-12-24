FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
# Directorio del almacen SQLite, propiedad del usuario de la app. Va en la etapa base para que exista tambien
# cuando el IDE construye solo esta etapa; un volume nuevo montado aqui hereda este propietario.
RUN mkdir -p /app/data && chown $APP_UID:$APP_UID /app/data
USER $APP_UID
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["global.json", "./"]
COPY ["treasurer/Treasurer.csproj", "treasurer/"]
RUN dotnet restore "treasurer/Treasurer.csproj"
COPY . .
WORKDIR "/src/treasurer"
RUN dotnet build "./Treasurer.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./Treasurer.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Treasurer.dll"]

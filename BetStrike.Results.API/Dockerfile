# 1. Imagem base para correr a aplicação
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app
EXPOSE 8080

# 2. Imagem base para compilar o código
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copiar o ficheiro de projeto e restaurar dependências
COPY ["BetStrike.Results.API/BetStrike.Results.API.csproj", "BetStrike.Results.API/"]
RUN dotnet restore "BetStrike.Results.API/BetStrike.Results.API.csproj"

# Copiar o resto do código e compilar
COPY . .
WORKDIR "/src/BetStrike.Results.API"
RUN dotnet build "BetStrike.Results.API.csproj" -c Release -o /app/build

# 3. Publicar a aplicação
FROM build AS publish
RUN dotnet publish "BetStrike.Results.API.csproj" -c Release -o /app/publish /p:UseAppHost=false

# 4. Imagem final (junta a base com a app publicada)
FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "BetStrike.Results.API.dll"]
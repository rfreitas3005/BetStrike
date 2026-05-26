FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS base
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

COPY ["BetStrike.Analytics/BetStrike.Analytics.csproj", "BetStrike.Analytics/"]
RUN dotnet restore "BetStrike.Analytics/BetStrike.Analytics.csproj"
COPY . .

WORKDIR "/src/BetStrike.Analytics"
RUN dotnet build "BetStrike.Analytics.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "BetStrike.Analytics.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "BetStrike.Analytics.dll"]

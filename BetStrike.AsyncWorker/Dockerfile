FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

COPY ["BetStrike.AsyncWorker/BetStrike.AsyncWorker.csproj", "BetStrike.AsyncWorker/"]
RUN dotnet restore "BetStrike.AsyncWorker/BetStrike.AsyncWorker.csproj"
COPY . .

WORKDIR "/src/BetStrike.AsyncWorker"
RUN dotnet build "BetStrike.AsyncWorker.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "BetStrike.AsyncWorker.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:8.0 AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "BetStrike.AsyncWorker.dll"]

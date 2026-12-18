FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/ReliefConnect.Core/*.csproj src/ReliefConnect.Core/
COPY src/ReliefConnect.Infrastructure/*.csproj src/ReliefConnect.Infrastructure/
COPY src/ReliefConnect.API/*.csproj src/ReliefConnect.API/
RUN dotnet restore src/ReliefConnect.API/ReliefConnect.API.csproj
COPY src/ src/
RUN dotnet publish src/ReliefConnect.API/ReliefConnect.API.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
USER $APP_UID
EXPOSE 10000
ENTRYPOINT ["sh", "-c", "exec dotnet ReliefConnect.API.dll --urls http://0.0.0.0:${PORT:-10000}"]

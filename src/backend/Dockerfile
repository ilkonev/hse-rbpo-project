FROM mcr.microsoft.com/dotnet/sdk:8.0@sha256:1b955f179b02df4f0eb5fadedaa898cbe44d620a64aab52eec72c8e91d1355b5 AS build
WORKDIR /src

COPY api/Volt.Api.csproj api/packages.lock.json api/
RUN dotnet restore api/Volt.Api.csproj --locked-mode

COPY api/ api/
RUN dotnet publish api/Volt.Api.csproj --configuration Release --output /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0-noble@sha256:fb50a3d0efad014b4fa8ee85fa498818172e38216cc73742821319f9db827bb2 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends --only-upgrade libc6 libc-bin \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Volt.Api.dll"]

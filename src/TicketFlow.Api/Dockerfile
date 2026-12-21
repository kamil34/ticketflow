# syntax=docker/dockerfile:1
# Base images are pinned by digest (Dependabot updates tag and digest together): a re-pushed tag can't change what is built.
# Build context: repository root (see docker-compose.yml)
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:8e275ae10c1e25bad09a33afd15ae38a96fb8c7b7183b3a158a35d58e4dd46da AS build
WORKDIR /src

# Restore first, in a separate layer, so package downloads are cached until a .csproj changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/TicketFlow.Domain/TicketFlow.Domain.csproj src/TicketFlow.Domain/
COPY src/TicketFlow.Contracts/TicketFlow.Contracts.csproj src/TicketFlow.Contracts/
COPY src/TicketFlow.Application/TicketFlow.Application.csproj src/TicketFlow.Application/
COPY src/TicketFlow.Infrastructure/TicketFlow.Infrastructure.csproj src/TicketFlow.Infrastructure/
COPY src/TicketFlow.Api/TicketFlow.Api.csproj src/TicketFlow.Api/
RUN dotnet restore src/TicketFlow.Api/TicketFlow.Api.csproj

COPY src/ src/
RUN dotnet publish src/TicketFlow.Api/TicketFlow.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:48d998547a4ababd526e52f9d11420393ca8671648025978813ec7f46feae8b4 AS runtime
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "TicketFlow.Api.dll"]

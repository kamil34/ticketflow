# syntax=docker/dockerfile:1
# Build context: repository root (see docker-compose.yml)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, in a separate layer, so package downloads are cached until a .csproj changes.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/TicketFlow.Domain/TicketFlow.Domain.csproj src/TicketFlow.Domain/
COPY src/TicketFlow.Contracts/TicketFlow.Contracts.csproj src/TicketFlow.Contracts/
COPY src/TicketFlow.Application/TicketFlow.Application.csproj src/TicketFlow.Application/
COPY src/TicketFlow.Infrastructure/TicketFlow.Infrastructure.csproj src/TicketFlow.Infrastructure/
COPY src/TicketFlow.Worker/TicketFlow.Worker.csproj src/TicketFlow.Worker/
RUN dotnet restore src/TicketFlow.Worker/TicketFlow.Worker.csproj

COPY src/ src/
RUN dotnet publish src/TicketFlow.Worker/TicketFlow.Worker.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "TicketFlow.Worker.dll"]

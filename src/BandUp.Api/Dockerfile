# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props BandUp.sln ./
COPY src/BandUp.Domain/BandUp.Domain.csproj src/BandUp.Domain/
COPY src/BandUp.Contracts/BandUp.Contracts.csproj src/BandUp.Contracts/
COPY src/BandUp.Application/BandUp.Application.csproj src/BandUp.Application/
COPY src/BandUp.Infrastructure/BandUp.Infrastructure.csproj src/BandUp.Infrastructure/
COPY src/BandUp.Api/BandUp.Api.csproj src/BandUp.Api/
RUN dotnet restore src/BandUp.Api/BandUp.Api.csproj

COPY src/ src/
COPY docs/writing/schemas/writing-feedback.model.v1.schema.json docs/writing/schemas/
RUN dotnet publish src/BandUp.Api/BandUp.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --create-home --uid 5678 appuser
USER appuser

COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080

ENTRYPOINT ["dotnet", "BandUp.Api.dll"]

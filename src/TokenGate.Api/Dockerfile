# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/TokenGate.Api/TokenGate.Api.csproj src/TokenGate.Api/
COPY src/TokenGate.Core/TokenGate.Core.csproj src/TokenGate.Core/
COPY src/TokenGate.Providers/TokenGate.Providers.csproj src/TokenGate.Providers/
COPY src/TokenGate.Cache/TokenGate.Cache.csproj src/TokenGate.Cache/
COPY src/TokenGate.Persistence/TokenGate.Persistence.csproj src/TokenGate.Persistence/
COPY src/TokenGate.Workers/TokenGate.Workers.csproj src/TokenGate.Workers/
COPY src/TokenGate.Evaluation/TokenGate.Evaluation.csproj src/TokenGate.Evaluation/
RUN dotnet restore src/TokenGate.Api/TokenGate.Api.csproj
COPY src/ src/
RUN dotnet publish src/TokenGate.Api/TokenGate.Api.csproj -c Release -o /app --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
LABEL org.opencontainers.image.title="TokenGate API" \
      org.opencontainers.image.description="OpenAI-compatible LLM gateway with caching, routing, budgets and evaluation" \
      org.opencontainers.image.source="https://github.com/code-amalps/TokenGate" \
      org.opencontainers.image.licenses="MIT"
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
ENV DOTNET_RUNNING_IN_CONTAINER=true
RUN adduser --disabled-password --gecos "" appuser && mkdir -p /data && chown appuser /data
COPY --from=build /app .
USER appuser
EXPOSE 8080
ENTRYPOINT ["dotnet", "TokenGate.Api.dll"]

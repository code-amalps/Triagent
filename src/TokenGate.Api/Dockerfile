# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/TokenGate.Api/TokenGate.Api.csproj src/TokenGate.Api/
COPY src/TokenGate.Core/TokenGate.Core.csproj src/TokenGate.Core/
COPY src/TokenGate.Providers/TokenGate.Providers.csproj src/TokenGate.Providers/
COPY src/TokenGate.Cache/TokenGate.Cache.csproj src/TokenGate.Cache/
COPY src/TokenGate.Persistence/TokenGate.Persistence.csproj src/TokenGate.Persistence/
COPY src/TokenGate.Persistence.SqlServer/TokenGate.Persistence.SqlServer.csproj src/TokenGate.Persistence.SqlServer/
COPY src/TokenGate.Workers/TokenGate.Workers.csproj src/TokenGate.Workers/
COPY src/TokenGate.Evaluation/TokenGate.Evaluation.csproj src/TokenGate.Evaluation/
RUN dotnet restore src/TokenGate.Api/TokenGate.Api.csproj
COPY src/ src/
ARG VERSION=1.0.0
RUN dotnet publish src/TokenGate.Api/TokenGate.Api.csproj -c Release -o /app --no-restore -p:Version=$VERSION

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG VERSION=1.0.0
LABEL org.opencontainers.image.title="TokenGate API" \
      org.opencontainers.image.description="OpenAI-compatible LLM gateway with caching, routing, budgets and evaluation" \
      org.opencontainers.image.source="https://github.com/code-amalps/Triagent" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.licenses="MIT"
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
ENV DOTNET_RUNNING_IN_CONTAINER=true
# Apply the base image's Ubuntu security updates before dropping root: the floating
# :10.0 tag can lag the patched libc packages the vulnerability gate checks.
RUN apt-get update \
    && apt-get upgrade -y \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data \
    && chown app:app /data
COPY --from=build /app .
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "TokenGate.Api.dll"]

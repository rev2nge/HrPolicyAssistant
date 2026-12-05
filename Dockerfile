# syntax=docker/dockerfile:1.7
#
# One Dockerfile for all .NET parts. Restore/build happen once and are shared by every target:
#
#   docker build --target api       -t hr-policy-api .
#   docker build --target functions -t hr-policy-functions .
#   docker build --target mcp       -t hr-policy-mcp .
#   docker build --target eval      -t hr-policy-eval .
#   docker build --target test      .          # runs the unit tests; the build fails if a test fails
#
# compose.yaml uses the same targets.

ARG DOTNET_VERSION=10.0
ARG FUNCTIONS_IMAGE=mcr.microsoft.com/azure-functions/dotnet-isolated:4-dotnet-isolated10.0

# ---------- restore (cached until a .csproj / props file changes) ----------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

COPY Directory.Build.props Directory.Packages.props HrPolicyAssistant.slnx ./
COPY src/HrPolicyAssistant.Core/HrPolicyAssistant.Core.csproj                     src/HrPolicyAssistant.Core/
COPY src/HrPolicyAssistant.Infrastructure/HrPolicyAssistant.Infrastructure.csproj src/HrPolicyAssistant.Infrastructure/
COPY src/HrPolicyAssistant.Api/HrPolicyAssistant.Api.csproj                       src/HrPolicyAssistant.Api/
COPY src/HrPolicyAssistant.Functions/HrPolicyAssistant.Functions.csproj           src/HrPolicyAssistant.Functions/
COPY src/HrPolicyAssistant.Mcp/HrPolicyAssistant.Mcp.csproj                       src/HrPolicyAssistant.Mcp/
COPY eval/HrPolicyAssistant.Eval/HrPolicyAssistant.Eval.csproj                    eval/HrPolicyAssistant.Eval/
COPY tests/HrPolicyAssistant.Tests/HrPolicyAssistant.Tests.csproj                 tests/HrPolicyAssistant.Tests/

RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet restore HrPolicyAssistant.slnx

# ---------- build ----------
COPY src/ src/
COPY eval/HrPolicyAssistant.Eval/ eval/HrPolicyAssistant.Eval/
COPY tests/ tests/

RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet build HrPolicyAssistant.slnx -c Release --no-restore

# ---------- unit tests ----------
FROM build AS test
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet test HrPolicyAssistant.slnx -c Release --no-build --logger "console;verbosity=normal"

# ---------- publish ----------
FROM build AS publish
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages \
    dotnet publish src/HrPolicyAssistant.Api/HrPolicyAssistant.Api.csproj             -c Release --no-build -o /out/api && \
    dotnet publish src/HrPolicyAssistant.Functions/HrPolicyAssistant.Functions.csproj -c Release --no-build -o /out/functions && \
    dotnet publish src/HrPolicyAssistant.Mcp/HrPolicyAssistant.Mcp.csproj             -c Release --no-build -o /out/mcp && \
    dotnet publish eval/HrPolicyAssistant.Eval/HrPolicyAssistant.Eval.csproj          -c Release --no-build -o /out/eval

# ---------- API ----------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS api
# Npgsql probes for Kerberos/GSSAPI; without this library it prints "Cannot load library libgssapi_krb5.so.2" (harmless).
RUN apt-get update \
 && apt-get install -y --no-install-recommends libgssapi-krb5-2 \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=publish /out/api .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# Non-root user shipped with the .NET images.
USER $APP_UID
ENTRYPOINT ["dotnet", "HrPolicyAssistant.Api.dll"]

# ---------- MCP server (HTTP at /mcp by default; add --stdio for Claude Desktop) ----------
FROM mcr.microsoft.com/dotnet/aspnet:${DOTNET_VERSION} AS mcp
WORKDIR /app
COPY --from=publish /out/mcp .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "HrPolicyAssistant.Mcp.dll"]

# ---------- Azure Functions (isolated worker) ----------
FROM ${FUNCTIONS_IMAGE} AS functions
ENV AzureWebJobsScriptRoot=/home/site/wwwroot \
    AzureFunctionsJobHost__Logging__Console__IsEnabled=true \
    FUNCTIONS_WORKER_RUNTIME=dotnet-isolated
COPY --from=publish /out/functions /home/site/wwwroot

# ---------- Eval runner ----------
FROM mcr.microsoft.com/dotnet/runtime:${DOTNET_VERSION} AS eval
WORKDIR /work
COPY --from=publish /out/eval /app
# Dataset and results are mounted at /work/eval (see compose.yaml), matching the runner's default paths.
ENTRYPOINT ["dotnet", "/app/HrPolicyAssistant.Eval.dll"]

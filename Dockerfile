# syntax=docker/dockerfile:1

# --- Build stage ---
# Runs on the machine that builds (BUILDPLATFORM) and cross-compiles for the image's platform
# (TARGETARCH: amd64 or arm64), so a multi-platform build needs no emulation.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# Restore as a separate layer for better caching.
# Copy every project file first so restoring the host transitively restores the layer projects.
# A new source project must be added here (and to the paths list of .github/workflows/docker.yml).
COPY Directory.Build.props ./
COPY PowerHub/PowerHub.csproj PowerHub/
COPY PowerHub.Application/PowerHub.Application.csproj PowerHub.Application/
COPY PowerHub.Domain/PowerHub.Domain.csproj PowerHub.Domain/
COPY PowerHub.Infrastructure/PowerHub.Infrastructure.csproj PowerHub.Infrastructure/
RUN dotnet restore PowerHub/PowerHub.csproj -a $TARGETARCH

# The version the hub reports. The workflow passes the release tag, or 0.0.0-unstable.g<commit>;
# a plain `docker build` gets 0.0.0-dev. Declared here, after the restore, so a new version does
# not throw away the restore layer.
ARG VERSION=0.0.0-dev

# Copy the rest and publish (framework-dependent; the runtime comes from the base image)
COPY . .
RUN dotnet publish PowerHub/PowerHub.csproj -c Release -a $TARGETARCH --no-restore --self-contained false \
    "-p:Version=${VERSION}" -o /app/publish

# --- Runtime stage ---
# The ASP.NET Core runtime image: the hub's dashboard is served by Kestrel.
# No RUN step in this stage: it would need emulation in a multi-platform build.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV DOTNET_ENVIRONMENT=Production

# Clear the base image's default ASPNETCORE_HTTP_PORTS=8080. The hub decides itself whether and
# where it listens (DashboardOptions); leaving this set would only produce a misleading warning
# at start.
ENV ASPNETCORE_HTTP_PORTS=

# The dashboard's default port (DashboardOptions__Port). Documentation only: publish it with
# `-p 8080:8080`, and change the mapping when you change the option.
EXPOSE 8080

# Override configuration at `docker run` time with environment variables, using .NET's `__`
# section separator, for example:
#   -e MqttOptions__Host=mqtt.example.com
ENTRYPOINT ["dotnet", "PowerHub.dll"]

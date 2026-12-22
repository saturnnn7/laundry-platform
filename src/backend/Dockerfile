# Build context is src/backend. The JSON schemas live in docs/api/contracts, so they
# come in as a named context. Run from the repo root:
# docker build --platform linux/amd64 --build-context laundry-contracts=docs/api/contracts -t laundry-backend:<tag> src/backend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Props and global.json sit at the root and apply to every project.
COPY . .

# The Telemetry project embeds these schemas from ../../../../../../docs/api/contracts.
# Without the named context the build fails, it does not pull an image.
COPY --from=laundry-contracts . /docs/api/contracts/

# Restore is its own step so a failed download is told apart from a compile error.
# Only the Host is restored: it does not reference the tests.
RUN dotnet restore src/Host/Host.csproj --runtime linux-x64

# Framework-dependent publish: the runtime comes from the aspnet image.
RUN dotnet publish src/Host/Host.csproj -c Release -r linux-x64 --self-contained false --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

# Configuration (Jwt__SigningKey, ConnectionStrings__Postgres) comes from
# environment variables at run time. Nothing is baked into the image.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

# ASP.NET Data Protection writes its keys here. The directory must exist and belong
# to the app user, so a named volume mounted on it copies that owner.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys \
    && chown -R $APP_UID:$APP_UID /home/app/.aspnet

# The base image provides a non-root user; the app does not need root.
USER $APP_UID

ENTRYPOINT ["dotnet", "Laundry.Host.dll"]

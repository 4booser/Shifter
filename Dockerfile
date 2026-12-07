# The web bundle builds first and in its own stage, so the npm layer is cached
# independently of the .NET sources: touching a controller does not reinstall
# node_modules.
FROM node:24-alpine AS client
WORKDIR /web
COPY ["web/package.json", "web/package-lock.json", "./"]
RUN npm ci
COPY web/ ./
# Beside it, not inside: the client's tsconfig points at ../shared, so the
# arithmetic both clients read has to land at /shared for the build to see it.
COPY shared/ /shared/
# Which build a crash report came from. Without it every report from
# production says "dev" and a fault that was fixed last week goes on being
# chased.
ARG BUILD_REF=dev
ENV NEXT_PUBLIC_BUILD=$BUILD_REF
# `next build` exports to out/, and the sync script copies that to
# ../server/wwwroot — which lands at /server/wwwroot here.
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
# Published for the one platform the image runs on. Without a runtime
# identifier the publish carries QuestPDF's native libraries for eight
# platforms, some 70 MB of them never loaded. The identifier follows the
# platform being built for rather than being written in: CI builds
# linux/amd64, and `docker compose up --build` on an arm64 laptop has to get
# arm64 libraries, or the PDFs fail there. TARGETARCH is set by BuildKit; a
# builder without it gets x64, as production does, and an architecture with
# no case here stops the build rather than shipping libraries it cannot load.
# (The migration bundles below are still linux-x64 only.)
ARG TARGETARCH
WORKDIR /source
COPY ["server/Shifter.csproj", "server/"]
RUN case "${TARGETARCH:-amd64}" in \
        amd64) echo linux-x64 ;; \
        arm64) echo linux-arm64 ;; \
        *) echo "No runtime identifier for $TARGETARCH" >&2; exit 1 ;; \
    esac > /source/rid \
    && dotnet restore "server/Shifter.csproj" -r "$(cat /source/rid)"
COPY server/ server/
COPY --from=client /server/wwwroot server/wwwroot
# SkipClientBuild: the bundle is already here, and this image has no npm.
# Framework-dependent: the runtime is the base image's, as before.
RUN dotnet publish "server/Shifter.csproj" \
    -c $BUILD_CONFIGURATION \
    -r "$(cat /source/rid)" \
    --self-contained false \
    --no-restore \
    -o /app/publish \
    /p:UseAppHost=false \
    -p:SkipClientBuild=true

# Migrations run from their own image before the API starts. It carries the SDK
# and the sources because `dotnet ef` needs both; the runtime image below stays
# small and has no tooling in it.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS migrate-build
WORKDIR /source
ENV PATH="${PATH}:/root/.dotnet/tools"
RUN dotnet tool install --global dotnet-ef --version 10.0.*
COPY ["server/Shifter.csproj", "server/"]
RUN dotnet restore "server/Shifter.csproj"
COPY server/ server/
# Compiled HERE, where the CI runner has memory to spare — not at deploy
# time on the production box. `dotnet ef database update` builds the project
# with Roslyn before migrating, and Roslyn on a one-gigabyte droplet next to
# a live Postgres is how the site once went down mid-deploy. A bundle is the
# same migration history, compiled once, run as a plain binary.
RUN dotnet ef migrations bundle --project server/Shifter.csproj \
        --context ShifterDbContext --self-contained -r linux-x64 -o /bundle-shifter \
    && dotnet ef migrations bundle --project server/Shifter.csproj \
        --context TokensDbContext --self-contained -r linux-x64 -o /bundle-tokens

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0 AS migrate
COPY --from=migrate-build /bundle-shifter /bundle-tokens /
# Two databases, two contexts, applied in order — as before, minus the
# compiler. The bundles read the same connection strings the old entrypoint
# used, passed explicitly because a bundle does not read ASP.NET config.
ENTRYPOINT ["sh", "-c", "\
    /bundle-shifter --connection \"$ConnectionStrings__Shifter\" && \
    /bundle-tokens --connection \"$ConnectionStrings__Tokens\""]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
# Nothing installed from apt. curl used to be, for the healthcheck alone, and
# on 11 November that one layer failed the production build: Ubuntu's mirrors
# did not resolve from GitHub's runners for over an hour, and a cache miss on
# it held back every release. The healthcheck in compose.prod.yaml asks
# /health with bash, which the image already has.
WORKDIR /app
EXPOSE 8080
# «Деплой прошёл» and «прод обновился» are different claims; /status telling
# the commit it was built from is what separates them.
ARG BUILD_REF=dev
ENV BUILD_REF=$BUILD_REF
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Shifter.dll"]

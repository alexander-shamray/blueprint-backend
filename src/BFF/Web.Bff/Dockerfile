# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# The tag names the exact patch global.json pins (§4.4), so a bump there is a
# bump here, in the same change.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Project files first, so the restore layer really does survive source-only
# changes.
#
# **Every project in the transitive closure gets a line, and a missing one
# fails four steps later rather than here.** dotnet restore writes each
# project's own project.assets.json; a csproj absent when it runs is not
# restored, and the --no-restore publish then fails with NETSDK1004 naming a
# project this file never mentions. **CI catches it since PR-25**: ci.yml's
# `images` job builds every image a changed service ships, so a missing line
# fails `docker build` on the pull request that added the reference. It used to
# surface only on the next compose pull request, that smoke being path-filtered
# on deploy/compose/** while a reference lands under src/.
#
# What that job does NOT close is a filter that never fires. The `bff` filter
# has to name every path this image copies, the protos of the services it
# calls included, which is why it reaches into their trees (§15.1).
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/Common.Domain/Common.Domain.csproj src/BuildingBlocks/Common.Domain/
COPY src/BuildingBlocks/Common.Application/Common.Application.csproj src/BuildingBlocks/Common.Application/
COPY src/BuildingBlocks/Common.Contracts/Common.Contracts.csproj src/BuildingBlocks/Common.Contracts/
COPY src/BuildingBlocks/Common.Infrastructure/Common.Infrastructure.csproj src/BuildingBlocks/Common.Infrastructure/
COPY src/BuildingBlocks/Common.Infrastructure.Messaging/Common.Infrastructure.Messaging.csproj src/BuildingBlocks/Common.Infrastructure.Messaging/
COPY src/BuildingBlocks/Common.Web/Common.Web.csproj src/BuildingBlocks/Common.Web/
COPY src/BuildingBlocks/Common.Assistant/Common.Assistant.csproj src/BuildingBlocks/Common.Assistant/
COPY src/BuildingBlocks/Common.Assistant.Anthropic/Common.Assistant.Anthropic.csproj src/BuildingBlocks/Common.Assistant.Anthropic/
COPY src/BFF/Web.Bff.Persistence/Web.Bff.Persistence.csproj src/BFF/Web.Bff.Persistence/
COPY src/BFF/Web.Bff/Web.Bff.csproj src/BFF/Web.Bff/

# The restores of every image take turns at one NuGet HTTP cache (§15.2), so a
# full-stack build downloads each package once instead of opening every
# restore against the feed at once. The packages still land in this layer, so
# the publish below never reads the mount, and a pruned cache costs a download.
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore src/BFF/Web.Bff/Web.Bff.csproj

# .editorconfig rides with the source, not the restore inputs: it is a build
# input under ADR-019 (EnforceCodeStyleInBuild reads it), and without it this
# publish would enforce a weaker style policy than every other build.
COPY .editorconfig ./
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/BFF/ src/BFF/

# The price of each linked .proto, which Web.Bff's csproj argues. Web.Bff
# compiles a peer's contract by relative path, so the file has to be in the
# build context even though no project of the peer's is — and it is a source
# input rather than a restore one, which is why it sits here and not above.
# Without its line, Grpc.Tools reports the .proto missing, in an image that
# builds nothing else of that service; a service's rename breaks it the same way.
COPY src/Services/Catalog/Catalog.Api/Protos/ src/Services/Catalog/Catalog.Api/Protos/
COPY src/Services/Notifications/Notifications.Api/Protos/ src/Services/Notifications/Notifications.Api/Protos/
COPY src/Services/Inventory/Inventory.Api/Protos/ src/Services/Inventory/Inventory.Api/Protos/
COPY src/Services/Ordering/Ordering.Api/Protos/ src/Services/Ordering/Ordering.Api/Protos/

RUN dotnet publish src/BFF/Web.Bff/Web.Bff.csproj \
    -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

# -extra, like every other image here, for §15.2's reason:
# Microsoft.Data.SqlClient refuses to open a connection under
# globalization-invariant mode, and this host opens one to its projection's
# database (ADR-051). ICU and tzdata are the whole difference; no shell, no
# root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8 AS final
WORKDIR /app
COPY --from=build /app/publish .

# Chiselled images ship no shell and run as a non-root user by default.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Web.Bff.dll"]

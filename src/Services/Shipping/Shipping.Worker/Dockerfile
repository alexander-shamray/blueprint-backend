# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# The tag names the exact patch global.json pins (§4.4), so a bump there is a
# bump here, in the same change.
FROM mcr.microsoft.com/dotnet/sdk:10.0.302-noble@sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Project files first, so the restore layer really does survive source-only
# changes — a COPY of the whole trees before restore re-keys its layer on
# every .cs edit and the cache claim becomes fiction. global.json first among
# equals: with it copied in, a tag that has drifted off the pin is a restore
# error here rather than a silently different set of analysers in the one
# build whose output ships.
#
# Every project in the transitive closure gets a line: dotnet restore walks
# the graph and writes each project's own project.assets.json, and a csproj
# missing from this list is simply not restored, so the --no-restore publish
# below fails with NETSDK1004 naming a project this file never mentions. A new
# ProjectReference anywhere in the chain needs a line here too, and §15.1's
# `images` job builds every image a changed service ships, api and migrator
# alike, so a missing line fails on the pull request that added the reference.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/Common.Domain/Common.Domain.csproj src/BuildingBlocks/Common.Domain/
COPY src/BuildingBlocks/Common.Application/Common.Application.csproj src/BuildingBlocks/Common.Application/
COPY src/BuildingBlocks/Common.Contracts/Common.Contracts.csproj src/BuildingBlocks/Common.Contracts/
COPY src/BuildingBlocks/Common.Infrastructure/Common.Infrastructure.csproj src/BuildingBlocks/Common.Infrastructure/
COPY src/BuildingBlocks/Common.Infrastructure.Messaging/Common.Infrastructure.Messaging.csproj src/BuildingBlocks/Common.Infrastructure.Messaging/
COPY src/BuildingBlocks/Common.Web/Common.Web.csproj src/BuildingBlocks/Common.Web/
COPY src/Services/Shipping/Shipping.Domain/Shipping.Domain.csproj src/Services/Shipping/Shipping.Domain/
COPY src/Services/Shipping/Shipping.Application/Shipping.Application.csproj src/Services/Shipping/Shipping.Application/
COPY src/Services/Shipping/Shipping.Infrastructure/Shipping.Infrastructure.csproj src/Services/Shipping/Shipping.Infrastructure/
COPY src/Services/Shipping/Shipping.Worker/Shipping.Worker.csproj src/Services/Shipping/Shipping.Worker/

# The restores of every image take turns at one NuGet HTTP cache (§15.2), so a
# full-stack build downloads each package once instead of opening every
# restore against the feed at once. The packages still land in this layer, so
# the publish below never reads the mount, and a pruned cache costs a download.
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore src/Services/Shipping/Shipping.Worker/Shipping.Worker.csproj

# .editorconfig rides with the source, not the restore inputs: it is a build
# input under ADR-019 (EnforceCodeStyleInBuild reads it), and without it this
# publish would enforce a weaker style policy than every other build.
COPY .editorconfig ./
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Services/Shipping/ src/Services/Shipping/

# Shipping.Infrastructure compiles Ordering's contract by relative path, as its
# csproj argues, so the file has to be in the build context though no Ordering
# project is. A source input rather than a restore one, which is why
# it sits here; ci.yml's shipping filter names the same path, so a change to
# the contract alone still rebuilds this image (§15.1).
COPY src/Services/Ordering/Ordering.Api/Protos/ src/Services/Ordering/Ordering.Api/Protos/

RUN dotnet publish src/Services/Shipping/Shipping.Worker/Shipping.Worker.csproj \
    -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

# -extra, not plain chiseled: the plain image runs in globalization-invariant
# mode and Microsoft.Data.SqlClient refuses to open a connection under it —
# the migrator found this at first run, and every service here talks to SQL.
# The extra layer is ICU and tzdata, nothing else; still no shell, no root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8 AS final
WORKDIR /app
COPY --from=build /app/publish .

# Chiselled images ship no shell and run as a non-root user by default.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Shipping.Worker.dll"]

# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# The ERP simulator's image, which Compose builds and nothing publishes. The
# README beside this file owns what it serves.
#
# The tag names the exact patch global.json pins (§4.4), so a bump there is a
# bump here, in the same change.
FROM mcr.microsoft.com/dotnet/sdk:10.0.302-noble@sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/erp-simulator/ErpSimulator.csproj tools/erp-simulator/

# One NuGet HTTP cache for every image's restore (§15.2).
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore tools/erp-simulator/ErpSimulator.csproj

# .editorconfig is a build input under ADR-019, as in every other image.
COPY .editorconfig ./
COPY tools/erp-simulator/ tools/erp-simulator/
RUN dotnet publish tools/erp-simulator/ErpSimulator.csproj \
    -c Release -o /app/publish --no-restore /p:UseAppHost=false

# The services' base: no shell, no root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8 AS final
WORKDIR /app
COPY --from=build /app/publish .

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ErpSimulator.dll"]

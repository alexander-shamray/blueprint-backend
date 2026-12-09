# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# ADR-285's conformance image: the suite as an SMS provider in another repository
# runs it. The README beside this file owns what it is given and how.
#
# The tag names the exact patch global.json pins (§4.4), so a bump there is a
# bump here, in the same change.
FROM mcr.microsoft.com/dotnet/sdk:10.0.302-noble@sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# The project file first, for the reason the service Dockerfiles give. It is
# the whole closure: the suite references no other project.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tests/Notifications.Conformance.Tests/Notifications.Conformance.Tests.csproj tests/Notifications.Conformance.Tests/

# One NuGet HTTP cache for every image's restore (§15.2).
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore tests/Notifications.Conformance.Tests/Notifications.Conformance.Tests.csproj \
    -p:ConformanceImage=true

# .editorconfig is a build input under ADR-019, as in every other image.
COPY .editorconfig ./
COPY tests/Notifications.Conformance.Tests/ tests/Notifications.Conformance.Tests/
# The app host stays, unlike a service's: xUnit v3 refuses to build a test
# project without one.
RUN dotnet publish tests/Notifications.Conformance.Tests/Notifications.Conformance.Tests.csproj \
    -c $BUILD_CONFIGURATION -o /app/publish --no-restore -p:ConformanceImage=true

# Runtime, not aspnet: a provider calls nothing back, so the suite has no
# listener. No shell, no root.
FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled-extra@sha256:baffb3b4670aceff8e9b80cca10cf6881e91ac3459a77eadc391fef3c258037f AS final
WORKDIR /app
COPY --from=build /app/publish .

USER $APP_UID
# The protocol's checks alone, which are all ConformanceImage compiles (ADR-262).
# The spelling is xUnit's own runner's, which a test assembly run directly is.
ENTRYPOINT ["dotnet", "Notifications.Conformance.Tests.dll", "-namespace", "Notifications.Conformance.Tests.Protocol"]

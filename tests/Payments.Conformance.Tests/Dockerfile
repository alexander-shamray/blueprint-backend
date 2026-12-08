# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# ADR-259's conformance image: the suite as a connector in another repository
# runs it. The README beside this file owns what it is given and how.
#
# The tag names the exact patch global.json pins (§4.4), so a bump there is a
# bump here, in the same change.
FROM mcr.microsoft.com/dotnet/sdk:10.0.302-noble@sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Project files first and every project of the closure, for the reasons the
# service Dockerfiles give: the suite and the simulator's provider side, and
# nothing of Payments.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY tools/psp-simulator/PspSimulator.csproj tools/psp-simulator/
COPY tests/Payments.Conformance.Tests/Payments.Conformance.Tests.csproj tests/Payments.Conformance.Tests/

# One NuGet HTTP cache for every image's restore (§15.2).
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore tests/Payments.Conformance.Tests/Payments.Conformance.Tests.csproj \
    -p:ConformanceImage=true

# .editorconfig is a build input under ADR-019, as in every other image.
COPY .editorconfig ./
COPY tools/psp-simulator/ tools/psp-simulator/
COPY tests/Payments.Conformance.Tests/ tests/Payments.Conformance.Tests/
# The app host stays, unlike a service's: xUnit v3 refuses to build a test
# project without one.
RUN dotnet publish tests/Payments.Conformance.Tests/Payments.Conformance.Tests.csproj \
    -c $BUILD_CONFIGURATION -o /app/publish --no-restore -p:ConformanceImage=true

# The services' base, for Kestrel: the listener a channel calls back. No
# shell, no root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:ec3eec864c197dc642d95cb0c5439cf4c8b8b2d12a1de3d93438580f3dace63e AS final
WORKDIR /app
COPY --from=build /app/publish .

USER $APP_UID
# Where the channel under test sends its notifications; loopback would be
# the container's own.
ENV CONFORMANCE_LISTEN=http://0.0.0.0:8080
EXPOSE 8080
# The protocol's checks alone, which are all ConformanceImage compiles (ADR-262).
# The spelling is xUnit's own runner's, which a test assembly run directly is.
ENTRYPOINT ["dotnet", "Payments.Conformance.Tests.dll", "-namespace", "Payments.Conformance.Tests.Protocol"]

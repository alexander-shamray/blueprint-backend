# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183

# ADR-226's composite host: one image for every host, an option beside the
# image each host ships (§15.2). The tag names the patch global.json pins (§4.4).
FROM mcr.microsoft.com/dotnet/sdk:10.0.302-noble@sha256:72dd743782f2ae7e5476fd64f6a460045e3998dc862218b80e6944cba79a01b0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src

# Project files first, for the restore layer's sake, as in every host's
# Dockerfile. This closure is every host's, so a ProjectReference added to any
# of them needs its line here too, and §15.1's `images` job is what says so.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/BuildingBlocks/Common.Domain/Common.Domain.csproj src/BuildingBlocks/Common.Domain/
COPY src/BuildingBlocks/Common.Application/Common.Application.csproj src/BuildingBlocks/Common.Application/
COPY src/BuildingBlocks/Common.Web/Common.Web.csproj src/BuildingBlocks/Common.Web/
COPY src/BuildingBlocks/Common.Contracts/Common.Contracts.csproj src/BuildingBlocks/Common.Contracts/
COPY src/BuildingBlocks/Common.Infrastructure/Common.Infrastructure.csproj src/BuildingBlocks/Common.Infrastructure/
COPY src/BuildingBlocks/Common.Infrastructure.Messaging/Common.Infrastructure.Messaging.csproj src/BuildingBlocks/Common.Infrastructure.Messaging/
COPY src/BuildingBlocks/Common.Assistant/Common.Assistant.csproj src/BuildingBlocks/Common.Assistant/
COPY src/BuildingBlocks/Common.Assistant.Anthropic/Common.Assistant.Anthropic.csproj src/BuildingBlocks/Common.Assistant.Anthropic/
COPY src/Services/Catalog/Catalog.Domain/Catalog.Domain.csproj src/Services/Catalog/Catalog.Domain/
COPY src/Services/Catalog/Catalog.Application/Catalog.Application.csproj src/Services/Catalog/Catalog.Application/
COPY src/Services/Catalog/Catalog.Infrastructure/Catalog.Infrastructure.csproj src/Services/Catalog/Catalog.Infrastructure/
COPY src/Services/Catalog/Catalog.Api/Catalog.Api.csproj src/Services/Catalog/Catalog.Api/
COPY src/Services/Exchange/Exchange.Domain/Exchange.Domain.csproj src/Services/Exchange/Exchange.Domain/
COPY src/Services/Exchange/Exchange.Application/Exchange.Application.csproj src/Services/Exchange/Exchange.Application/
COPY src/Services/Exchange/Exchange.Infrastructure/Exchange.Infrastructure.csproj src/Services/Exchange/Exchange.Infrastructure/
COPY src/Services/Exchange/Exchange.Api/Exchange.Api.csproj src/Services/Exchange/Exchange.Api/
COPY src/Services/Inventory/Inventory.Domain/Inventory.Domain.csproj src/Services/Inventory/Inventory.Domain/
COPY src/Services/Inventory/Inventory.Application/Inventory.Application.csproj src/Services/Inventory/Inventory.Application/
COPY src/Services/Inventory/Inventory.Infrastructure/Inventory.Infrastructure.csproj src/Services/Inventory/Inventory.Infrastructure/
COPY src/Services/Inventory/Inventory.Api/Inventory.Api.csproj src/Services/Inventory/Inventory.Api/
COPY src/Services/Notifications/Notifications.Application/Notifications.Application.csproj src/Services/Notifications/Notifications.Application/
COPY src/Services/Notifications/Notifications.Infrastructure/Notifications.Infrastructure.csproj src/Services/Notifications/Notifications.Infrastructure/
COPY src/Services/Notifications/Notifications.Api/Notifications.Api.csproj src/Services/Notifications/Notifications.Api/
COPY src/Services/Notifications/Notifications.Worker/Notifications.Worker.csproj src/Services/Notifications/Notifications.Worker/
COPY src/Services/Ordering/Ordering.Domain/Ordering.Domain.csproj src/Services/Ordering/Ordering.Domain/
COPY src/Services/Ordering/Ordering.Application/Ordering.Application.csproj src/Services/Ordering/Ordering.Application/
COPY src/Services/Ordering/Ordering.Infrastructure/Ordering.Infrastructure.csproj src/Services/Ordering/Ordering.Infrastructure/
COPY src/Services/Ordering/Ordering.Api/Ordering.Api.csproj src/Services/Ordering/Ordering.Api/
COPY src/Services/Payments/Payments.Domain/Payments.Domain.csproj src/Services/Payments/Payments.Domain/
COPY src/Services/Payments/Payments.Application/Payments.Application.csproj src/Services/Payments/Payments.Application/
COPY src/Services/Payments/Payments.Infrastructure/Payments.Infrastructure.csproj src/Services/Payments/Payments.Infrastructure/
COPY src/Services/Payments/Payments.Api/Payments.Api.csproj src/Services/Payments/Payments.Api/
COPY src/Services/Payments/Payments.Worker/Payments.Worker.csproj src/Services/Payments/Payments.Worker/
COPY src/Services/Privacy/Privacy.Domain/Privacy.Domain.csproj src/Services/Privacy/Privacy.Domain/
COPY src/Services/Privacy/Privacy.Application/Privacy.Application.csproj src/Services/Privacy/Privacy.Application/
COPY src/Services/Privacy/Privacy.Infrastructure/Privacy.Infrastructure.csproj src/Services/Privacy/Privacy.Infrastructure/
COPY src/Services/Privacy/Privacy.Api/Privacy.Api.csproj src/Services/Privacy/Privacy.Api/
COPY src/Services/Receipts/Receipts.Domain/Receipts.Domain.csproj src/Services/Receipts/Receipts.Domain/
COPY src/Services/Receipts/Receipts.Application/Receipts.Application.csproj src/Services/Receipts/Receipts.Application/
COPY src/Services/Receipts/Receipts.Infrastructure/Receipts.Infrastructure.csproj src/Services/Receipts/Receipts.Infrastructure/
COPY src/Services/Receipts/Receipts.Api/Receipts.Api.csproj src/Services/Receipts/Receipts.Api/
COPY src/Services/Shipping/Shipping.Domain/Shipping.Domain.csproj src/Services/Shipping/Shipping.Domain/
COPY src/Services/Shipping/Shipping.Application/Shipping.Application.csproj src/Services/Shipping/Shipping.Application/
COPY src/Services/Shipping/Shipping.Infrastructure/Shipping.Infrastructure.csproj src/Services/Shipping/Shipping.Infrastructure/
COPY src/Services/Shipping/Shipping.Worker/Shipping.Worker.csproj src/Services/Shipping/Shipping.Worker/
COPY src/BFF/Web.Bff.Persistence/Web.Bff.Persistence.csproj src/BFF/Web.Bff.Persistence/
COPY src/BFF/Web.Bff/Web.Bff.csproj src/BFF/Web.Bff/
COPY src/Gateway/Gateway.Api/Gateway.Api.csproj src/Gateway/Gateway.Api/
COPY src/Composite/Platform.Composite/Platform.Composite.csproj src/Composite/Platform.Composite/

# One NuGet HTTP cache for every image's restore (§15.2).
RUN --mount=type=cache,id=nuget-http-cache,target=/root/.nuget/http-cache,sharing=locked \
    NUGET_HTTP_CACHE_PATH=/root/.nuget/http-cache \
    dotnet restore src/Composite/Platform.Composite/Platform.Composite.csproj

# .editorconfig is a build input under ADR-019, so it rides with the source.
COPY .editorconfig ./
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Services/ src/Services/
COPY src/BFF/ src/BFF/
COPY src/Gateway/ src/Gateway/
COPY src/Composite/ src/Composite/
RUN dotnet publish src/Composite/Platform.Composite/Platform.Composite.csproj \
    -c $BUILD_CONFIGURATION -o /app/publish --no-restore /p:UseAppHost=false

# -extra for ICU and tzdata, which Microsoft.Data.SqlClient needs, as in every
# host's image; no shell, no root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra@sha256:d423e62cc92855b5bfcd0ddde7d03d11731d5e689ec82f7e93a1756302a400a8 AS final
WORKDIR /app
COPY --from=build /app/publish .

USER $APP_UID
# The ports composite.json gives the hosts §14.1's units publish.
EXPOSE 5000 5101 5102 5103 5104 5105 5110 5114 5200
ENTRYPOINT ["dotnet", "Platform.Composite.dll"]

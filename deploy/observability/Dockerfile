# The loaded alert rules and the dashboards, for a stack with no checkout of
# this repository (ADR-279). check.py holds the two COPY lines to what it judges.
FROM scratch

# The version of the building blocks the rules were checked with, which CI
# passes; a build by hand is `local`, as a pack by hand is (ADR-263).
ARG SET_VERSION=local
LABEL org.opencontainers.image.version=$SET_VERSION

COPY deploy/observability/alerts/platform-alerts.yaml /alerts/
COPY deploy/observability/dashboards/ /dashboards/

# The Keycloak §14.1 pins, with the phone sign-in authenticator in its providers (ADR-303). Two stages, so no JDK
# or Maven is needed on a developer's machine, and the build stage runs the unit tests, so no image is built from
# a red suite. Both are plain stages the classic builder reads too, as §12.4's Testcontainers fixture builds this.
FROM maven:3.10.0-eclipse-temurin-27@sha256:a83dca2f65c72ace081f55a63231adbd6d88741caa4fdc68f7d5c9e450d1070c AS build
WORKDIR /build
# PinTest reads this file beside the POM, to hold the provided modules to the last stage's tag.
COPY pom.xml Dockerfile ./
# Not quiet: each download's line and rate is what shows a slow repository.
RUN mvn -B dependency:go-offline
COPY src ./src
# Testcontainers sends its build context with every file dated 1970, and Maven's resource copy then skips the
# templates, the bundles and the service registration, so the JAR loads no factory: the touch dates them now.
RUN find src -type f -exec touch {} + && mvn -B package

# The last stage is the image Compose runs and the version PinTest compares, so it stays last.
FROM quay.io/keycloak/keycloak:26.8.2-4
COPY --from=build /build/target/phone-sign-in.jar /opt/keycloak/providers/phone-sign-in.jar

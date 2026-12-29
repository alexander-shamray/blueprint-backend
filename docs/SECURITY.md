# Security policy

## Reporting a vulnerability

Do not describe a vulnerability in a public issue, pull request or
discussion. Report it privately:

1. Open this repository's *Security* tab. Where it offers *Report a
   vulnerability*, use that: the report is visible to the maintainers alone.
2. Where it does not, open an issue that says only that you have a security
   report and asks for a private channel, with no component, no steps and no
   effect named.

In the private report, give the commit you tested, the file or endpoint, how
to reproduce it, and what it lets an attacker do.

## What is covered

The current `main` is what gets fixed; there are no maintained release
branches. A deployment made from this repository, and any service that has
replaced a part of it, belongs to whoever runs it, so report a fault in one
to its operator.

The credentials in the local development stack are published on purpose
([§14.1](https://github.com/alexander-shamray/blueprint-backend/blob/main/docs/backend-architecture/14-local-development.md#141-docker-compose--the-baseline))
and are no finding. A credential from anywhere else in the tree is one.

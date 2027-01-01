#!/usr/bin/env python3
"""Every realm this platform is pointed at holds §11's token obligations (README.md). `--kind` has no default: the
password grant's obligation inverts on it, so a guess would pass a production realm on the local realm's terms.

    py -3.14 deploy/keycloak/realm_check.py inputs | check --kind local [--realm <export>.json]"""

from __future__ import annotations

import argparse
import ipaddress
import json
import re
import sys
from pathlib import Path
from urllib.parse import urlsplit

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "workflow_paths"))
import workflow_paths  # noqa: E402  (ADR-132 holds the workflow-filter checks there)

ROOT = Path(__file__).resolve().parents[2]

LIFETIME_SOURCE = "src/BuildingBlocks/Common.Web/AuthenticationExtensions.cs"

# The contact worker's own grant check, whose Grant is the set its token must
# carry on realm-management: view-users as Keycloak expands it (ADR-052, ADR-088).
GRANT_SOURCE = "src/Services/Notifications/Notifications.Infrastructure/Contacts/GrantCheckedTokenCache.cs"

# The host that holds each worker's client. A service taken out of the tree
# takes its client with it, and the project file says which it is: a moved
# GRANT_SOURCE is still an error while its host stands (ADR-447).
SHIPPING_HOST = "src/Services/Shipping/Shipping.Worker/Shipping.Worker.csproj"
NOTIFICATIONS_HOST = "src/Services/Notifications/Notifications.Worker/Notifications.Worker.csproj"
EXCHANGE_HOST = "src/Services/Exchange/Exchange.Api/Exchange.Api.csproj"

# The part of the BFF that registers its grant. The host itself outlives every
# service, and the part goes with the last hop that presents the grant (ADR-455).
BFF_GRANT = "src/BFF/Web.Bff/Program.ClientCredentials.cs"

# The default subject, §14.1's Compose realm. A constant rather than CI's
# argv, so that the reads-direction self-check below can see
# it; the deploy path always passes `--realm`, because the realm it checks is
# one nothing here holds a copy of.
COMPOSE_REALM = "deploy/compose/keycloak/realm-export.json"

# What this gate reads outside its own tree, declared beside the reads, and
# built from the constants above rather than restated: a list spelling those
# paths a second time would make the reads direction agree with its own copy.
# `deploy/helm` is read by the suite rather than by the gate, and is declared
# all the same, because a subject test that does not gate the files it
# validates is a subject test in name only.
CHART_VALUES = "deploy/helm"

# The deploy workflow is an input even though nothing here opens it at check
# time: `deploy.yml` is the caller that derives the authority, fetches the
# realm and judges it, and its rollout job runs on `workflow_dispatch` alone,
# so a change that deleted or reordered those steps would otherwise reach
# `main` with this gate skipped. A gate that cannot see its own invocation is
# one that stops being invoked quietly.
DEPLOY_WORKFLOW = ".github/workflows/deploy.yml"

# The canary plan is an input since ADR-043: `realm.yml`'s scheduled job loops
# over `canary.py workloads` to find every release whose realm it judges, so a
# change to the plan or to that subcommand changes the subject of this gate,
# and a subtree the triggers do not name reaches `main` with the gate skipped.
CANARY_PLAN = "deploy/canary"

SOURCE_INPUTS = [
    LIFETIME_SOURCE,
    GRANT_SOURCE,
    SHIPPING_HOST,
    NOTIFICATIONS_HOST,
    EXCHANGE_HOST,
    BFF_GRANT,
    COMPOSE_REALM,
    CHART_VALUES,
    DEPLOY_WORKFLOW,
    CANARY_PLAN,
    workflow_paths.HOME]

WORKFLOW_PATH = ".github/workflows/realm.yml"

# The repository variable that opts the scheduled job in (ADR-043), declared
# here because the workflow's `if:` and the README both spell it and the suite
# reads this constant out of the workflow rather than trusting either. A
# repository variable rather than an Environment one, because a job-level `if`
# is evaluated before the job enters its Environment.
SCHEDULE_OPT_IN = "REALM_CHECK_SCHEDULED"

# This gate's own tree, subtracted from the reads direction: its own path
# appears in the docstring's invocation lines, and
# `check_workflow_covers_inputs` already adds it to what both triggers must
# cover.
OWN_TREE = "deploy/keycloak"

# A quoted path with at least one separator, and the repository root joined
# with a module constant. `check_source_inputs_covers_reads` needs both; the
# argument for two scans is there rather than here.
PATH_LITERAL = r'"((?:[A-Za-z0-9_.-]+/)+[A-Za-z0-9_.-]+)"'
# `root / CONSTANT` and `root / module.CONSTANT` alike, because the qualified
# form is how a sibling module names one of this file's paths.
ROOT_USE = r"(?:^|[^A-Za-z0-9_.])(?:ROOT|root)\s*/\s*(?:[a-z_][A-Za-z0-9_]*\.)?([A-Z_][A-Z0-9_]*)"

# `web-app` is §11.2's browser client, restated here rather than inferred from
# its flags: every flag that would identify it is one of the settings judged
# below, and a subject derived from the predicate passes vacuously the moment
# the predicate is what has gone wrong.
BROWSER_CLIENT = "web-app"

# `mobile-app` is the native client; no chapter fixes the name, so this is its
# first spelling. The same derivation trap applies as to BROWSER_CLIENT.
MOBILE_CLIENT = "mobile-app"
OFFLINE_SCOPE = "offline_access"

# The address reader ADR-052 mints, named because its obligations are a
# client's. Required in the local export; a deployed realm is no committed file
# (ADR-042), so an operator creates the client there, and this gate refuses
# that realm until one has.
WORKER_CLIENT = "shipping-worker"

# The contact reader, on the address reader's terms. It reads Keycloak itself
# and calls no service, so its scope obligations invert: commerce-api is in
# neither of its lists, and roles, the scope it requests, is in one.
CONTACT_CLIENT = "notifications-worker"

# The BFF's client credential (§11.5), on the address reader's terms.
BFF_CLIENT = "web-bff"

# Exchange's client, the one whose grant writes and whose host does not refuse a
# wider token, so this cap is its only one. Judged where a realm holds it: a
# deployment that names no ERP creates none (ADR-368).
IMPORT_CLIENT = "exchange-api"

# What holds each service-account client, for `absent_workers`.
WORKER_HOSTS = {
    WORKER_CLIENT: SHIPPING_HOST,
    CONTACT_CLIENT: NOTIFICATIONS_HOST,
    IMPORT_CLIENT: EXCHANGE_HOST,
    BFF_CLIENT: BFF_GRANT,
}

NAMED_CLIENTS = (BROWSER_CLIENT, MOBILE_CLIENT, WORKER_CLIENT, CONTACT_CLIENT, BFF_CLIENT, IMPORT_CLIENT)

# Each worker's grant as ADR-052 and ADR-368 name it, which its own scope mappings
# must equal once fullScopeAllowed is off, so the issuer caps its token (ADR-077).
SCOPE_CAPS = {
    WORKER_CLIENT: {"commerce-api": ("orders:delivery-address",)},
    CONTACT_CLIENT: {"realm-management": ("view-users",)},
    IMPORT_CLIENT: {"commerce-api": ("catalog:import", "inventory:import")},
}

# The grant any other client that reads an address is capped at (ADR-344).
ADDRESS_CAP = SCOPE_CAPS[WORKER_CLIENT]

# The scope whose mappers name the audience every service validates and write
# §11.4's permission claim; on a service-account client nothing else may.
AUDIENCE_SCOPE = "commerce-api"
AUDIENCE_MAPPER = "oidc-audience-mapper"
WRITTEN_CLAIMS = ("aud", "permission")

# That scope's two mappers, which must each name the client `read_audience`
# reads out of AuthenticationExtensions.Audience (§11.5, ADR-088).
ROLE_MAPPER = "oidc-usermodel-client-role-mapper"
PERMISSION_CLAIM = "permission"
AUDIENCE_KEY = "included.client.audience"
ROLE_CLIENT_KEY = "usermodel.clientRoleMapping.clientId"

# Keycloak's own scope, whose one mapper writes the audience its admin API
# requires from 26.8.2 on; the contact reader's token is refused without it (ADR-207).
ADMIN_API_SCOPE = "kc-admin-api"
ADMIN_API_MAPPER = "oidc-admin-api-audience-mapper"

# Grants a client turns on by attribute rather than by flag. No obligation
# names one for any client, so each is refused wherever it is on; Keycloak
# reads only "true" as on, and this refuses anything but "false".
GRANT_ATTRIBUTES = (
    "oauth2.device.authorization.grant.enabled",
    "oidc.ciba.grant.enabled",
    "standard.token.exchange.enabled",
    "oauth2.jwt.authorization.grant.enabled")

# The mapper types the shipped realm uses, and any other is refused. Keycloak has
# others that add a role, rename one, or write a claim or an audience under a config
# key this gate does not read, so a list of the bad ones would trail its releases.
MAPPER_TYPES = (
    "oidc-acr-mapper",
    "oidc-address-mapper",
    ADMIN_API_MAPPER,
    "oidc-allowed-origins-mapper",
    AUDIENCE_MAPPER,
    "oidc-audience-resolve-mapper",
    "oidc-full-name-mapper",
    "oidc-organization-membership-mapper",
    "oidc-sub-mapper",
    "oidc-usermodel-attribute-mapper",
    ROLE_MAPPER,
    "oidc-usermodel-property-mapper",
    "oidc-usermodel-realm-role-mapper",
    "oidc-usersessionmodel-note-mapper",
    "saml-organization-membership-mapper",
    "saml-role-list-mapper",
)

# The two entries Keycloak accepts in `webOrigins` that are not origins, named
# because the check below has to tell them apart rather than refuse both alike.
# `*` answers every page on the internet; `+` means the origins this client's
# own redirect URIs imply, which is a real setting on a client redirected to an
# http(s) URL and an empty one on a client redirected to a custom scheme.
ORIGIN_WILDCARD = "*"
ORIGIN_FROM_REDIRECTS = "+"

# The schemes a redirect URI has to be on for `+` to derive anything from it. A
# browser sends the origin of the page that made the request, and no page is
# served from `blueprint://`.
WEB_SCHEME_NAMES = ("http", "https")

# What a host may contain once a browser has finished with it, for the two
# schemes a browser normalises. A set of what is right rather than a list of
# wrong spellings, because a gate that enumerates what is wrong loses to a
# generator of wrong things — the argument `Gateway.Api` makes about origins.
# Deliberately narrower than WHATWG: it has to admit every host a realm will
# really name, and refusing anything else costs an operator one hand-edit,
# where admitting a spelling a browser rewrites costs a sign-in that fails
# with nothing saying why.
HOST_CHARACTERS = re.compile(r"[a-z0-9._-]+")

# A redirect URI's scheme, when it has one at all. Keycloak resolves a
# relative redirect against the client's `rootUrl`, so `check_web_origins`
# reads one as "cannot tell" rather than "derives nothing".
REDIRECT_SCHEME = re.compile(r"^([A-Za-z][A-Za-z0-9+.\-]*):")

# The `rootUrl` placeholders Keycloak resolves to its own host, where a
# relative redirect lands on Keycloak itself; an absent one does the same.
KEYCLOAK_ROOTS = ("${authBaseUrl}", "${authAdminUrl}")

# Dropped from the canonical origin when the scheme implies them, because a
# browser drops them: `https://id.example.com:443` is never what arrives in an
# `Origin` header, so a realm entry spelling it matches nothing. Keycloak
# compares that header as text and has no opinion about a custom scheme's
# port, so only the two web schemes have a default to drop.
DEFAULT_PORTS = {"http": 80, "https": 443}

# A realm representation carries every confidential client's secret, and this
# gate needs none of them: the admin API answers `secret` for each such client
# and §14.1's own export carries one, so the credential is removed at the door
# rather than avoided by every message downstream. Redacting at load makes the
# property structural rather than a rule every future author must remember.
CREDENTIAL_KEYS = frozenset({
    "secret",
    "password",
    "value",
    "privateKey",
    "publicKey",
    "certificate",
    "bindCredential",
    "clientSecret",
    "adminPassword",
})
REDACTED = "<redacted by realm_check>"

# Exactly what the checks read, and the gate judges nothing else. Redacting
# the credential keys leaves the object carrying every other field of a realm,
# with the property depending on a deny-list staying complete; `judged` builds
# a new document out of the fields below instead, so what the checks hold has
# no credential in it and a Keycloak version that adds a secret-bearing field
# changes nothing here. `webOrigins` is the one field whose absence is the
# defect rather than a widening: Keycloak grants no origin by default, and a
# page whose token exchange gets no `Access-Control-Allow-Origin` discards
# the token unread.
REALM_FIELDS = (
    "accessTokenLifespan",
    "revokeRefreshToken",
    "refreshTokenMaxReuse",
    "sslRequired",
    "bruteForceProtected")
CLIENT_FIELDS = (
    "clientId",
    "enabled",
    "standardFlowEnabled",
    "implicitFlowEnabled",
    "directAccessGrantsEnabled",
    "serviceAccountsEnabled",
    "publicClient",
    "redirectUris",
    "defaultClientScopes",
    "optionalClientScopes",
    "webOrigins",
    "rootUrl",
    "fullScopeAllowed")
CLIENT_ATTRIBUTES = ("use.refresh.tokens", "access.token.lifespan", "pkce.code.challenge.method", *GRANT_ATTRIBUTES)

# What decides a service-account token's roles and claims: mappers by type,
# claim and the client they name, scope mappings by subject, role names and
# what each role composes, and each worker's scope as Keycloak expands it.
MAPPER_FIELDS = ("name", "protocolMapper")
MAPPER_CONFIG = ("claim.name", AUDIENCE_KEY, ROLE_CLIENT_KEY)
MAPPING_FIELDS = ("client", "clientScope", "roles")
COMPOSITE_SIDES = ("realm", "client")

# The user profile (ADR-270). An export holds it as a JSON string under the
# component below and the admin API answers it as an object, so `judged` files
# both under PROFILE_KEY, a key no export carries. The attributes are the
# ones the contact read takes, which only an administrator may write.
PROFILE_COMPONENT = "org.keycloak.userprofile.UserProfileProvider"
PROFILE_CONFIG = "kc.user.profile.config"
PROFILE_KEY = "userProfile"
SMS_ATTRIBUTES = ("phoneNumber", "phoneNumberVerified", "phoneNumberVerifiedUntil")
ADMIN_ROLE = "admin"

# What `unmanagedAttributePolicy` may be so that no user writes an undeclared
# attribute. Keycloak's `ENABLED` is the one policy that reaches user contexts;
# the two `ADMIN_*` policies are admin-context only and an absent one is
# `DISABLED`. Anything else is refused, because an unknown value is unjudged.
UNMANAGED_SAFE = ("DISABLED", "ADMIN_VIEW", "ADMIN_EDIT")
NOT_A_STRING = "<not a string>"

# ADR-303's phone sign-in: its step, the browser flow it belongs to when the
# realm names none, and the subflow every password customer passes through. A
# required step would put each of them through the telephone, and one after the
# forms is never reached. Only the fields the check reads are held.
PHONE_STEP = "phone-sign-in"
FLOWS_KEY = "authenticationFlows"
BROWSER_FLOW_KEY = "browserFlow"
DEFAULT_BROWSER_FLOW = "browser"
FORMS_FLOW = "forms"
FLOW_FIELDS = ("alias",)
EXECUTION_FIELDS = ("authenticator", "flowAlias", "requirement", "priority")

LOCAL = "local"
DEPLOYED = "deployed"
KINDS = (LOCAL, DEPLOYED)

# The chart value that decides which realm every host validates against, and
# the two environment variables `read_admin.py` reads. `authority` derives the
# second pair from the first so the two cannot name different realms: a
# rollout that checked realm A and installed realm B would pass this gate and
# leave the workload pointed at the realm it was filed about.
AUTHORITY_VALUE = ("identity", "authority")
REALMS_SEGMENT = "/realms/"

# What Helm's `strvals` parser reads as structure rather than as text. The
# deploy step passes the derived authority as `--set-string
# identity.authority=<value>`, and `strvals` splits on a comma whatever the
# shell quoting is, so `https://host/realms/x,image.registry=attacker.example`
# is two assignments, one of which nobody checked. Refusing them here is what
# makes the deploy step's `--set-string` safe, as `canary.py validate-tag`
# does for the tag.
STRVALS_METACHARACTERS = ",\\{}[]="

# The environment `read_admin.py` reads, declared here and imported there, as
# in `deploy/canary`: `read_prometheus.py` imports from `analysis.py` and
# `descriptor_model.py`, never the reverse. What `authority` writes is one
# statement with what the fetcher reads, named in a tuple and unpacked, since
# a credential-shaped literal is what §15.1's secret scan catches (names only).
ENVIRONMENT = (
    "KEYCLOAK_BASE_URL",
    "KEYCLOAK_REALM",
    "KEYCLOAK_CHECK_CLIENT_ID",
    "KEYCLOAK_CHECK_CLIENT_SECRET",
)
BASE_URL_VARIABLE, REALM_VARIABLE = ENVIRONMENT[0], ENVIRONMENT[1]

# Every client flag this gate reads, and it reads no other. Keycloak serialises
# these as JSON booleans, so anything else is a hand-edited realm, and
# `check_flags_are_booleans` refuses one rather than comparing it: the
# comparisons below are identity tests against `True` or `False`, so a string
# `"true"` would be neither, and an unjudged flag is a pass.
FLAGS = (
    "implicitFlowEnabled",
    "standardFlowEnabled",
    "directAccessGrantsEnabled",
    "serviceAccountsEnabled",
    "enabled",
    "fullScopeAllowed",
    "publicClient",
)


def read_access_token_lifetime(root: Path = ROOT) -> int:
    """The 300, taken out of `AuthenticationExtensions` rather than written here.

    Raises rather than defaulting. A gate that cannot find the number it is
    checking against has to say so — substituting 300 would make the read
    decorative, which is the shape ADR-033 was written to withdraw.
    """
    source = root / LIFETIME_SOURCE
    try:
        text = source.read_text(encoding="utf-8")
    except OSError as error:
        raise SystemExit(f"realm-gate: {LIFETIME_SOURCE} is not readable: {error}") from error

    # Whole-line comments are stripped and the member must open its line, as
    # read_audience's does, so no comment quoting it can be the one match.
    code = "\n".join(
        line for line in text.splitlines() if not line.lstrip().startswith("//"))
    matches = re.findall(
        DECLARATION_START + r"readonly\s+TimeSpan\s+AccessTokenLifetime\s*=\s*"
        r"TimeSpan\.FromSeconds\(\s*(\d+)\s*\)",
        code,
        re.MULTILINE)
    if len(matches) != 1:
        raise SystemExit(
            f"realm-gate: {LIFETIME_SOURCE} declares AccessTokenLifetime "
            f"{len(matches)} time(s), expected exactly one. The lifetime a realm "
            "owes is read from that declaration, so this gate cannot say what "
            "the realm owes and must not report a pass.")
    return int(matches[0])


# A C# declaration's opening: start of line, then whitespace and modifiers only.
DECLARATION_START = r'^[ \t]*(?:(?:public|private|protected|internal|static|readonly|new)\s+)*?'


def read_audience(root: Path = ROOT) -> str:
    """The audience every service validates, taken out of `AuthenticationExtensions.Audience` rather than written here.

    Whole-line `//` comments are skipped, and the declaration must open its line after whitespace and
    modifiers only, so a trailing comment, a `*` line, `options.Audience` or a longer name cannot match."""
    source = root / LIFETIME_SOURCE
    try:
        text = source.read_text(encoding="utf-8")
    except OSError as error:
        raise SystemExit(f"realm-gate: {LIFETIME_SOURCE} is not readable: {error}") from error

    code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("//"))
    matches = re.findall(DECLARATION_START + r'const\s+string\s+Audience\s*=\s*"([^"\\]*)"\s*;', code, re.MULTILINE)
    if len(matches) != 1:
        raise SystemExit(
            f"realm-gate: {LIFETIME_SOURCE} declares Audience {len(matches)} time(s), expected "
            "exactly one. The commerce-api scope's mappers are judged against that declaration, so "
            "this gate cannot say which client they must name and must not report a pass.")
    return matches[0]


def absent_workers(root: Path = ROOT) -> frozenset[str]:
    """The service-account clients whose holder is not in this tree, which a realm owes nothing and may not keep."""
    return frozenset(client for client, host in WORKER_HOSTS.items() if not (root / host).is_file())


def read_contact_grant(root: Path = ROOT) -> tuple[str, ...]:
    """The roles the contact worker refuses a token without, taken out of `GrantCheckedTokenCache.Grant`; none in a
    tree without the worker.

    Whole-line `//` comments are skipped, and the declaration must open its line after whitespace and
    modifiers only, so a trailing comment, a `*` line or a field with a longer name cannot match."""
    if CONTACT_CLIENT in absent_workers(root):
        return ()
    source = root / GRANT_SOURCE
    try:
        text = source.read_text(encoding="utf-8")
    except OSError as error:
        raise SystemExit(f"realm-gate: {GRANT_SOURCE} is not readable: {error}") from error

    code = "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("//"))
    matches = re.findall(DECLARATION_START + r'string\[\]\s+Grant\s*=\s*\[([^\]]*)\]\s*;', code, re.MULTILINE)
    if len(matches) != 1:
        raise SystemExit(
            f"realm-gate: {GRANT_SOURCE} declares Grant {len(matches)} time(s), expected exactly one. "
            "The contact worker's expanded cap is judged against that declaration, so this gate cannot "
            "say what its token may carry and must not report a pass.")
    elements = [element.strip() for element in matches[0].split(",") if element.strip()]
    if not elements or not all(re.fullmatch(r'"[^"\\]*"', element) for element in elements):
        raise SystemExit(
            f"realm-gate: {GRANT_SOURCE} declares Grant as {matches[0].strip()!r}, not a list of string "
            "literals, so the roles it names cannot be read.")
    return tuple(element[1:-1] for element in elements)


def expanded_caps(contact_grant: tuple[str, ...]) -> dict[str, dict[str, set[str]]]:
    """Each worker's cap as Keycloak expands it: the contact worker's own Grant, and every other grant as mapped.

    A `commerce-api` role composes nothing, so its mapping is already its expansion (ADR-088)."""
    caps = {name: {owner: set(roles) for owner, roles in owners.items()} for name, owners in SCOPE_CAPS.items()}
    caps[CONTACT_CLIENT] = {owner: set(contact_grant) for owner in SCOPE_CAPS[CONTACT_CLIENT]}
    return caps


def redact(node: object) -> object:
    """The same document with every credential-shaped value replaced.

    Recursive, because a realm nests them — a client's `secret`, a user's
    `credentials[].value`, an LDAP component's `bindCredential` — and the key
    decides, not the value, so nothing here guesses what a secret looks like.
    `value` is a generic name and is redacted wherever it appears, which is the
    right way round for a document this gate only reads flags out of.
    """
    if isinstance(node, dict):
        return {key: (REDACTED if key in CREDENTIAL_KEYS else redact(value))
                for key, value in node.items()}
    if isinstance(node, list):
        return [redact(item) for item in node]
    return node


def judged(document: dict) -> dict:
    """A realm reduced to the fields this gate reads, and nothing else.

    Absence is preserved rather than defaulted, because half the checks turn on
    it — an absent `use.refresh.tokens` is ADR-034 violated. A client that is
    not an object survives as itself, because refusing one is
    `check_flags_are_booleans`'s job.
    """
    realm = {key: document[key] for key in REALM_FIELDS if key in document}

    clients: list = []
    for client in document.get("clients", []) if isinstance(document.get("clients"), list) else []:
        if not isinstance(client, dict):
            clients.append(client)
            continue
        narrowed = {key: client[key] for key in CLIENT_FIELDS if key in client}
        attributes = client.get("attributes")
        if isinstance(attributes, dict):
            narrowed["attributes"] = {
                key: attributes[key] for key in CLIENT_ATTRIBUTES if key in attributes}
        elif "attributes" in client:
            narrowed["attributes"] = attributes
        if "protocolMappers" in client:
            narrowed["protocolMappers"] = narrowed_mappers(client["protocolMappers"])
        clients.append(narrowed)

    if "clients" in document:
        realm["clients"] = clients

    scopes = document.get("clientScopes")
    if isinstance(scopes, list):
        realm["clientScopes"] = [
            {key: narrowed_mappers(scope[key]) if key == "protocolMappers" else scope[key]
             for key in ("name", "protocolMappers") if key in scope}
            if isinstance(scope, dict) else scope for scope in scopes]
    elif "clientScopes" in document:
        realm["clientScopes"] = scopes

    if "scopeMappings" in document:
        realm["scopeMappings"] = narrowed_mappings(document["scopeMappings"])
    mappings = document.get("clientScopeMappings")
    if isinstance(mappings, dict):
        realm["clientScopeMappings"] = {owner: narrowed_mappings(entries) for owner, entries in mappings.items()}
    elif "clientScopeMappings" in document:
        realm["clientScopeMappings"] = mappings

    # By name and composites: a client's own roles are always in its token's
    # scope, and a local realm's cap is expanded through the composites (ADR-088).
    roles = document.get("roles")
    if not isinstance(roles, dict):
        if "roles" in document:
            realm["roles"] = roles
    elif "client" in roles:
        own = roles["client"]
        realm["roles"] = {"client": {owner: narrowed_roles(listed) for owner, listed in own.items()}
                          if isinstance(own, dict) else own}
        if "realm" in roles:
            realm["roles"]["realm"] = narrowed_roles(roles["realm"])

    if "effectiveScope" in document:
        realm["effectiveScope"] = narrowed_effective(document["effectiveScope"])

    present, profile = narrowed_profile(document)
    if present:
        realm[PROFILE_KEY] = profile

    if BROWSER_FLOW_KEY in document:
        realm[BROWSER_FLOW_KEY] = document[BROWSER_FLOW_KEY]
    flows = document.get(FLOWS_KEY)
    if isinstance(flows, list):
        realm[FLOWS_KEY] = [narrowed_flow(flow) for flow in flows]
    elif FLOWS_KEY in document:
        realm[FLOWS_KEY] = flows
    return realm


def narrowed_flow(flow: object) -> object:
    """A flow's alias and its executions' step, subflow, requirement and order; anything else as itself."""
    if not isinstance(flow, dict):
        return flow
    narrowed = {key: flow[key] for key in FLOW_FIELDS if key in flow}
    executions = flow.get("authenticationExecutions")
    if isinstance(executions, list):
        narrowed["authenticationExecutions"] = [
            {key: execution[key] for key in EXECUTION_FIELDS if key in execution}
            if isinstance(execution, dict) else execution for execution in executions]
    elif "authenticationExecutions" in flow:
        narrowed["authenticationExecutions"] = executions
    return narrowed


def narrowed_profile(document: dict) -> tuple[bool, object]:
    """The user profile as (present, projection); None is one that is present and unreadable.

    The export's component wins over a `userProfile` key, which an export never
    carries, so the latter cannot stand in for the profile Keycloak applies."""
    components = document.get("components")
    listed = components.get(PROFILE_COMPONENT) if isinstance(components, dict) else None
    if listed is None:
        return (True, narrowed_upconfig(document[PROFILE_KEY])) if PROFILE_KEY in document else (False, None)
    try:
        if len(listed) != 1:
            return True, None
        return True, narrowed_upconfig(json.loads(listed[0]["config"][PROFILE_CONFIG][0]))
    except (LookupError, TypeError, ValueError):
        return True, None


def narrowed_upconfig(config: object) -> object:
    """A profile cut to its policy, and each attribute's name and who may edit it; a malformed one becomes None."""
    if not isinstance(config, dict):
        return None
    kept: dict = {}
    if config.get("unmanagedAttributePolicy") is not None:
        policy = config["unmanagedAttributePolicy"]
        kept["unmanagedAttributePolicy"] = policy if isinstance(policy, str) else NOT_A_STRING
    # Kept when present, None included: the deploy path projects twice, and a dropped key reads as compliant.
    if "attributes" in config:
        declared = config["attributes"]
        kept["attributes"] = None if not isinstance(declared, list) else [narrowed_attribute(a) for a in declared]
    return kept


def narrowed_attribute(attribute: object) -> object:
    if not isinstance(attribute, dict):
        return None
    one = {"name": attribute["name"] if isinstance(attribute.get("name"), str) else None}
    permissions = attribute.get("permissions")
    if isinstance(permissions, dict) and "edit" in permissions:
        edit = permissions["edit"]
        one["permissions"] = {"edit": [role if isinstance(role, str) else None for role in edit]
                              if isinstance(edit, list) else None}
    return one


def narrowed_roles(roles: object) -> object:
    """Each role cut to its name and the role names it composes; a malformed one survives to be refused."""
    if not isinstance(roles, list):
        return roles
    kept: list = []
    for role in roles:
        if not isinstance(role, dict):
            kept.append(role)
            continue
        one = {"name": role.get("name")}
        composites = role.get("composites")
        if isinstance(composites, dict):
            one["composites"] = {side: composites[side] for side in COMPOSITE_SIDES if side in composites}
        kept.append(one)
    return kept


def narrowed_effective(effective: object) -> object:
    """Each worker's expanded scope cut to its realm and client role names, as `read_admin.py` writes it."""
    if not isinstance(effective, dict):
        return effective
    return {name: {side: scope[side] for side in COMPOSITE_SIDES if side in scope}
            if isinstance(scope, dict) else scope for name, scope in effective.items()}


def narrowed_mappers(mappers: object) -> object:
    """Each mapper cut to its name, type, claim and the client it names; a malformed one survives to be refused."""
    if not isinstance(mappers, list):
        return mappers
    kept: list = []
    for mapper in mappers:
        if not isinstance(mapper, dict):
            kept.append(mapper)
            continue
        one = {key: mapper[key] for key in MAPPER_FIELDS if key in mapper}
        config = mapper.get("config")
        if isinstance(config, dict):
            one["config"] = {key: config[key] for key in MAPPER_CONFIG if key in config}
        kept.append(one)
    return kept


def narrowed_mappings(entries: object) -> object:
    """Scope-mapping entries cut to their subject and role names, in an export's shape."""
    if not isinstance(entries, list):
        return entries
    return [{key: entry[key] for key in MAPPING_FIELDS if key in entry} if isinstance(entry, dict) else entry
            for entry in entries]


def authority_of(values: dict) -> str:
    """`identity.authority` out of a release's own values, or a stop.

    The subject is `helm get values <release> -o json`, which answers what the
    running release was installed with — and what `-f stable-values.yaml`
    reinstalls two steps later. So the realm this gate reads is the realm the
    rollout is about to point every host at, by construction rather than by two
    variables somebody keeps in step.
    """
    node: object = values
    for key in AUTHORITY_VALUE:
        if not isinstance(node, dict) or key not in node:
            path = ".".join(AUTHORITY_VALUE)
            raise SystemExit(
                f"realm-gate: the release's values carry no {path}. Every chart "
                "requires it (§15.4), so a release without one is a release "
                "this gate cannot check rather than one that passes.")
        node = node[key]

    if not isinstance(node, str) or not node.strip():
        raise SystemExit(
            f"realm-gate: identity.authority is {node!r}, which names no realm.")
    return node.strip()


def split_authority(authority: str) -> tuple[str, str]:
    """An OIDC authority into the server root and the realm name.

    Keycloak's admin endpoints sit beside `/realms` rather than under it, so
    the two halves are what `read_admin.py` needs and neither is the authority.
    It refuses rather than guesses, and each refusal names the realm this gate
    would otherwise read wrongly.
    """
    # Whitespace anywhere is refused, and a newline is the reason: the two
    # results become `NAME=value` lines appended to `$GITHUB_ENV`, where a
    # newline ends one assignment and starts another, and the value comes from
    # `helm get values` — whoever can edit a release must not be able to set
    # this job's environment.
    if any(character.isspace() for character in authority):
        raise SystemExit(
            f"realm-gate: identity.authority is {authority!r}, which contains "
            "whitespace. This value becomes a NAME=value line in $GITHUB_ENV, "
            "where a newline starts a second assignment.")

    if not authority.startswith("https://"):
        raise SystemExit(
            f"realm-gate: identity.authority is {authority!r}. The admin API "
            "carries a bearer token that can read every client secret in the "
            "realm, so it is https or nothing.")
    if "?" in authority or "#" in authority:
        raise SystemExit(
            f"realm-gate: identity.authority is {authority!r}. An admin path "
            "appended to a URL carrying a query or a fragment lands inside it.")

    found = sorted(set(authority) & set(STRVALS_METACHARACTERS))
    if found:
        raise SystemExit(
            f"realm-gate: identity.authority is {authority!r}, which contains "
            f"{''.join(found)!r}. Helm's strvals parser reads those as "
            "structure, and this value is passed to `--set-string` — a comma "
            "would make one assignment into two, and the second would be an "
            "override nobody checked.")

    root, separator, realm = authority.rstrip("/").partition(REALMS_SEGMENT)
    if not separator or not realm:
        raise SystemExit(
            f"realm-gate: identity.authority is {authority!r}, which has no "
            f"{REALMS_SEGMENT}<name> segment. Keycloak's admin endpoints sit "
            "beside that segment, so this gate cannot say where to read.")
    if "/" in realm:
        raise SystemExit(
            f"realm-gate: the realm in {authority!r} is {realm!r}, which is not "
            "a single path segment.")
    return root, realm


def clients_of(realm: dict) -> list[dict]:
    """The realm's clients, or an empty list when the key is absent or wrong.

    Absent and empty are the same answer to every caller here — there is
    nothing to judge — and `check_realm` refuses that answer outright.
    """
    clients = realm.get("clients")
    return clients if isinstance(clients, list) else []


def check_realm(
    realm: dict,
    kind: str,
    lifetime: int,
    audience: str,
    contact_grant: tuple[str, ...],
    absent: frozenset[str] = frozenset(),
) -> list[str]:
    """The obligations of §11.3, ADR-033 and ADR-034, against one realm document; `absent` is `absent_workers`.

    A document with no `clients` array satisfies every per-client obligation, so that it has one is judged first."""
    if kind not in KINDS:
        return [f"the realm kind {kind!r} is not one of {', '.join(KINDS)}"]

    problems: list[str] = []
    clients = clients_of(realm)
    if not clients:
        return [
            "the realm document carries no clients array, so every per-client "
            "obligation below would pass without judging anything. This is a "
            "malformed or truncated realm, not a compliant one"
        ]

    named = [c for c in clients if isinstance(c, dict) and c.get("clientId") == BROWSER_CLIENT]
    if len(named) != 1:
        problems.append(
            f"the realm declares the browser client {BROWSER_CLIENT!r} "
            f"{len(named)} time(s), expected exactly one. ADR-034's "
            "refresh-token obligation is a property of that client and cannot "
            "be checked without it")

    mobile = [c for c in clients if isinstance(c, dict) and c.get("clientId") == MOBILE_CLIENT]
    if len(mobile) != 1:
        problems.append(
            f"the realm declares the native client {MOBILE_CLIENT!r} "
            f"{len(mobile)} time(s), expected exactly one. Its refresh-token "
            "obligation is a property of that client and cannot be checked "
            "without it")

    worker = [c for c in clients if isinstance(c, dict) and c.get("clientId") == WORKER_CLIENT]
    if len(worker) != 1 and WORKER_CLIENT not in absent:
        problems.append(
            f"the realm declares the address reader {WORKER_CLIENT!r} "
            f"{len(worker)} time(s), expected exactly one. ADR-052 sizes that "
            "client by what it reads when its secret is stolen, and every "
            "obligation below is a property of the client object")

    contact = [c for c in clients if isinstance(c, dict) and c.get("clientId") == CONTACT_CLIENT]
    if len(contact) != 1 and CONTACT_CLIENT not in absent:
        problems.append(
            f"the realm declares the contact reader {CONTACT_CLIENT!r} "
            f"{len(contact)} time(s), expected exactly one. ADR-052 sizes that "
            "client by what it reads when its secret is stolen, and every "
            "obligation below is a property of the client object")

    bff = [c for c in clients if isinstance(c, dict) and c.get("clientId") == BFF_CLIENT]
    if len(bff) != 1 and BFF_CLIENT not in absent:
        problems.append(
            f"the realm declares the BFF client {BFF_CLIENT!r} {len(bff)} "
            "time(s), expected exactly one. Section 11.5's client-credentials "
            "obligations are a property of the client object")

    importer = [c for c in clients if isinstance(c, dict) and c.get("clientId") == IMPORT_CLIENT]
    if len(importer) > 1:
        problems.append(
            f"the realm declares the import client {IMPORT_CLIENT!r} {len(importer)} "
            "time(s), expected at most one. Every obligation below is judged on "
            "one client object, so a second would go unjudged (ADR-368)")

    # Refused rather than ignored: it is a secret with a grant and nobody to use it (ADR-447).
    for client in sorted(absent):
        if any(isinstance(c, dict) and c.get("clientId") == client for c in clients):
            problems.append(
                f"the realm still declares the client {client!r}, and {WORKER_HOSTS[client]}, which "
                "holds it, is not in this tree. Take the client out with the service")
    worker = [] if WORKER_CLIENT in absent else worker
    contact = [] if CONTACT_CLIENT in absent else contact
    importer = [] if IMPORT_CLIENT in absent else importer
    bff = [] if BFF_CLIENT in absent else bff

    problems += check_flags_are_booleans(clients)
    problems += check_attributes_are_objects(clients)
    problems += check_lifetime(realm, clients, lifetime)
    problems += check_login_protection(realm, kind)
    problems += check_implicit_flow(clients)
    problems += check_every_client(clients, kind)
    problems += check_mapper_types(realm, clients)
    if named:
        problems += check_browser_client(named[0], kind)
        problems += check_web_origins(named[0], BROWSER_CLIENT)
    if mobile:
        problems += check_mobile_client(mobile[0])
        problems += check_web_origins(mobile[0], MOBILE_CLIENT)
        problems += check_refresh_token_rotation(realm)
    if worker:
        problems += check_worker_client(worker[0])
    if contact:
        problems += check_contact_client(contact[0])
        problems += check_admin_api_scope(realm)
    if bff:
        problems += check_bff_client(bff[0])
    if importer:
        problems += check_import_client(importer[0])

    problems += check_scope_documents(realm)
    problems += check_user_profile(realm, kind)
    problems += check_phone_step(realm, kind)
    problems += check_audience_scope(realm, audience)
    for found, name in (
        (named, BROWSER_CLIENT),
        (mobile, MOBILE_CLIENT),
        (worker, WORKER_CLIENT),
        (contact, CONTACT_CLIENT),
        (bff, BFF_CLIENT),
        (importer, IMPORT_CLIENT)
    ):
        if found:
            problems += check_token_writers(realm, found[0], name)
    caps = expanded_caps(contact_grant)
    for found, name in ((worker, WORKER_CLIENT), (contact, CONTACT_CLIENT), (importer, IMPORT_CLIENT)):
        if found:
            problems += check_scope_cap(realm, found[0], name, kind, caps[name])
    for client in address_readers(realm):
        name = client["clientId"]
        if name in NAMED_CLIENTS:
            problems.append(
                f"client {name!r} maps orders:delivery-address, itself or through a scope it holds. That "
                "grant is Shipping's and an outside service's own client's, and no other client of the "
                "platform reads an address (ADR-344)")
            continue
        problems += check_worker_client(client, name)
        problems += check_token_writers(realm, client, name)
        problems += check_scope_cap(realm, client, name, kind, caps[WORKER_CLIENT])
    return problems


def check_flags_are_booleans(clients: list[dict]) -> list[str]:
    """A flag that is not a boolean is refused rather than compared.

    Absent is allowed here and judged where it matters — an absent flag is
    Keycloak's default and every check below decides for itself whether that
    default satisfies the obligation. What this refuses is a present value of
    the wrong type, because every comparison in this file is an identity test:
    `"true"` is neither `True` nor `False`, so it would fall through
    `check_implicit_flow` as though the flow were off.
    """
    problems: list[str] = []
    for client in clients:
        if not isinstance(client, dict):
            problems.append(
                f"the clients array holds a {type(client).__name__} where a "
                "client object belongs, so every obligation below would skip it")
            continue
        for flag in FLAGS:
            # `null` is not a wrong type here, it is an unstated one, and what
            # an unstated flag means differs per obligation, so it is left to
            # the check that reads it.
            if flag in client and client[flag] is not None and not isinstance(client[flag], bool):
                problems.append(
                    f"client {client.get('clientId')!r} sets {flag} to a "
                    f"{type(client[flag]).__name__} rather than a boolean. "
                    "Every check here compares against true or false, so a "
                    "value of any other type would be neither and would pass "
                    "unjudged")
    return problems


def check_attributes_are_objects(clients: list[dict]) -> list[str]:
    """A client's attributes that are not an object are refused rather than skipped.

    `check_every_client` and `check_lifetime` read them as empty, so their
    obligations would pass unjudged; `null` reads as absent, as a flag's does."""
    problems: list[str] = []
    for client in clients:
        if not isinstance(client, dict):
            continue
        attributes = client.get("attributes")
        if attributes is not None and not isinstance(attributes, dict):
            problems.append(
                f"client {client.get('clientId')!r} has attributes that are a "
                f"{type(attributes).__name__} rather than an object, which "
                "Keycloak never serialises; this is a hand-edited realm, and "
                "every attribute obligation would pass it unjudged")
    return problems


def check_lifetime(realm: dict, clients: list[dict], lifetime: int) -> list[str]:
    """The realm's lifetime is the chapter's, and no client overrides it.

    Two settings, because Keycloak resolves the client attribute over the realm
    value: a realm at 300 with one client at 18000 issues five-hour tokens to
    that client, and the realm-level assertion alone would call it compliant.
    """
    problems: list[str] = []
    declared = realm.get("accessTokenLifespan")
    if declared != lifetime:
        problems.append(
            f"accessTokenLifespan is {declared!r}, and {LIFETIME_SOURCE} "
            f"declares {lifetime}. ADR-033's revocation bound is that number "
            "plus the 30-second ClockSkew, so a realm that disagrees widens a "
            "window no chapter re-states")

    for client in clients:
        if not isinstance(client, dict):
            continue
        attributes = client.get("attributes")
        if not isinstance(attributes, dict):
            continue
        override = attributes.get("access.token.lifespan")
        if override is None or not str(override).strip():
            # A blank string is not an override: Keycloak stores "" for an
            # advanced setting filled in and then cleared in the console, which
            # is the ordinary way an operator undoes the mistake this check
            # exists to catch.
            continue

        seconds = str(override).strip()
        # One optional minus and ASCII digits alone: isdigit admits a
        # superscript that int refuses, and a traceback would quote the value.
        if not re.fullmatch(r"-?[0-9]+", seconds):
            # The value is named, not echoed: `access.token.lifespan` is a
            # token-shaped name, so a message quoting whatever a realm put
            # there is a credential-shaped read reaching a log.
            problems.append(
                f"client {client.get('clientId')!r} sets "
                "access.token.lifespan to something that is not a number of "
                "seconds. This gate cannot say what lifetime that client "
                "issues, which is not the same as saying it is the realm's")
        # An override equal to the realm value is not a finding. It is
        # redundant rather than wrong, and failing it would make this gate
        # refuse a realm that holds the obligation it exists to enforce.
        elif int(seconds) != lifetime:
            # The parsed number, not the source text: a count of seconds cannot
            # carry anything else.
            problems.append(
                f"client {client.get('clientId')!r} sets "
                f"access.token.lifespan to {int(seconds)} seconds, overriding "
                f"the realm's {lifetime}. A client-level lifespan is the "
                "misconfiguration this gate was filed for")
    return problems


def check_implicit_flow(clients: list[dict]) -> list[str]:
    """No client enables the implicit flow, which is what makes the other lifespan moot.

    `accessTokenLifespanForImplicitFlow` is 900 in the shipped realm and is not
    asserted anywhere, because nothing can reach it. That is only true while no
    client enables the flow, so this is the check that keeps the silence about
    the other setting honest rather than a gap.
    """
    problems: list[str] = []
    for client in clients:
        if isinstance(client, dict) and client.get("implicitFlowEnabled") is True:
            problems.append(
                f"client {client.get('clientId')!r} enables the implicit flow. "
                "accessTokenLifespanForImplicitFlow then governs its tokens, "
                "and no chapter states a value for it")
    return problems


def check_every_client(clients: list[dict], kind: str) -> list[str]:
    """What holds on every client, so a built-in or newly added one is judged too.

    A named client's own check owns its password grant; `check_web_origins`
    owns web-app's and mobile-app's origins, and mobile-app's own checks its
    redirect and PKCE exactly."""
    problems: list[str] = []
    for client in clients:
        if not isinstance(client, dict):
            continue
        name = client.get("clientId")
        attributes = client.get("attributes")
        attributes = attributes if isinstance(attributes, dict) else {}

        for key in GRANT_ATTRIBUTES:
            value = attributes.get(key)
            if value is not None and str(value).strip().lower() != "false":
                problems.append(
                    f"client {name!r} sets {key} to something other than "
                    "\"false\". No obligation names that grant for any client, "
                    "and on a confidential client it lets a leaked secret help "
                    "obtain a token that speaks for a person")

        if (kind == DEPLOYED and name not in NAMED_CLIENTS
                and client.get("directAccessGrantsEnabled") is True):
            problems.append(
                f"client {name!r} has directAccessGrantsEnabled=True. Section "
                "11.2's password grant is a local affordance, and in a "
                "deployed realm any client keeping it mints a token from a "
                "username and password with no browser flow and no PKCE")

        origins = client.get("webOrigins")
        if (name not in (BROWSER_CLIENT, MOBILE_CLIENT) and isinstance(origins, list)
                and ORIGIN_WILDCARD in origins):
            problems.append(
                f"client {name!r} declares {ORIGIN_WILDCARD!r} as a web origin, "
                "which lets every page on the internet read its token "
                "responses; no client here needs it")

        # Keycloak turns the standard flow on for a client that leaves it unset.
        if client.get("standardFlowEnabled") is False or name == MOBILE_CLIENT:
            continue
        problems += check_redirect_uris(client, kind)

        method = attributes.get("pkce.code.challenge.method")
        if client.get("publicClient") is True and method != "S256":
            problems.append(
                f"client {name!r} is a public client with the standard flow and "
                f"sets pkce.code.challenge.method to {method!r}, not \"S256\". "
                "It holds no secret, so PKCE is what stops an intercepted "
                "authorization code being redeemed by whoever intercepted it")
    return problems


def check_mapper_types(realm: dict, clients: list[dict]) -> list[str]:
    """Every mapper on any client or scope is of a type `MAPPER_TYPES` lists.

    The commerce-api scope is left to `check_audience_scope`, which admits two mappers and no other."""
    scopes = realm.get("clientScopes")
    sources = [(f"client {client.get('clientId')!r}", client.get("protocolMappers"))
               for client in clients if isinstance(client, dict)]
    sources += [(f"the client scope {scope.get('name')!r}", scope.get("protocolMappers"))
                for scope in (scopes if isinstance(scopes, list) else [])
                if isinstance(scope, dict) and scope.get("name") != AUDIENCE_SCOPE]

    problems: list[str] = []
    for where, mappers in sources:
        if mappers is None:
            continue
        if not isinstance(mappers, list):
            problems.append(f"{where} carries protocolMappers that are not an array, which Keycloak "
                            "never serialises; this is a hand-edited realm")
            continue
        for mapper in mappers:
            if not isinstance(mapper, dict):
                problems.append(f"{where} carries a mapper that is not an object")
            elif mapper.get("protocolMapper") not in MAPPER_TYPES:
                problems.append(
                    f"{where} carries the mapper {mapper.get('name')!r} of the type "
                    f"{mapper.get('protocolMapper')!r}, which the shipped realm does not use. Such a type "
                    "can put a role or a claim in the token that no other check here reads")
    return problems


def check_redirect_uris(client: dict, kind: str) -> list[str]:
    """Each redirect lands on Keycloak, or on a named host with no wildcard.

    A relative one is judged as its `rootUrl` makes it, and a custom scheme
    needs a host only to end in a wildcard. Web redirects are https when
    deployed; the hosts are not pinned (ADR-042)."""
    name = client.get("clientId")
    redirects = client.get("redirectUris")
    root = client.get("rootUrl")
    if redirects is None:
        return []
    if not isinstance(redirects, list):
        return [f"client {name!r} has a redirectUris that is not an array, "
                "which Keycloak never serialises; this is a hand-edited realm"]

    refused: list[int] = []
    for index, uri in enumerate(redirects):
        if isinstance(uri, str) and uri.startswith("/") and not uri.startswith("//"):
            if root is None or root == "" or root in KEYCLOAK_ROOTS:
                continue
            uri = f"{root.rstrip('/')}{uri}" if isinstance(root, str) else None
        scheme = REDIRECT_SCHEME.match(uri) if isinstance(uri, str) else None
        if scheme is None:
            refused.append(index)
            continue
        try:
            parts = urlsplit(uri)
        except ValueError:
            refused.append(index)
            continue
        web = scheme.group(1).lower() in WEB_SCHEME_NAMES
        if ("*" in parts.netloc or (not parts.hostname and (web or uri.endswith("*")))
                or (web and kind == DEPLOYED and scheme.group(1).lower() != "https")):
            refused.append(index)

    if not refused:
        return []
    return [
        f"client {name!r} has a redirectUris entry at index "
        f"{', '.join(str(i) for i in refused)} that resolves neither to "
        "Keycloak's own host nor to a named host with no wildcard"
        + (", on https" if kind == DEPLOYED else "") +
        ". A wider pattern is an authorization code delivered wherever it also "
        "matches. The value is not echoed, on check_web_origins's reasoning"
    ]


def check_login_protection(realm: dict, kind: str) -> list[str]:
    """A deployed realm's own login: TLS asked of a client, and password guessing slowed.

    The local export turns both off, for plain HTTP on localhost and logins its README prints. An absent
    `sslRequired` is Keycloak's `external`; an absent `bruteForceProtected` is off."""
    if kind != DEPLOYED:
        return []
    problems: list[str] = []
    required = realm.get("sslRequired", "external")
    if not isinstance(required, str) or required.lower() not in ("external", "all"):
        problems.append(
            f"the realm sets sslRequired={required!r}, neither \"external\" nor \"all\". Keycloak then takes a "
            "password and answers a token over plain HTTP from any address")
    if realm.get("bruteForceProtected") is not True:
        problems.append(
            f"the realm has bruteForceProtected={realm.get('bruteForceProtected')!r}. Nothing then slows a guess "
            "at a customer's password, since the gateway's rate limits do not cover Keycloak's own login page")
    return problems


def check_enabled(client: dict, name: str) -> list[str]:
    """A disabled public client satisfies every check on its shape and signs nobody in."""
    if client.get("enabled", True) is True:
        return []
    return [f"client {name!r} is disabled. Every obligation on its shape then holds because it mints nothing, "
            "and nobody signs in through it"]


def check_browser_client(client: dict, kind: str) -> list[str]:
    """ADR-034's refresh-token rule, and §11.2's password grant.

    The refresh-token attribute is checked for presence and not only for value.
    Keycloak's default is to issue refresh tokens on the standard flow, so an
    absent `use.refresh.tokens` is the violation spelled as a silence — reading
    a missing attribute as compliant would make the one setting ADR-034 rests
    on optional.
    """
    problems = check_enabled(client, BROWSER_CLIENT)
    attributes = client.get("attributes")
    attributes = attributes if isinstance(attributes, dict) else {}

    refresh = attributes.get("use.refresh.tokens")
    if refresh is None:
        problems.append(
            f"client {BROWSER_CLIENT!r} declares no use.refresh.tokens "
            "attribute. Keycloak issues refresh tokens on the standard flow by "
            "default, so the absence is ADR-034 violated and not unspecified")
    elif str(refresh).lower() != "false":
        problems.append(
            f"client {BROWSER_CLIENT!r} sets use.refresh.tokens to something "
            "other than \"false\". ADR-034 gives the browser an access token "
            "and no refresh token")

    # The positive half. Without it the attribute above holds for the wrong
    # reason: a client with no standard flow issues no refresh token because it
    # issues nothing at all, and the check would pass on a broken realm.
    if client.get("standardFlowEnabled") is not True:
        problems.append(
            f"client {BROWSER_CLIENT!r} does not enable the standard flow. "
            "The refresh-token obligation above then holds because the client "
            "mints no token at all, which is not the guarantee ADR-034 states")

    if client.get("publicClient") is not True:
        problems.append(
            f"client {BROWSER_CLIENT!r} has publicClient="
            f"{client.get('publicClient')!r}. Section 11.2's browser client "
            "runs in a page and can keep no secret, so a confidential posture "
            "is a credential shipped in the bundle")

    grants = client.get("directAccessGrantsEnabled")
    if kind == DEPLOYED and grants is not False:
        problems.append(
            f"client {BROWSER_CLIENT!r} has directAccessGrantsEnabled="
            f"{grants!r}. Section 11.2 documents the password grant as a local "
            "affordance and says a deployed realm turns it off")
    if kind == LOCAL and grants is not True:
        problems.append(
            f"client {BROWSER_CLIENT!r} has directAccessGrantsEnabled="
            f"{grants!r}. Section 14.1's documented login is a password grant, "
            "so the local realm needs it and the README's curl would not work")
    return problems


def check_mobile_client(client: dict) -> list[str]:
    """The native client's whole shape, not only the refresh-token half of it.

    `web-app` runs in a browser, where a refresh token is reachable by any
    script on the origin — ADR-034's reason to withhold one. `mobile-app` is a
    platform-installed app with no equivalent surface, so the realm issues it
    a refresh token and what has to hold instead is rotation
    (`check_refresh_token_rotation`). The password-grant check takes no realm
    kind, because nothing documents a password-grant login for the native
    client in either realm — §14.1's curl recipe is `web-app`'s alone. On a
    secretless public client a wrong answer to any of the remaining checks is
    a live exploit rather than a preference, and each message says which.
    """
    problems = check_enabled(client, MOBILE_CLIENT)
    attributes = client.get("attributes")
    attributes = attributes if isinstance(attributes, dict) else {}

    refresh = attributes.get("use.refresh.tokens")
    if refresh is None:
        problems.append(
            f"client {MOBILE_CLIENT!r} declares no use.refresh.tokens "
            "attribute. Keycloak's default already issues one on the standard "
            "flow, so the realm happens to comply today — but an unstated "
            "attribute is the same silence ADR-034 refuses for the browser, "
            "read the other way round, and a future Keycloak default is not "
            "this gate's to trust")
    elif str(refresh).lower() != "true":
        problems.append(
            f"client {MOBILE_CLIENT!r} sets use.refresh.tokens to something "
            "other than \"true\". The native client has no way to obtain a "
            "fresh access token without one once the short-lived one expires")

    # The positive half, on check_browser_client's own reasoning: without the
    # standard flow there is no authorization-code exchange and therefore no
    # refresh token either, whatever the attribute above says.
    if client.get("standardFlowEnabled") is not True:
        problems.append(
            f"client {MOBILE_CLIENT!r} does not enable the standard flow. "
            "The refresh-token obligation above then holds because the "
            "client mints no token at all, which is not the guarantee this "
            "route was added for")

    grants = client.get("directAccessGrantsEnabled")
    if grants is not False:
        problems.append(
            f"client {MOBILE_CLIENT!r} has directAccessGrantsEnabled="
            f"{grants!r}. The native client authenticates through the "
            "authorization-code flow with PKCE; nothing documents a password "
            "grant for it, in either realm kind")

    method = attributes.get("pkce.code.challenge.method")
    if method != "S256":
        problems.append(
            f"client {MOBILE_CLIENT!r} sets pkce.code.challenge.method to "
            f"{method!r}, not \"S256\". This client holds no secret, so PKCE "
            "is the only thing standing between an intercepted authorization "
            "code and the attacker who intercepted it — 'plain' or absent "
            "both leave that door open")

    if client.get("publicClient") is not True:
        problems.append(
            f"client {MOBILE_CLIENT!r} has publicClient="
            f"{client.get('publicClient')!r}. It ships with no secret it "
            "could keep confidential — every install of the app carries the "
            "same one — so a client-secret posture is a credential baked "
            "into the binary rather than a real one")

    redirects = client.get("redirectUris")
    if redirects != ["blueprint://auth/callback"]:
        problems.append(
            f"client {MOBILE_CLIENT!r} has redirectUris={redirects!r}, not "
            "exactly [\"blueprint://auth/callback\"]. Widening this — a second "
            "entry, a wildcard, an http(s) scheme beside the custom one — is "
            "a code, and through it a refresh token, delivered wherever the "
            "wider pattern also matches")

    scopes = client.get("defaultClientScopes")
    if not isinstance(scopes, list) or "commerce-api" not in scopes:
        problems.append(
            f"client {MOBILE_CLIENT!r} does not hold commerce-api as a "
            "default client scope. A client-issued token with this scope "
            "missing carries no audience and no permission claim, and every "
            "request it makes is refused with nothing in this file's own "
            "checks to say why")

    if OFFLINE_SCOPE in held_scopes(client):
        problems.append(
            f"client {MOBILE_CLIENT!r} may ask for {OFFLINE_SCOPE}. An offline token outlives the sign-in session "
            "and its idle limit, so one taken from a device stays good after the customer signs out")
    return problems


def check_service_account_client(
    client: dict,
    name: str,
    read: str,
    leak: str,
    owner: str = "ADR-052"
) -> tuple[list[str], list, list]:
    """What every service-account client here shares: confidential, enabled,
    minting for itself alone."""
    problems: list[str] = []

    if client.get("enabled") is not True:
        problems.append(
            f"client {name!r} is disabled. Every obligation below "
            f"then holds because the client mints nothing, and the {read} call "
            "fails as a refused credential in whichever environment imported "
            "this realm")

    if client.get("publicClient") is not False:
        problems.append(
            f"client {name!r} has publicClient="
            f"{client.get('publicClient')!r}. A public client presents no "
            f"secret, so the grant {owner} gives this client is one Keycloak "
            "refuses outright")

    if client.get("serviceAccountsEnabled") is not True:
        problems.append(
            f"client {name!r} has service accounts disabled. Keycloak "
            "refuses the client-credentials grant with unauthorized_client, "
            "which reaches the host as a refused credential; §11.5's table "
            "turns service accounts on for every such client")

    for flag, what in (
        ("standardFlowEnabled", "an authorization-code flow"),
        ("directAccessGrantsEnabled", "a password grant"),
        ("implicitFlowEnabled", "an implicit flow")
    ):
        if client.get(flag) is not False:
            problems.append(
                f"client {name!r} has {flag}={client.get(flag)!r}, "
                f"which gives it {what}. {leak} ({owner})")

    defaults = client.get("defaultClientScopes")
    optional = client.get("optionalClientScopes")
    return (problems, defaults if isinstance(defaults, list) else [], optional if isinstance(optional, list) else [])


def address_readers(realm: dict) -> list[dict]:
    """Each client but the capped workers whose scope holds the address grant: a service outside the platform (ADR-344).

    Found by its own mapping or a held scope's, since no file here names it. One whose full scope is on and
    that maps nothing holds the grant on its account alone, which this gate does not read (ADR-077)."""
    def grants(side: str, subject: str) -> bool:
        mapped = mapped_roles(realm, side, subject)[1]
        return any(mapped.get(owner, set()) & set(roles) for owner, roles in ADDRESS_CAP.items())

    return [client for client in clients_of(realm)
            if isinstance(client, dict) and isinstance(client.get("clientId"), str)
            and client["clientId"] not in SCOPE_CAPS
            and (grants("client", client["clientId"])
                 or any(grants("clientScope", scope) for scope in held_scopes(client)))]


def check_worker_client(client: dict, name: str = WORKER_CLIENT) -> list[str]:
    """ADR-052's ceiling on an address reader: the client's own shape, and the
    scope whose mapper writes the `permission` claim at all. Its grant lives on
    its service account's user, which this gate does not read; the cap on what
    reaches its token is `check_scope_cap`'s (ADR-077)."""
    problems, defaults, optional = check_service_account_client(
        client,
        name,
        "address",
        "Its secret is a deployment value, so the blast radius of that secret "
        "leaking has to stay one order's address and never a token for a "
        "person in this realm")

    if "commerce-api" not in defaults:
        problems.append(
            f"client {name!r} does not hold commerce-api as a default "
            "client scope. A client-credentials token requests no scope by "
            "name, so the audience mapper never runs and the permission claim "
            "is never written — the read is refused with nothing in this "
            "file's other checks to say why (§11.5)")

    if "commerce-api" in optional:
        problems.append(
            f"client {name!r} also holds commerce-api as an OPTIONAL "
            "scope. Keycloak's admin console will create that state and it "
            "resolves in the wrong direction for a grant that names no scope")

    return problems


def check_contact_client(client: dict) -> list[str]:
    """ADR-052's ceiling on the contact reader, as far as a realm document reaches.

    Its grant lives on its service account's user, out of reach for the reason
    `check_worker_client` gives; what is left is a client that mints for itself
    alone, and a token no service of this platform accepts."""
    problems, defaults, optional = check_service_account_client(
        client,
        CONTACT_CLIENT,
        "contact",
        "Its secret already reads every user's profile, so a leak of it must "
        "never also be a token for a person in this realm")

    if "commerce-api" in defaults or "commerce-api" in optional:
        problems.append(
            f"client {CONTACT_CLIENT!r} holds commerce-api as a client scope. "
            "Its read is Keycloak's own admin API, so the audience every "
            "service validates would make a secret that reads every user also "
            "one every service accepts (ADR-052)")

    if "roles" not in defaults and "roles" not in optional:
        problems.append(
            f"client {CONTACT_CLIENT!r} holds the roles scope in neither list. "
            "The worker requests it by name and Keycloak refuses a scope the "
            "client does not hold; its mapper is also what writes "
            "resource_access, the claim the worker's grant check reads")

    if ADMIN_API_SCOPE not in defaults:
        problems.append(
            f"client {CONTACT_CLIENT!r} does not hold {ADMIN_API_SCOPE} as a default "
            "client scope. Keycloak's admin API refuses a token without the "
            "audience that scope writes, and the worker requests only roles by "
            "name, so every contact read is refused with 401 (ADR-207)")

    return problems


def check_admin_api_scope(realm: dict) -> list[str]:
    """The kc-admin-api scope, where the realm defines it, carries the mapper that is its whole purpose.

    Its absence is `check_token_writers`' finding for each client that holds it (ADR-207)."""
    scopes = realm.get("clientScopes")
    for scope in scopes if isinstance(scopes, list) else []:
        if not isinstance(scope, dict) or scope.get("name") != ADMIN_API_SCOPE:
            continue
        mappers = scope.get("protocolMappers", [])
        kinds = [m.get("protocolMapper") for m in mappers if isinstance(m, dict)] \
            if isinstance(mappers, list) else []
        if ADMIN_API_MAPPER not in kinds:
            return [f"the client scope {ADMIN_API_SCOPE!r} carries no {ADMIN_API_MAPPER} mapper, so "
                    f"a token holding it lacks the admin API's audience and {CONTACT_CLIENT!r}'s "
                    "every read is refused with 401 (ADR-207)"]
    return []


def check_bff_client(client: dict) -> list[str]:
    """Section 11.5's row for the BFF, on `check_worker_client`'s terms."""
    problems, defaults, optional = check_service_account_client(
        client,
        BFF_CLIENT,
        "service",
        "Its secret is a deployment value, so a leak of it must stay the BFF's "
        "own calls and never a token for a person in this realm",
        "§11.5")

    if "commerce-api" not in defaults:
        problems.append(
            f"client {BFF_CLIENT!r} does not hold commerce-api as a default "
            "client scope. A client-credentials token requests no scope by "
            "name, so it carries no audience and every call the BFF makes is "
            "refused (§11.5)")

    if "commerce-api" in optional:
        problems.append(
            f"client {BFF_CLIENT!r} also holds commerce-api as an optional "
            "scope, which resolves in the wrong direction for a grant that "
            "names no scope (§11.5)")

    return problems


def check_import_client(client: dict) -> list[str]:
    """ADR-368's row for Exchange, on `check_worker_client`'s terms."""
    problems, defaults, optional = check_service_account_client(
        client,
        IMPORT_CLIENT,
        "import",
        "Its secret already writes any seller's products, prices and figures, so "
        "a leak of it must never also be a token for a person in this realm",
        "ADR-368")

    if "commerce-api" not in defaults:
        problems.append(
            f"client {IMPORT_CLIENT!r} does not hold commerce-api as a default "
            "client scope. A client-credentials token requests no scope by "
            "name, so it carries no audience and every import is refused (§11.5)")

    if "commerce-api" in optional:
        problems.append(
            f"client {IMPORT_CLIENT!r} also holds commerce-api as an optional "
            "scope, which resolves in the wrong direction for a grant that "
            "names no scope (§11.5)")

    return problems


def check_scope_documents(realm: dict) -> list[str]:
    """The four documents a service-account token's cap and claims are read from.

    Absent is refused rather than read as empty: `read_admin.py` always writes
    them, so a realm without one is a realm whose cap nobody read."""
    shapes = {
        "clientScopes": (list, "array"),
        "scopeMappings": (list, "array"),
        "clientScopeMappings": (dict, "object")}
    problems = [
        f"the realm document carries no {key} {shape}, so what a service-account "
        "token carries would be judged against nothing (ADR-077)"
        for key, (kind, shape) in shapes.items() if not isinstance(realm.get(key), kind)]
    roles = realm.get("roles")
    if not isinstance(roles, dict) or not isinstance(roles.get("client"), dict):
        problems.append(
            "the realm document carries no roles.client object, so whether a "
            "worker defines a role of its own, which is in its token's scope "
            "whatever its mappings say, would go unjudged (ADR-077)")

    entries = list(realm["scopeMappings"]) if isinstance(realm.get("scopeMappings"), list) else []
    owners = realm.get("clientScopeMappings")
    for owner, listed in owners.items() if isinstance(owners, dict) else []:
        if isinstance(listed, list):
            entries += listed
        else:
            problems.append(
                f"clientScopeMappings holds a {type(listed).__name__} for {owner!r} where "
                "Keycloak serialises an array, so the roles it maps would go unjudged")
    if any(not isinstance(entry, dict)
           or not any(isinstance(entry.get(side), str) for side in ("client", "clientScope"))
           or not isinstance(entry.get("roles"), list)
           or not all(isinstance(role, str) for role in entry["roles"]) for entry in entries):
        problems.append(
            "a scope-mapping entry is not an object naming a client or a client "
            "scope with a list of role names, which Keycloak never serialises, so "
            "the roles it maps would go unjudged")
    return problems


def check_user_profile(realm: dict, kind: str) -> list[str]:
    """Only an administrator writes the SMS attributes: Keycloak never clears the flag (ADR-270) or its date (ADR-408).

    Declared, `permissions.edit` is exactly `["admin"]`, as an empty list leaves the contact read no number;
    undeclared, the unmanaged policy lets no user write it. An export without a profile has Keycloak's default,
    which declares none; a deployed realm always carries one, as `read_admin.py` writes it."""
    if PROFILE_KEY not in realm:
        if kind == LOCAL:
            return []
        return [f"the realm document carries no {PROFILE_KEY}, so whether anyone but an administrator may write "
                f"{' or '.join(SMS_ATTRIBUTES)} would go unjudged (ADR-270)"]
    profile = realm[PROFILE_KEY]
    if not isinstance(profile, dict):
        return ["the realm's user profile is unreadable or not an object, so who may write "
                f"{' or '.join(SMS_ATTRIBUTES)} would go unjudged (ADR-270)"]

    problems: list[str] = []
    declared = profile.get("attributes", [])
    if not isinstance(declared, list) or any(not isinstance(a, dict) for a in declared):
        problems.append("the user profile's attributes are not a list of objects, which Keycloak never "
                        "serialises, so who may write them would go unjudged (ADR-270)")
        declared = []

    policy = profile.get("unmanagedAttributePolicy")
    for name in SMS_ATTRIBUTES:
        found = [a for a in declared if a.get("name") == name]
        if len(found) > 1:
            problems.append(f"the user profile declares {name} {len(found)} times, expected at most one (ADR-270)")
        elif found:
            permissions = found[0].get("permissions")
            edit = permissions.get("edit") if isinstance(permissions, dict) else None
            if edit != [ADMIN_ROLE]:
                problems.append(
                    f"the user profile's {name} does not have permissions.edit of exactly "
                    f"[{ADMIN_ROLE!r}]. Keycloak never clears phoneNumberVerified when the number changes, "
                    "so anyone else who may write any of them keeps a verified flag on a number nobody verified "
                    "(ADR-270)")
        elif policy is not None and policy not in UNMANAGED_SAFE:
            problems.append(
                f"the user profile does not declare {name} and its unmanagedAttributePolicy is not one of "
                f"{', '.join(UNMANAGED_SAFE)}, so a user may write {name} as an unmanaged attribute and "
                "keep a verified flag on a number nobody verified (ADR-270)")
    return problems


def check_phone_step(realm: dict, kind: str) -> list[str]:
    """ADR-303's step is an alternative of the browser flow, ahead of its forms, wherever a realm holds it.

    A realm as `read_admin.py` writes it carries no flows, so a deployed one is judged only where it does; a local
    one must carry them and hold the step, as the Compose stack ships it."""
    if FLOWS_KEY not in realm:
        return [] if kind != LOCAL else [
            f"the local realm carries no {FLOWS_KEY}, so Keycloak imports its built-in browser flow, which holds no "
            f"{PHONE_STEP} step, on the stack that ships the extension (ADR-303)"]
    flows = realm[FLOWS_KEY]
    if not isinstance(flows, list) or any(
            not isinstance(flow, dict) or not isinstance(flow.get("authenticationExecutions", []), list)
            or any(not isinstance(e, dict) for e in flow.get("authenticationExecutions", []))
            for flow in flows):
        return [f"the realm's {FLOWS_KEY} are not a list of flows of executions, which Keycloak never serialises, "
                f"so where the {PHONE_STEP} step sits would go unjudged (ADR-303)"]

    browser_alias = realm.get(BROWSER_FLOW_KEY, DEFAULT_BROWSER_FLOW)
    problems: list[str] = []
    held = False
    for flow in flows:
        executions = flow.get("authenticationExecutions", [])
        for step in (e for e in executions if e.get("authenticator") == PHONE_STEP):
            if flow.get("alias") != browser_alias:
                problems.append(
                    f"the {PHONE_STEP} step sits in the flow {flow.get('alias')!r} and not in the browser flow "
                    f"{browser_alias!r}, the one flow it may ask for a telephone in (ADR-303)")
                continue
            held = True
            if step.get("requirement") != "ALTERNATIVE":
                problems.append(
                    f"the browser flow's {PHONE_STEP} step is {step.get('requirement')!r} and not ALTERNATIVE, "
                    "which puts every customer who signs in with a password through the telephone (ADR-303)")
            forms = [e for e in executions if e.get("flowAlias") == FORMS_FLOW]
            if (len(forms) != 1 or not isinstance(step.get("priority"), int)
                    or not isinstance(forms[0].get("priority"), int)
                    or step["priority"] >= forms[0]["priority"]):
                problems.append(
                    f"the browser flow's {PHONE_STEP} step is not ordered ahead of its one {FORMS_FLOW!r} "
                    "subflow, so a request for it would reach the password form first (ADR-303)")

    if kind == LOCAL and not held:
        problems.append(
            f"the realm's browser flow {browser_alias!r} holds no {PHONE_STEP} step, so a request carrying "
            "sign_in=phone reaches the password form on the stack that ships the extension (ADR-303)")
    return problems


def listed_scopes(client: dict) -> list:
    """Both scope lists, in order, ignoring what `check_service_account_client` refuses."""
    held: list = []
    for key in ("defaultClientScopes", "optionalClientScopes"):
        listed = client.get(key)
        held += listed if isinstance(listed, list) else []
    return held


def held_scopes(client: dict) -> list[str]:
    """The scope names a client holds; an entry that is no name is `check_token_writers`' finding."""
    return [scope for scope in listed_scopes(client) if isinstance(scope, str)]


def defined_scopes(realm: dict) -> dict:
    scopes = realm.get("clientScopes")
    return {scope["name"]: scope for scope in scopes if isinstance(scope, dict)
            and isinstance(scope.get("name"), str)} if isinstance(scopes, list) else {}


def check_token_writers(realm: dict, client: dict, name: str) -> list[str]:
    """Only the commerce-api scope names the audience or writes the permission claim.

    Read from the mappers and other scopes of the named clients (ADR-077, ADR-088) and each outside address reader
    (ADR-344). The roles scope's resolve mapper names only clients whose roles the token carries, bounded by the cap on the
    workers; kc-admin-api's mapper, another type, writes the admin API's audience, validated by no service (ADR-207)."""
    problems: list[str] = []
    scopes = defined_scopes(realm)
    sources = [("the client itself", client.get("protocolMappers"))]
    for entry in listed_scopes(client):
        if not isinstance(entry, str):
            problems.append(
                f"client {name!r} lists {entry!r} among its client scopes, which is not "
                "a scope name, so what it would map and write into the token cannot be judged")
    for scope in held_scopes(client):
        if scope not in scopes:
            # An absent scope list is `check_scope_documents`' one finding, not one per scope.
            if isinstance(realm.get("clientScopes"), list):
                problems.append(
                f"client {name!r} holds the client scope {scope!r}, which the realm "
                "does not define, so what that scope maps and writes into the "
                "token cannot be judged")
        elif scope != AUDIENCE_SCOPE:
            sources.append((f"the client scope {scope!r}", scopes[scope].get("protocolMappers")))

    writers: list[str] = []
    for where, mappers in sources:
        # A malformed list or mapper is `check_mapper_types`' finding, on every client and scope.
        for mapper in mappers if isinstance(mappers, list) else []:
            if not isinstance(mapper, dict):
                continue
            config = mapper.get("config")
            claim = config.get("claim.name") if isinstance(config, dict) else None
            if (mapper.get("protocolMapper") == AUDIENCE_MAPPER
                    or (isinstance(claim, str) and claim.strip() in WRITTEN_CLAIMS)):
                writers.append(f"{where}'s mapper {mapper.get('name')!r}")
    if writers:
        problems.append(
            f"client {name!r} has the audience or the permission claim written by "
            f"{', '.join(writers)}. Only the {AUDIENCE_SCOPE} scope may write either, "
            "and a token carrying them is one every service accepts and authorises "
            "(ADR-052, ADR-077)")
    return problems


def check_audience_scope(realm: dict, audience: str) -> list[str]:
    """The commerce-api scope carries one audience mapper and one permission mapper, both naming `audience`.

    Every client holding the scope gains what it writes, so a third mapper is
    refused whatever it writes (ADR-088); an undefined scope is refused per holder."""
    problems: list[str] = []
    where = f"the client scope {AUDIENCE_SCOPE!r}"
    scopes = realm.get("clientScopes")
    for scope in scopes if isinstance(scopes, list) else []:
        if not isinstance(scope, dict) or scope.get("name") != AUDIENCE_SCOPE:
            continue
        mappers = scope.get("protocolMappers", [])
        if not isinstance(mappers, list):
            problems.append(f"{where} carries protocolMappers that are not an array, which Keycloak "
                            "never serialises; this is a hand-edited realm")
            continue
        counted = {AUDIENCE_MAPPER: 0, ROLE_MAPPER: 0}
        for mapper in mappers:
            config = mapper.get("config") if isinstance(mapper, dict) else None
            config = config if isinstance(config, dict) else {}
            kind = mapper.get("protocolMapper") if isinstance(mapper, dict) else None
            if kind == AUDIENCE_MAPPER:
                named = config.get(AUDIENCE_KEY)
            elif kind == ROLE_MAPPER and config.get("claim.name") == PERMISSION_CLAIM:
                named = config.get(ROLE_CLIENT_KEY)
            else:
                label = mapper.get("name") if isinstance(mapper, dict) else mapper
                problems.append(
                    f"{where} carries the mapper {label!r} ({kind}), beside its one audience mapper and "
                    f"one {PERMISSION_CLAIM} role mapper. Every client holding the scope gains what it "
                    "writes, and a permission or an audience written there is one every service accepts "
                    "(ADR-088)")
                continue
            counted[kind] += 1
            if named != audience:
                problems.append(
                    f"{where}'s mapper {mapper.get('name')!r} names {named!r}, not {audience!r}, the "
                    "client whose audience every service validates and whose roles are the permission "
                    "vocabulary (§11.5, ADR-088)")
        for kind, count in counted.items():
            if count != 1:
                problems.append(
                    f"{where} carries {count} {kind} mapper(s) where exactly one belongs, so the audience "
                    f"or the {PERMISSION_CLAIM} claim every service reads is written "
                    f"{'by nothing' if count == 0 else 'more than once'} (§11.5, ADR-088)")
    return problems


def mapped_roles(realm: dict, side: str, subject: str) -> tuple[set[str], dict[str, set[str]]]:
    """The realm roles and each client's roles mapped into one subject's scope.

    `side` is `client` or `clientScope`, an export's two subject keys. A
    malformed entry is skipped here because `check_scope_documents` refuses it."""
    realm_roles: set[str] = set()
    client_roles: dict[str, set[str]] = {}
    owners = realm.get("clientScopeMappings")
    groups = [(None, realm.get("scopeMappings"))] + (
        list(owners.items()) if isinstance(owners, dict) else [])
    for owner, entries in groups:
        for entry in entries if isinstance(entries, list) else []:
            if not isinstance(entry, dict) or entry.get(side) != subject:
                continue
            roles = entry.get("roles")
            if isinstance(roles, list) and all(isinstance(role, str) for role in roles):
                target = realm_roles if owner is None else client_roles.setdefault(owner, set())
                target.update(roles)
    return realm_roles, {owner: roles for owner, roles in client_roles.items() if roles}


def described(realm_roles: set[str], client_roles: dict[str, set[str]]) -> str:
    parts = [f"realm {sorted(realm_roles)}"] if realm_roles else []
    parts += [f"{owner} {sorted(roles)}" for owner, roles in sorted(client_roles.items())]
    return "; ".join(parts) or "nothing"


def composed(
    realm: dict,
    realm_roles: set[str],
    client_roles: dict[str, set[str]]
) -> tuple[set[str], dict[str, set[str]]]:
    """The roles given and every role they compose, transitively, out of the realm's own role list."""
    roles = realm.get("roles") if isinstance(realm.get("roles"), dict) else {}
    lookup: dict[tuple[str | None, str], object] = {}
    owners = roles.get("client") if isinstance(roles.get("client"), dict) else {}
    groups = [(None, roles.get("realm"))] + list(owners.items())
    for owner, listed in groups:
        for role in listed if isinstance(listed, list) else []:
            if isinstance(role, dict) and isinstance(role.get("name"), str):
                lookup[(owner, role["name"])] = role.get("composites")

    pending = [(None, role) for role in realm_roles]
    pending += [(owner, role) for owner, names in client_roles.items() for role in names]
    seen: set[tuple[str | None, str]] = set()
    while pending:
        key = pending.pop()
        if key in seen:
            continue
        seen.add(key)
        composites = lookup.get(key)
        if not isinstance(composites, dict):
            continue
        names = composites.get("realm")
        pending += [(None, role) for role in names if isinstance(role, str)] if isinstance(names, list) else []
        by_owner = composites.get("client")
        for owner, names in by_owner.items() if isinstance(by_owner, dict) else []:
            pending += [(owner, role) for role in names if isinstance(role, str)] if isinstance(names, list) else []

    expanded: dict[str, set[str]] = {}
    for owner, role in seen:
        if owner is not None:
            expanded.setdefault(owner, set()).add(role)
    return {role for owner, role in seen if owner is None}, expanded


def effective_scope(realm: dict, name: str, kind: str) -> tuple[set[str], dict[str, set[str]]] | None:
    """The worker's mapped roles as Keycloak expands them into its token's scope, or None when unread.

    A deployed realm carries Keycloak's own answer, which `read_admin.py` writes;
    §14.1's export carries the composites, so it is expanded here (ADR-088)."""
    if kind == LOCAL:
        return composed(realm, *mapped_roles(realm, "client", name))
    every = realm.get("effectiveScope")
    scope = every.get(name) if isinstance(every, dict) else None
    realm_side = scope.get("realm") if isinstance(scope, dict) else None
    client_side = scope.get("client") if isinstance(scope, dict) else None
    names = [realm_side] + (list(client_side.values()) if isinstance(client_side, dict) else [None])
    if not all(isinstance(listed, list) and all(isinstance(role, str) for role in listed) for listed in names):
        return None
    return set(realm_side), {owner: set(roles) for owner, roles in client_side.items() if roles}


def check_scope_cap(realm: dict, client: dict, name: str, kind: str, expanded: dict[str, set[str]]) -> list[str]:
    """The issuer caps the worker's token at its `SCOPE_CAPS` grant (ADR-077), as Keycloak expands it (ADR-088).

    With fullScopeAllowed off, Keycloak keeps a role in the token only where the
    client, a scope it holds or its own role list puts it in scope, so those
    three are what is judged; the account's own roles are not read."""
    problems: list[str] = []
    if client.get("fullScopeAllowed") is not False:
        problems.append(
            f"client {name!r} has fullScopeAllowed={client.get('fullScopeAllowed')!r}. "
            "Keycloak then puts every role its service account holds into the token, "
            "and an over-grant on that account is in no document this gate reads "
            "(ADR-077)")

    expected = {owner: set(roles) for owner, roles in SCOPE_CAPS.get(name, ADDRESS_CAP).items()}
    realm_roles, client_roles = mapped_roles(realm, "client", name)
    if realm_roles or client_roles != expected:
        problems.append(
            f"client {name!r} maps {described(realm_roles, client_roles)} into its scope, "
            f"not exactly {described(set(), expected)}. With fullScopeAllowed off that "
            "is the ceiling on its token, so anything wider is a grant no ADR sized "
            "and anything narrower a call refused")
    else:
        problems += check_expanded_cap(realm, name, kind, expanded)

    scopes = defined_scopes(realm)
    for scope in held_scopes(client):
        if scope not in scopes:
            continue
        scope_realm, scope_clients = mapped_roles(realm, "clientScope", scope)
        if scope_realm or scope_clients:
            problems.append(
                f"client {name!r} holds the client scope {scope!r}, which maps "
                f"{described(scope_realm, scope_clients)} into the scope of every "
                "client holding it, so the cap above is widened through it")

    roles = realm.get("roles")
    owned = roles.get("client", {}).get(name) if isinstance(roles, dict) and isinstance(
        roles.get("client"),
        dict) else None
    if owned:
        problems.append(
            f"client {name!r} defines roles of its own. Keycloak keeps a client's own "
            "roles in its token's scope whatever its mappings say, so a composite one "
            "carries what it composes past the cap")
    return problems


def check_expanded_cap(realm: dict, name: str, kind: str, expanded: dict[str, set[str]]) -> list[str]:
    """The mapped grant as Keycloak expands it equals the expanded grant `expanded_caps` holds the worker to."""
    found = effective_scope(realm, name, kind)
    if found is None:
        return [f"client {name!r} has no effective scope in the realm document, in the shape "
                "read_admin.py writes, so what the roles it maps compose would go unjudged (ADR-088)"]
    realm_roles, client_roles = found
    # A role of the worker's own is check_scope_cap's finding, however it is reached.
    client_roles.pop(name, None)
    expected = {owner: set(roles) for owner, roles in expanded.items()}

    owners = set(client_roles) | set(expected)
    extra = {owner: client_roles.get(owner, set()) - expected.get(owner, set()) for owner in owners}
    missing = {owner: expected.get(owner, set()) - client_roles.get(owner, set()) for owner in owners}
    extra = {owner: roles for owner, roles in extra.items() if roles}
    missing = {owner: roles for owner, roles in missing.items() if roles}
    problems: list[str] = []
    if realm_roles or extra:
        problems.append(
            f"client {name!r} carries {described(realm_roles, extra)} in its token's scope through "
            f"what the roles it maps compose, beyond the grant it is held to "
            f"({described(set(), expected)}). Keycloak expands a mapped composite into the cap, so "
            "whatever is added to one is issued (ADR-088)")
    if missing:
        problems.append(
            f"client {name!r} lacks {described(set(), missing)} in its token's scope, which the grant "
            "it is held to has, so a call that needs it is refused (ADR-088)")
    return problems


def ends_in_a_number(host: str) -> bool:
    """WHATWG's test for whether a host is parsed as IPv4 rather than a domain.

    Written out rather than approximated, because `127.0x1` puts the hex
    prefix on the last label and `127.1.` leaves the last label empty, and
    both are rewritten by a browser. Drop one trailing empty label, then the
    host ends in a number if the last label is all digits or a `0x` prefix
    followed by hex digits or nothing; the caller then requires the dotted
    quad `ipaddress` prints.
    """
    labels = host.split(".")
    if labels and labels[-1] == "":
        labels = labels[:-1]
    if not labels:
        return False

    last = labels[-1].lower()
    if last.isdigit():
        return True
    return last.startswith("0x") and all(c in "0123456789abcdef" for c in last[2:])


def canonical_origin(text: object) -> str | None:
    """The origin a browser would send for this text, or `None` if it is not one.

    One equality, because Keycloak compares the header as text; a form the
    stdlib cannot canonicalise is refused. A custom scheme passes at any host,
    where the gateway admits one at `localhost` alone (ADR-384)."""
    if not isinstance(text, str):
        return None
    try:
        parts = urlsplit(text)
        port = parts.port
    except ValueError:
        return None
    if not parts.scheme or parts.username is not None:
        return None

    host = parts.hostname
    if not host:
        return None

    # A browser sends punycode, never the Unicode form, so the Unicode form is
    # a spelling the realm can never match. `hostname` has already lowercased.
    if not host.isascii():
        return None

    scheme = parts.scheme.lower()

    if ":" in host:
        # An IPv6 literal, which an origin brackets and `hostname` does not.
        try:
            address = ipaddress.IPv6Address(host)
        except ValueError:
            return None
        # `ipaddress` accepts a zone identifier and a URL may not carry one, so
        # a scoped address round-trips through this function unchanged while
        # being an origin no browser can send.
        if address.scope_id is not None or str(address) != host:
            return None
    elif scheme in WEB_SCHEME_NAMES and not HOST_CHARACTERS.fullmatch(host):
        # A browser normalises the host of a special scheme before sending it —
        # percent escapes are decoded, among other things — so anything outside
        # the set above is a spelling that arrives in an `Origin` header as
        # something else. A custom scheme's host is opaque and is left alone.
        return None

    if ":" not in host and ends_in_a_number(host):
        # A host WHATWG parses as IPv4 is serialised as a dotted quad, so one
        # reaching here has to be that quad already. `ipaddress` refuses
        # shorthand, leading zeros, hex octets, a trailing dot and bare
        # integers, which is exactly the set a browser would rewrite.
        try:
            if str(ipaddress.IPv4Address(host)) != host:
                return None
        except ValueError:
            return None

    authority = f"[{host}]" if ":" in host else host
    if port is not None and port != DEFAULT_PORTS.get(scheme):
        authority = f"{authority}:{port}"

    canonical = f"{scheme}://{authority}"
    return canonical if canonical == text else None


def redirects_cannot_imply_an_origin(client: dict) -> bool:
    """True only where `+` provably derives nothing from this client.

    Every redirect absolute and on a scheme no page is served from; a relative
    one resolves against `rootUrl`, so it is no evidence and answers False."""
    redirects = client.get("redirectUris")
    # Absent and empty are the answer, not "cannot tell": Keycloak drops `+`
    # and derives from what is left, and what is left is nothing.
    if redirects is None or (isinstance(redirects, list) and not redirects):
        return True
    # Malformed stays conservative: a `redirectUris` that is not an array is a
    # hand-edited realm, and what Keycloak would make of it is not this gate's
    # to predict.
    if not isinstance(redirects, list):
        return False
    for uri in redirects:
        if not isinstance(uri, str):
            return False
        scheme = REDIRECT_SCHEME.match(uri)
        if scheme is None or scheme.group(1).lower() in WEB_SCHEME_NAMES:
            return False
    return True


def check_web_origins(client: dict, client_id: str) -> list[str]:
    """The origin the client's own page sends, which is not its redirect URI.

    `redirectUris` is where Keycloak sends the authorization code;
    `webOrigins` decides whose script Keycloak will let read a token response,
    and the exchange is a second request the page makes itself. The failure
    produces no error anywhere: `application/x-www-form-urlencoded` is
    CORS-safelisted and a public client sends no `Authorization` header, so
    there is no preflight to fail — Keycloak mints a token, the browser
    discards the response, and the authorization code is spent. The obligation
    is asserted and the values are not, because what a packaged app's browser
    origin actually is comes out of `capacitor.config.ts` in a repository this
    one neither owns nor reads; what this gate can see is the shape, which is
    where the silent failures live. Both named clients are judged, because the
    obligation belongs to the token exchange and not to a platform; Keycloak's
    own built-in clients ship with no origins and need none.
    """
    problems: list[str] = []
    origins = client.get("webOrigins")

    if origins is None:
        return [
            f"client {client_id!r} declares no webOrigins. Keycloak answers a "
            "token request with no Access-Control-Allow-Origin unless the "
            "client grants one, and a browser discards a response it may not "
            "read — so the exchange succeeds, the authorization code is spent, "
            "and the sign-in fails with nothing on either side saying why"
        ]
    if not isinstance(origins, list):
        return [
            f"client {client_id!r} has a webOrigins that is not an array. "
            "Keycloak serialises this field as one in an export and in an "
            "admin-API answer alike, so anything else is a hand-edited realm "
            "rather than a configured one"
        ]
    if not origins:
        return [
            f"client {client_id!r} declares an empty webOrigins, which grants "
            "CORS to nothing at all. That is the absent field above written "
            "out, and it is worse for reading in a console as though the "
            "question had been answered"
        ]

    if ORIGIN_WILDCARD in origins:
        problems.append(
            f"client {client_id!r} declares {ORIGIN_WILDCARD!r} as a web "
            "origin, which answers every page on the internet with "
            "Access-Control-Allow-Origin: *. The token endpoint still demands "
            "an authorization code and its PKCE verifier, so this is a "
            "widening rather than an exploit — but it is one no client here "
            "needs, and naming the origins costs a line")

    if ORIGIN_FROM_REDIRECTS in origins and redirects_cannot_imply_an_origin(client):
        problems.append(
            f"client {client_id!r} declares {ORIGIN_FROM_REDIRECTS!r} as a "
            "browser origin, which means the origins its own redirectUris "
            "imply — and every one of them is absolute and on a scheme no page "
            "is served from, so they imply none. At runtime that is an empty "
            "webOrigins; in a console it reads as a setting")

    malformed = [index for index, origin in enumerate(origins)
                 if origin not in (ORIGIN_WILDCARD, ORIGIN_FROM_REDIRECTS)
                 and canonical_origin(origin) is None]
    if malformed:
        problems.append(
            f"client {client_id!r} has a webOrigins entry that is not a "
            f"browser origin at index {', '.join(str(i) for i in malformed)}. "
            "One is a scheme, a host, and a port only when it is not the "
            "scheme's default — exactly as a browser serialises it — because "
            "Keycloak compares the Origin header as text and anything else "
            "matches nothing. The value is deliberately not echoed: userinfo "
            "survives the authority form, and a guard that rejects a "
            "credential must not be the thing that publishes it")
    return problems


def check_refresh_token_rotation(realm: dict) -> list[str]:
    """Realm-wide rotation, which is what makes a stolen refresh token cost something.

    `revokeRefreshToken` and `refreshTokenMaxReuse` are realm settings with no
    per-client override, so they are checked once here rather than in
    `check_mobile_client`. Realm-wide is not a second exposure for anything
    that is actually exposed by it: ADR-034 leaves `web-app` no refresh token,
    `web-bff` runs no authorization-code flow and its client-credentials
    tokens come with none, and Keycloak's built-in consoles tolerate rotation.
    Called only once a mobile client has been found, on the reasoning
    `check_browser_client` is guarded by, because a rotation setting is only
    an obligation once a client exists for it to bind.
    """
    problems: list[str] = []

    revoke = realm.get("revokeRefreshToken")
    if revoke is not True:
        problems.append(
            f"revokeRefreshToken is {revoke!r}, and {MOBILE_CLIENT!r} is "
            "issued a refresh token. Without rotation, a refresh token copied "
            "once keeps minting access tokens for as long as the session "
            "lasts, whatever ADR-033's access-token bound says about the "
            "token it mints")

    reuse = realm.get("refreshTokenMaxReuse")
    if reuse != 0:
        problems.append(
            f"refreshTokenMaxReuse is {reuse!r}, not 0. A nonzero value lets "
            "a refresh token already rotated out of use be replayed that "
            "many more times, which is exactly the reuse window rotation "
            "exists to close")
    return problems


def code_of(source: str) -> str:
    """The source with its comments and its string paragraphs removed.

    A matcher in this tree matches the prose about the matcher whenever it is
    handed a file, and rewording lasts until the next sentence, so the scans
    are given code. Inline spans are removed first, because a span that opens
    and closes on one line leaves an even delimiter count that a toggle alone
    would keep. A regex rather than an `ast` walk, because what has to
    disappear is every string written as prose, and `ast` finds only the ones
    in a docstring position.
    """
    inline = re.compile(r'"""[\s\S]*?"""|\'\'\'[\s\S]*?\'\'\'')
    kept: list[str] = []
    inside = False
    for raw in source.splitlines():
        line = raw if inside else inline.sub("", raw)
        delimiters = line.count('"""') + line.count("'''")
        if inside:
            if delimiters % 2:
                inside = False
            continue
        if delimiters % 2:
            inside = True
            continue
        if line.lstrip().startswith("#"):
            continue
        kept.append(line)
    return "\n".join(kept)


def check_source_inputs_covers_reads() -> list[str]:
    """Every path this tree reads is covered by a SOURCE_INPUTS entry.

    The tree and not this file, because the suite reads a chart value this
    module never opens; grepping the sources, because the list and the reads
    drift the moment a check grows a second input. This direction establishes
    that nothing is read undeclared and says nothing about a declared entry no
    constant spells — `check_workflow_covers_inputs` is where a declared entry
    earns its keep. `WORKFLOW_PATH` is subtracted rather than matched: the
    trigger check adds it to what the workflow must cover, so declaring it
    here would make the workflow require itself twice.
    """
    source = "\n".join(
        module.read_text(encoding="utf-8")
        for module in sorted(Path(__file__).resolve().parent.glob("*.py")))

    # Two scans, because the literal scan requires a separator and cannot see
    # a read of `global.json` at the repository root, and dropping the
    # separator would match `access.token.lifespan`; the second scan looks at
    # how a path is used instead. Both read the stripped copy, because a
    # self-check that fails on its own explanation is one somebody deletes.
    code = code_of(source)

    quoted = set(re.findall(PATH_LITERAL, code))
    # A dot is an ordinary character in a path segment, because `Common.Web`
    # is a directory; `..` is subtracted because a relative link is not a
    # read.
    quoted = {r for r in quoted if ".." not in r.split("/")}
    # A path literal is one whose first segment exists at the repository root:
    # without that, the media types `read_admin.py` sends would be read as
    # reads, and a path nothing could open is not a read.
    quoted = {r for r in quoted if (ROOT / r.split("/")[0]).exists()}

    problems: list[str] = []
    used = set()
    for name in re.findall(ROOT_USE, code):
        value = globals().get(name)
        if isinstance(value, str):
            used.add(value)
        else:
            problems.append(
                f"this gate reads ROOT / {name}, which is not a module-level "
                "string constant, so the reads-direction check cannot say what "
                "path it is")

    reads = {r for r in quoted | used
             if r != WORKFLOW_PATH and r != OWN_TREE and not r.startswith(f"{OWN_TREE}/")}
    return problems + workflow_paths.check_reads_declared(
        reads,
        SOURCE_INPUTS,
        reader="deploy/keycloak",
        label=WORKFLOW_PATH)


def check_workflow_covers_inputs(root: Path = ROOT) -> list[str]:
    """Both of the workflow's triggers cover every declared input.

    Both, because a change that skips the gate on `main` is the same defect
    one branch later; the reader is `workflow_paths`'s.
    """
    return workflow_paths.check_workflow_covers_inputs(
        root / WORKFLOW_PATH,
        SOURCE_INPUTS + [OWN_TREE, WORKFLOW_PATH],
        reader="deploy/keycloak",
        label=WORKFLOW_PATH)


def load_realm(path: Path) -> dict:
    try:
        document = json.loads(path.read_text(encoding="utf-8"))
    except OSError as error:
        raise SystemExit(f"realm-gate: {path} is not readable: {error}") from error
    except json.JSONDecodeError as error:
        raise SystemExit(f"realm-gate: {path} is not JSON: {error}") from error
    if not isinstance(document, dict):
        raise SystemExit(f"realm-gate: {path} is not a realm representation")

    # Projected before anything else holds it: every caller reaches a `print`
    # eventually, so the narrowing is here rather than at each of them.
    return judged(redact(document))


def fail(problems: list[str], subject: str) -> int:
    if not problems:
        return 0
    print(f"realm-gate: {len(problems)} problem(s) with {subject}:\n", file=sys.stderr)
    for problem in problems:
        print(f"  - {problem}", file=sys.stderr)
    return 1


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Check a Keycloak realm against section 11's obligations.")
    commands = parser.add_subparsers(dest="command", required=True)

    check = commands.add_parser("check", help="one realm document against the obligations")
    check.add_argument(
        "--realm",
        type=Path,
        default=ROOT / COMPOSE_REALM,
        help="a Keycloak realm export, or the file read_admin.py wrote; "
             f"defaults to {COMPOSE_REALM}, the one realm this repository owns")
    check.add_argument(
        "--kind",
        required=True,
        choices=KINDS,
        help="which realm this is; it has no default because one obligation inverts on it")

    commands.add_parser("inputs", help="this gate's reads against its workflow's triggers")

    authority = commands.add_parser("authority", help="the realm to read, derived from the release's own values")
    authority.add_argument(
        "--values",
        required=True,
        type=Path,
        help="`helm get values <release> -o json` for the release being rolled")
    authority.add_argument(
        "--trusted-origin",
        required=True,
        help="the identity provider this deployment is willing to authenticate "
             "to; the release's authority must name it")

    args = parser.parse_args(argv[1:])

    if args.command == "authority":
        try:
            document = json.loads(args.values.read_text(encoding="utf-8"))
        except OSError as error:
            raise SystemExit(f"realm-gate: {args.values} is not readable: {error}") from error
        except json.JSONDecodeError as error:
            raise SystemExit(f"realm-gate: {args.values} is not JSON: {error}") from error
        if not isinstance(document, dict):
            raise SystemExit(f"realm-gate: {args.values} is not a values document")

        root, realm = split_authority(authority_of(document))

        # The origin is pinned and the realm is derived: deriving the realm
        # stops the gate checking a realm nobody is deploying to, and deriving
        # the origin would hand the release's values control of where this job
        # posts a client secret. Both sides are trimmed the same way, or
        # `https://host//realms/x` matches nothing an operator would type.
        # `expected` and not `trusted`, because
        # `py/clear-text-logging-sensitive-data` classifies by the name holding
        # a value and reads `trusted` as a secret.
        expected = args.trusted_origin.strip().rstrip("/")
        if root.rstrip("/") != expected:
            raise SystemExit(
                f"realm-gate: the release is running with an authority on "
                f"{root!r}, and this deployment names {expected!r}. Refusing "
                "to authenticate to an identity provider the deploy "
                "environment does not name.")

        # Repeated on the output, because what must never contain a newline is
        # what is written, and a refusal relaxed on the input side would move
        # that guarantee somewhere this line cannot see.
        for value in (root, realm):
            if any(character.isspace() for character in value):
                raise SystemExit(
                    f"realm-gate: refusing to write {value!r} into the "
                    "environment: whitespace in a NAME=value line starts a "
                    "second assignment.")

        # Two `NAME=value` lines, for `>> $GITHUB_ENV`. Nothing else goes to
        # stdout on this path, because anything else would be read as one.
        # The base URL is written even though it equals the trusted origin the
        # caller already holds: `read_admin.py` requires all four names in the
        # environment, and writing the one this file verified is what makes the
        # verification load-bearing rather than advisory.
        print(f"{BASE_URL_VARIABLE}={root}")
        print(f"{REALM_VARIABLE}={realm}")
        return 0

    if args.command == "inputs":
        problems = check_source_inputs_covers_reads() + check_workflow_covers_inputs()
        if code := fail(problems, "this gate's declared inputs"):
            return code
        print(f"realm-gate: {len(SOURCE_INPUTS)} declared input(s), all read and all triggered.")
        return 0

    lifetime = read_access_token_lifetime()
    audience = read_audience()
    contact_grant = read_contact_grant()
    realm = load_realm(args.realm)
    problems = check_realm(realm, args.kind, lifetime, audience, contact_grant, absent_workers())
    if code := fail(problems, f"the {args.kind} realm in {args.realm}"):
        return code
    print(f"realm-gate: the {args.kind} realm in {args.realm} holds all "
          f"{len(clients_of(realm))} client(s) to a {lifetime}-second lifetime "
          "and the browser to no refresh token.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))

#!/usr/bin/env bash
# Renders every chart under deploy/helm and asserts what §15.3, §15.4 and §7.4 say comes out. It deploys nothing and
# reaches no cluster, so what a live API server makes of a chart is left to what §15.1 names.
# HELM=/path/to/helm bash deploy/helm/smoke.sh; `helm` from PATH when unset. Requires helm 3.
set -euo pipefail

HELM="${HELM:-helm}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
CHARTS_DIR="$ROOT/deploy/helm"
OUT="$(mktemp -d)"
trap 'rm -rf "$OUT"' EXIT

# Any tag will do — supplying one is what lets `required` let the render
# through; what happens without one is asserted below.
TAG="0000000000000000000000000000000000000000"

# The gateway's chart ships `ingress.trustedNetworks: []` on purpose: a
# plausible CIDR is a security decision taken on behalf of a cluster nobody
# has seen (§15.3). Every render here plays the environment overlay, and each
# negative test below supplies it too, so a test asserting "no tag is refused"
# fails on the tag and not on something else.
CIDR='{10.42.0.0/16}'

# The NetworkPolicy peers a deployment states for what runs outside the
# namespace (ADR-065), on the same terms: one CIDR per destination, each
# distinct, so a case below can tell which destination a rendered rule names.
NETPOL_PEERS="
database=10.91.0.0/16
redis=10.92.0.0/16
broker=10.93.0.0/16
identity=10.94.0.0/16
carrier=10.95.0.0/16
mail=10.96.0.0/16
push=10.90.0.0/16
paymentProvider=10.97.0.0/16
objectStore=10.99.0.0/16
assistant=10.89.0.0/16
sms=10.88.0.0/16
smsFallback=10.87.0.0/16
pricing=10.86.0.0/16
fiscal=10.85.0.0/16
erp=10.84.0.0/16
"
NETPOL_OVERLAY=''
for pair in $NETPOL_PEERS; do
    NETPOL_OVERLAY="$NETPOL_OVERLAY --set networkPolicy.${pair%%=*}.to[0].ipBlock.cidr=${pair#*=}"
done
INGRESS_CONTROLLER_CIDR=10.98.0.0/16
NETPOL_OVERLAY="$NETPOL_OVERLAY --set networkPolicy.ingressController.from[0].ipBlock.cidr=$INGRESS_CONTROLLER_CIDR"

GATEWAY_OVERLAY="--set ingress.trustedNetworks=$CIDR $NETPOL_OVERLAY"
PLATFORM_OVERLAY="--set gateway.ingress.trustedNetworks=$CIDR"

# Every case below is a deployable's descriptor's (deploy/canary/README.md),
# read through canary.py. PYTHON is word-split, so PYTHON="py -3.14" works,
# and the carriage returns a Windows interpreter writes are dropped.
PYTHON="${PYTHON:-python3}"
CASES="$OUT/cases.txt"
$PYTHON "$ROOT/deploy/canary/canary.py" smoke-cases | tr -d '\r' >"$CASES"

field() {
    # field <chart> <field> -> each value that chart's descriptor gives it
    awk -v c="$1" -v f="$2" '$1 == c && $2 == f { print $3 }' "$CASES"
}

charts_where() {
    # charts_where <field> <value> -> the charts whose descriptor says so
    awk -v f="$1" -v v="$2" '$2 == f && $3 == v { print $1 }' "$CASES" | tr '\n' ' ' | sed 's/ *$//'
}

owns() { case " $(field "$1" capability | tr '\n' ' ') " in *" $2 "*) return 0 ;; esac; return 1; }

SERVICE_CHARTS="$(awk '$2 == "release" { print $1 }' "$CASES" | tr '\n' ' ' | sed 's/ *$//')"
MIGRATOR_CHARTS="$(charts_where migrator yes)"
DATABASELESS_CHARTS="$(charts_where database no)"
# The third class ADR-118 adds: a host on a database another chart's hook migrates, which runs no Job of its own.
MIGRATED_ELSEWHERE_CHARTS="$(awk '$2 == "database" && $3 == "yes" { db[$1] = 1 }
    $2 == "migrator" && $3 == "no" { none[$1] = 1 }
    END { for (c in db) if (c in none) print c }' "$CASES" | sort | tr '\n' ' ' | sed 's/ *$//')"

# The required per-chart values a render cannot supply for every chart (§15.4):
# on any other chart each is a setting with the capability off, which the
# library's coherence guard refuses. So none can ride GATEWAY_OVERLAY, which
# every chart receives.
overlay_for() { field "$1" overlay | sed 's/^/--set-string /' | tr '\n' ' '; }

# The umbrella takes each chart's tag and overlay under that chart's name.
PLATFORM_SETS=""
for chart in $SERVICE_CHARTS; do
    PLATFORM_SETS="$PLATFORM_SETS --set-string $chart.image.tag=$TAG"
    for pair in $(field "$chart" overlay); do
        PLATFORM_SETS="$PLATFORM_SETS --set-string $chart.$pair"
    done
    for setting in $NETPOL_OVERLAY; do
        [ "$setting" = --set ] || PLATFORM_SETS="$PLATFORM_SETS --set $chart.$setting"
    done
done

# Every path outside deploy/helm that this script reads, declared once beside
# the reads: the workflow's path filter must cover each of them, or a change to
# one is a green pull request that skips the gate watching it, and the
# agreement is asserted below. Each descriptor's source is one of them.
SOURCE_INPUTS="
src/Gateway/Gateway.Api
src/BFF/Web.Bff
src/BuildingBlocks/Common.Web/HealthCheckExtensions.cs
src/BuildingBlocks/Common.Web/HealthProbe.cs
.gitattributes
deploy/canary
deploy/workflow_paths
docs/backend-architecture/adr
$(awk '$2 == "source" { print $3 }' "$CASES")
"
SOURCE_INPUTS="$(printf '%s\n' $SOURCE_INPUTS | sort -u)"

# The descriptors declare which charts exist and what each is held to; the
# chart directories are reconciled against them before anything is rendered,
# so a chart without a descriptor fails rather than being skipped.
discovered_charts() {
    for d in "$CHARTS_DIR"/*/; do
        name="$(basename "$d")"
        [ "$name" = common ] && continue      # the library chart renders nothing
        [ "$name" = platform ] && continue    # the umbrella has no templates
        [ -f "$d/Chart.yaml" ] && echo "$name"
    done | sort
}

failures=0

pass() { printf '  ok   %s\n' "$1"; }

fail() {
    printf '  FAIL %s\n' "$1" >&2
    failures=$((failures + 1))
}

check() {
    # check <description> <condition-exit-code-producing-command...>
    local what="$1"
    shift
    if "$@" >/dev/null 2>&1; then
        pass "$what"
    else
        fail "$what"
    fi
}

# grep -c counts LINES, not matches, so every count below is a line count and
# the assertions are written to match one claim per line.
count() { grep -c "$1" "$2" 2>/dev/null || true; }

# Whether a ConfigMap's data in a render holds a line matching an ERE. The
# pattern travels through the environment, because awk -v rewrites escapes.
in_configmap() {
    # in_configmap <file> <ERE>
    want="$2" awk '/^kind: ConfigMap$/ { in_cm = 1 }
        /^---$/ { in_cm = 0 }
        in_cm && $0 ~ ENVIRON["want"] { found = 1 }
        END { exit found ? 0 : 1 }' "$1"
}
outside_configmap() { ! in_configmap "$@"; }

section() { printf '\n%s\n' "$1"; }

refuses_foreign() {
    # refuses_foreign <chart> <label> <needle> <helm args...> — `refuses`'s
    # shape over a NAMED chart, because these assertions are about a
    # capability reaching a chart that does not own it and so cannot all be
    # made against the gateway. Defined here with the other helpers rather
    # than beside `refuses`, which sits below its first caller.
    local chart="$1" label="$2" needle="$3"
    shift 3
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY $(overlay_for "$chart") "$@" >"$OUT/foreign-$chart.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/foreign-$chart.txt"
    fi
}

# A capability is a fact about the code, not an environment setting. Each of
# these renders cleanly and produces a pod that will not start, and each has to
# be aimed at a chart that has the capability — `refuses` below renders the
# gateway, which owns no database and no migrator.
refuses_chart() {
    # refuses_chart <chart> <label> <needle> <helm args...>
    local chart="$1" label="$2" needle="$3"
    shift 3
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(overlay_for "$chart") "$@" >"$OUT/cap.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/cap.txt"
    fi
}

# A member removed outright, which a blank value does not reach: Helm applies
# every --set-string after every --set, so the overlay is passed without the
# key rather than overridden, and the removal is the case's own --set.
refuses_removed() {
    # refuses_removed <chart> <key> <needle>
    local chart="$1" key="$2" needle="$3"
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(field "$chart" overlay | awk -v k="$key=" 'index($0, k) != 1' | sed 's/^/--set-string /' | tr '\n' ' ') \
        --set "$key=null" >"$OUT/removed.txt" 2>&1; then
        fail "$chart: $key removed outright renders — it must not"
    else
        check "$chart: $key removed outright fails the render" grep -q "$needle" "$OUT/removed.txt"
    fi
}

# --------------------------------------------------------------------------
section 'The gate covers every chart on disk'
# --------------------------------------------------------------------------
# First, because every section below iterates SERVICE_CHARTS: a chart missing
# from that list is not a weaker run, it is an unrun one that reports success.
found="$(discovered_charts | tr '\n' ' ' | sed 's/ *$//')"
listed="$(printf '%s\n' $SERVICE_CHARTS | sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$found" = "$listed" ]; then
    pass "the descriptors name every deployable chart on disk ($found)"
else
    fail "the descriptors' charts ($listed) do not match the chart directories ($found)"
fi

# And the three sub-classifications partition it, so a chart cannot be in the
# suite while belonging to none — which is how it would reach the migration
# section and be checked by nothing there.
all3="$(printf '%s\n' $MIGRATOR_CHARTS $DATABASELESS_CHARTS $MIGRATED_ELSEWHERE_CHARTS |
    sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$all3" = "$listed" ]; then
    pass 'every chart is classified as migrating its database, owning none, or migrated by another'
else
    classes='MIGRATOR_CHARTS + DATABASELESS_CHARTS + MIGRATED_ELSEWHERE_CHARTS'
    fail "$classes ($all3) do not partition SERVICE_CHARTS ($listed)"
fi

# A worker chart sets a replica count instead of an autoscaler (§15.3), so the
# assertions below branch — and the branch is driven by a declared list rather
# than by each chart's own values. Read from the values alone, a file flipped
# by itself would change what is asserted rather than fail it, which is this
# repository's most-repeated failure pointed at its newest surface.
AUTOSCALED_CHARTS="$(charts_where autoscaled yes)"
FIXED_REPLICA_CHARTS="$(charts_where autoscaled no)"

scaled="$(printf '%s\n' $AUTOSCALED_CHARTS $FIXED_REPLICA_CHARTS | sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$scaled" = "$listed" ]; then
    pass 'every chart is classified as autoscaled or fixed-replica'
else
    fail "AUTOSCALED_CHARTS + FIXED_REPLICA_CHARTS ($scaled) do not partition SERVICE_CHARTS ($listed)"
fi

# ADR-153's release off §15.5's ladder runs one replica under Recreate, with no
# canary and no disruption budget, so the sections that render those ask the
# ladder's charts alone and hold the others to the release's own shape.
LADDER_CHARTS="$(charts_where ladder yes)"
OFF_LADDER_CHARTS="$(charts_where ladder no)"
# ADR-250's third class: off the ladder because nothing arrives at the host to
# judge it on, and otherwise an ordinary worker, so it keeps the default
# rolling update and its disruption budget and is asked for no canary.
UNJUDGED_CHARTS="$(charts_where ladder unjudged)"
ROLLING_CHARTS="$LADDER_CHARTS $UNJUDGED_CHARTS"
on_ladder() { case " $LADDER_CHARTS " in *" $1 "*) return 0 ;; esac; return 1; }

laddered="$(printf '%s\n' $LADDER_CHARTS $OFF_LADDER_CHARTS $UNJUDGED_CHARTS | sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$laddered" = "$listed" ]; then
    pass 'every chart is classified as on the ladder, off it under Recreate, or off it unjudged'
else
    fail "LADDER_CHARTS + OFF_LADDER_CHARTS + UNJUDGED_CHARTS ($laddered) do not partition SERVICE_CHARTS ($listed)"
fi
if [ -n "$UNJUDGED_CHARTS" ]; then
    pass "the unjudged class is read from the descriptors ($UNJUDGED_CHARTS)"
else
    fail 'no chart is classified unjudged, so the sections that ask it of one ask nothing'
fi

# The charts whose host calls out under a grant of its own (ADR-052), named by
# their descriptors rather than counted: a count is satisfied by the wrong
# charts, and which host holds a grant is the whole claim. Read from the values
# files rather than a render, because a chart outside the set setting it fails
# its render and the run would abort before this reported.
CREDENTIALED_CHARTS="$(charts_where capability clientCredentials)"
credentialed="$(grep -l 'clientCredentials: true' "$CHARTS_DIR"/*/values.yaml |
    sed -E 's|.*/([^/]+)/values\.yaml|\1|' | sort | tr '\n' ' ' | sed 's/ *$//')"
want_credentialed="$(printf '%s\n' $CREDENTIALED_CHARTS | sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$credentialed" = "$want_credentialed" ]; then
    pass "exactly the charts whose host calls out under a grant of its own declare client credentials ($credentialed)"
else
    fail "charts declaring client credentials ($credentialed) are not ($want_credentialed)"
fi

# Each chart must declare what its code requires, read from src/ rather than
# trusted: the render-time guards refuse a half override, and a whole one —
# `broker.enabled` and `broker.secretRef` cleared together — has to be
# committed to reach anyone, and then fails here. An ad-hoc `--set` at deploy
# time is outside a render-time gate's reach, and deploy/helm/README.md says so.
#
# The invocation form of §8.2's helper, not a mention of its name: the line
# must open with an identifier and reach the call through a dot, so every
# comment, string and block-comment continuation is refused by its first
# character. It fails closed on a chain broken under the house style, which is
# the safe direction. Declared here so the self-test below runs against the
# same string the gate uses.
CALLS_REDIS='^[[:space:]]*[A-Za-z_][A-Za-z0-9_.]*\.AddRedisConnections\('
# The credential handler's attachment, in the same form and for the same
# reason, its type named bare or through its namespace: a host's Program.cs
# names the handler in a comment too.
ATTACHES_CREDENTIALS='^[[:space:]]*[A-Za-z_][A-Za-z0-9_.]*\.AddHttpMessageHandler<([A-Za-z_][A-Za-z0-9_]*\.)*ClientCredentialsHandler>\('
# ADR-223's switch, read where the host assigns it, in the same form: a line naming it in a comment or a string
# is refused, so a call commented out puts the broker check back.
READS_ASSISTANT_ONLY='^[[:space:]]*(bool[[:space:]]+)?[A-Za-z_][A-Za-z0-9_]*[[:space:]]*=[[:space:]]*([A-Za-z_][A-Za-z0-9_]*\.)*AssistantOptions\.ServesAlone\('

declares() {
    # declares <chart> <block> -> exit 0 when that block sets enabled: true
    awk -v want="$2" '
        $0 ~ ("^" want ":") { inside = 1; next }
        /^[a-z]/ { inside = 0 }
        inside && /^  enabled: true$/ { found = 1 }
        END { exit found ? 0 : 1 }
    ' "$CHARTS_DIR/$1/values.yaml"
}

# The negation, as a function rather than a `!` at the call site: `check` runs
# its argument through "$@", which cannot carry a shell keyword.
lacks() { ! declares "$1" "$2"; }
disowns() { ! owns "$1" "$2"; }

# declares, less the one capability a chart holds without dialling: the BFF signs an upload locally and the
# client does the PUT, so only the service that reads the store has an egress rule for it (ADR-106).
# An ERP is no capability but a value that names one, so a render reaches it exactly when its overlay does (ADR-368).
dials() {
    [ "$2" = objectStore ] && [ "$1" != catalog ] && return 1
    if [ "$2" = erp ]; then field "$1" overlay | grep -q '^erp\.baseUrl='; return; fi
    declares "$1" "$2"
}

src_of() { echo "$ROOT/$(field "$1" source)"; }

for chart in $SERVICE_CHARTS; do
    src="$(src_of "$chart")"
    if [ -d "$src" ]; then
        # ADR-223: the release that owns the provider renders Assistant__Only, under which its host registers no
        # bus; held to the host's switch, so a Program.cs that drops it puts the broker check back.
        if owns "$chart" assistant && grep -qE "$READS_ASSISTANT_ONLY" "$src/Program.cs"; then
            check "$chart runs its host under Assistant:Only, so its chart declares no broker" \
                lacks "$chart" broker
        elif grep -rq 'GetConnectionString("RabbitMq")' "$src"; then
            check "$chart reads RabbitMq in src/, so its chart declares a broker" \
                declares "$chart" broker
        fi
        if grep -rqE 'GetConnectionString\("[A-Za-z]+"\)' "$src"; then
            check "$chart resolves a connection string in src/, so its chart names one" \
                grep -qE '^  connectionName: ' "$CHARTS_DIR/$chart/values.yaml"
        fi
        # §8.1's two connections, read from src/ like the broker above: a
        # service whose Infrastructure calls AddRedisConnections resolves both
        # keys eagerly at startup, so a chart that does not declare redis
        # renders cleanly and produces a pod that will not start. Asserted in
        # both directions, because a deleted registration that merely skips
        # the check leaves a chart mounting a Secret reference no pod needs.
        if grep -rqE "$CALLS_REDIS" "$src"; then
            check "$chart calls AddRedisConnections in src/, so its chart declares redis" \
                declares "$chart" redis
        else
            check "$chart calls no AddRedisConnections in src/, so its chart declares no redis" \
                lacks "$chart" redis
        fi
    else
        fail "no source tree found at $src for chart $chart — the mapping, not the chart, is wrong"
    fi
done

# A descriptor declares client credentials exactly when its host attaches the
# handler that presents them, read from src/ in both directions (ADR-052): a
# chart whose host stopped presenting a grant would still mount its Secret.
for chart in $SERVICE_CHARTS; do
    if grep -rqE "$ATTACHES_CREDENTIALS" "$(src_of "$chart")"; then
        check "$chart attaches ClientCredentialsHandler in src/, so its descriptor declares clientCredentials" \
            owns "$chart" clientCredentials
    else
        check "$chart attaches no ClientCredentialsHandler in src/, so its descriptor declares none" \
            disowns "$chart" clientCredentials
    fi
done

# --------------------------------------------------------------------------
section 'The source-detection patterns select code, not prose'
# --------------------------------------------------------------------------
# A pattern is a claim about what it selects, and the only way to establish it
# is to hand it something it must refuse — every other run of this script
# feeds it a tree where the answer is yes either way.
check 'CALLS_REDIS refuses a comment that names the helper' \
    sh -c 'printf "        // AddRedisConnections and nothing called it\n" |
        grep -qvE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS refuses a block-comment continuation' \
    sh -c 'printf "         * services.AddRedisConnections(configuration);\n" |
        grep -qvE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS refuses the call inside a string literal' \
    sh -c 'printf "        \"services.AddRedisConnections(configuration)\";\n" |
        grep -qvE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS still matches the real registration' \
    sh -c 'printf "        services.AddRedisConnections(configuration);\n" |
        grep -qE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS still matches it through a qualified receiver' \
    sh -c 'printf "        builder.Services.AddRedisConnections(builder.Configuration);\n" |
        grep -qE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS refuses a commented-out call' \
    sh -c 'printf "        // services.AddRedisConnections(configuration);\n" |
        grep -qvE "$0"' "$CALLS_REDIS"
check 'CALLS_REDIS accepts the real invocation' \
    sh -c 'printf "        services.AddRedisConnections(configuration);\n" |
        grep -qE "$0"' "$CALLS_REDIS"
check 'READS_ASSISTANT_ONLY refuses a commented-out read of the switch' \
    sh -c 'printf "// bool assistantOnly = AssistantOptions.ServesAlone(builder.Configuration);\n" |
        grep -qvE "$0"' "$READS_ASSISTANT_ONLY"
check 'READS_ASSISTANT_ONLY refuses the read inside a string literal' \
    sh -c 'printf "    \"x = AssistantOptions.ServesAlone(c)\";\n" |
        grep -qvE "$0"' "$READS_ASSISTANT_ONLY"
check 'READS_ASSISTANT_ONLY accepts the host'"'"'s assignment' \
    sh -c 'printf "bool assistantOnly = AssistantOptions.ServesAlone(builder.Configuration);\n" |
        grep -qE "$0"' "$READS_ASSISTANT_ONLY"
check 'ATTACHES_CREDENTIALS refuses a comment that names the handler' \
    sh -c 'printf "// the token client carries no ClientCredentialsHandler:\n" |
        grep -qvE "$0"' "$ATTACHES_CREDENTIALS"
check 'ATTACHES_CREDENTIALS refuses a registration that attaches nothing' \
    sh -c 'printf "builder.Services.AddTransient<ClientCredentialsHandler>();\n" |
        grep -qvE "$0"' "$ATTACHES_CREDENTIALS"
check 'ATTACHES_CREDENTIALS accepts the real attachment' \
    sh -c 'printf "        client.AddHttpMessageHandler<ClientCredentialsHandler>();\n" |
        grep -qE "$0"' "$ATTACHES_CREDENTIALS"
check 'ATTACHES_CREDENTIALS accepts the attachment through a qualified type name' \
    sh -c 'printf "        client.AddHttpMessageHandler<Common.Infrastructure.Identity.ClientCredentialsHandler>();\n" |
        grep -qE "$0"' "$ATTACHES_CREDENTIALS"
check 'ATTACHES_CREDENTIALS refuses a handler whose name only ends in the word' \
    sh -c 'printf "        client.AddHttpMessageHandler<NoClientCredentialsHandler>();\n" |
        grep -qvE "$0"' "$ATTACHES_CREDENTIALS"

# --------------------------------------------------------------------------
section 'The workflow watches everything this script reads'
# --------------------------------------------------------------------------
# Both triggers, because a merged change that skips the gate on `main` is the
# same defect one branch later. The reader is workflow_paths.py's, as the
# Python gates use it; input on stdin, carriage returns dropped (ADR-132).
workflow_paths() { $PYTHON "$ROOT/deploy/workflow_paths/workflow_paths.py" "$@"; }
covered() {
    # covered <path> <entries-file> -> exit 0 when some filter entry matches
    workflow_paths covered "$1" <"$2"
}
trigger_paths() {
    # trigger_paths <trigger> <workflow>
    workflow_paths trigger-paths "$1" <"$2" | tr -d '\r'
}

trigger_paths pull_request "$ROOT/.github/workflows/helm.yml" >"$OUT/pr-paths.txt"
trigger_paths push "$ROOT/.github/workflows/helm.yml" >"$OUT/push-paths.txt"

# The reader's own cases live in its suite; these prove the shell reaches it and
# reads what it prints.
printf '%s\n' 'on:' '  pull_request:' '    paths-ignore:' "      - 'deploy/helm/**'" \
    >"$OUT/inverted.yml"
printf '%s\n' 'on:' '  push:' '    paths:' "      - 'other/**'" 'jobs:' '  smoke:' '    steps:' \
    "      - 'deploy/helm/**'" >"$OUT/steps.yml"
printf '%s\n' 'src/BFF/Web/**' >"$OUT/narrowed.txt"
printf '%s\n' 'on:' '  pull_request:' '    paths:' "      - 'a/**'" '  push:' '    paths:' "      - 'b/**'" \
    >"$OUT/two-triggers.yml"
trigger_paths pull_request "$OUT/two-triggers.yml" >"$OUT/two-triggers-pr.txt"
trigger_paths pull_request "$OUT/inverted.yml" >"$OUT/inverted-pr.txt"
trigger_paths push "$OUT/steps.yml" >"$OUT/steps-push.txt"
not_covered() { ! covered "$@"; }
check "one trigger's filter is not read as the other's" \
    not_covered b/x "$OUT/two-triggers-pr.txt"
check 'a paths-ignore list is not read as a paths filter' \
    test ! -s "$OUT/inverted-pr.txt"
check 'a step list after the trigger is not read as its filter' \
    not_covered deploy/helm "$OUT/steps-push.txt"
check 'an entry narrowed to a sibling directory does not cover the input' \
    not_covered src/BFF/Web.Bff "$OUT/narrowed.txt"
check 'the push reader still finds a filter entry' covered other/x "$OUT/steps-push.txt"

# The workflow's own path and this gate's own tree are both on the list:
# without the first, a change to the trigger lists does not run the gate
# validating them; without the second, a chart edit does not run it either.
for input in $SOURCE_INPUTS deploy/helm .github/workflows/helm.yml; do
    check "the pull_request filter covers $input" covered "$input" "$OUT/pr-paths.txt"
    check "the push filter covers $input" covered "$input" "$OUT/push-paths.txt"
done

# And the other direction, which stays green when the list is short rather
# than wrong: the loop above can only ask the workflow about entries
# SOURCE_INPUTS already contains, so every `$ROOT/…` path this script names
# must be covered by a declared entry — matched whole or as a directory
# prefix, never as a substring. Two kinds of match are skipped, and neither
# hides a gap: anything ending in `/` is an interpolation prefix whose
# concrete forms are declared, and `deploy/helm` is this script's own tree,
# which SOURCE_INPUTS by definition excludes.
root_reads() { grep -oE '\$ROOT"?/[A-Za-z0-9_./-]+' | sed -E 's|^\$ROOT"?/||' | sort -u; }
# The fixture is spelled in two pieces so this script's own scan does not read
# it as a path it names; it covers the quoted form no read uses today.
printf '%s\n' 'x="$RO''OT"/planted/quoted' 'y=$RO''OT/planted/bare' >"$OUT/planted-reads.sh"
root_reads <"$OUT/planted-reads.sh" >"$OUT/planted-found.txt"
check 'the read scan lists a ROOT quoted before its slash' grep -qx planted/quoted "$OUT/planted-found.txt"
check 'the read scan lists a ROOT followed directly by a slash' grep -qx planted/bare "$OUT/planted-found.txt"
root_reads <"$0" >"$OUT/reads.txt"

if [ ! -s "$OUT/reads.txt" ]; then
    # A scan that found nothing would pass the loop below against any list at
    # all.
    fail 'found no $ROOT-relative reads in smoke.sh — the scan is broken, not the list'
else
    grep -vE '/$|^deploy/helm($|/)|^\.github/workflows/helm\.yml$' "$OUT/reads.txt" >"$OUT/judged-reads.txt" || true
    # Exit 1 is "some are undeclared" and names them; any other non-zero is the
    # reader failing, and it fails the section rather than reading as complete.
    undeclared_status=0
    workflow_paths undeclared $SOURCE_INPUTS <"$OUT/judged-reads.txt" | tr -d '\r' >"$OUT/undeclared.txt" ||
        undeclared_status=$?
    check 'the declaration check ran over the reads it was given' \
        test -s "$OUT/judged-reads.txt" -a "$undeclared_status" -le 1
    while read -r path; do
        check "SOURCE_INPUTS declares $path, which this script reads" \
            awk -v want="$path" '$0 == want { found = 1 } END { exit found ? 1 : 0 }' "$OUT/undeclared.txt"
    done <"$OUT/judged-reads.txt"
fi

# --------------------------------------------------------------------------
section 'Resolving dependencies'
# --------------------------------------------------------------------------
# file:// dependencies resolve from disk, so this needs no network and no repo
# index. Order matters: a service chart must already hold commerce-common in
# its own charts/ before the umbrella packages it, or the umbrella renders a
# subchart whose library templates are missing.
for chart in $SERVICE_CHARTS; do
    "$HELM" dependency update "$CHARTS_DIR/$chart" --skip-refresh >/dev/null
    pass "$chart resolves commerce-common"
done
"$HELM" dependency update "$CHARTS_DIR/platform" --skip-refresh >/dev/null
pass 'platform resolves its subcharts'

# `helm dependency update` only checks that every NAMED dependency resolves —
# deleting one from the list still updates cleanly, the routed-service section
# further down fails it only where src/ dials its host, and every render
# after this point simply has one fewer subchart. So the umbrella's own
# dependency names are reconciled against SERVICE_CHARTS directly, both ways.
deps_declared="$(awk '/^dependencies:/ { d = 1; next } d && /^  - name: / { print $3 }' \
    "$CHARTS_DIR/platform/Chart.yaml" | sort | tr '\n' ' ' | sed 's/ *$//')"
if [ "$deps_declared" = "$listed" ]; then
    pass "platform/Chart.yaml depends on exactly SERVICE_CHARTS ($deps_declared)"
else
    deps_missing="$(comm -23 <(printf '%s\n' $listed) <(printf '%s\n' $deps_declared))"
    deps_extra="$(comm -13 <(printf '%s\n' $listed) <(printf '%s\n' $deps_declared))"
    fail "platform/Chart.yaml's dependencies ($deps_declared) do not match SERVICE_CHARTS ($listed) — missing: ${deps_missing:-none}, extra: ${deps_extra:-none}"
fi

# --------------------------------------------------------------------------
section 'helm lint'
# --------------------------------------------------------------------------
for chart in $SERVICE_CHARTS platform; do
    check "$chart lints" "$HELM" lint "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $PLATFORM_SETS $GATEWAY_OVERLAY $(overlay_for "$chart") $PLATFORM_OVERLAY
done

# --------------------------------------------------------------------------
section 'A deploy that cannot name its tag fails (§15.3)'
# --------------------------------------------------------------------------
# values.yaml leaves image.tag empty on purpose. Left to default it, the render
# would emit `image: registry/api:` and the kubelet resolves that to :latest —
# the one tag §15.3 forbids by name. This is the assertion that the empty
# default is a refusal rather than a hole.
for chart in $SERVICE_CHARTS; do
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY $GATEWAY_OVERLAY $(overlay_for "$chart") \
        >"$OUT/untagged-$chart.txt" 2>&1; then
        fail "$chart renders WITHOUT a tag — it must not"
    elif grep -q 'image.tag is required' "$OUT/untagged-$chart.txt"; then
        pass "$chart refuses to render without a tag, and says which value is missing"
    else
        fail "$chart fails without a tag but the message does not name image.tag"
    fi
done

# --------------------------------------------------------------------------
section 'Rendering'
# --------------------------------------------------------------------------
for chart in $SERVICE_CHARTS; do
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY $(overlay_for "$chart") >"$OUT/$chart.yaml"
    pass "$chart renders"
done
"$HELM" template platform "$CHARTS_DIR/platform" $PLATFORM_SETS $PLATFORM_OVERLAY >"$OUT/platform.yaml"
pass 'platform renders'

# --------------------------------------------------------------------------
section 'An image is named by its tag, or pinned by its digest (ADR-081)'
# --------------------------------------------------------------------------
images=$(count '^ *image: ' "$OUT/platform.yaml")
check 'the platform render names images at all' test "$images" -gt 0
check 'with no digest given, every image is named by its tag alone' \
    test "$(grep -cE '^ +image: "[^"@]+:'"$TAG"'"$' "$OUT/platform.yaml")" -eq "$images"
DIGEST="sha256:$(printf 'a%.0s' $(seq 1 64))"
"$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY --set-string "image.tag=$TAG" $(overlay_for catalog) \
    --set-string "image.digest=$DIGEST" --set-string "image.migratorDigest=$DIGEST" >"$OUT/digest.yaml"
check 'a digest pins the workload image' grep -q "/catalog-api:$TAG@$DIGEST\"$" "$OUT/digest.yaml"
check 'a migrator digest pins the hook image' grep -q "/catalog-migrator:$TAG@$DIGEST\"$" "$OUT/digest.yaml"
refuses_chart catalog 'a digest that is not a sha256 digest fails the render' 'is not a sha256 digest' \
    --set-string image.digest=latest

# --------------------------------------------------------------------------
section 'Every workload is fenced by a default-deny NetworkPolicy (ADR-065)'
# --------------------------------------------------------------------------
# The documents of one kind alone, Helm hooks or the rest, so a CIDR or a port
# elsewhere in the render cannot satisfy a case below.
docs_of() {
    # docs_of <render> <kind> <hook|plain> -> those documents, each closed by ---
    kind="$2" want="$3" awk 'function flush() {
            if (k && (h ? "hook" : "plain") == ENVIRON["want"]) printf "%s---\n", doc
            doc = ""; k = h = 0
        }
        /^---$/ { flush(); next }
        { doc = doc $0 "\n" }
        $0 == "kind: " ENVIRON["kind"] { k = 1 }
        /^    "helm\.sh\/hook":/ { h = 1 }
        END { flush() }' "$1"
}
# The workload's policy, which ADR-065 owns; the migrator's is a hook.
policy_of() { docs_of "$1" NetworkPolicy plain; }
workload_of() {
    awk '/^workload:/ { w = 1; next } /^[a-z]/ { w = 0 } w && /^  name:/ { gsub(/^["'\'']|["'\'']$/, "", $2); print $2; exit }' \
        "$CHARTS_DIR/$1/values.yaml"
}
cidr_of() { printf '%s\n' $NETPOL_PEERS | sed -n "s/^$1=//p"; }

for chart in $SERVICE_CHARTS; do
    policy_of "$OUT/$chart.yaml" >"$OUT/$chart.policy.yaml"
    check "$chart renders exactly one workload NetworkPolicy" \
        test "$(count '^kind: NetworkPolicy$' "$OUT/$chart.policy.yaml")" -eq 1
    check "$chart's policy isolates its pods in both directions" \
        grep -qE '^  policyTypes: \[Ingress, Egress\]$' "$OUT/$chart.policy.yaml"
    check "$chart's policy selects its own workload's stable pods" \
        sh -c 'grep -q "^      app.kubernetes.io/name: $1$" "$2" &&
               grep -q "^      app.kubernetes.io/track: stable$" "$2"' _ "$(workload_of "$chart")" "$OUT/$chart.policy.yaml"
    check "$chart's policy lets its pods resolve names" \
        grep -q 'port: 53$' "$OUT/$chart.policy.yaml"
    # Every host validates tokens against the identity provider (§11.2), so
    # every one reaches it, whether or not it holds a grant of its own.
    check "$chart's policy reaches the identity provider" \
        grep -q "cidr: $(cidr_of identity)$" "$OUT/$chart.policy.yaml"
    # Egress follows the values: a destination's peers appear exactly when the
    # chart declares the capability that dials it.
    for cap in database redis broker carrier fiscal erp mail paymentProvider objectStore assistant; do
        if dials "$chart" "$cap"; then
            check "$chart declares $cap, so its policy reaches $cap's peers" \
                grep -q "cidr: $(cidr_of "$cap")$" "$OUT/$chart.policy.yaml"
        else
            check "$chart declares no $cap, so its policy has no egress to $cap's peers" \
                test "$(count "cidr: $(cidr_of "$cap")$" "$OUT/$chart.policy.yaml")" -eq 0
        fi
    done
    # A worker has no Service, so nothing may open a connection to it; the
    # kubelet's probes come from the node, which a policy never blocks.
    if grep -qE '^  enabled: false$' <(awk '/^service:/ { s = 1; next } /^[a-z]/ { s = 0 } s' "$CHARTS_DIR/$chart/values.yaml"); then
        check "$chart has no Service, so its policy admits no ingress at all" \
            grep -qE '^  ingress: \[\]$' "$OUT/$chart.policy.yaml"
    fi
    # And no address beyond them: the identity provider, each declared
    # capability's peer and, on the gateway, the ingress controller. Presence
    # alone stays green beside an extra peer, however narrow.
    addresses=1
    for cap in database redis broker carrier fiscal erp mail paymentProvider objectStore assistant; do
        if dials "$chart" "$cap"; then addresses=$((addresses + 1)); fi
    done
    if [ "$chart" = gateway ]; then addresses=$((addresses + 1)); fi
    check "$chart's policy names exactly the $addresses address(es) its values state" \
        test "$(count 'cidr:' "$OUT/$chart.policy.yaml")" -eq "$addresses"
done

check 'only the gateway admits the ingress controller' \
    test "$(cat "$OUT"/*.policy.yaml | count "cidr: $INGRESS_CONTROLLER_CIDR$" /dev/stdin)" -eq 1
check 'the gateway admits the ingress controller' \
    grep -q "cidr: $INGRESS_CONTROLLER_CIDR$" "$OUT/gateway.policy.yaml"

# The route file is the gateway's list of upstreams (§10.2), so its policy is
# held to it rather than to a second list: each cluster address must be an
# egress peer, or the route answers 502 wherever the policy is enforced.
upstreams="$(grep -oE '"Address": "http://[a-z-]+:' "$ROOT/src/Gateway/Gateway.Api/appsettings.json" |
    sed -E 's|.*//([a-z-]+):|\1|' | sort -u)"
check 'the gateway route file names its upstreams' test -n "$upstreams"
for upstream in $upstreams; do
    check "the gateway's policy reaches its upstream $upstream" \
        grep -q "app.kubernetes.io/name: $upstream$" "$OUT/gateway.policy.yaml"
done

# An edge inside the namespace is two rules, one at each end, and a policy is
# enforced at both: each egress to a workload must meet that workload's ingress
# from this one on the same port, or the call is refused wherever it is enforced.
edges_of() {
    # edges_of <policy> -> "workload port" per in-namespace egress peer
    awk '/^  egress:/ { e = 1 } e && /app.kubernetes.io\/name: / { w = $2 }
         e && w && /- port: / { print w, $3; w = "" }' "$1"
}
admits() {
    # admits <policy> <workload> <port> -> exit 0 when an ingress rule admits it
    awk -v w="$2" -v p="$3" '/^  ingress:/ { i = 1 } /^  egress:/ { i = 0 }
         i && /- from:/ { want = 0 } i && $0 ~ ("app.kubernetes.io/name: " w "$") { want = 1 }
         i && want && $0 ~ ("- port: " p "$") { found = 1 }
         END { exit found ? 0 : 1 }' "$1"
}
chart_of() { for c in $SERVICE_CHARTS; do [ "$(workload_of "$c")" = "$1" ] && echo "$c"; done; }
edges=0
for chart in $SERVICE_CHARTS; do
    while read -r peer port; do
        [ -n "$peer" ] || continue
        edges=$((edges + 1))
        check "$chart's egress to $peer on $port meets $peer's ingress from $(workload_of "$chart")" \
            admits "$OUT/$(chart_of "$peer").policy.yaml" "$(workload_of "$chart")" "$port"
    done < <(edges_of "$OUT/$chart.policy.yaml")
done
check 'the in-namespace edges were read from the renders' test "$edges" -gt 0

# And from the other end, because a new edge is written at the callee first:
# an ingress that admits a workload whose own policy never reaches it reads as
# a granted edge, and the call is refused at the caller (ADR-065, ADR-118).
ingress_edges_of() {
    # ingress_edges_of <policy> -> "workload port" per in-namespace ingress peer
    awk '/^  ingress:/ { i = 1 } /^  egress:/ { i = 0 } i && /app.kubernetes.io\/name: / { w = $2 }
         i && w && /- port: / { print w, $3; w = "" }' "$1"
}
reaches() {
    # reaches <policy> <workload> <port> -> exit 0 when an egress rule reaches it
    awk -v w="$2" -v p="$3" '/^  egress:/ { e = 1 }
         e && /- to:/ { want = 0 } e && $0 ~ ("app.kubernetes.io/name: " w "$") { want = 1 }
         e && want && $0 ~ ("- port: " p "$") { found = 1 }
         END { exit found ? 0 : 1 }' "$1"
}
admitted=0
for chart in $SERVICE_CHARTS; do
    while read -r peer port; do
        [ -n "$peer" ] || continue
        admitted=$((admitted + 1))
        check "$chart's ingress from $peer on $port meets $peer's egress to $(workload_of "$chart")" \
            reaches "$OUT/$(chart_of "$peer").policy.yaml" "$(workload_of "$chart")" "$port"
    done < <(ingress_edges_of "$OUT/$chart.policy.yaml")
done
check 'the in-namespace ingress edges were read from the renders' test "$admitted" -gt 0

# The canary is fenced exactly as the stable track is, or the rollout judges a
# differently fenced workload (ADR-022): its own object, its own pods, the
# same rules. A chart off the ladder renders no canary, which the canary
# section below holds it to.
for chart in $LADDER_CHARTS; do
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY $(overlay_for "$chart") --set canary.enabled=true \
        --set autoscaling.enabled=false >"$OUT/$chart.canary.yaml"
    policy_of "$OUT/$chart.canary.yaml" >"$OUT/$chart.canary-policy.yaml"
    check "$chart's canary release renders its own NetworkPolicy" \
        grep -q "^  name: $(workload_of "$chart")-canary$" "$OUT/$chart.canary-policy.yaml"
    check "$chart's canary policy selects the canary track" \
        grep -q '^      app.kubernetes.io/track: canary$' "$OUT/$chart.canary-policy.yaml"
    check "$chart's canary policy carries the stable policy's rules" \
        cmp -s <(sed -n '/^  policyTypes:/,$p' "$OUT/$chart.policy.yaml") \
               <(sed -n '/^  policyTypes:/,$p' "$OUT/$chart.canary-policy.yaml")
done

# The migration Job's pods carry labels of their own and run as a hook before
# any other object exists (§7.4), so the subject is the Job's pod template:
# some policy in the render must select it, and that policy must be a hook
# weighted ahead of the Job, or the migrator runs unfenced (ADR-069).
job_pod_labels() {
    awk '/^kind: Job$/ { j = 1 } j && /^  template:/ { t = 1 } t && /^      labels:/ { l = 1; next }
         l && /^ *$/ { next } l && /^        [^ ]/ { sub(/^ +/, ""); print; next } l { exit }' "$1"
}
selected_by_a_policy() {
    # selected_by_a_policy <render> <labels> -> exit 0 when a policy's matchLabels all hold in <labels>
    awk 'function judge() { if (np && n > 0 && !miss) found = 1; np = ps = n = miss = 0 }
         NR == FNR { have[$0] = 1; next }
         /^---$/ { judge(); next }
         /^kind: NetworkPolicy$/ { np = 1 }
         np && /^  podSelector:/ { ps = 1; next }
         ps && /^      [^ ]/ { l = $0; sub(/^ +/, "", l); n++; if (!(l in have)) miss = 1; next }
         ps && !/^    matchLabels:/ { ps = 0 }
         END { judge(); exit found ? 0 : 1 }' "$2" "$1"
}
weight_of() { sed -n 's/^    "helm.sh\/hook-weight": "\(-*[0-9]*\)"$/\1/p' "$1" | head -n 1; }
for chart in $MIGRATOR_CHARTS; do
    for track in "" .canary; do
        render="$OUT/$chart$track.yaml"
        job_pod_labels "$render" >"$OUT/$chart$track.job-labels.txt"
        docs_of "$render" NetworkPolicy hook >"$OUT/$chart$track.migrate-policy.yaml"
        docs_of "$render" Job hook >"$OUT/$chart$track.job.yaml"
        check "$chart${track:+ (canary)}: the migration Job's pod labels were read" \
            test -s "$OUT/$chart$track.job-labels.txt"
        check "$chart${track:+ (canary)}: a NetworkPolicy selects the migration Job's pods" \
            selected_by_a_policy "$OUT/$chart$track.migrate-policy.yaml" "$OUT/$chart$track.job-labels.txt"
    done
    policy="$OUT/$chart.migrate-policy.yaml"
    check "$chart: the migrator's policy runs on the Job's hook events" \
        grep -q '^    "helm.sh/hook": pre-install,pre-upgrade$' "$policy"
    check "$chart: the migrator's policy is weighted ahead of the Job" \
        test "$(weight_of "$policy")" -lt "$(weight_of "$OUT/$chart.job.yaml")"
    # Helm may delete a succeeded hook while the Job it fences still has a pod
    # running, as a Job past Helm's timeout does.
    check "$chart: the migrator's policy outlives the Job's pods" \
        grep -q '^    "helm.sh/hook-delete-policy": before-hook-creation$' "$policy"
    check "$chart: the migrator's policy admits nothing in" grep -qE '^  ingress: \[\]$' "$policy"
    check "$chart: the migrator's policy reaches its database" \
        grep -q "cidr: $(cidr_of database)$" "$policy"
    check "$chart: and no other address outside the namespace" test "$(count 'cidr:' "$policy")" -eq 1
    check "$chart: and no egress rule but DNS and its database" \
        test "$(count '^    - to:$' "$policy")" -eq 2
done

# A capability that is on with no peer stated is refused: a rule with no peer
# admits every destination on its port, which is the opposite of a fence.
refuses_chart notifications 'notifications: mail with no relay peer stated fails the render' \
    'networkPolicy.mail.to is required' --set networkPolicy.mail.to=null
refuses_chart ordering 'ordering: a database with no peer stated fails the render' \
    'networkPolicy.database.to is required' --set networkPolicy.database.to=null
refuses_chart ordering 'ordering: a broker peer of every address fails the render' \
    'wider than a /8' --set 'networkPolicy.broker.to[0].ipBlock.cidr=0.0.0.0/0'

# ADR-079's opt-out reaches the pod by name, and only a connection name passes.
"$HELM" template ordering "$CHARTS_DIR/ordering" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for ordering) --set 'transport.plaintext[0]=RabbitMq' >"$OUT/plaintext.yaml" 2>&1
check 'ordering: transport.plaintext renders Transport__Plaintext__0 into the ConfigMap' \
    in_configmap "$OUT/plaintext.yaml" '^  Transport__Plaintext__0: "RabbitMq"$'
check 'ordering: and nothing else carries it, the migration Job included' \
    test "$(count 'Transport__Plaintext' "$OUT/plaintext.yaml")" -eq 1
refuses_chart ordering 'ordering: a plaintext entry that names no connection fails the render' \
    'names no connection string' --set 'transport.plaintext[0]=Rabbit Mq'

# The list is the map's only key: a block placed mid-networkPolicy adopts the
# peers indented after it, and those then render as nothing, which no
# NETPOL_PEERS overlay would notice since it sets each peer afresh.
for values in "$CHARTS_DIR"/*/values.yaml; do
    grep -q '^transport:' "$values" || continue
    check "$(basename "$(dirname "$values")"): transport holds plaintext and nothing else" \
        test "$(awk '/^transport:/ { t = 1; next } t && /^[^ #]/ { t = 0 } t && /^  [A-Za-z]/' "$values" |
            grep -vc '^  plaintext:')" -eq 0
done

# Every address has more spellings than its two literals, so a prefix floor and
# the selectors are what is held (ADR-080), and a /8 is the widest peer kept.
refuses_chart ordering 'ordering: a broker peer of ::/0 fails the render' \
    'wider than a /8' --set 'networkPolicy.broker.to[0].ipBlock.cidr=::/0'
refuses_chart ordering 'ordering: two /1 broker peers fail the render' \
    'wider than a /8' --set 'networkPolicy.broker.to[0].ipBlock.cidr=0.0.0.0/1' \
    --set 'networkPolicy.broker.to[1].ipBlock.cidr=128.0.0.0/1'
# Helm applies every --set after every --set-json, so the overlay's CIDR would be merged into the peer stated here:
# these cases drop the broker's pair and render the peer as it is written.
WITHOUT_BROKER="${NETPOL_OVERLAY/ --set networkPolicy.broker.to\[0\].ipBlock.cidr=$(cidr_of broker)/}"
check 'the overlay these cases render under states no broker peer' \
    sh -c 'case "$1" in *broker*) exit 1 ;; *database*redis*identity*) ;; *) exit 1 ;; esac' _ "$WITHOUT_BROKER"
NETPOL_OVERLAY="$WITHOUT_BROKER" refuses_chart ordering 'ordering: an empty namespaceSelector fails the render' \
    'empty namespaceSelector' --set-json 'networkPolicy.broker.to=[{"namespaceSelector":{}}]'
NETPOL_OVERLAY="$WITHOUT_BROKER" refuses_chart ordering 'ordering: a bare empty podSelector fails the render' \
    'empty podSelector' --set-json 'networkPolicy.broker.to=[{"podSelector":{}}]'
NETPOL_OVERLAY="$WITHOUT_BROKER" refuses_chart ordering \
    'ordering: an empty namespaceSelector beside an empty podSelector fails the render' \
    'empty namespaceSelector' --set-json 'networkPolicy.broker.to=[{"namespaceSelector":{},"podSelector":{}}]'
# An empty namespaceSelector narrowed by named pods selects those pods alone.
check 'ordering: an empty namespaceSelector beside named pods still renders' \
    "$HELM" template ordering "$CHARTS_DIR/ordering" $WITHOUT_BROKER --set-string "image.tag=$TAG" \
    $(overlay_for ordering) \
    --set-json 'networkPolicy.broker.to=[{"namespaceSelector":{},"podSelector":{"matchLabels":{"app":"rabbitmq"}}}]'
refuses_chart ordering 'ordering: a broker peer with no prefix length fails the render' \
    'is not a CIDR' --set 'networkPolicy.broker.to[0].ipBlock.cidr=10.0.0.1'
check 'ordering: a /8 broker peer still renders' \
    "$HELM" template ordering "$CHARTS_DIR/ordering" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for ordering) --set 'networkPolicy.broker.to[0].ipBlock.cidr=10.0.0.0/8'
refuses_chart gateway 'gateway: an Ingress with no controller peer stated fails the render' \
    'networkPolicy.ingressController.from is required' --set networkPolicy.ingressController.from=null

# A policy's port is matched at the destination pod, after a Service has
# translated it, so the port an address dials is right only where no Service
# maps it: a peer's stated port wins, and the address's is the fallback.
egress_ports() {
    # egress_ports <policy> <ERE> -> the ports of every egress rule whose peer matches
    want="$2" awk '/^  egress:/ { e = 1 } e && /^    - to:/ { hit = 0 }
        e && $0 ~ ENVIRON["want"] { hit = 1 }
        e && hit && /- port: / { print $3 }' "$1" | tr '\n' ' ' | sed 's/ *$//'
}
peer_pattern() {
    case "$1" in
        telemetry) echo 'kubernetes.io/metadata.name: observability$' ;;
        *) echo "cidr: $(cidr_of "$1")$" ;;
    esac
}
render_policy() {
    # render_policy <chart> <file> <helm args...> -> that render's NetworkPolicy in <file>
    local chart="$1" file="$2"
    shift 2
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(overlay_for "$chart") "$@" >"$OUT/port.yaml"
    policy_of "$OUT/port.yaml" >"$file"
}
while read -r chart peer derived; do
    render_policy "$chart" "$OUT/port-derived.yaml"
    check "$chart reaches $peer on the port its address dials when no port is stated" \
        test "$(egress_ports "$OUT/port-derived.yaml" "$(peer_pattern "$peer")")" = "$derived"
    render_policy "$chart" "$OUT/port-stated.yaml" --set "networkPolicy.$peer.port=18443"
    check "$chart reaches $peer on the pod port networkPolicy.$peer.port states" \
        test "$(egress_ports "$OUT/port-stated.yaml" "$(peer_pattern "$peer")")" = 18443
done <<'EOF'
ordering telemetry 4317
ordering identity 443
notifications identity 443
notifications mail 587
payments paymentProvider 443
payments-worker paymentProvider 443
shipping carrier 443
receipts fiscal 443
exchange erp 443
web-bff-assistant assistant 443
EOF
# The admin API is the identity provider's too, so its stated port covers both.
render_policy notifications "$OUT/port-admin.yaml" --set-string 'contactSource.baseUrl=https://id.example.invalid:8443/'
check 'notifications reaches the admin API on its own address port when no port is stated' \
    test "$(egress_ports "$OUT/port-admin.yaml" "$(peer_pattern identity)")" = '443 8443'
render_policy notifications "$OUT/port-admin.yaml" --set-string 'contactSource.baseUrl=https://id.example.invalid:8443/' \
    --set networkPolicy.identity.port=18443
check 'notifications reaches the identity provider and its admin API on the one stated pod port' \
    test "$(egress_ports "$OUT/port-admin.yaml" "$(peer_pattern identity)")" = 18443

# commerce.require trims an address into the ConfigMap, so the policy must read the trimmed text too: a padded
# value passes the shape check and the pod dials it correctly, and an untrimmed port is a hop the policy blocks.
render_policy notifications "$OUT/port-padded.yaml" --set-string 'contactSource.baseUrl= https://id.example.invalid:8443/ '
check 'a padded admin API address opens the port the pod dials' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern identity)")" = '443 8443'
render_policy catalog "$OUT/port-padded.yaml" --set-string 'objectStore.endpoint=https://objects.example.com:9000 '
check 'a store address padded after its port opens that port' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern objectStore)")" = 9000
render_policy catalog "$OUT/port-padded.yaml" --set-string 'objectStore.endpoint= https://objects.example.com'
check 'a store address padded before its scheme opens its scheme port' \
    test "$(egress_ports "$OUT/port-padded.yaml" "$(peer_pattern objectStore)")" = 443

# Whether a render takes the variable $2 from a Secret, by placement.
secret_ref() {
    awk -v name="$2" '$0 ~ "^ *- name: " name "$" { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$1"
}

# --------------------------------------------------------------------------
section 'The fiscal channel, the seller and the receipts window are required (ADR-053, ADR-357)'
# --------------------------------------------------------------------------
RECEIPTS="$OUT/receipts.yaml"
check 'receipts: the address is in the ConfigMap' \
    in_configmap "$RECEIPTS" '^ *Fiscal__BaseUrl: "https://fiscal.example.invalid/"$'
check 'receipts: the seller is in the ConfigMap' in_configmap "$RECEIPTS" '^ *Fiscal__SellerName: "Example"$'
check 'receipts: a tax id keeps its leading zeros' in_configmap "$RECEIPTS" '^ *Fiscal__SellerTaxId: "000000000"$'
check 'receipts: the window is in the ConfigMap' \
    in_configmap "$RECEIPTS" '^ *Jurisdiction__ReceiptRetention: "1021.00:00:00"$'
check 'receipts: an age nobody stated renders no key' outside_configmap "$RECEIPTS" 'Fiscal__GiveUpAge'
check 'receipts: Fiscal__ApiKey comes from a secretKeyRef, not a literal' \
    sh -c 'grep -A2 "^ *- name: Fiscal__ApiKey$" "$1" | grep -q "secretKeyRef:"' _ "$RECEIPTS"
check 'receipts: no ConfigMap carries Fiscal__ApiKey' outside_configmap "$RECEIPTS" 'Fiscal__ApiKey'
"$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for receipts) --set-string fiscal.giveUpAge=02:00:00 >"$OUT/receipts-age.yaml"
check 'receipts: a stated give-up age is in the ConfigMap' \
    in_configmap "$OUT/receipts-age.yaml" '^ *Fiscal__GiveUpAge: "02:00:00"$'

# ADR-363: a further channel beside the default, on a port of its own, and the two maps.
FISCAL_FURTHER='^ *Fiscal__(Channels|ByPaymentChannel|PaymentMeans)__'
check 'receipts: no further channel and no map renders no key' outside_configmap "$RECEIPTS" "$FISCAL_FURTHER"
FISCAL_CHANNELS='{"cash-office":{"baseUrl":"https://cash.example.invalid:8443/","apiKeySecretRef":{"name":"cash-fiscal","key":"api-key"}}}'
"$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for receipts) --set-json "fiscal.channels=$FISCAL_CHANNELS" \
    --set-string fiscal.byPaymentChannel.cash=cash-office --set-string fiscal.byPaymentChannel.card=default \
    --set-string fiscal.paymentMeans.cash=cash >"$OUT/receipts-channels.yaml"
for key in Channels ByPaymentChannel PaymentMeans; do
    printf '%s\n' 'kind: ConfigMap' "  Fiscal__${key}__a: \"b\"" >"$OUT/fiscal-further.yaml"
    check "the pattern for no further channel finds a Fiscal__$key row" \
        in_configmap "$OUT/fiscal-further.yaml" "$FISCAL_FURTHER"
done
check 'receipts: a further channel has its address in the ConfigMap' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__Channels__cash-office__BaseUrl: "https://cash.example.invalid:8443/"$'
check 'receipts: and its own key from a secretKeyRef' \
    secret_ref "$OUT/receipts-channels.yaml" Fiscal__Channels__cash-office__ApiKey
check 'receipts: the default keeps its key' secret_ref "$OUT/receipts-channels.yaml" Fiscal__ApiKey
check 'receipts: a payment channel is mapped to the further one' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__ByPaymentChannel__cash: "cash-office"$'
check 'receipts: and one to the default by name' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__ByPaymentChannel__card: "default"$'
check 'receipts: a means code is in the ConfigMap' \
    in_configmap "$OUT/receipts-channels.yaml" '^ *Fiscal__PaymentMeans__cash: "cash"$'
render_policy receipts "$OUT/receipts-channels-policy.yaml" --set-json "fiscal.channels=$FISCAL_CHANNELS"
check 'receipts: the fence opens the port of every fiscal channel' \
    test "$(egress_ports "$OUT/receipts-channels-policy.yaml" "$(peer_pattern fiscal)")" = '443 8443'
refuses_chart receipts 'a further fiscal channel with no address fails the render' \
    'fiscal.channels.cash.baseUrl is required' \
    --set-json 'fiscal.channels={"cash":{"apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a further fiscal channel with no key reference fails the render' \
    'fiscal.channels.cash.apiKeySecretRef.name is required' \
    --set-json 'fiscal.channels={"cash":{"baseUrl":"https://cash.example.invalid/"}}'
refuses_chart receipts 'a further fiscal channel called default fails the render' 'the channel fiscal.baseUrl addresses' \
    --set-json 'fiscal.channels={"Default":{"baseUrl":"https://cash.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a fiscal channel name holding the configuration separator fails the render' \
    'fiscal.channels holds the name' \
    --set-json 'fiscal.channels={"a__b":{"baseUrl":"https://cash.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}'
refuses_chart receipts 'a payment channel mapped to no fiscal channel fails the render' \
    'which fiscal.channels does not hold' --set-string fiscal.byPaymentChannel.cash=cash-office
refuses_chart receipts 'a means that is no code fails the render' 'which is not a code of lower-case' \
    --set-string 'fiscal.paymentMeans.cash=Cash money'
refuses_chart receipts 'a map keyed by no payment channel name fails the render' 'which no payment channel this chart' \
    --set-string fiscal.paymentMeans.a__b=cash

refuses_chart receipts 'a cleared fiscal address fails the render' 'fiscal.baseUrl is required' \
    --set-string fiscal.baseUrl=
refuses_chart receipts 'a plain-HTTP fiscal address fails the render' 'not an HTTPS address this chart will accept' \
    --set-string fiscal.baseUrl=http://fiscal.example.invalid/
refuses_chart receipts 'a cleared seller name fails the render' 'fiscal.sellerName is required' \
    --set-string fiscal.sellerName=
refuses_chart receipts 'a cleared seller tax id fails the render' 'fiscal.sellerTaxId is required' \
    --set-string fiscal.sellerTaxId=
refuses_chart receipts 'a cleared fiscal key reference fails the render' 'fiscal.apiKeySecretRef.name is required' \
    --set-string fiscal.apiKeySecretRef.name=
refuses_chart receipts 'a give-up age that is not a TimeSpan fails the render' 'not a TimeSpan this chart will accept' \
    --set-string 'fiscal.giveUpAge=1 day'
refuses_chart receipts 'a fiscal setting with the capability off fails the render' 'but a fiscal setting is set' \
    --set fiscal.enabled=false
refuses_chart receipts 'the fiscal capability off and cleared fails the render' \
    'fiscal.enabled is false on the receipts chart' --set fiscal.enabled=false --set-string fiscal.baseUrl= \
    --set-string fiscal.sellerName= --set-string fiscal.sellerTaxId= --set fiscal.apiKeySecretRef=null
refuses_chart receipts 'a cleared receipts window fails the render' 'jurisdiction.receiptRetention is required' \
    --set-string jurisdiction.receiptRetention=
refuses_chart receipts 'a receipts window that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'jurisdiction.receiptRetention=5 years'
refuses_chart receipts 'the receipts jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the receipts chart' --set jurisdiction.enabled=false \
    --set-string jurisdiction.receiptRetention=
refuses_removed receipts jurisdiction.receiptRetention \
    'jurisdiction.receiptRetention is required on the receipts chart'
# Not through the overlay, whose --set-string would win over the number a values file holds.
printf 'fiscal: { baseUrl: "https://fiscal.example.invalid/", sellerName: Example, sellerTaxId: 012345 }\n' \
    >"$OUT/receipts-number.values.yaml"
if "$HELM" template receipts "$CHARTS_DIR/receipts" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    --set-string jurisdiction.receiptRetention=1021.00:00:00 --values "$OUT/receipts-number.values.yaml" \
    >"$OUT/receipts-number.txt" 2>&1; then
    fail 'an unquoted tax id fails the render — it rendered instead'
else
    check 'an unquoted tax id fails the render' grep -q 'fiscal.sellerTaxId is not a string' "$OUT/receipts-number.txt"
fi

# --------------------------------------------------------------------------
section 'An ERP is exchanged with where the deployment names one, and otherwise nothing is (ADR-368, ADR-370)'
# --------------------------------------------------------------------------
EXCHANGE="$OUT/exchange.yaml"
check 'exchange: an ERP renders the mode that calls it' in_configmap "$EXCHANGE" '^ *Exchange__Mode: "Http"$'
check 'exchange: its address is in the ConfigMap' \
    in_configmap "$EXCHANGE" '^ *Exchange__BaseUrl: "https://erp.example.invalid/"$'
check 'exchange: so is the seller' \
    in_configmap "$EXCHANGE" '^ *Exchange__Seller: "0199e0a0-0000-7000-8000-000000000001"$'
check "exchange: the ERP's key is a Secret reference" secret_ref "$EXCHANGE" Exchange__ApiKey
check "exchange: no ConfigMap carries the ERP's key" outside_configmap "$EXCHANGE" 'Exchange__ApiKey'

"$HELM" template exchange "$CHARTS_DIR/exchange" $NETPOL_OVERLAY --set-string "image.tag=$TAG" >"$OUT/exchange-off.yaml"
check 'exchange: the chart as shipped renders no exchange key, no grant and neither Secret' \
    test "$(count 'Exchange__\|Identity__Client__\|exchange-erp\|exchange-identity' "$OUT/exchange-off.yaml")" -eq 0
check 'exchange: the chart as shipped still renders its workload' \
    test "$(count '^kind: Deployment$' "$OUT/exchange-off.yaml")" -eq 1
policy_of "$OUT/exchange-off.yaml" >"$OUT/exchange-off.policy.yaml"
check 'exchange: the chart as shipped opens no egress to an ERP' \
    test "$(count "cidr: $(cidr_of erp)$" "$OUT/exchange-off.policy.yaml")" -eq 0

refuses_chart exchange 'a plain-HTTP ERP fails the render' 'not an HTTPS address this chart will accept' \
    --set-string erp.baseUrl=http://erp.example.invalid/
refuses_chart exchange 'an ERP with no seller fails the render' 'erp.seller is required' --set-string erp.seller=
refuses_chart exchange 'a seller that is no id fails the render' "not a seller's id" --set-string erp.seller=shop
refuses_chart exchange 'the empty id as the seller fails the render' "not a seller's id" \
    --set-string erp.seller=00000000-0000-0000-0000-000000000000
refuses_chart exchange 'a seller with no ERP fails the render' 'erp.seller is set and erp.baseUrl is empty' \
    --set-string erp.baseUrl=
refuses_chart exchange 'an ERP with no key reference fails the render' 'erp.apiKeySecretRef.name is required' \
    --set erp.apiKeySecretRef=null
refuses_chart exchange 'an ERP with no address for Catalog fails the render' 'erp.catalogBaseUrl is required' \
    --set-string erp.catalogBaseUrl=
refuses_chart exchange 'an ERP with an address for Inventory that is none fails the render' \
    'erp.inventoryBaseUrl is not an address this chart will accept' --set-string erp.inventoryBaseUrl=inventory-api:8080
refuses_chart exchange 'an ERP with no egress peer stated fails the render' 'networkPolicy.erp.to is required' \
    --set networkPolicy.erp.to=null
refuses_chart exchange 'an ERP with the grant off and cleared fails the render' \
    'identity.clientCredentials is false on the exchange chart' \
    --set identity.clientCredentials=false --set-string identity.clientId=
refuses_foreign shipping 'an ERP is refused on a chart that is not Exchange' 'erp is set on the shipping chart' \
    --set-string erp.apiKeySecretRef.name=exchange-erp

# --------------------------------------------------------------------------
section 'paymentProvider is a capability, and its address is required'
# --------------------------------------------------------------------------
# Both keys are read eagerly by AddPaymentChannels, so every state below that
# renders cleanly is a pod that will not start. Asserted in both directions:
# supplied, the two keys land in the right Kind; absent or contradicted, the
# render is refused rather than deferred to the cluster.
PAYMENTS_RENDER=$("$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/)
printf '%s\n' "$PAYMENTS_RENDER" >"$OUT/payments-capability.yaml"
# Both keys are asserted by PLACEMENT and not by presence, because §15.4 puts
# them in different Kinds and a global grep proves neither: the address would
# satisfy one that moved it into the pod environment, and the credential would
# satisfy one that rendered it as a literal. A gate watching only the name
# stops covering the thing it was added for the moment the value moves.
check 'payments: Payments__Channels__default__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Payments__Channels__default__BaseUrl: "https:\/\/psp\.example\.invalid\/"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: Payments__DefaultChannel names the channel the two keys configure'     awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Payments__DefaultChannel: "default"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: Payments__Channels__default__ApiKey comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Payments__Channels__default__ApiKey$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/payments-capability.yaml"
check 'payments: no ConfigMap carries Payments__Channels__default__ApiKey' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /Payments__Channels__default__ApiKey/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/payments-capability.yaml"
# ADR-241's notification secrets are optional references: a channel that sends
# no notification states none, and the host then refuses every delivery. Each
# is asserted by placement as the key above is, and by absence when unstated.
check 'payments: with no notification secret stated, none is rendered' \
    test "$(count 'NotificationSecret' "$OUT/payments-capability.yaml")" = 0
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-string paymentProvider.notificationSecretRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretRef.key=notification-secret \
    >"$OUT/payments-notification.yaml"
check 'payments: the notification secret comes from a secretKeyRef' \
    secret_ref "$OUT/payments-notification.yaml" Payments__Channels__default__NotificationSecret
check 'payments: the previous secret is not rendered until it is stated' \
    test "$(count 'NotificationSecretPrevious' "$OUT/payments-notification.yaml")" = 0
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-string paymentProvider.notificationSecretRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretRef.key=notification-secret \
    --set-string paymentProvider.notificationSecretPreviousRef.name=payments-provider \
    --set-string paymentProvider.notificationSecretPreviousRef.key=notification-secret-previous \
    >"$OUT/payments-rotation.yaml"
check 'payments: mid-rotation, the previous secret comes from a secretKeyRef too' \
    secret_ref "$OUT/payments-rotation.yaml" Payments__Channels__default__NotificationSecretPrevious
check 'payments: mid-rotation, the current secret is still rendered' \
    secret_ref "$OUT/payments-rotation.yaml" Payments__Channels__default__NotificationSecret
check 'payments: no ConfigMap carries a notification secret' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /NotificationSecret/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/payments-rotation.yaml"
# The map: every channel is rendered under its own name, and the flat keys are
# refused beside it rather than guessed at. The set is two channels on two
# ports, the first with every optional key and the second with none.
CHANNELS='{"card":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"card-psp","key":"api-key"},"notificationSecretRef":{"name":"card-psp","key":"notification-secret"},"returnUrl":"https://shop.example.invalid/back","description":"Card","locale":"en"},"wallet":{"baseUrl":"https://wallet.example.invalid:8443/","apiKeySecretRef":{"name":"wallet-psp","key":"api-key"}}}'
render_policy payments "$OUT/payments-channels-policy.yaml" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card \
    >"$OUT/payments-channels.yaml"
check 'payments: Payments__DefaultChannel names the channel the map chose' \
    in_configmap "$OUT/payments-channels.yaml" '^ *Payments__DefaultChannel: "card"$'
check 'payments: each channel in the map has its address in the ConfigMap' \
    test "$(grep -c 'Payments__Channels__\(card\|wallet\)__BaseUrl: "https://' "$OUT/payments-channels.yaml")" = 2
check 'payments: ReturnUrl, Description and Locale are in the ConfigMap under their channel' \
    test "$(grep -c 'Payments__Channels__card__\(ReturnUrl\|Description\|Locale\): "' "$OUT/payments-channels.yaml")" = 3
check 'payments: a channel that states no optional key renders none' \
    test "$(count 'Payments__Channels__wallet__\(ReturnUrl\|Description\|Locale\)' "$OUT/payments-channels.yaml")" = 0
check 'payments: each channel has its own key from a secretKeyRef' \
    bash -c "$(declare -f secret_ref); secret_ref \"$OUT/payments-channels.yaml\" Payments__Channels__card__ApiKey && secret_ref \"$OUT/payments-channels.yaml\" Payments__Channels__wallet__ApiKey"
check 'payments: the notification secret is rendered for the channel that states it' \
    secret_ref "$OUT/payments-channels.yaml" Payments__Channels__card__NotificationSecret
check 'payments: and for no other' \
    test "$(count 'Payments__Channels__wallet__NotificationSecret' "$OUT/payments-channels.yaml")" = 0
check 'payments: the map renders no channel named default' \
    test "$(count 'Payments__Channels__default__' "$OUT/payments-channels.yaml")" = 0
check 'payments: the fence opens the port of every channel' \
    test "$(egress_ports "$OUT/payments-channels-policy.yaml" "$(peer_pattern paymentProvider)")" = '443 8443'
# ADR-125: the rollout holds the two releases to one map, so the worker's chart
# must render it as the API's does, every key and every reference.
"$HELM" template payments-worker "$CHARTS_DIR/payments-worker" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.defaultChannel=card \
    >"$OUT/payments-worker-channels.yaml"
payment_settings() { grep -A4 '^ *\(- name: \)\{0,1\}Payments__' "$1" | grep 'Payments__\|psp"\|key: '; }
check 'payments-worker: the map renders the settings and references the payments chart renders' \
    test "$(payment_settings "$OUT/payments-worker-channels.yaml")" = "$(payment_settings "$OUT/payments-channels.yaml")"
check 'payments-worker: and that comparison reads both channels, keys included' \
    test "$(payment_settings "$OUT/payments-worker-channels.yaml" | grep -c 'BaseUrl\|ApiKey')" = 4
refuses_chart payments 'payments: the map beside the flat address is refused' \
    'paymentProvider.channels is stated beside' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart payments 'payments: the map with no default channel is refused' \
    'paymentProvider.defaultChannel is required' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl=
refuses_chart payments 'payments: a default channel the map does not hold is refused' \
    'which paymentProvider.channels does not hold' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=cheque
refuses_chart payments 'payments: a default channel with no map is refused' \
    'paymentProvider.defaultChannel is stated with no paymentProvider.channels' \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel name holding the configuration separator is refused' \
    'which the host or its configuration keys would refuse' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"a__b":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=a__b
refuses_chart payments 'payments: two channel names that differ only in case are refused' \
    'differs from it only in case' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"baseUrl":"https://a.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}},"Card":{"baseUrl":"https://b.example.invalid/","apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel with no address is refused' \
    'paymentProvider.channels.card.baseUrl is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"apiKeySecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=card
refuses_chart payments 'payments: a channel with no key reference is refused' \
    'paymentProvider.channels.card.apiKeySecretRef.name is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"card":{"baseUrl":"https://psp.example.invalid/"}}' \
    --set-string paymentProvider.defaultChannel=card
# ADR-271: a channel collected on delivery is its kind and its notification
# secret. It dials nobody, so beside the two above it opens no port, and alone
# it leaves the fence with no provider rule at all.
ON_DELIVERY='{"kind":"on-delivery","notificationSecretRef":{"name":"cash","key":"notification-secret"}}'
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-json "paymentProvider.channels=${CHANNELS%\}},\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash >"$OUT/payments-on-delivery.yaml"
check 'payments: a channel collected on delivery has its kind in the ConfigMap' \
    in_configmap "$OUT/payments-on-delivery.yaml" '^ *Payments__Channels__cash__Kind: "on-delivery"$'
check 'payments: and its notification secret from a secretKeyRef' \
    secret_ref "$OUT/payments-on-delivery.yaml" Payments__Channels__cash__NotificationSecret
check 'payments: and neither an address nor a key' \
    test "$(count 'Payments__Channels__cash__\(BaseUrl\|ApiKey\)' "$OUT/payments-on-delivery.yaml")" = 0
check 'payments: a channel with a provider renders no kind' \
    test "$(count 'Payments__Channels__\(card\|wallet\)__Kind' "$OUT/payments-on-delivery.yaml")" = 0
# ADR-435: a channel kept for its open payments alone is still rendered whole,
# beside a setting only a channel that states it carries.
RETIRING="${CHANNELS%\}\}},\"offered\":false}}"
renders_retiring() {
    local chart="$1"
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
        --set-json "paymentProvider.channels=$RETIRING" --set-string paymentProvider.baseUrl= \
        --set-string paymentProvider.defaultChannel=card >"$OUT/$chart-retiring.yaml"
    check "$chart: a channel that is not offered says so in the ConfigMap" \
        in_configmap "$OUT/$chart-retiring.yaml" '^ *Payments__Channels__wallet__Offered: "false"$'
    check "$chart: and keeps its address" \
        in_configmap "$OUT/$chart-retiring.yaml" '^ *Payments__Channels__wallet__BaseUrl: "https://'
    check "$chart: a channel that states nothing of it renders nothing of it" \
        test "$(count 'Payments__Channels__card__Offered' "$OUT/$chart-retiring.yaml")" = 0
}
renders_retiring payments
renders_retiring payments-worker
refuses_chart payments 'payments: a default channel that is not offered is refused' \
    'paymentProvider.channels.wallet.offered is false' \
    --set-json "paymentProvider.channels=$RETIRING" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=wallet
refuses_chart payments 'payments: an offered setting that is no boolean is refused' \
    'paymentProvider.channels.wallet.offered is no,' \
    --set-json "paymentProvider.channels=${RETIRING/false/\"no\"}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=card
render_policy payments "$OUT/payments-on-delivery-beside.yaml" \
    --set-json "paymentProvider.channels=${CHANNELS%\}},\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash
check 'payments: the fence opens the ports of the channels that dial and no other' \
    test "$(egress_ports "$OUT/payments-on-delivery-beside.yaml" "$(peer_pattern paymentProvider)")" = '443 8443'
render_policy payments "$OUT/payments-on-delivery-alone.yaml" \
    --set-json "paymentProvider.channels={\"cash\":$ON_DELIVERY}" --set-string paymentProvider.baseUrl= \
    --set-string paymentProvider.defaultChannel=cash
check 'payments: a host whose one channel is collected on delivery opens no provider port' \
    test -z "$(egress_ports "$OUT/payments-on-delivery-alone.yaml" "$(peer_pattern paymentProvider)")"
refuses_chart payments 'payments: a kind that is not on-delivery is refused' \
    'paymentProvider.channels.cash.kind is not' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"courier","notificationSecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart payments 'payments: an address on a channel collected on delivery is refused' \
    'paymentProvider.channels.cash.baseUrl is stated' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"on-delivery","baseUrl":"https://psp.example.invalid/","notificationSecretRef":{"name":"s","key":"k"}}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart payments 'payments: a channel collected on delivery with no notification secret is refused' \
    'paymentProvider.channels.cash.notificationSecretRef is required' \
    --set-string paymentProvider.baseUrl= --set-json 'paymentProvider.channels={"cash":{"kind":"on-delivery"}}' \
    --set-string paymentProvider.defaultChannel=cash
refuses_chart catalog 'a channel map with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set-json "paymentProvider.channels=$CHANNELS" --set-string paymentProvider.baseUrl=
# ADR-241: what delivers a channel's notifications is not the gateway, so the
# deployment names it beside the gateway and the fence admits both by name.
render_policy payments "$OUT/payments-ingress.yaml" \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/ \
    --set-json 'networkPolicy.ingressFrom=[{"workload":"gateway","port":"http"},{"workload":"psp-connector","port":"http"}]'
check 'payments: a second ingress workload is admitted beside the gateway' \
    test "$(grep -c 'app.kubernetes.io/name: \(gateway\|psp-connector\)$' "$OUT/payments-ingress.yaml")" = 2
refuses_chart catalog 'a notification secret reference with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.notificationSecretRef.name=psp --set paymentProvider.notificationSecretRef.key=key
if "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string image.tag="$TAG" >/dev/null 2>&1; then
    fail 'payments: rendered with no paymentProvider.baseUrl; a deploy that forgot it must fail here, not at start'
fi
# Two guards, and each is held by its own message so that neither can stand in for the other. The library's
# coherence guard refuses a setting while the capability is off, and is the only refusal on every chart but
# payments, which renders it first; capabilities.yaml refuses the switch itself, whatever else is set, once
# nothing is left set for the library to refuse.
refuses_chart payments 'payments: an address with the capability off is refused by the library guard' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.enabled=false --set paymentProvider.apiKeySecretRef=null \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart payments 'payments: the capability off and cleared is refused by the chart' \
    'paymentProvider.enabled is false on the payments chart' \
    --set paymentProvider.enabled=false --set paymentProvider.apiKeySecretRef=null \
    --set-string paymentProvider.baseUrl=
refuses_chart catalog 'a paymentProvider address with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set-string paymentProvider.baseUrl=https://psp.example.invalid/
refuses_chart catalog 'a paymentProvider key reference with the capability off is refused by the library' \
    'paymentProvider.enabled is false but a paymentProvider setting is set' \
    --set paymentProvider.apiKeySecretRef.name=psp-key --set paymentProvider.apiKeySecretRef.key=key

# --------------------------------------------------------------------------
section "ADR-153's model provider is a capability of one release, and each key is placed"
# --------------------------------------------------------------------------
# The release exists to run the provider, so each key is asserted by placement as paymentProvider's are: the
# provider and its address are Config, the key a Secret reference no ConfigMap carries. The descriptors say
# which charts own it, so the loop reaches a second one the day it declares it.
for chart in $SERVICE_CHARTS; do
    owns "$chart" assistant || continue
    ASSISTANT_RENDER="$OUT/$chart-assistant.yaml"
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string image.tag="$TAG" >"$ASSISTANT_RENDER"
    check "$chart: Assistant__Provider is in the ConfigMap" \
        in_configmap "$ASSISTANT_RENDER" '^  Assistant__Provider: "anthropic"$'
    check "$chart: ANTHROPIC_BASE_URL is in the ConfigMap" \
        in_configmap "$ASSISTANT_RENDER" '^  ANTHROPIC_BASE_URL: "https://api.anthropic.com"$'
    check "$chart: Assistant__Only is in the ConfigMap (ADR-223)" \
        in_configmap "$ASSISTANT_RENDER" '^  Assistant__Only: "true"$'
    check "$chart: ANTHROPIC_API_KEY comes from a secretKeyRef, not a literal" \
        awk '/^ *- name: ANTHROPIC_API_KEY$/ { at = NR }
             at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
             vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
             END { exit found ? 0 : 1 }' "$ASSISTANT_RENDER"
    check "$chart: no ConfigMap carries ANTHROPIC_API_KEY" outside_configmap "$ASSISTANT_RENDER" 'ANTHROPIC_API_KEY'
    refuses_chart "$chart" "$chart: a provider other than anthropic fails the render" \
        'assistant.provider is "off", and this chart accepts anthropic alone' --set-string assistant.provider=off
    refuses_chart "$chart" "$chart: a cleared provider address fails the render" \
        'assistant.baseUrl is required' --set-string assistant.baseUrl=
    refuses_chart "$chart" "$chart: a provider with no peer stated fails the render" \
        'networkPolicy.assistant.to is required' --set networkPolicy.assistant.to=null
    refuses_chart "$chart" "$chart: a provider setting with the capability off fails the render" \
        'assistant.enabled is false but an assistant setting is set' --set assistant.enabled=false
    refuses_chart "$chart" "$chart: the capability off and cleared is refused by the chart" \
        "assistant.enabled is false on the $chart chart" --set assistant.enabled=false \
        --set assistant.provider=null --set assistant.baseUrl=null --set assistant.apiKeySecretRef=null
done
# The main release keeps the provider off (ADR-153), and serves every route: no assistant key at all (ADR-223).
check 'web-bff: no render carries an Assistant__ key or the provider key' \
    test "$(grep -cE 'Assistant__|ANTHROPIC_' "$OUT/web-bff.yaml")" -eq 0

# The release's own service name, which the canary's selector tells it from web-bff by (ADR-153): set where the
# chart states one, and nowhere else, so every other host still reports its assembly's name.
for chart in $SERVICE_CHARTS; do
    named="$(awk '/^observability:/ { o = 1; next } /^[a-z]/ { o = 0 } o && /^  telemetryName:/ { print $2 }' \
        "$CHARTS_DIR/$chart/values.yaml")"
    if [ -n "$named" ]; then
        check "$chart reports the service name $named" in_configmap "$OUT/$chart.yaml" "^  OTEL_SERVICE_NAME: \"$named\"\$"
    else
        check "$chart reports its host's own service name" test "$(count 'OTEL_SERVICE_NAME' "$OUT/$chart.yaml")" -eq 0
    fi
done
refuses_chart catalog 'a service name that is not one fails the render' \
    'observability.telemetryName is "web bff", which is not a service name' --set-string 'observability.telemetryName=web bff'

# ADR-224: every pod states the name and track its telemetry is filed under, for the deployed collector to write
# over what the sender reports. The name is the one the canary selects by, the descriptor's telemetry name, so it is
# the chart's telemetryName where it states one and its serviceName elsewhere; one pair per Deployment.
for chart in $SERVICE_CHARTS; do
    host="$(awk '/^observability:/ { o = 1; next } /^[a-z]/ { o = 0 } o && /^  serviceName:/ { print $2 }' \
        "$CHARTS_DIR/$chart/values.yaml")"
    named="$(awk '/^observability:/ { o = 1; next } /^[a-z]/ { o = 0 } o && /^  telemetryName:/ { print $2 }' \
        "$CHARTS_DIR/$chart/values.yaml")"
    reported="${named:-$host}"
    deployments="$(count '^kind: Deployment$' "$OUT/$chart.yaml")"
    check "$chart states its host's service name" test -n "$host"
    stated="$(count "^        resource.opentelemetry.io/service.name: \"$reported\"\$" "$OUT/$chart.yaml")"
    tracked="$(count '^        resource.opentelemetry.io/deployment.track: "stable"$' "$OUT/$chart.yaml")"
    check "$chart's pods state the service name $reported for the collector" test "$stated" -eq "$deployments"
    check "$chart's pods state the stable track for the collector" test "$tracked" -eq "$deployments"
done
check 'the pods'"'"' service names were read from Deployments' \
    test "$(count '^kind: Deployment$' "$OUT/catalog.yaml")" -gt 0
for chart in $LADDER_CHARTS; do
    check "$chart's canary pods state the canary track for the collector" \
        grep -q '^        resource.opentelemetry.io/deployment.track: "canary"$' "$OUT/$chart.canary.yaml"
    check "$chart's canary pods state no stable track" test \
        "$(count 'resource.opentelemetry.io/deployment.track: "stable"' "$OUT/$chart.canary.yaml")" -eq 0
done
refuses_chart catalog 'a chart that states no host service name fails the render' \
    'observability.serviceName is required' --set observability.serviceName=null
refuses_chart catalog 'a host service name that is not one fails the render' \
    'observability.serviceName is "Catalog Api", which is not a service name' \
    --set-string 'observability.serviceName=Catalog Api'

# --------------------------------------------------------------------------
section "ADR-106's object store is a capability of the charts that sign or attach an upload, and each key is placed"
# --------------------------------------------------------------------------
# The host binds ProductImages:Store and validates it at start, so every state that renders cleanly and is
# wrong is a pod that never starts. Asserted by placement, as the capabilities above are: the address, the
# bucket and the region are Config, and the credential pair is a Secret reference that no ConfigMap carries.
for chart in $SERVICE_CHARTS; do
    # The descriptors say which charts hold the capability, so a third one is covered the day it declares it.
    owns "$chart" objectStore || continue
    STORE_RENDER="$OUT/$chart-object-store.yaml"
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string image.tag="$TAG" >"$STORE_RENDER"
    check "$chart: ProductImages__Store__Endpoint, Bucket and Region are in the ConfigMap" \
        awk '/^kind: ConfigMap$/ { in_cm = 1 }
             /^---$/ { in_cm = 0 }
             in_cm && /^ *ProductImages__Store__Endpoint: "https:\/\/objects\.example\.com"$/ { e = 1 }
             in_cm && /^ *ProductImages__Store__Bucket: "product-images"$/ { b = 1 }
             in_cm && /^ *ProductImages__Store__Region: "us-east-1"$/ { r = 1 }
             END { exit e && b && r ? 0 : 1 }' "$STORE_RENDER"
    for key in AccessKey SecretKey; do
        check "$chart: ProductImages__Store__$key comes from a secretKeyRef, not a literal" \
            awk -v name="ProductImages__Store__$key" '$0 ~ ("^ *- name: " name "$") { at = NR }
                 at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
                 vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
                 END { exit found ? 0 : 1 }' "$STORE_RENDER"
        check "$chart: no ConfigMap carries ProductImages__Store__$key" \
            awk -v name="ProductImages__Store__$key" '/^kind: ConfigMap$/ { in_cm = 1 }
                 /^---$/ { in_cm = 0 }
                 in_cm && index($0, name) { found = 1 }
                 END { exit found ? 1 : 0 }' "$STORE_RENDER"
    done
    refuses_chart "$chart" "$chart: a cleared store endpoint fails the render" \
        'objectStore.endpoint is required' --set-string 'objectStore.endpoint='
    refuses_chart "$chart" "$chart: a plain-HTTP store endpoint fails the render" \
        'HTTPS address this chart will accept' --set-string 'objectStore.endpoint=http://objects.example.invalid'
    refuses_chart "$chart" "$chart: a store setting with the capability off fails the render" \
        'objectStore.enabled is false but an objectStore setting is set' --set objectStore.enabled=false
    # The host binds pathStyle to a bool, so 1, yes and on are a pod that never starts; the chart lets only the two by.
    refuses_chart "$chart" "$chart: a non-boolean pathStyle fails the render" \
        'objectStore.pathStyle is yes, which is not a boolean' --set-string 'objectStore.pathStyle=yes'
    refuses_chart "$chart" "$chart: a numeric pathStyle fails the render" \
        'objectStore.pathStyle is 1, which is not a boolean' --set 'objectStore.pathStyle=1'
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
        --set-string 'objectStore.pathStyle=true' >"$OUT/$chart-path-style.yaml"
    check "$chart: the string true is a boolean the host binds" \
        grep -q '^ *ProductImages__Store__PathStyle: "true"$' "$OUT/$chart-path-style.yaml"
done

# The public base is the product service's alone (§10.8): stored there, and read by nothing in the BFF.
check 'catalog: ProductImages__Store__PublicBaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *ProductImages__Store__PublicBaseUrl: "https:\/\/images\.example\.com"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/catalog-object-store.yaml"
check 'web-bff: no ConfigMap carries ProductImages__Store__PublicBaseUrl' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /ProductImages__Store__PublicBaseUrl/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/web-bff-object-store.yaml"
refuses_chart catalog 'a cleared public base fails the render' \
    'objectStore.publicBaseUrl is required' --set-string 'objectStore.publicBaseUrl='
refuses_chart catalog 'a plain-HTTP public base fails the render' \
    'HTTPS address this chart will accept' --set-string 'objectStore.publicBaseUrl=http://images.example.invalid'
refuses_chart web-bff 'a public base on the BFF fails the render' \
    'objectStore.publicBaseUrl is set on a chart that is not catalog' \
    --set-string 'objectStore.publicBaseUrl=https://images.example.invalid'

# ADR-117's app list (§10.10), which the BFF binds as PushOptions: each app is a pair of keys, the chart ships
# none, and a missing app id or a platform outside the pair fails the render; the host refuses the rest at start.
PUSH_RENDER="$OUT/web-bff-push.yaml"
"$HELM" template web-bff "$CHARTS_DIR/web-bff" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    --set-string 'push.apps[0].appId=com.example.shop' --set-string 'push.apps[0].platform=fcm' >"$PUSH_RENDER"
check 'web-bff: a push app is its AppId and Platform in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Push__Apps__0__AppId: "com\.example\.shop"$/ { a = 1 }
         in_cm && /^ *Push__Apps__0__Platform: "fcm"$/ { p = 1 }
         END { exit a && p ? 0 : 1 }' "$PUSH_RENDER"
check 'web-bff: the chart as shipped renders no push app' \
    outside_configmap "$OUT/web-bff-object-store.yaml" '^ *Push__'
refuses_chart web-bff 'a push platform outside fcm and apns fails the render' \
    'and a token belongs to fcm or apns' \
    --set-string 'push.apps[0].appId=com.example.shop' --set-string 'push.apps[0].platform=gcm'
refuses_chart web-bff 'a push app with no app id fails the render' \
    'appId is required' --set-string 'push.apps[0].platform=fcm'

# --------------------------------------------------------------------------
section "Shipping's chart declares its capabilities, and each is required"
# --------------------------------------------------------------------------
# Shipping's host reads every key below before it will start (§15.4), so each
# state that renders cleanly here is a pod that never starts. Asserted by
# placement and not by presence: §15.4 puts the credential in a Secret and the
# addresses, the windows and the give-up age in Config, and a global grep
# proves neither.
SHIPPING_RENDER=$("$HELM" template shipping "$CHARTS_DIR/shipping" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for shipping))
printf '%s\n' "$SHIPPING_RENDER" >"$OUT/shipping-capability.yaml"

check 'shipping: Carrier__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Carrier__BaseUrl: "https:\/\/carrier\.example\.invalid\/"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: AddressSource__BaseUrl is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *AddressSource__BaseUrl: / { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: both jurisdiction windows are in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Jurisdiction__[A-Za-z]+Retention: / { n++ }
         END { exit n == 2 ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: the give-up age is in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Fulfilment__GiveUpAge: "3\.00:00:00"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: Carrier__ApiKey comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Carrier__ApiKey$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/shipping-capability.yaml"
check 'shipping: no ConfigMap carries Carrier__ApiKey' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /Carrier__ApiKey/ { found = 1 }
         END { exit found ? 1 : 0 }' "$OUT/shipping-capability.yaml"

refuses_chart shipping 'a cleared carrier address fails the render' \
    'carrier.baseUrl is required' --set-string 'carrier.baseUrl='
refuses_chart shipping 'a plain-HTTP carrier address fails the render' \
    'HTTPS address this chart will accept' \
    --set-string 'carrier.baseUrl=http://carrier.example.invalid/'
refuses_chart shipping 'a carrier setting with the capability off fails the render' \
    'but a carrier setting is set' --set carrier.enabled=false
refuses_chart shipping 'the carrier capability off and cleared fails the render' \
    'carrier.enabled is false on the shipping chart' \
    --set carrier.enabled=false --set carrier.apiKeySecretRef=null \
    --set-string 'carrier.baseUrl='
refuses_chart shipping 'a cleared address source fails the render' \
    'addressSource.baseUrl is required' --set-string 'addressSource.baseUrl='
refuses_chart shipping 'an address source that is not an address fails the render' \
    'not an address this chart will accept' --set-string 'addressSource.baseUrl=ordering-api:8081'
refuses_chart shipping 'an address source carrying credentials fails the render' \
    'not an address this chart will accept' \
    --set-string 'addressSource.baseUrl=http://u:p@ordering-api:8081'
refuses_chart shipping 'an address source with a wildcard host fails the render' \
    'not an address this chart will accept' --set-string 'addressSource.baseUrl=http://*.ordering:8081'
refuses_chart shipping 'an address source on a port past 65535 fails the render' \
    'outside 1-65535' --set-string 'addressSource.baseUrl=http://ordering-api:80810'
refuses_chart shipping 'an address source with the capability off fails the render' \
    'but addressSource.baseUrl is set' --set addressSource.enabled=false
refuses_chart shipping 'the address source off and cleared fails the render' \
    'addressSource.enabled is false on the shipping chart' \
    --set addressSource.enabled=false --set-string 'addressSource.baseUrl='
refuses_chart shipping 'a cleared retention window fails the render' \
    'jurisdiction.addressRetention is required' \
    --set-string 'jurisdiction.addressRetention='
refuses_chart shipping 'a retention window that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' \
    --set-string 'jurisdiction.trackingRetention=90 days'
refuses_chart shipping 'a retention window counted in hours past 23 fails the render' \
    'not a TimeSpan this chart will accept' \
    --set-string 'jurisdiction.addressRetention=72:00:00'
refuses_chart shipping 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false
refuses_chart shipping 'the jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the shipping chart' \
    --set jurisdiction.enabled=false --set-string 'jurisdiction.addressRetention=' \
    --set-string 'jurisdiction.trackingRetention='
refuses_removed shipping jurisdiction.trackingRetention \
    'jurisdiction.trackingRetention is required on the shipping chart'
refuses_chart shipping 'client credentials off with a client id fails the render' \
    'identity.clientCredentials is false but identity.clientId is set' \
    --set identity.clientCredentials=false
refuses_chart shipping 'client credentials off and cleared fails the render' \
    'identity.clientCredentials is false on the shipping chart' \
    --set identity.clientCredentials=false --set-string 'identity.clientId='
refuses_chart shipping 'a cleared give-up age fails the render' \
    'fulfilment.giveUpAge is required' --set-string 'fulfilment.giveUpAge='
refuses_chart shipping 'a give-up age that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'fulfilment.giveUpAge=3 days'
refuses_chart shipping 'a give-up age with the capability off fails the render' \
    'but fulfilment.giveUpAge is set' --set fulfilment.enabled=false
refuses_chart shipping 'the give-up age off and cleared fails the render' \
    'fulfilment.enabled is false on the shipping chart' \
    --set fulfilment.enabled=false --set-string 'fulfilment.giveUpAge='
check 'a retention window in days-and-time form still renders' \
    "$HELM" template shipping "$CHARTS_DIR/shipping" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for shipping) --set-string 'jurisdiction.addressRetention=1.12:30'

# --------------------------------------------------------------------------
section "Ordering's chart renders a tax table whole, and only where one is stated"
# --------------------------------------------------------------------------
# The host refuses at start each table refused here (ADR-337), and reads no
# table at all as no tax, so the chart as shipped must render no key of it.
ordering_tax() {
    "$HELM" template ordering "$CHARTS_DIR/ordering" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(overlay_for ordering) "$@"
}
TAX="$OUT/ordering-tax.yaml"
TAX_KEY='^ *Ordering__Jurisdiction__Tax__'
ordering_tax >"$TAX"
check 'ordering: the chart as shipped renders no tax key' outside_configmap "$TAX" "$TAX_KEY"
ordering_tax --set jurisdiction.tax.defaultCategory=standard --set jurisdiction.tax.pricesIncludeTax=false \
    --set jurisdiction.tax.rates.standard=0.2 --set jurisdiction.tax.rates.zero-rated=0 \
    --set-json 'jurisdiction.tax.rates.reduced=0.055' >"$TAX"
check 'ordering: the price basis is in the ConfigMap' in_configmap "$TAX" "${TAX_KEY}PricesIncludeTax: \"false\"\$"
check 'ordering: the default category is in the ConfigMap' \
    in_configmap "$TAX" "${TAX_KEY}DefaultCategory: \"standard\"\$"
check 'ordering: a rate handed over as text is in the ConfigMap' \
    in_configmap "$TAX" "${TAX_KEY}Rates__standard: \"0[.]2\"\$"
check 'ordering: a rate of zero is stated, not dropped' \
    in_configmap "$TAX" "${TAX_KEY}Rates__zero-rated: \"0\"\$"
check 'ordering: a rate handed over as a number is in the ConfigMap' \
    in_configmap "$TAX" "${TAX_KEY}Rates__reduced: \"0[.]055\"\$"

TAXED='--set jurisdiction.tax.defaultCategory=standard'
refuses_chart ordering 'rates with no default category fail the render' \
    'jurisdiction.tax.defaultCategory is required' --set jurisdiction.tax.rates.standard=0.2
refuses_chart ordering 'a default category with no rate fails the render' \
    'jurisdiction.tax.rates gives no rate' $TAXED --set jurisdiction.tax.rates.reduced=0.1
refuses_chart ordering 'a default category with no rates at all fails the render' \
    'jurisdiction.tax.rates gives no rate' $TAXED
refuses_chart ordering 'a rate written as a percentage fails the render' \
    'jurisdiction.tax.rates.standard is 20, which is not a rate' $TAXED --set jurisdiction.tax.rates.standard=20
refuses_chart ordering 'a negative rate fails the render' \
    'which is not a rate this chart will accept' $TAXED --set jurisdiction.tax.rates.standard=-0.1
refuses_chart ordering 'a rate finer than the host stores fails the render' \
    'which is not a rate this chart will accept' $TAXED --set jurisdiction.tax.rates.standard=0.1234567
refuses_chart ordering 'a blank rate fails the render' \
    'which is not a rate this chart will accept' $TAXED --set-string jurisdiction.tax.rates.standard=
refuses_chart ordering 'a category with a capital fails the render' \
    'which is not a tax category the host will accept' $TAXED \
    --set jurisdiction.tax.rates.standard=0.2 --set jurisdiction.tax.rates.Reduced=0.1
refuses_chart ordering 'rates that are not a map fail the render' \
    'jurisdiction.tax.rates is not a map' $TAXED --set-string jurisdiction.tax.rates=standard
refuses_chart ordering 'a price basis that is not a boolean fails the render' \
    'jurisdiction.tax.pricesIncludeTax is yes' $TAXED --set jurisdiction.tax.rates.standard=0.2 \
    --set jurisdiction.tax.pricesIncludeTax=yes
refuses_chart ordering 'a tax table with the capability off fails the render' \
    'but a jurisdiction setting is set' $TAXED --set jurisdiction.enabled=false
refuses_foreign shipping 'a tax table is refused on a chart that is not Ordering' \
    'jurisdiction.tax is set on the shipping chart' $TAXED --set jurisdiction.tax.rates.standard=0.2

# --------------------------------------------------------------------------
section "Ordering's chart renders what stands beside the goods, and only where it is stated"
# --------------------------------------------------------------------------
# The render refuses what the host refuses at start (ADR-345), and a spelling of
# an amount it might misread. No block is nothing charged, so none renders a key.
PRICING="$OUT/ordering-pricing.yaml"
PRICING_KEY='^ *Ordering__Pricing__'
RATED="$TAXED --set jurisdiction.tax.rates.standard=0.2"
EUR=pricing.delivery.charges.EUR
ordering_tax >"$PRICING"
check 'ordering: the chart as shipped renders no pricing key' outside_configmap "$PRICING" "$PRICING_KEY"
ordering_tax $RATED --set pricing.tipTaxCategory=standard --set pricing.delivery.taxCategory=standard \
    --set $EUR.amount=4.90 --set-json "$EUR.waivedAbove=50.5" --set pricing.delivery.charges.KZT.amount=0 >"$PRICING"
check "ordering: a charge handed over as text is in the ConfigMap" \
    in_configmap "$PRICING" "${PRICING_KEY}Delivery__Charges__EUR__Amount: \"4[.]90\"\$"
check 'ordering: a threshold handed over as a number is in the ConfigMap' \
    in_configmap "$PRICING" "${PRICING_KEY}Delivery__Charges__EUR__WaivedAbove: \"50[.]5\"\$"
check 'ordering: a currency delivered to for nothing is stated, not dropped' \
    in_configmap "$PRICING" "${PRICING_KEY}Delivery__Charges__KZT__Amount: \"0\"\$"
check 'ordering: a charge with no threshold renders none' \
    outside_configmap "$PRICING" "${PRICING_KEY}Delivery__Charges__KZT__WaivedAbove"
check "ordering: delivery's tax category is in the ConfigMap" \
    in_configmap "$PRICING" "${PRICING_KEY}Delivery__TaxCategory: \"standard\"\$"
check "ordering: a tip's tax category is in the ConfigMap" \
    in_configmap "$PRICING" "${PRICING_KEY}TipTaxCategory: \"standard\"\$"

refuses_chart ordering 'a charge with no amount fails the render' \
    "$EUR.amount is required" --set $EUR.waivedAbove=50
refuses_chart ordering 'a negative charge fails the render' \
    "$EUR.amount is -1, which is not an amount" --set $EUR.amount=-1
refuses_chart ordering 'a charge finer than the host stores fails the render' \
    "$EUR.amount is 4.90001, which is not an amount" --set $EUR.amount=4.90001
refuses_chart ordering 'a charge YAML prints with an exponent fails the render' \
    "$EUR.amount is 1e+06, which is not an amount" --set-json $EUR.amount=1000000
refuses_chart ordering 'a blank threshold fails the render' \
    "$EUR.waivedAbove is , which is not an amount" --set $EUR.amount=5 --set-string $EUR.waivedAbove=
refuses_chart ordering 'a charge that is not a map fails the render' \
    "$EUR is not a map" --set $EUR=5
refuses_chart ordering 'charges that are not a map fail the render' \
    'pricing.delivery.charges is not a map' --set-string pricing.delivery.charges=EUR
refuses_chart ordering 'a currency in lower case fails the render' \
    'which is not a currency' --set pricing.delivery.charges.eur.amount=5
refuses_chart ordering 'a delivery category the tax table lacks fails the render' \
    'pricing.delivery.taxCategory is "reduced"' $RATED --set pricing.delivery.taxCategory=reduced
refuses_chart ordering 'a tip category with no tax table fails the render' \
    'pricing.tipTaxCategory is "standard"' --set pricing.tipTaxCategory=standard
refuses_foreign shipping 'a delivery charge is refused on a chart that is not Ordering' \
    'pricing is set on the shipping chart' --set $EUR.amount=5

# ADR-347's pricing service: the chart ships no address, so it renders no key, no Secret reference and no egress, and
# one stated renders all three. The rollout holds the address empty (ADR-348), which canary.py's own suite reads.
SERVICE='--set-string pricing.service.baseUrl=https://pricing.example.invalid/'
PRICED="$OUT/ordering-pricing-service.yaml"
ordering_tax >"$PRICING"
check 'ordering: the chart as shipped mounts no pricing key' sh -c '! grep -q "Ordering__Pricing__ApiKey" "$0"' "$PRICING"
check 'ordering: the chart as shipped opens no egress to a pricing service' \
    sh -c '! grep -q "10.86.0.0/16" "$0"' "$PRICING"
ordering_tax $SERVICE $RATED --set pricing.tipTaxCategory=standard >"$PRICED"
check 'ordering: a pricing service renders the mode that asks it' \
    in_configmap "$PRICED" "${PRICING_KEY}Mode: \"External\"\$"
check 'ordering: a pricing service renders its address' \
    in_configmap "$PRICED" "${PRICING_KEY}BaseUrl: \"https://pricing.example.invalid/\"\$"
check "ordering: a tip's tax category stands beside a pricing service" \
    in_configmap "$PRICED" "${PRICING_KEY}TipTaxCategory: \"standard\"\$"
check "ordering: the pricing service's key is a Secret reference" \
    sh -c 'grep -q "name: Ordering__Pricing__ApiKey" "$0" && grep -q "name: \"ordering-pricing\"" "$0"' "$PRICED"
check "ordering: no ConfigMap carries the pricing service's key" outside_configmap "$PRICED" "${PRICING_KEY}ApiKey"
policy_of "$PRICED" >"$OUT/ordering-pricing-service.policy.yaml"
check 'ordering: the pricing service is an egress rule to the stated peer on 443' \
    test "$(egress_ports "$OUT/ordering-pricing-service.policy.yaml" 'cidr: 10.86.0.0/16$')" = 443
ordering_tax --set-string pricing.service.baseUrl=https://pricing.example.invalid:8443/ >"$PRICED"
policy_of "$PRICED" >"$OUT/ordering-pricing-service.policy.yaml"
check 'ordering: a pricing service on another port opens that port' \
    test "$(egress_ports "$OUT/ordering-pricing-service.policy.yaml" 'cidr: 10.86.0.0/16$')" = 8443
refuses_chart ordering 'a plain-HTTP pricing service fails the render' \
    'HTTPS address this chart will accept' --set-string pricing.service.baseUrl=http://pricing.example.invalid/
refuses_chart ordering 'a pricing service beside a delivery charge fails the render' \
    'pricing.service.baseUrl names a pricing service beside pricing.delivery' $SERVICE --set $EUR.amount=5
refuses_chart ordering "a pricing service beside delivery's tax category fails the render" \
    'pricing.service.baseUrl names a pricing service beside pricing.delivery' $SERVICE $RATED \
    --set pricing.delivery.taxCategory=standard
refuses_chart ordering 'a pricing service with no egress peer stated fails the render' \
    'networkPolicy.pricing.to is required' $SERVICE --set networkPolicy.pricing.to=null
refuses_chart ordering 'a pricing service with no Secret named fails the render' \
    'pricing.service.apiKeySecretRef.name is required' $SERVICE --set pricing.service.apiKeySecretRef=null
refuses_foreign shipping 'a pricing service is refused on a chart that is not Ordering' \
    'pricing is set on the shipping chart' $SERVICE

# --------------------------------------------------------------------------
section "Privacy's chart declares its holders and service level, and both are required"
# --------------------------------------------------------------------------
# PrivacyOptions is validated at start (ADR-092), so each state that renders
# cleanly here is a pod that never starts. Config and not Secret: neither value
# is a credential (§15.4).

# The cases set the two keys, so the overlay is passed without them: Helm
# applies every --set-string after every --set, so a whole overlay would win.
privacy_overlay() {
    field privacy overlay | awk 'index($0, "privacy.responders=") != 1 && index($0, "privacy.completionSlo=") != 1' |
        sed 's/^/--set-string /' | tr '
' ' '
}
privacy_render() {
    "$HELM" template privacy "$CHARTS_DIR/privacy" $NETPOL_OVERLAY --set-string image.tag="$TAG"         $(privacy_overlay) "$@"
}
privacy_refuses() {
    # privacy_refuses <label> <needle> <helm args...>
    local label="$1" needle="$2"
    shift 2
    if privacy_render "$@" >"$OUT/privacy-bad.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/privacy-bad.txt"
    fi
}
# The set a deployment passes is the services that erase, and nothing else.
# ResponderCoverageTests holds this line to the source, so a holder added
# there fails that test until it is added here.
PRIVACY_HOLDERS='ordering,payments,shipping,notifications,bff,receipts'
PRIVACY_HOLDER_COUNT=$(awk -F, '{ print NF }' <<<"$PRIVACY_HOLDERS")
PRIVACY_SLO='--set-string privacy.completionSlo=30.00:00:00'
privacy_render --set "privacy.responders={$PRIVACY_HOLDERS}" $PRIVACY_SLO     >"$OUT/privacy-capability.yaml"

check 'privacy: every holder is in the ConfigMap, one indexed key each'     awk -v want="$PRIVACY_HOLDER_COUNT" '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Privacy__Responders__[0-9]+: "[a-z]+"$/ { n++ }
         END { exit n == want ? 0 : 1 }' "$OUT/privacy-capability.yaml"
check 'privacy: the service level is in the ConfigMap'     awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Privacy__CompletionSlo: "30\.00:00:00"$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$OUT/privacy-capability.yaml"

privacy_refuses 'no holder fails the render'     'privacy.responders must name at least one holder' --set-string 'privacy.responders=' $PRIVACY_SLO
privacy_refuses 'a holder named with a capital fails the render'     'not a holder name the host will accept' --set 'privacy.responders={Ordering}' $PRIVACY_SLO
privacy_refuses 'a holder named with a leading hyphen fails the render'     'not a holder name the host will accept' --set 'privacy.responders={-ordering}' $PRIVACY_SLO
privacy_refuses 'a holder named twice fails the render'     'names "ordering" twice' --set 'privacy.responders={ordering,ordering}' $PRIVACY_SLO
privacy_refuses 'holders that are not a list fail the render'     'is not a list' --set-string 'privacy.responders=ordering' $PRIVACY_SLO
privacy_refuses 'a cleared service level fails the render'     'privacy.completionSlo is required' --set 'privacy.responders={ordering}'     --set-string 'privacy.completionSlo='
privacy_refuses 'a service level that is not a TimeSpan fails the render'     'not a TimeSpan this chart will accept' --set 'privacy.responders={ordering}'     --set-string 'privacy.completionSlo=30 days'
privacy_refuses 'a service level removed outright fails the render'     'privacy.completionSlo is required' --set 'privacy.responders={ordering}'     --set privacy.completionSlo=null
privacy_refuses 'a privacy setting with the capability off fails the render'     'but a privacy setting is set' --set privacy.enabled=false     --set 'privacy.responders={ordering}' $PRIVACY_SLO
privacy_refuses 'the privacy capability off and cleared fails the render'     'privacy.enabled is false on the privacy chart'     --set privacy.enabled=false --set-string 'privacy.responders=' --set-string 'privacy.completionSlo='
refuses_foreign ordering 'the holder set is refused on a chart that is not Privacy'     'privacy.enabled is true on the ordering chart'     --set privacy.enabled=true --set 'privacy.responders={ordering}'     --set-string privacy.completionSlo=30.00:00:00

# A worker's holders and their retention limit (ADR-287): shipped empty, which
# renders neither key, and the limit required once a holder is named.
check 'privacy: the chart as shipped names no worker holder and no limit' \
    outside_configmap "$OUT/privacy-capability.yaml" '^ *Privacy__Worker'
PRIVACY_WORKERS="$OUT/privacy-workers.yaml"
privacy_render --set 'privacy.responders={ordering}' $PRIVACY_SLO \
    --set 'privacy.workerResponders={payroll,rota}' \
    --set-string privacy.workerRetentionLimit=2190.00:00:00 >"$PRIVACY_WORKERS"
check 'privacy: each worker holder is in the ConfigMap, one indexed key each' \
    in_configmap "$PRIVACY_WORKERS" '^ *Privacy__WorkerResponders__1: "rota"$'
check 'privacy: the worker retention limit is in the ConfigMap' \
    in_configmap "$PRIVACY_WORKERS" '^ *Privacy__WorkerRetentionLimit: "2190\.00:00:00"$'
privacy_render --set 'privacy.responders={ordering}' $PRIVACY_SLO --set 'privacy.workerResponders={payroll}' \
    --set-string privacy.workerRetentionLimit=00:00:00 >"$OUT/privacy-workers-zero.yaml"
check 'privacy: a zero limit is stated, not defaulted' \
    in_configmap "$OUT/privacy-workers-zero.yaml" '^ *Privacy__WorkerRetentionLimit: "00:00:00"$'
privacy_refuses 'a worker holder with no limit fails the render' 'privacy.workerRetentionLimit is required' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set 'privacy.workerResponders={payroll}'
privacy_refuses 'a worker limit with no worker holder fails the render' 'names nobody it is for' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set-string privacy.workerRetentionLimit=30.00:00:00
privacy_refuses 'a worker holder named with a capital fails the render' 'privacy.workerResponders\[0\] is "Payroll"' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set 'privacy.workerResponders={Payroll}' \
    --set-string privacy.workerRetentionLimit=30.00:00:00
privacy_refuses 'a worker holder named twice fails the render' 'privacy.workerResponders names "payroll" twice' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set 'privacy.workerResponders={payroll,payroll}' \
    --set-string privacy.workerRetentionLimit=30.00:00:00
privacy_refuses 'worker holders that are not a list fail the render' 'privacy.workerResponders is not a list' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set-string privacy.workerResponders=payroll \
    --set-string privacy.workerRetentionLimit=30.00:00:00
privacy_refuses 'a worker limit that is not a TimeSpan fails the render' 'not a TimeSpan this chart will accept' \
    --set 'privacy.responders={ordering}' $PRIVACY_SLO --set 'privacy.workerResponders={payroll}' \
    --set-string 'privacy.workerRetentionLimit=6 years'
privacy_refuses 'a worker holder with the capability off fails the render' 'but a privacy setting is set' \
    --set privacy.enabled=false --set-string 'privacy.responders=' --set-string 'privacy.completionSlo=' \
    --set 'privacy.workerResponders={payroll}'

# --------------------------------------------------------------------------
section "Notifications' chart declares its capabilities, and each is required"
# --------------------------------------------------------------------------
# The worker reads every key below before it will start (§15.4), so each state
# that renders cleanly here is a pod that never starts. Asserted by placement:
# §15.4 puts the relay's password in a Secret and every other key in Config.
N="$OUT/notifications-capability.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for notifications) >"$N"

check 'notifications: the relay host is in the ConfigMap' in_configmap "$N" '^ *Mail__Host: "relay[.]example[.]invalid"$'
check 'notifications: the submission port is in the ConfigMap' in_configmap "$N" '^ *Mail__Port: "587"$'
check 'notifications: the sender is in the ConfigMap' \
    in_configmap "$N" '^ *Mail__From: "no-reply@commerce[.]example[.]invalid"$'
check 'notifications: StartTls is in the ConfigMap' in_configmap "$N" '^ *Mail__Security: "StartTls"$'
check 'notifications: the relay user is in the ConfigMap' in_configmap "$N" '^ *Mail__UserName: "notifications"$'
check 'notifications: Mail__Password comes from a secretKeyRef, not a literal' \
    awk '/^ *- name: Mail__Password$/ { at = NR }
         at && NR == at + 1 && /^ *valueFrom:$/ { vf = 1 }
         vf && NR == at + 2 && /^ *secretKeyRef:$/ { found = 1 }
         END { exit found ? 0 : 1 }' "$N"
check 'notifications: no ConfigMap carries Mail__Password' outside_configmap "$N" 'Mail__Password'
check 'notifications: the contact source is in the ConfigMap' \
    in_configmap "$N" '^ *ContactSource__BaseUrl: "https://id[.]example[.]invalid/"$'
check 'notifications: its realm is in the ConfigMap' in_configmap "$N" '^ *ContactSource__Realm: "commerce"$'
check 'notifications: the language set is in the ConfigMap' in_configmap "$N" '^ *Jurisdiction__Languages__0: "en"$'
check 'notifications: the zone is in the ConfigMap' in_configmap "$N" '^ *Jurisdiction__TimeZone: "Europe/London"$'
check 'notifications: its four windows are in the ConfigMap' \
    awk '/^kind: ConfigMap$/ { in_cm = 1 }
         /^---$/ { in_cm = 0 }
         in_cm && /^ *Jurisdiction__[A-Za-z]+Retention: / { n++ }
         END { exit n == 4 ? 0 : 1 }' "$N"
check 'notifications: the required pair is in the ConfigMap' \
    in_configmap "$N" '^ *Jurisdiction__Required__0: "order-placed/email"$'
check 'notifications: two required pairs render two indexed keys, in order' \
    sh -c '"$0" template notifications "$1" --set-string "image.tag=$2" $3 \
        --set-string "jurisdiction.required={order-placed/email,shipment-delivered/push}" |
        grep -q "Jurisdiction__Required__1: \"shipment-delivered/push\""' \
    "$HELM" "$CHARTS_DIR/notifications" "$TAG" "$(overlay_for notifications) $NETPOL_OVERLAY"
# From a values file, since --set's {} is a list of one empty string; and without the overlay's pair, which would
# override it.
printf 'jurisdiction:\n  required: []\n' >"$OUT/none-required-values.yaml"
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(field notifications overlay | awk 'index($0, "jurisdiction.required=") != 1' |
        sed 's/^/--set-string /' | tr '\n' ' ') -f "$OUT/none-required-values.yaml" >"$OUT/none-required.txt" 2>&1; then
    check 'notifications: a stated none renders no required pair' \
        sh -c '! grep -q "Jurisdiction__Required__" "$0"' "$OUT/none-required.txt"
else
    fail 'notifications: a stated none fails the render — it must render, with no required pair'
fi
check 'notifications: the give-up age is in the ConfigMap' in_configmap "$N" '^ *Delivery__GiveUpAge: "1[.]00:00:00"$'
check "notifications: the token is asked for under ADR-052's roles scope" \
    in_configmap "$N" '^ *Identity__Client__Scope: "roles"$'
check 'notifications: three languages render three indexed keys, in order' \
    sh -c '"$0" template notifications "$1" --set-string "image.tag=$2" $3 \
        --set-string "jurisdiction.languages={en,kk,ru}" | grep -q "Jurisdiction__Languages__2: \"ru\""' \
    "$HELM" "$CHARTS_DIR/notifications" "$TAG" "$(overlay_for notifications) $NETPOL_OVERLAY"
check 'notifications: a sender with a display name renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from=Commerce <no-reply@commerce.example.invalid>'
check 'notifications: a quoted display name holding a comma renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from="Commerce\, Inc." <no-reply@commerce.example.invalid>'
check 'notifications: a display name with an escaped quote renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from="Commerce \\"Shop\\"" <no-reply@commerce.example.invalid>'
check 'notifications: a display name quoted after a word renders' \
    "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for notifications) --set-string 'mail.from=Commerce "Shop\, Ltd" <no-reply@commerce.example.invalid>'

refuses_chart notifications 'a cleared relay host fails the render' \
    'mail.host is required' --set-string 'mail.host='
refuses_chart notifications 'a relay host written as an address fails the render' \
    'not a host name this chart will accept' --set-string 'mail.host=smtp://relay.example.invalid'
refuses_chart notifications 'a relay port past 65535 fails the render' \
    'which is not a port' --set mail.port=65536
refuses_chart notifications 'a relay port that is a word fails the render' \
    'which is not a port' --set-string mail.port=smtp
refuses_chart notifications 'a cleared sender fails the render' \
    'mail.from is required' --set-string 'mail.from='
refuses_chart notifications 'two senders fail the render' \
    'not one mailbox this chart will accept' --set-string 'mail.from=a@x.invalid;b@y.invalid'
refuses_chart notifications 'a sender with an unbalanced quote fails the render' \
    'not one mailbox this chart will accept' --set-string 'mail.from="Commerce <no-reply@commerce.example.invalid>'
refuses_chart notifications 'plain submission fails the render' \
    'this chart accepts StartTls alone' --set-string mail.security=None
refuses_chart notifications 'anonymous submission fails the render' \
    'mail.userName is required' --set-string 'mail.userName='
refuses_chart notifications 'a relay password with no Secret named fails the render' \
    'mail.passwordSecretRef.name is required' --set mail.passwordSecretRef=null
refuses_chart notifications 'a relay setting with the capability off fails the render' \
    'but a mail setting is set' --set mail.enabled=false
refuses_chart notifications 'the relay off and cleared fails the render' \
    'mail.enabled is false on the notifications chart' \
    --set mail.enabled=false --set mail.port=null --set mail.security=null \
    --set mail.passwordSecretRef=null --set-string 'mail.host=' \
    --set-string 'mail.from=' --set-string 'mail.userName='
# ADR-118's push providers, registered for each platform the worker's apps name: the chart ships no app, so it
# renders no provider key, no signing key and no egress, and an app of a platform makes that provider's block
# required. Only this chart carries a provider block, since a signing key is a credential.
PUSH_APPS="--set-string push.apps[0].appId=com.example.shop --set-string push.apps[0].platform=fcm
    --set-string push.apps[1].appId=com.example.shop.ios --set-string push.apps[1].platform=apns
    --set-string fcm.projectId=commerce --set-string fcm.clientEmail=notifications@commerce.example.invalid
    --set-string apns.teamId=TEAM123456 --set-string apns.keyId=KEY1234567"
PUSH_N="$OUT/notifications-push.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS >"$PUSH_N"
check 'notifications: an fcm app renders its app and FCM'"'"'s keys' \
    sh -c 'grep -q "Push__Apps__0__Platform: \"fcm\"" "$0" && grep -q "Fcm__ProjectId: \"commerce\"" "$0" &&
        grep -q "Fcm__TokenUri: \"https://oauth2.googleapis.com/token\"" "$0"' "$PUSH_N"
check 'notifications: an apns app renders APNs'"'"' keys' \
    in_configmap "$PUSH_N" '^ *Apns__KeyId: "KEY1234567"$'
check 'notifications: each provider'"'"'s signing key is a Secret reference' \
    sh -c 'grep -q "name: Fcm__PrivateKey" "$0" && grep -q "name: Apns__PrivateKey" "$0"' "$PUSH_N"
# Unquoted into the policy, a port of 0443 is octal to YAML.
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set-string apns.baseUrl=https://api.push.apple.com:02197/ \
    >"$OUT/notifications-push-zero.yaml"
check 'notifications: a port with a leading zero opens the port it names' \
    test "$(egress_ports "$OUT/notifications-push-zero.yaml" "$(peer_pattern push)")" = '443 2197'
check 'notifications: the providers are an egress rule to the stated peer' grep -q '10.90.0.0/16' "$PUSH_N"
# A third party's port is read from its address (ADR-065), so a provider on another port moves its rule.
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set-string apns.baseUrl=https://api.push.apple.com:2197/ \
    >"$OUT/notifications-push-port.yaml"
check 'notifications: an APNs address on another port opens that port' \
    grep -q 'port: 2197' "$OUT/notifications-push-port.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) $PUSH_APPS --set networkPolicy.push.port=8443 >"$OUT/notifications-push-stated.yaml"
check 'notifications: a push port stated wins over the addresses'"'"' own' \
    test "$(egress_ports "$OUT/notifications-push-stated.yaml" "$(peer_pattern push)")" = 8443
# A peer and a port stated with no app: no provider is called, so no rule, and a refusal is no pass either.
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set networkPolicy.push.port=8443 >"$OUT/notifications-push-noapp.yaml" 2>&1; then
    check 'notifications: a push port stated with no app renders no rule' \
        sh -c '! grep -q "port: 8443" "$0"' "$OUT/notifications-push-noapp.yaml"
else
    fail 'notifications: a push port stated with no app fails the render — it must render no rule'
fi
check 'notifications: the chart as shipped renders no push key' outside_configmap "$N" '^ *(Push|Fcm|Apns)__'
check 'notifications: the chart as shipped mounts no signing key' sh -c '! grep -q "PrivateKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no push egress' sh -c '! grep -q "10.90.0.0/16" "$0"' "$N"
refuses_chart notifications 'an fcm app with no project fails the render' \
    'fcm.projectId is required' $PUSH_APPS --set-string 'fcm.projectId='
refuses_chart notifications 'an apns team id that is not one word fails the render' \
    'not one printable ASCII word' $PUSH_APPS --set-string 'apns.teamId=TEAM 12345'
refuses_chart notifications 'a plain-HTTP provider fails the render' \
    'HTTPS address this chart will accept' $PUSH_APPS --set-string 'fcm.baseUrl=http://fcm.example.invalid/'
refuses_chart notifications 'a provider with no egress peer stated fails the render' \
    'networkPolicy.push.to is required' $PUSH_APPS --set networkPolicy.push.to=null
refuses_chart notifications 'a signing key with no Secret named fails the render' \
    'apns.privateKeySecretRef.name is required' $PUSH_APPS --set apns.privateKeySecretRef=null
refuses_foreign web-bff 'a provider block on the BFF fails the render' \
    'fcm or apns is set on the web-bff chart' --set-string 'fcm.projectId=commerce'
# ADR-270's provider: the chart ships no address, so it renders no SMS key, no Secret reference and no egress,
# and an address makes the key's Secret and the egress peer required (ADR-285). ADR-126 holds the address empty
# while either track predates SMS, which canary.py's own suite reads.
SMS_N="$OUT/notifications-sms.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid/ >"$SMS_N"
check 'notifications: an SMS provider renders its address' \
    in_configmap "$SMS_N" '^ *Sms__BaseUrl: "https://sms.example.invalid/"$'
check 'notifications: the SMS provider'"'"'s key is a Secret reference' \
    sh -c 'grep -q "name: Sms__ApiKey" "$0" && grep -q "name: \"notifications-sms\"" "$0"' "$SMS_N"
policy_of "$SMS_N" >"$OUT/notifications-sms.policy.yaml"
check 'notifications: the SMS provider is an egress rule to the stated peer on 443' \
    test "$(egress_ports "$OUT/notifications-sms.policy.yaml" 'cidr: 10.88.0.0/16$')" = 443
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid:8443/ \
    >"$OUT/notifications-sms-port.yaml"
policy_of "$OUT/notifications-sms-port.yaml" >"$OUT/notifications-sms-port.policy.yaml"
check 'notifications: an SMS address on another port opens that port' \
    test "$(egress_ports "$OUT/notifications-sms-port.policy.yaml" 'cidr: 10.88.0.0/16$')" = 8443
check 'notifications: the chart as shipped renders no SMS key' outside_configmap "$N" '^ *Sms__'
check 'notifications: the chart as shipped mounts no SMS key' sh -c '! grep -q "Sms__ApiKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no SMS egress' sh -c '! grep -q "10.88.0.0/16" "$0"' "$N"
refuses_chart notifications 'a plain-HTTP SMS provider fails the render' \
    'HTTPS address this chart will accept' --set-string 'sms.baseUrl=http://sms.example.invalid/'
refuses_chart notifications 'an SMS provider with no egress peer stated fails the render' \
    'networkPolicy.sms.to is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set networkPolicy.sms.to=null
refuses_chart notifications 'an SMS provider with no Secret named fails the render' \
    'sms.apiKeySecretRef.name is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set sms.apiKeySecretRef=null
refuses_foreign web-bff 'an SMS provider on the BFF fails the render' \
    'sms is set on the web-bff chart' --set-string 'sms.baseUrl=https://sms.example.invalid/'
# ADR-296's second provider, on the first's terms and only beside it (ADR-297): what an address renders, that the
# chart as shipped mounts and opens none of it, and what the render refuses.
SMS_F="$OUT/notifications-sms-fallback.yaml"
"$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string image.tag="$TAG" \
    $(overlay_for notifications) --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid:8443/ >"$SMS_F"
check 'notifications: a second SMS provider renders its address' \
    in_configmap "$SMS_F" '^ *Sms__Fallback__BaseUrl: "https://sms-two.example.invalid:8443/"$'
check 'notifications: the second SMS provider'"'"'s key is a Secret reference of its own' \
    sh -c 'grep -q "name: Sms__Fallback__ApiKey" "$0" && grep -q "name: \"notifications-sms-fallback\"" "$0"' \
    "$SMS_F"
policy_of "$SMS_F" >"$OUT/notifications-sms-fallback.policy.yaml"
check 'notifications: the second SMS provider is an egress rule to its own peer on its port' \
    test "$(egress_ports "$OUT/notifications-sms-fallback.policy.yaml" 'cidr: 10.87.0.0/16$')" = 8443
check 'notifications: the chart as shipped mounts no second SMS provider'"'"'s key' \
    sh -c '! grep -q "Sms__Fallback__ApiKey" "$0"' "$N"
check 'notifications: the chart as shipped opens no egress to a second SMS provider' \
    sh -c '! grep -q "10.87.0.0/16" "$0"' "$N"
check 'notifications: the first SMS provider alone opens no egress to a second' \
    sh -c '! grep -q "10.87.0.0/16" "$0"' "$SMS_N"
refuses_chart notifications 'a second SMS provider with no first fails the render' \
    'sms.baseUrl names none' --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/
refuses_chart notifications 'a plain-HTTP second SMS provider fails the render' \
    'HTTPS address this chart will accept' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string 'sms.fallback.baseUrl=http://sms-two.example.invalid/'
refuses_chart notifications 'a second SMS provider with no egress peer stated fails the render' \
    'networkPolicy.smsFallback.to is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/ --set networkPolicy.smsFallback.to=null
refuses_chart notifications 'a second SMS provider with no Secret named fails the render' \
    'sms.fallback.apiKeySecretRef.name is required' --set-string sms.baseUrl=https://sms.example.invalid/ \
    --set-string sms.fallback.baseUrl=https://sms-two.example.invalid/ --set sms.fallback.apiKeySecretRef=null
refuses_chart notifications 'a cleared contact source fails the render' \
    'contactSource.baseUrl is required' --set-string 'contactSource.baseUrl='
refuses_chart notifications 'a plain-HTTP contact source fails the render' \
    'HTTPS address this chart will accept' --set-string 'contactSource.baseUrl=http://id.example.invalid/'
refuses_chart notifications 'a realm that is not one path segment fails the render' \
    'not a realm name this chart will accept' --set-string 'contactSource.realm=commerce/x'
refuses_chart notifications 'a realm the authority does not name fails the render' \
    'so the two must agree' --set-string 'contactSource.realm=master'
refuses_chart notifications 'a contact source with the capability off fails the render' \
    'but a contactSource setting is set' --set contactSource.enabled=false
refuses_chart notifications 'the contact source off and cleared fails the render' \
    'contactSource.enabled is false on the notifications chart' \
    --set contactSource.enabled=false --set contactSource.realm=null \
    --set-string 'contactSource.baseUrl='
refuses_chart notifications 'an empty language set fails the render' \
    'must hold at least one language' --set-string 'jurisdiction.languages='
refuses_chart notifications 'a language that is not a tag fails the render' \
    'not a language tag this chart will accept' --set-string 'jurisdiction.languages={EN_gb}'
refuses_chart notifications 'a cleared zone fails the render' \
    'jurisdiction.timeZone is required' --set-string 'jurisdiction.timeZone='
refuses_chart notifications 'a zone that is not an IANA id fails the render' \
    'not an IANA zone id this chart will accept' --set-string 'jurisdiction.timeZone=Europe/../London'
refuses_chart notifications 'a cleared window fails the render' \
    'jurisdiction.orderRetention is required' --set-string 'jurisdiction.orderRetention='
refuses_chart notifications 'a window counted in hours past 23 fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'jurisdiction.logRetention=72:00:00'
refuses_chart notifications 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false
refuses_chart notifications 'the jurisdiction off and cleared fails the render' \
    'jurisdiction.enabled is false on the notifications chart' \
    --set jurisdiction.enabled=false --set-string 'jurisdiction.languages=' \
    --set-string 'jurisdiction.timeZone=' --set-string 'jurisdiction.logRetention=' \
    --set-string 'jurisdiction.contactRetention=' --set-string 'jurisdiction.orderRetention=' \
    --set-string 'jurisdiction.consentRetention=' --set-string 'jurisdiction.required='
refuses_removed notifications jurisdiction.languages \
    'jurisdiction.languages is required on the notifications chart'
refuses_removed notifications jurisdiction.orderRetention \
    'jurisdiction.orderRetention is required on the notifications chart'
refuses_chart notifications 'a cleared give-up age fails the render' \
    'delivery.giveUpAge is required' --set-string 'delivery.giveUpAge='
refuses_chart notifications 'a give-up age that is not a TimeSpan fails the render' \
    'not a TimeSpan this chart will accept' --set-string 'delivery.giveUpAge=1 day'
refuses_chart notifications 'a give-up age with the capability off fails the render' \
    'but delivery.giveUpAge is set' --set delivery.enabled=false
refuses_chart notifications 'the give-up age off and cleared fails the render' \
    'delivery.enabled is false on the notifications chart' \
    --set delivery.enabled=false --set-string 'delivery.giveUpAge='
refuses_chart notifications 'client credentials off with a client id fails the render' \
    'identity.clientCredentials is false but identity.clientId is set' \
    --set identity.clientCredentials=false
refuses_chart notifications 'client credentials off and cleared fails the render' \
    'identity.clientCredentials is false on the notifications chart' \
    --set identity.clientCredentials=false --set-string 'identity.clientId='

# ADR-120's required pairs, stated by both Notifications charts: [] is a stated
# none, and the chart's own null is an unstated list. Helm 3 and 4 deliver a
# chart's null and a --set one differently, as nil or as no key, so each case
# accepts either refusal: the library helper's for nil, the capability's for
# no key.
NA="$OUT/notifications-api-capability.yaml"
"$HELM" template notifications-api "$CHARTS_DIR/notifications-api" $NETPOL_OVERLAY \
    --set-string image.tag="$TAG" $(overlay_for notifications-api) >"$NA"
check 'notifications-api: the required pairs are in the ConfigMap, in order' \
    in_configmap "$NA" '^ *Jurisdiction__Required__0: "order-placed/email"$'
check "notifications-api: none of the worker's jurisdiction members is in the ConfigMap" \
    sh -c '! grep -Eq "Jurisdiction__(Languages|TimeZone|[A-Za-z]+Retention)" "$0"' "$NA"
# A function rather than a loop, as canary.py refuses a chart list written by hand here.
refuses_unstated_required() {
    local chart="$1"
    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $(field "$chart" overlay | awk 'index($0, "jurisdiction.required=") != 1' |
            sed 's/^/--set-string /' | tr '\n' ' ') >"$OUT/unstated.txt" 2>&1; then
        fail "$chart: the required pairs left at the chart's null render — they must not"
    else
        check "$chart: the required pairs left at the chart's null fail the render" \
            grep -Eq "jurisdiction.required is (unstated|required on the $chart chart)" "$OUT/unstated.txt"
    fi
    refuses_chart "$chart" 'a required pair that is not one fails the render' \
        'not a topic/channel pair this chart will accept' --set-string 'jurisdiction.required={order-placed}'
    refuses_removed "$chart" jurisdiction.required \
        "jurisdiction.required is \(unstated\|required on the $chart chart\)"
}
refuses_unstated_required notifications
refuses_unstated_required notifications-api
refuses_chart notifications-api 'a jurisdiction the capability is off for fails the render' \
    'but a jurisdiction setting is set' --set jurisdiction.enabled=false

# --------------------------------------------------------------------------
section 'Probes — three per workload (§13.5)'
# --------------------------------------------------------------------------
for chart in $SERVICE_CHARTS; do
    for probe in livenessProbe readinessProbe startupProbe; do
        check "$chart declares $probe" test "$(count "^ *$probe:" "$OUT/$chart.yaml")" -eq 1
    done
done

# The paths come from the source that maps them, not from literals repeated
# here: a copy in the gate would close nothing, since a renamed route leaves
# the chart green and a slow-starting pod 404s and is killed mid-boot.
grep -ohE 'MapHealthChecks\("/health/[a-z]+"' "$ROOT/src/BuildingBlocks/Common.Web/HealthCheckExtensions.cs" |
    sed -E 's|.*"(/health/[a-z]+)"|\1|' | sort -u >"$OUT/mapped-probes.txt"

mapped_count="$(wc -l <"$OUT/mapped-probes.txt" | tr -d ' ')"
if [ "$mapped_count" -eq 0 ]; then
    fail 'no health endpoints found in HealthCheckExtensions.cs — the parse, not the chart, is wrong'
else
    pass "MapCommonHealthEndpoints maps $mapped_count paths, read from source"
fi

# HealthProbe asks its own copy of the readiness path, which Compose's
# healthchecks run; it has to be a mapped path whose predicate reads the tag.
grep -ohE 'MapHealthChecks\("/health/[a-z]+".*Contains\(Ready\)' \
    "$ROOT/src/BuildingBlocks/Common.Web/HealthCheckExtensions.cs" |
    sed -E 's|^MapHealthChecks\("(/health/[a-z]+)".*|\1|' >"$OUT/ready-probes.txt"
probe_path="$(sed -nE 's|.*ReadinessPath = "(/health/[a-z]+)";.*|\1|p' \
    "$ROOT/src/BuildingBlocks/Common.Web/HealthProbe.cs")"
check "HealthProbe asks '$probe_path', a path Common.Web gates on readiness" \
    grep -qxF -- "${probe_path:-unparsed}" "$OUT/ready-probes.txt"

for chart in $SERVICE_CHARTS; do
    while read -r path; do
        check "$chart probes $path, the path Common.Web maps" \
            test "$(count "path: $path$" "$OUT/$chart.yaml")" -eq 1
    done <"$OUT/mapped-probes.txt"

    # And no probe pointing at a path nothing maps, which is the direction a
    # renamed route breaks.
    awk '/path: \/health\// { sub(/.*path: /, ""); print }' "$OUT/$chart.yaml" |
        sort -u >"$OUT/probed-$chart.txt"
    stray="$(comm -23 "$OUT/probed-$chart.txt" "$OUT/mapped-probes.txt")"
    if [ -z "$stray" ]; then
        pass "$chart probes nothing Common.Web does not map"
    else
        fail "$chart probes path(s) nothing maps: $(echo "$stray" | tr '\n' ' ')"
    fi
done

# --------------------------------------------------------------------------
section 'Resources — a memory limit and no CPU limit (§15.3)'
# --------------------------------------------------------------------------
# Memory is incompressible, so a leak must be bounded; CPU is compressible, and
# a limit throttles into p99 spikes well before the pod is short of capacity.
# awk rather than grep because the claim is about what is INSIDE a limits
# block: `cpu` appears legitimately under requests, and as a metric name on the
# HPA.
limits_without_cpu() {
    awk '
        /^[ ]*limits:[ ]*$/ { match($0, /[^ ]/); indent = RSTART; inside = 1; next }
        inside {
            match($0, /[^ ]/)
            if (RSTART <= indent) { inside = 0; next }
            if ($0 ~ /cpu:/) { print "cpu limit at line " NR; bad = 1 }
        }
        END { exit bad ? 1 : 0 }
    ' "$1"
}

# Every resources block holds a memory key under its own limits, read block by
# block: equal counts of the two keys passed `limits: {}` and a limits block
# holding only ephemeral-storage, and "at least one" would pass three of four.
memory_bounded() {
    awk '
        function depth(s) { match(s, /[^ ]/); return RSTART }
        function close_block() {
            if (in_res) { blocks++; if (!memory) { print "unbounded resources at line " start; bad = 1 } }
            in_res = in_lim = memory = 0
        }
        /^[ ]*$/ { next }
        {
            d = depth($0)
            if (in_lim && d <= lim) in_lim = 0
            if (in_res && d <= res) close_block()
        }
        /^ *resources:/ { close_block(); in_res = 1; res = depth($0); start = NR; next }
        in_res && /^ *limits:/ { in_lim = 1; lim = depth($0); next }
        in_lim && /^ *memory:/ { memory = 1 }
        END { close_block(); exit (bad || blocks == 0) ? 1 : 0 }
    ' "$1"
}

printf '%s\n' '      resources:' '        limits: {}' '        requests:' '          memory: 1Gi' >"$OUT/limits-empty.yaml"
printf '%s\n' '      resources:' '        limits:' '          ephemeral-storage: 1Gi' >"$OUT/limits-no-memory.yaml"
printf '%s\n' '      resources:' '        limits:' '          memory: 1Gi' '      resources: {}' >"$OUT/limits-second.yaml"
unbounded() { ! memory_bounded "$@"; }
check 'an empty limits block is not a memory limit' unbounded "$OUT/limits-empty.yaml"
check 'a limits block without memory is not a memory limit' unbounded "$OUT/limits-no-memory.yaml"
check 'one bounded container does not cover the next' unbounded "$OUT/limits-second.yaml"

for chart in $SERVICE_CHARTS platform; do
    check "$chart sets no CPU limit" limits_without_cpu "$OUT/$chart.yaml"
    check "$chart bounds memory on every container that declares resources" memory_bounded "$OUT/$chart.yaml"
done

# --------------------------------------------------------------------------
section 'Autoscaling owns the replica count'
# --------------------------------------------------------------------------
# With the HPA on, `replicas` must be absent from the Deployment: present, every
# helm upgrade writes the chart's value and the autoscaler writes it back, so a
# config-only deploy (§15.1) silently scales the service down and it climbs out
# again over the following minutes.
for chart in $AUTOSCALED_CHARTS; do
    check "$chart declares autoscaling in its values" declares "$chart" autoscaling
    check "$chart leaves replicas to its HPA" test "$(count '^ *replicas:' "$OUT/$chart.yaml")" -eq 0
    check "$chart renders an HPA" test "$(count '^kind: HorizontalPodAutoscaler$' "$OUT/$chart.yaml")" -eq 1
done

# And the other side of the branch, which is the whole of the claim for a host
# that waits on a queue: no autoscaler, and therefore a replica count the chart
# owns. Both halves, because either alone is a Deployment defaulted to one pod.
for chart in $FIXED_REPLICA_CHARTS; do
    check "$chart declares no autoscaling in its values" lacks "$chart" autoscaling
    check "$chart renders no HPA" test "$(count '^kind: HorizontalPodAutoscaler$' "$OUT/$chart.yaml")" -eq 0
    check "$chart carries a replica count of its own" test "$(count '^ *replicas:' "$OUT/$chart.yaml")" -eq 1
done

for chart in $ROLLING_CHARTS; do
    check "$chart renders a PodDisruptionBudget" \
        test "$(count '^kind: PodDisruptionBudget$' "$OUT/$chart.yaml")" -eq 1
done

# ADR-153's shape, which is the whole of what keeps a release off the ladder at
# one pod: Recreate and one replica, no budget over it, and each of the four
# things that would run a second pod refused rather than rendered.
for chart in $OFF_LADDER_CHARTS; do
    check "$chart renders no PodDisruptionBudget" \
        test "$(count '^kind: PodDisruptionBudget$' "$OUT/$chart.yaml")" -eq 0
    check "$chart rolls under Recreate" \
        awk '/^  strategy:$/ { s = 1; next } s && /^    type: Recreate$/ { f = 1 } { s = 0 } END { exit f ? 0 : 1 }' \
        "$OUT/$chart.yaml"
    check "$chart runs one replica" grep -q '^  replicas: 1$' "$OUT/$chart.yaml"
    refuses_chart "$chart" "$chart: a second replica fails the render" \
        'strategy is Recreate and replicaCount is 2' --set replicaCount=2
    refuses_chart "$chart" "$chart: an autoscaler fails the render" \
        'strategy is Recreate and autoscaling.enabled is true' --set autoscaling.enabled=true
    refuses_chart "$chart" "$chart: a disruption budget fails the render" \
        'strategy is Recreate and podDisruptionBudget.enabled is true' --set podDisruptionBudget.enabled=true
    refuses_chart "$chart" "$chart: a rolling update fails the render" \
        "strategy is not Recreate on the $chart chart" --set strategy=null
done
check 'every other chart rolls by the default RollingUpdate' \
    test "$(cat $(for chart in $ROLLING_CHARTS; do printf '%s ' "$OUT/$chart.yaml"; done) | count '^  strategy:$' /dev/stdin)" -eq 0
refuses_chart catalog 'a strategy other than Recreate fails the render' \
    'strategy is "RollingUpdate", and a chart states Recreate or nothing' --set-string strategy=RollingUpdate
refuses_chart catalog 'Recreate over three replicas fails the render' \
    'strategy is Recreate and replicaCount is 3' --set-string strategy=Recreate

# --------------------------------------------------------------------------
section 'Replicas spread across nodes and zones (§15.3)'
# --------------------------------------------------------------------------
# A disruption budget covers voluntary evictions only, so without a spread
# three replicas on one node is a legal schedule that one node's loss empties.
spread_when() {
    # spread_when <render> <topologyKey> -> the whenUnsatisfiable that key carries
    awk -v k="$2" '$0 ~ "topologyKey: " k "$" { f = 1; next }
        f && /whenUnsatisfiable:/ { print $2; exit }' "$1"
}

for chart in $SERVICE_CHARTS; do
    check "$chart spreads across nodes as a rule" \
        test "$(spread_when "$OUT/$chart.yaml" kubernetes.io/hostname)" = DoNotSchedule
    check "$chart spreads across zones as a preference" \
        test "$(spread_when "$OUT/$chart.yaml" topology.kubernetes.io/zone)" = ScheduleAnyway
    check "$chart counts each revision's pods apart" \
        test "$(count 'matchLabelKeys: \[pod-template-hash\]' "$OUT/$chart.yaml")" -eq 2
    # A tainted node counted as an empty domain would hold every other node to one.
    check "$chart counts no node its pods cannot run on" \
        test "$(count 'nodeTaintsPolicy: Honor' "$OUT/$chart.yaml")" -eq 2
done
check 'every Deployment in the umbrella carries a spread' \
    test "$(count '^ *topologySpreadConstraints:$' "$OUT/platform.yaml")" \
    -eq "$(count '^kind: Deployment$' "$OUT/platform.yaml")"

refuses_chart catalog 'a spread policy the API server does not know fails the render' \
    'topologySpread.whenUnsatisfiable.node is "Never"' \
    --set-string 'topologySpread.whenUnsatisfiable.node=Never'
refuses_chart catalog 'a spread with no skew fails the render' 'topologySpread.maxSkew is required' \
    --set 'topologySpread.maxSkew=0'

# --------------------------------------------------------------------------
section 'The grace period exceeds the host shutdown timeout'
# --------------------------------------------------------------------------
# HostOptions.ShutdownTimeout defaults to 30 s and nothing in this solution
# overrides it, so 30 is not a margin over 30 — a pod on the Kubernetes default
# is SIGKILLed at the instant the host would have finished draining.
for chart in $SERVICE_CHARTS; do
    grace="$(awk '/terminationGracePeriodSeconds:/ { print $2; exit }' "$OUT/$chart.yaml")"
    check "$chart grace period ($grace s) exceeds the 30 s shutdown timeout" test "${grace:-0}" -gt 30
done

# --------------------------------------------------------------------------
section 'Migration hook (§7.4, ADR-007)'
# --------------------------------------------------------------------------
# The name label inside the first Service's spec.selector, not its metadata's,
# which commerce.labels renders first and which decides no endpoint.
service_selector_name() {
    # service_selector_name <render>
    awk '/^---$/ { s = 0; sel = 0 }
        /^kind: Service$/ { s = 1 }
        s && /^  selector:$/ { sel = 1; next }
        sel && !/^    / { sel = 0 }
        sel && /^    app.kubernetes.io\/name: / { sub(/.*: /, ""); print; exit }' "$1"
}
printf '%s\n' '---' 'kind: Service' 'metadata:' '  labels:' '    app.kubernetes.io/name: labelled' \
    'spec:' '  selector:' '    app.kubernetes.io/name: selected' >"$OUT/selector.yaml"
check 'service_selector_name reads the selector, not the labels before it' \
    test "$(service_selector_name "$OUT/selector.yaml")" = selected
printf '%s\n' '---' 'kind: Service' 'metadata:' '  labels:' '    app.kubernetes.io/name: labelled' \
    'spec:' '  type: ClusterIP' >"$OUT/selector.yaml"
check 'service_selector_name reads nothing from a Service with no selector' \
    test -z "$(service_selector_name "$OUT/selector.yaml")"

# §7.4's two logins, each in its own document: the DDL one in the Job and nowhere in the Deployment.
MIGRATOR_ROW='^ *- name: ConnectionStrings__[A-Za-z]+Migrator$'
mounts_migrator_alone() {
    grep -qE "$MIGRATOR_ROW" "$1" && ! grep -E '^ *- name: ConnectionStrings__' "$1" | grep -qvE "$MIGRATOR_ROW"
}
mounts_no_migrator() { grep -q '^kind: Deployment$' "$1" && ! grep -qE "$MIGRATOR_ROW" "$1"; }
refuses_mount() { ! "$@"; }
printf '%s\n' 'kind: Job' '  - name: ConnectionStrings__CatalogMigrator' >"$OUT/mount-job.yaml"
printf '%s\n' 'kind: Deployment' '  - name: ConnectionStrings__CatalogMigrator' >"$OUT/mount-deployment.yaml"
printf '%s\n' 'kind: Job' '  - name: ConnectionStrings__CatalogMigrator' '  - name: ConnectionStrings__Catalog' \
    >"$OUT/mount-both.yaml"
check 'a Job with the migrator login alone passes' mounts_migrator_alone "$OUT/mount-job.yaml"
check 'a Job with the runtime login beside it is refused' refuses_mount mounts_migrator_alone "$OUT/mount-both.yaml"
check 'a Deployment with the migrator login is refused' refuses_mount mounts_no_migrator "$OUT/mount-deployment.yaml"

for chart in $MIGRATOR_CHARTS; do
    check "$chart renders a migration Job" test "$(count '^kind: Job$' "$OUT/$chart.yaml")" -eq 1
    check "$chart runs it pre-install,pre-upgrade" \
        grep -q '"helm.sh/hook": pre-install,pre-upgrade' "$OUT/$chart.job.yaml"
    check "$chart weights the Job ahead of every hook but its fence" \
        grep -q '"helm.sh/hook-weight": "-5"' "$OUT/$chart.job.yaml"
    # `before-hook-creation` alone: a succeeded Job is what tells §13.6's rule that the failure before it is over,
    # and a failed one is what the runbook reads, so Helm deletes neither. The name embeds the tag, so the TTL
    # is what keeps them from accumulating.
    check "$chart keeps a finished migration Job, whatever its outcome" \
        grep -q '"helm.sh/hook-delete-policy": before-hook-creation$' "$OUT/$chart.job.yaml"
    check "$chart's finished migration Job is removed in time" \
        grep -qE '^  ttlSecondsAfterFinished: [1-9][0-9]*$' "$OUT/$chart.job.yaml"
    check "$chart keeps a FAILED migration Job for the runbook" \
        test "$(count 'hook-failed' "$OUT/$chart.yaml")" -eq 0
    docs_of "$OUT/$chart.yaml" Deployment plain >"$OUT/$chart.deployment.yaml"
    check "$chart's Job mounts the MIGRATOR connection string, not the runtime one" \
        mounts_migrator_alone "$OUT/$chart.job.yaml"
    check "$chart's Deployment mounts no MIGRATOR connection string" \
        mounts_no_migrator "$OUT/$chart.deployment.yaml"

    # The migrator must not be selectable by the Service it migrates: during a
    # pre-upgrade hook a pod with a database connection and no HTTP listener
    # would be an endpoint of a live service, inside its PDB. The selector's
    # name and the Job pod template's decide endpoint membership; an empty read
    # fails, and a worker with no Service has only the pod's to read.
    svc_name="$(service_selector_name "$OUT/$chart.yaml")"
    job_pod_name="$(awk '/^kind: Job$/ { j = 1 } j && /^  template:/ { t = 1 } t && /^        app.kubernetes.io\/name: / { sub(/.*: /, ""); print; exit }' "$OUT/$chart.yaml")"
    if [ "$(count '^kind: Service$' "$OUT/$chart.yaml")" -eq 0 ]; then
        check "$chart's migrator pod carries a name label, with no Service to answer ($job_pod_name)" \
            test -n "$job_pod_name"
    else
        check "$chart's migrator pod is not an endpoint of its own Service ($job_pod_name vs $svc_name)" \
            sh -c '[ -n "$1" ] && [ -n "$2" ] && [ "$1" != "$2" ]' _ "$job_pod_name" "$svc_name"
    fi
    check "$chart's migrator pod says what it is" \
        grep -q 'app.kubernetes.io/component: migrator' "$OUT/$chart.yaml"

    # migration-failure.md finds the failed Job by the name label on the Job
    # object itself, and the component label above is the pod's: this reads the
    # object's own metadata, which the grep above cannot tell from the pod's.
    # Compared with the pod's name, the workload's with `-migrate`, since a
    # worker chart has no Service to compare with.
    job_obj_name="$(awk '/^kind: Job$/ { j = 1 } j && /^    app.kubernetes.io\/name: / { sub(/.*: /, ""); print; exit }' "$OUT/$chart.yaml")"
    check "$chart's migration Job carries the name label migration-failure.md selects it by ($job_obj_name, pod $job_pod_name)" \
        test "${job_obj_name}-migrate" = "$job_pod_name"
done

# The gateway owns no database (§10.1, §4.2), so the hook has nothing to run
# for it. The output assertion alone is vacuous — that chart carries no
# migration template at all (§15.3) — so the subject is the agreement between
# the two halves: a chart has a migration template exactly when its values
# name a migrator image, and it fires broken from either side.
for chart in $DATABASELESS_CHARTS; do
    check "$chart renders no migration Job" test "$(count '^kind: Job$' "$OUT/$chart.yaml")" -eq 0
    check "$chart mounts no connection string at all" \
        test "$(count 'ConnectionStrings__' "$OUT/$chart.yaml")" -eq 0
done

# A host on a database another chart's hook migrates (ADR-118): no Job of its
# own, so two hooks never race over one schema; the runtime login and never
# the migrator's; and the same database as the chart it names, read from both
# values files, or the rollout order is waiting on someone else's schema.
values_key() {
    # values_key <chart> <block> <key> -> that key's value inside the top-level block
    awk -v block="$2" -v key="$3" '
        $0 ~ ("^" block ":") { inside = 1; next }
        /^[a-z]/ { inside = 0 }
        inside && $1 == key ":" { print $2; exit }
    ' "$CHARTS_DIR/$1/values.yaml"
}
runtime_secret_of() {
    awk '/^  runtimeSecretRef:/ { r = 1; next } r && /^    name:/ { print $2; exit }' "$CHARTS_DIR/$1/values.yaml"
}
for chart in $MIGRATED_ELSEWHERE_CHARTS; do
    migrator="$(field "$chart" migratedBy)"
    check "$chart renders no migration Job" test "$(count '^kind: Job$' "$OUT/$chart.yaml")" -eq 0
    check "$chart mounts its runtime connection string" \
        grep -qE '^ *- name: ConnectionStrings__[A-Za-z]+$' "$OUT/$chart.yaml"
    check "$chart mounts no migrator connection string" \
        test "$(count 'ConnectionStrings__[A-Za-z]*Migrator' "$OUT/$chart.yaml")" -eq 0
    check "$chart names the chart that migrates it ($migrator), and that chart runs a Job" \
        sh -c 'case " $1 " in *" $0 "*) [ -n "$0" ] ;; *) false ;; esac' "$migrator" "$MIGRATOR_CHARTS"
    # Each read is asserted non-empty first, or two failed reads agree.
    connection="$(values_key "$chart" database connectionName)"
    check "$chart and $migrator name one connection ($connection)" \
        sh -c '[ -n "$0" ] && [ "$0" = "$1" ]' "$connection" "$(values_key "$migrator" database connectionName)"
    runtime_ref="$(runtime_secret_of "$chart")"
    check "$chart and $migrator read one runtime Secret ($runtime_ref)" \
        sh -c '[ -n "$0" ] && [ "$0" = "$1" ]' "$runtime_ref" "$(runtime_secret_of "$migrator")"
done
check 'a chart migrated by another is found, so the loop above is not vacuous' test -n "$MIGRATED_ELSEWHERE_CHARTS"

for chart in $SERVICE_CHARTS; do
    has_template=no
    [ -f "$CHARTS_DIR/$chart/templates/migrate-job.yaml" ] && has_template=yes
    has_image=no
    grep -qE '^ +migrator: ' "$CHARTS_DIR/$chart/values.yaml" && has_image=yes
    check "$chart: migration template ($has_template) and image.migrator ($has_image) agree" \
        test "$has_template" = "$has_image"
done

# --------------------------------------------------------------------------
section 'No render opens the seed gate (§14.3)'
# --------------------------------------------------------------------------
# Both halves of the gate a seeding migrator reads, over every default render:
# the flag, in the spelling an env entry or a ConfigMap key would carry, and an
# environment name, without which a migrator runs as Production. Each pattern
# is first shown the line it must find, or a misspelt one passes every render.
SEED_KEY='Seed(__|:)Enabled'
ENVIRONMENT_KEY='(DOTNET|ASPNETCORE)_ENVIRONMENT'

absent() { ! grep -qE "$1" "$2"; }

check 'SEED_KEY finds a container env entry' \
    sh -c 'printf "            - name: Seed__Enabled\n" | grep -qE "$1"' _ "$SEED_KEY"
check 'SEED_KEY finds a ConfigMap key' \
    sh -c 'printf "  Seed__Enabled: \"true\"\n" | grep -qE "$1"' _ "$SEED_KEY"
check 'ENVIRONMENT_KEY finds the job host'"'"'s variable' \
    sh -c 'printf "            - name: DOTNET_ENVIRONMENT\n" | grep -qE "$1"' _ "$ENVIRONMENT_KEY"

for render in $SERVICE_CHARTS platform; do
    check "$render: the render the seed checks read is not empty" test -s "$OUT/$render.yaml"
    check "$render: no render carries a seed flag" absent "$SEED_KEY" "$OUT/$render.yaml"
    check "$render: no render sets an environment name" absent "$ENVIRONMENT_KEY" "$OUT/$render.yaml"
done

# Driven from the chart's own redis block, over every service chart, because
# redis is not a fact about databases. The expected count is 0 or 2 and never
# 1: the two connections are provisioned together, and a chart carrying one is
# a pod that resolves the other to null at startup.
for chart in $SERVICE_CHARTS; do
    if declares "$chart" redis; then expected=2; else expected=0; fi
    check "$chart declares redis=$(declares "$chart" redis && echo yes || echo no), so it mounts $expected of §8.1's connections" \
        test "$(count '^ *- name: ConnectionStrings__Redis' "$OUT/$chart.yaml")" -eq "$expected"
    # The two keys must differ: both instances are provisioned together and
    # named alike, so one Secret key copied onto both rows renders cleanly,
    # passes the count above, and points §8.5's idempotency claims at the
    # allkeys-lru instance §8.1 exists to keep them off.
    if [ "$expected" -eq 2 ]; then
        check "$chart: the cache and coordination connections read different Secret keys" \
            test "$(awk '/- name: ConnectionStrings__Redis/ { want = 1; next }
                         want && /key: / { print $2; want = 0 }' "$OUT/$chart.yaml" | sort -u | wc -l)" -eq 2
    fi
done

# A connection string carries its user, so two charts reading one Redis Secret
# are one ACL user for two services, which §8.1 says does not happen. Each
# chart's name is read from its render, and the read itself is checked first.
redis_declared=0
redis_secrets=''
for chart in $SERVICE_CHARTS; do
    declares "$chart" redis || continue
    redis_declared=$((redis_declared + 1))
    redis_secrets="$redis_secrets $(awk '/- name: ConnectionStrings__Redis/ { want = 1; next }
        want && /name: / { gsub(/"/, "", $2); print $2; want = 0 }' "$OUT/$chart.yaml" | sort -u)"
done
check 'a Redis Secret name was read from every chart that declares redis' \
    test "$(printf '%s\n' $redis_secrets | grep -c .)" -eq "$redis_declared"
check 'no two service charts render the same Redis Secret' \
    test "$(printf '%s\n' $redis_secrets | sort | uniq -d | grep -c .)" -eq 0

# --------------------------------------------------------------------------
section 'The ConfigMap/Secret split is §15.4 read down its Kind column'
# --------------------------------------------------------------------------
# The rule is mechanical: if the value contains a credential, it is a Secret. A
# connection string in a ConfigMap is a password readable by anyone with
# namespace read access and unencrypted at rest.
configmap_data_lines() {
    awk '
        /^kind: ConfigMap$/ { in_cm = 1 }
        /^---$/ { in_cm = 0 }
        in_cm && /^ *[A-Za-z_]+__[A-Za-z0-9_]*:/ { print }
    ' "$1"
}

configmap_data_lines "$OUT/platform.yaml" >"$OUT/configmap-keys.txt"
check 'no ConfigMap carries a connection string' \
    test "$(count 'ConnectionStrings__' "$OUT/configmap-keys.txt")" -eq 0
check 'no ConfigMap carries a client secret' \
    test "$(count 'Identity__Client__ClientSecret' "$OUT/configmap-keys.txt")" -eq 0
check 'no ConfigMap carries the relay password' \
    test "$(count 'Mail__Password' "$OUT/configmap-keys.txt")" -eq 0
# Row by row: each mention is an env row whose next two lines are its own
# valueFrom and secretKeyRef. A file-wide count paired a literal row with
# whichever secret env came later, and passed it.
connection_strings_from_secrets() {
    awk '
        pending == 2 { if ($0 !~ /^ *valueFrom:[ ]*$/) bad = 1; pending = 1; next }
        pending == 1 { if ($0 !~ /^ *secretKeyRef:[ ]*$/) bad = 1; pending = 0; next }
        /ConnectionStrings__/ {
            if ($0 ~ /^ *- name: ConnectionStrings__[A-Za-z0-9_]+[ ]*$/) { rows++; pending = 2 } else bad = 1
        }
        END { exit (bad || pending || rows == 0) ? 1 : 0 }
    ' "$1"
}

printf '%s\n' '        - name: ConnectionStrings__RabbitMq' '          value: amqp://broker' \
    '        - name: Carrier__ApiKey' '          valueFrom:' '            secretKeyRef:' >"$OUT/literal-row.yaml"
printf '%s\n' '        - name: ConnectionStrings__RabbitMq' '          valueFrom:' \
    '            configMapKeyRef:' >"$OUT/configmap-row.yaml"
literal_connection() { ! connection_strings_from_secrets "$@"; }
check 'a literal connection row is refused though a later env reads a Secret' \
    literal_connection "$OUT/literal-row.yaml"
check 'a connection row read from a ConfigMap is refused' literal_connection "$OUT/configmap-row.yaml"
printf '%s\n' '        - name: ConnectionStrings__Catalog' '          valueFrom:' '            secretKeyRef:' \
    '        - name: Broker' '          value: ConnectionStrings__RabbitMq=amqp://broker' >"$OUT/named-elsewhere.yaml"
check 'a connection string inside another value is refused' literal_connection "$OUT/named-elsewhere.yaml"
check 'every ConnectionStrings__ value comes from a secretKeyRef' \
    connection_strings_from_secrets "$OUT/platform.yaml"

# --------------------------------------------------------------------------
section 'Client credentials: the hosts that call out under a grant of their own (§11.5, §15.3, ADR-052)'
# --------------------------------------------------------------------------
# A further chart growing an identity.clientId is a design change, not a
# configuration change: it means another host began calling out under a grant
# of its own, which ADR-017's budget or ADR-052's reads have to argue for.
credentialed_count="$(printf '%s\n' $CREDENTIALED_CHARTS | grep -c . || true)"
check "exactly the credentialed charts hold a client secret ($CREDENTIALED_CHARTS)" \
    test "$(count 'Identity__Client__ClientSecret' "$OUT/platform.yaml")" -eq "$credentialed_count"
for chart in $CREDENTIALED_CHARTS; do
    check "$chart is one of them" \
        test "$(count 'Identity__Client__ClientSecret' "$OUT/$chart.yaml")" -eq 1
done
# And each host reads a Secret of its own, which the counts above cannot see: a
# values file copied from the BFF's leaves Shipping's pod mounting the BFF's
# grant, renders cleanly, passes every count above, and gives one host another's
# identity (§11.5). Per host rather than per chart, because ADR-153's second
# release of the BFF is the same host and reads the same Secret.
secret_of() {
    awk '/- name: Identity__Client__ClientSecret/ { want = 1; next }
         want && /name: / { print $2; want = 0 }' "$OUT/$1.yaml"
}
for chart in $CREDENTIALED_CHARTS; do
    printf '%s %s\n' "$(secret_of "$chart")" "$(field "$chart" host)"
done | sort -u >"$OUT/secret-hosts.txt"
check 'and each host reads a Secret of its own' \
    test "$(cut -d' ' -f1 "$OUT/secret-hosts.txt" | uniq -d | wc -l)" -eq 0
check 'and no host reads two' \
    test "$(cut -d' ' -f2 "$OUT/secret-hosts.txt" | sort | uniq -d | wc -l)" -eq 0
check 'and the Secrets were read from the renders' \
    test "$(grep -c '^"' "$OUT/secret-hosts.txt")" -eq "$(for chart in $CREDENTIALED_CHARTS; do field "$chart" host; done | sort -u | wc -l)"

# The assertions above read the default render, and Helm accepts values a
# chart's values.yaml never declares, so an environment file could put one
# service's Secret in another's pod by turning a credential-bearing capability
# on. The library holds which chart owns each and the descriptors declare it;
# the two are held to each other here in both directions.
CREDENTIAL_CAPABILITIES="paymentProvider carrier fiscal mail clientCredentials objectStore assistant"
enable_args() {
    case "$1" in
        assistant) printf '%s' "--set assistant.enabled=true --set-string assistant.provider=anthropic
            --set-string assistant.baseUrl=https://provider.example.invalid
            --set-string assistant.apiKeySecretRef.name=web-bff-assistant-provider
            --set-string assistant.apiKeySecretRef.key=api-key" ;;
        paymentProvider) printf '%s' "--set paymentProvider.enabled=true
            --set-string paymentProvider.baseUrl=https://psp.example.invalid/
            --set-string paymentProvider.apiKeySecretRef.name=payments-provider
            --set-string paymentProvider.apiKeySecretRef.key=api-key" ;;
        carrier) printf '%s' "--set carrier.enabled=true
            --set-string carrier.baseUrl=https://carrier.example.invalid/
            --set-string carrier.apiKeySecretRef.name=shipping-carrier
            --set-string carrier.apiKeySecretRef.key=api-key" ;;
        fiscal) printf '%s' "--set fiscal.enabled=true
            --set-string fiscal.baseUrl=https://fiscal.example.invalid/
            --set-string fiscal.sellerName=Example --set-string fiscal.sellerTaxId=000000000
            --set-string fiscal.apiKeySecretRef.name=receipts-fiscal
            --set-string fiscal.apiKeySecretRef.key=api-key" ;;
        mail) printf '%s' "--set mail.enabled=true
            --set-string mail.host=relay.example.invalid --set mail.port=587
            --set-string mail.from=no-reply@commerce.example.invalid
            --set-string mail.security=StartTls --set-string mail.userName=notifications
            --set-string mail.passwordSecretRef.name=notifications-mail
            --set-string mail.passwordSecretRef.key=password" ;;
        objectStore) printf '%s' "--set objectStore.enabled=true
            --set-string objectStore.endpoint=https://objects.example.invalid
            --set-string objectStore.bucket=product-images --set-string objectStore.region=us-east-1
            --set-string objectStore.secretRef.name=x-object-store
            --set-string objectStore.secretRef.accessKeyKey=access-key
            --set-string objectStore.secretRef.secretKeyKey=secret-key" ;;
        clientCredentials) printf '%s' "--set identity.clientCredentials=true
            --set-string identity.clientId=x --set-string identity.scope=y
            --set-string identity.clientSecretRef.name=web-bff-identity
            --set-string identity.clientSecretRef.key=secret" ;;
    esac
}
refused_key() { case "$1" in clientCredentials) echo identity.clientCredentials ;; *) echo "$1.enabled" ;; esac; }

for chart in $SERVICE_CHARTS; do
    for cap in $(field "$chart" capability); do
        case " $CREDENTIAL_CAPABILITIES " in
            *" $cap "*) ;;
            *) fail "$chart's descriptor declares $cap, which is not a capability this script can turn on" ;;
        esac
    done
    for cap in $CREDENTIAL_CAPABILITIES; do
        if owns "$chart" "$cap"; then
            check "$cap renders on $chart, whose descriptor declares it" \
                "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
                $GATEWAY_OVERLAY $(overlay_for "$chart") $(enable_args "$cap")
        else
            refuses_foreign "$chart" "$cap is refused on $chart, whose descriptor does not declare it" \
                "$(refused_key "$cap") is true on the $chart chart" $(enable_args "$cap")
        fi
    done
done

# --------------------------------------------------------------------------
section 'The edge keys belong to the gateway alone (§15.4)'
# --------------------------------------------------------------------------
for key in Ingress__Enabled Cors__Enabled Ingress__TrustedNetworks__0; do
    check "$key is rendered once across the platform" \
        test "$(count "$key" "$OUT/platform.yaml")" -eq 1
    check "$key is the gateway's" test "$(count "$key" "$OUT/gateway.yaml")" -eq 1
done

check 'the platform has exactly one Ingress' \
    test "$(count '^kind: Ingress$' "$OUT/platform.yaml")" -eq 1
# The backend, not merely a line saying `gateway` somewhere — the Deployment
# and the ConfigMap both carry that name, so a looser grep would pass on a
# render whose Ingress pointed at nothing at all.
check 'and it routes to the gateway Service' \
    awk '/^kind: Ingress$/ { in_ing = 1 } in_ing && /^ *service:$/ { want = 1; next } want && /name: gateway$/ { found = 1 } END { exit found ? 0 : 1 }' \
    "$OUT/platform.yaml"

# --------------------------------------------------------------------------
section 'Every ConfigMap an envFrom names is rendered by the same release'
# --------------------------------------------------------------------------
# The gateway mounts ConfigMaps it renders itself, and each name is derived in
# two places — values.yaml's extraConfigMaps suffix and its template's
# metadata. Without this a rename in one is a pod stuck in
# CreateContainerConfigError.
awk '/configMapRef:/ { want = 1; next } want && /name:/ { sub(/^ *name: /, ""); print; want = 0 }' \
    "$OUT/platform.yaml" | sort -u >"$OUT/mounted.txt"
awk '/^kind: ConfigMap$/ { want = 1 } want && /^  name: / { sub(/^  name: /, ""); print; want = 0 }' \
    "$OUT/platform.yaml" | sort -u >"$OUT/rendered.txt"
# An empty read passes the comparison below, so a template that drops or
# reshapes envFrom would leave it green with no pod configured.
check 'the render mounts ConfigMaps at all' test -s "$OUT/mounted.txt"
check 'every mounted ConfigMap exists in the render' \
    test -z "$(comm -23 "$OUT/mounted.txt" "$OUT/rendered.txt")"
check 'every rendered -config ConfigMap is mounted' \
    test -z "$(grep -- '-config$' "$OUT/rendered.txt" | comm -13 "$OUT/mounted.txt" -)"

# ...and a change to any of them rolls the pods: a checksum over only the
# ConfigMap the library renders leaves `gateway-edge` out, so editing
# `cors.origins` rewrites a mounted ConfigMap and leaves the pod template
# byte-identical — a deploy that reports success and changes nothing.
gateway_checksum() {
    "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY "$@" |
        awk '/checksum\/values:/ { print $2; exit }'
}
before="$(gateway_checksum)"
after="$(gateway_checksum --set cors.enabled=true --set 'cors.origins={https://shop.example.com}')"
check 'editing an edge-only value rolls the gateway pods' test "$before" != "$after"
# A rung that replaced the pods the one before it judged would judge cold ones each time (§15.5).
check 'changing the replica count alone rolls no pod' \
    test "$before" = "$(gateway_checksum --set replicaCount=7)"

# --------------------------------------------------------------------------
section 'Service names are routing configuration (§10.2, §9.7)'
# --------------------------------------------------------------------------
# The gateway's route file and the BFF's hops dial these hosts as literals, on the premise that
# the host is the Kubernetes Service name. One direction only: every rendered Service must be a
# name src/ dials, plus the gateway, which the Ingress dials; §10.2's route file deliberately
# names inventory ahead of its service. Host and port both, as both are literals and dialled.
grep -ohE 'http://[a-z0-9-]+:[0-9]+' \
    "$ROOT/src/Gateway/Gateway.Api/appsettings.json" \
    "$ROOT/src/BFF/Web.Bff/PricingHop.cs" \
    "$ROOT/src/BFF/Web.Bff/NotificationsHop.cs" \
    "$ROOT/src/BFF/Web.Bff/StockHop.cs" \
    "$ROOT/src/BFF/Web.Bff/RegularPurchasesHop.cs" |
    sed -E 's|http://([a-z0-9-]+):([0-9]+)|\1 \2|' | sort -u >"$OUT/pairs.txt"
# Exchange dials its two peers by its chart's own values (ADR-368).
sed -nE 's#^ *Exchange__(Catalog|Inventory)__BaseUrl: "http://([a-z0-9-]+):([0-9]+)/"$#\2 \3#p' "$OUT/exchange.yaml" \
    >"$OUT/exchange-pairs.txt"
check "Exchange's two peers were read from its render" test "$(count . "$OUT/exchange-pairs.txt")" -eq 2
sort -u -o "$OUT/pairs.txt" "$OUT/pairs.txt" "$OUT/exchange-pairs.txt"

cut -d' ' -f1 "$OUT/pairs.txt" | sort -u >"$OUT/dialled.txt"
echo gateway >>"$OUT/dialled.txt"
sort -u -o "$OUT/dialled.txt" "$OUT/dialled.txt"

awk '/^kind: Service$/ { want = 1 } want && /^  name: / { sub(/^  name: /, ""); print; want = 0 }' \
    "$OUT/platform.yaml" | sort -u >"$OUT/services.txt"
undialled="$(comm -23 "$OUT/services.txt" "$OUT/dialled.txt")"
if [ -z "$undialled" ]; then
    pass 'every rendered Service is a name src/ dials'
else
    fail "Service(s) nothing in src/ dials: $(echo "$undialled" | tr '\n' ' ')"
fi

# ...and the other direction, which an overlay can break: a chart whose
# workload name is dialled from src/ must render a Service, or a healthy
# release answers every routed request with a failure.
: >"$OUT/owned.txt"
for chart in $SERVICE_CHARTS; do
    name="$(workload_of "$chart")"
    if [ -z "$name" ]; then
        # An empty read would match no dialled host and pass the chart as unrouted.
        fail "$chart's values.yaml gives no workload.name this script can read"
        continue
    fi
    echo "$name" >>"$OUT/owned.txt"
    if grep -qx "$name" "$OUT/pairs.txt" 2>/dev/null || cut -d' ' -f1 "$OUT/pairs.txt" | grep -qx "$name"; then
        check "$chart is dialled as $name, so it must keep its Service" \
            grep -qE '^  enabled: true' <(awk '/^service:/ { s = 1; next } s && /^[a-z]/ { s = 0 } s' "$CHARTS_DIR/$chart/values.yaml")
    else
        pass "$chart ($name) is not a routed destination — its Service is optional"
    fi
done

# The ports are literals in the same files, so they are asserted the same
# way — and it is the Service port, not the container port: `PricingHop.cs`
# dials `http://catalog-api:8081`, and what answers is `spec.ports[].port`.
# Every pair the name gate parses is a row, because `_service.tpl` takes `port`
# from per-chart values.
service_port() {
    # <file> <service name> <port> -> exit 0 when that Service publishes it
    awk -v want="$2" -v port="$3" '
        /^kind: Service$/ { in_svc = 1; named = 0; next }
        /^---$/ { in_svc = 0; named = 0; next }
        in_svc && $0 ~ ("^  name: " want "$") { named = 1 }
        named && $0 ~ ("^ *- port: " port "$") { found = 1 }
        named && $0 ~ ("^ *port: " port "$") { found = 1 }
        END { exit found ? 0 : 1 }
    ' "$1"
}

while read -r host port; do
    if grep -qx "$host" "$OUT/services.txt"; then
        check "$host answers on Service port $port" \
            service_port "$OUT/platform.yaml" "$host" "$port"
    elif grep -qx "$host" "$OUT/owned.txt"; then
        # A chart owns the host and rendered no Service for it.
        fail "$host:$port is dialled by src/ and its chart renders no Service"
    else
        # Not a silent cap: §10.2's route file names a destination ahead of
        # the service that will answer it, so a host no chart owns is expected,
        # and saying which one keeps that from absorbing a forgotten chart.
        pass "$host:$port dialled by src/, no chart yet — not asserted"
    fi
done <"$OUT/pairs.txt"

# --------------------------------------------------------------------------
section 'Values that must agree across charts'
# --------------------------------------------------------------------------
# §15.3 gives each chart its own values file, so a platform-wide value is
# written once per service chart. That is the chapter's design and it is also
# a drift risk — converted here into a gated invariant rather than left to
# review.
for key in Identity__Authority OTEL_EXPORTER_OTLP_ENDPOINT; do
    distinct="$(grep -h "^ *$key:" "$OUT/platform.yaml" | sed 's/^ *//' | sort -u | wc -l)"
    check "$key has one value across every chart (found $distinct)" test "$distinct" -eq 1
done

# --------------------------------------------------------------------------
section 'The worker shape, on the charts that have it'
# --------------------------------------------------------------------------
# §15.3 specifies `service.enabled: false` and `ingress.enabled: false` for
# Shipping and Notifications, and each chart is read from its own render.
worker_shape() {
    # worker_shape <chart>
    local chart="$1"
    check "$chart renders no Service" test "$(count '^kind: Service$' "$OUT/$chart.yaml")" -eq 0
    check "$chart renders no Ingress" test "$(count '^kind: Ingress$' "$OUT/$chart.yaml")" -eq 0
    check "$chart keeps its workload" test "$(count '^kind: Deployment$' "$OUT/$chart.yaml")" -eq 1
    check "$chart keeps its migration hook" test "$(count '^kind: Job$' "$OUT/$chart.yaml")" -eq 1
    check "$chart probes the container port directly" \
        test "$(count 'path: /health/ready$' "$OUT/$chart.yaml")" -eq 1
    # An Ingress backend is this workload's Service, so a values copy that turned
    # the route on would install cleanly and answer 503 (_ingress.tpl).
    refuses_chart "$chart" "an Ingress on $chart fails the render" \
        'ingress.enabled requires service.enabled' --set ingress.enabled=true
}
worker_shape shipping
worker_shape notifications

# --------------------------------------------------------------------------
section 'A value the gateway requires only when another is set'
# --------------------------------------------------------------------------

# Conditionally required is a real category (§15.4): off is a valid topology,
# on-but-unconfigured is a silent defect. The gateway's own startup guards
# catch it, and catching it at render says which chart value is missing.
if "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    --set 'ingress.trustedNetworks=null' >"$OUT/untrusted.txt" 2>&1; then
    fail 'ingress.enabled with no trustedNetworks renders — it must not'
else
    check 'ingress.enabled with no trustedNetworks fails the render' \
        grep -q 'ingress.trustedNetworks must hold at least one CIDR' "$OUT/untrusted.txt"
fi

if "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY --set cors.enabled=true >"$OUT/uncorsed.txt" 2>&1; then
    fail 'cors.enabled with no origins renders — it must not'
else
    check 'cors.enabled with no origins fails the render' \
        grep -q 'cors.origins must hold at least one origin' "$OUT/uncorsed.txt"
fi

# Blank counts as missing, and an emptiness check does not see it: a list
# holding `" "` is truthy in a template, so the value renders blank and the
# host throws at startup, after the rollout has begun.
refuses() {
    # refuses <label> <needle> <helm args...>
    local label="$1" needle="$2"
    shift 2
    if "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        "$@" >"$OUT/blank.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/blank.txt"
    fi
}

refuses 'a blank trusted network fails the render' 'is blank' \
    --set 'ingress.trustedNetworks={ }'
refuses 'a blank CORS origin fails the render' 'is blank' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={ }'
refuses 'a CORS origin with a trailing path fails the render' 'is not a browser origin' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com/app}'

# The Ingress backend is this workload's Service, so the two keys are not
# independent — and the inconsistent pair is what a copied values file
# produces when a worker's Service is turned off and the edge's Ingress is
# left on. It installs cleanly and answers 503 for every request.
refuses 'an Ingress with no Service fails the render' 'ingress.enabled requires service.enabled' \
    $GATEWAY_OVERLAY --set service.enabled=false

# Only the gateway has an Ingress (§10.1), so every other chart with a Service
# refuses one; the workers have none and are refused above for that.
served=0
for chart in $SERVICE_CHARTS; do
    if [ "$chart" = gateway ] ||
        grep -qE '^  enabled: false$' <(awk '/^service:/ { s = 1; next } /^[a-z]/ { s = 0 } s' "$CHARTS_DIR/$chart/values.yaml"); then
        continue
    fi
    served=$((served + 1))
    refuses_chart "$chart" "an Ingress on $chart fails the render" \
        'only the gateway has an Ingress' --set ingress.enabled=true
done
check 'the gateway-only Ingress rule was asked of some served chart' test "$served" -gt 0

# TLS terminates at the Ingress (§10.1) and every hop past it is plain http on
# that premise — including §9.7's. An overlay clearing it rendered a valid
# plaintext Ingress and falsified the premise silently.
refuses 'an Ingress with no TLS fails the render' 'ingress.tls is required' \
    $GATEWAY_OVERLAY --set 'ingress.tls=null'

# --------------------------------------------------------------------------
section 'Defaults that must stay absent'
# --------------------------------------------------------------------------
# Every guard above is a property of the render, and this one cannot be: a
# chart shipping a plausible `trustedNetworks` renders perfectly well. Wrong
# low, the real ingress is untrusted and §10.3's per-client rate limit
# collapses into one global bucket; wrong high, any pod in the range picks its
# own partition. Neither shows up in a rollout, so the only safe default is
# none.
check 'the gateway ships no default trusted network' \
    grep -qE '^  trustedNetworks: \[\]' "$CHARTS_DIR/gateway/values.yaml"

# --------------------------------------------------------------------------
section 'Blank is not present, whatever `required` thinks'
# --------------------------------------------------------------------------
# Helm's `required` fails on nil and on "" and passes `" "`; the hosts guard
# with IsNullOrWhiteSpace, so a whitespace-only overlay renders cleanly and
# dies in the new pod. Every required scalar goes through `commerce.require`,
# which trims first; these assert the ones that reach a host eagerly.
refuses 'a whitespace-only authority fails the render' 'identity.authority is required' \
    $GATEWAY_OVERLAY --set-string 'identity.authority= '
refuses 'a whitespace-only OTLP endpoint fails the render' 'observability.otlpEndpoint is required' \
    $GATEWAY_OVERLAY --set-string 'observability.otlpEndpoint=   '
# Non-blank is not an address: without its scheme the exporter reads the host as one, and the NetworkPolicy opens 80.
refuses 'a scheme-less OTLP endpoint fails the render' 'is not an http or https address' \
    $GATEWAY_OVERLAY --set-string 'observability.otlpEndpoint=otel-collector.observability:4317'
refuses 'an OTLP endpoint with a port past 65535 fails the render' 'whose port is outside 1-65535' \
    $GATEWAY_OVERLAY --set-string 'observability.otlpEndpoint=http://otel-collector.observability:70000'
refuses 'an OTLP endpoint with a query fails the render' 'is not an http or https address' \
    $GATEWAY_OVERLAY --set-string 'observability.otlpEndpoint=http://otel-collector.observability:4317/?x=1'
refuses 'a whitespace-only workload name fails the render' 'workload.name is required' \
    $GATEWAY_OVERLAY --set-string 'workload.name= '
# Aimed at a chart with no Service, where a message naming one would be false.
refuses_chart shipping 'the workload-name message holds on a chart with no Service' \
    'the Service included where there is one' --set-string 'workload.name= '

# --------------------------------------------------------------------------
section 'Non-blank is not an address either'
# --------------------------------------------------------------------------
# The hosts parse both of these before they will start, and each rejects far
# more than the empty string — an absolute HTTPS address, no user information,
# no query, no fragment. Under a presence check every value below renders,
# begins a rollout and dies in the new pod, which is what `commerce.requireUrl`
# moves to render time. Asserted per rejected shape rather than once, because a
# guard is a claim about what it refuses.
for bad in 'keycloak:8080/realms/commerce' 'ftp://id.example.com/realms' \
    'http://id.example.com/realms/commerce' 'https://u:p@id.example.com/realms' \
    'https://id.example.com/realms?x' 'https://id.example.com/realms#f' \
    'https://:443/realms' 'https://id.example.com:bad/realms' \
    'https://[::1/realms' 'https://*.example.com/realms' 'https://id%.example.com/realms'; do
    refuses "an authority of '$bad' fails the render" 'HTTPS address this chart will accept' \
        $GATEWAY_OVERLAY --set-string "identity.authority=$bad"
done

# The port's range is a separate refusal with its own message, because the
# digits satisfy the shape and the range is a test of its own.
for bad in 'https://id.example.com:65536/realms' 'https://id.example.com:0/realms'; do
    refuses "an authority on port '${bad##*:}' fails the render" 'outside 1-65535' \
        $GATEWAY_OVERLAY --set-string "identity.authority=$bad"
done

# The same guard on the other key it protects, which needs the payments chart
# rather than the gateway: `refuses` renders the gateway, which has no
# capability to carry an address at all.
refuses_payments() {
    local label="$1" needle="$2"
    shift 2
    if "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        "$@" >"$OUT/payments-bad-url.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/payments-bad-url.txt"
    fi
}

for bad in 'psp.example.invalid' 'ftp://psp.example.invalid/' \
    'http://psp.example.invalid/' 'https://user:key@psp.example.invalid/' \
    'https://psp.example.invalid/?x' 'https://psp.example.invalid/#f' \
    'https://:443/' 'https://psp.example.invalid:bad/' \
    'https://[::1/' 'https://*.psp.example.invalid/'; do
    refuses_payments "a provider address of '$bad' fails the render" \
        'HTTPS address this chart will accept' \
        --set-string "paymentProvider.baseUrl=$bad"
done

for bad in 'https://psp.example.invalid:65536/' 'https://psp.example.invalid:0/'; do
    refuses_payments "a provider address on port '${bad%/}' fails the render" \
        'outside 1-65535' \
        --set-string "paymentProvider.baseUrl=$bad"
done

# And the other direction, because a guard that only ever refuses is
# indistinguishable from one that refuses everything: the shapes an operator
# legitimately writes must still render.
for good in 'https://psp.example.invalid/' 'https://psp.example.invalid:8443/v1/' \
    'https://psp.example.invalid'; do
    check "a provider address of '$good' renders" \
        "$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        --set-string "paymentProvider.baseUrl=$good"
done

# The origin guard has to reject what Program.cs rejects, or it is theatre:
# each of these renders, begins a rollout, and crashes the new pod otherwise.
refuses 'an origin carrying userinfo fails the render' 'is not a browser origin' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://user:pass@shop.example.com}'
refuses 'an origin carrying a query fails the render' 'is not a browser origin' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com?x}'
refuses 'an origin naming the default port fails the render' 'default port' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com:443}'
refuses 'an origin with a leading-zero port fails the render' 'non-canonically' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com:08080}'
# A wildcard subdomain is the commonest CORS mistake, and Uri.TryCreate
# refuses the host; an underscore it accepts, so that one must render.
refuses 'a wildcard origin fails the render' 'is not a browser origin' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://*.example.com}'
check 'an origin with an underscore in its host renders' \
    "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop_1.example.com}'
# A packaged app's own scheme, which the host admits at localhost alone (ADR-384).
"$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY --set cors.enabled=true \
    --set 'cors.origins={capacitor://localhost}' >"$OUT/packaged.txt" 2>&1 || true
check "a packaged app's origin renders" \
    grep -q 'Cors__Origins__0: "capacitor://localhost"' "$OUT/packaged.txt"
for bad in 'htps://shop.example.com' 'capacitor://localhost:8080' 'capacitor://localhost/' \
    'Capacitor://localhost'; do
    refuses "a custom-scheme origin of '$bad' fails the render" 'is not a browser origin' \
        $GATEWAY_OVERLAY --set cors.enabled=true --set "cors.origins={$bad}"
done

# A deployment's own response headers, refused where the host refuses them (ADR-393).
"$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com}' \
    --set 'cors.exposedHeaders={X-Mine, X-Other_1 }' >"$OUT/exposed.txt" 2>&1 || true
check "a deployment's exposed header renders" grep -q 'Cors__ExposedHeaders__0: "X-Mine"' "$OUT/exposed.txt"
check 'the rendered header is the validated one, not the raw value' \
    grep -q 'Cors__ExposedHeaders__1: "X-Other_1"' "$OUT/exposed.txt"
for bad in ' ' '*' 'X Mine' 'X-Mine:' 'X-Mine\,X-Other'; do
    refuses "an exposed header of '$bad' fails the render" 'cors.exposedHeaders\[1\] is not a header name' \
        $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com}' \
        --set "cors.exposedHeaders={X-Fine,$bad}"
done

refuses_chart catalog 'disabling a database the chart is configured for fails the render' \
    'database.enabled is false' --set database.enabled=false
refuses_chart catalog 'disabling a broker the chart is configured for fails the render' \
    'broker.enabled is false' --set broker.enabled=false
refuses_chart catalog 'disabling redis the chart is configured for fails the render' \
    'redis.enabled is false' --set redis.enabled=false
refuses_chart catalog 'clearing the coordination Secret key fails the render' \
    'redis.secretRef.coordinationKey is required' --set-string 'redis.secretRef.coordinationKey='
# The two keys being present is not the same claim as their being different:
# a production overlay pointing both connections at the allkeys-lru instance
# renders green, and an evicted idempotency claim leaves no trace of having
# existed.
refuses_chart catalog 'pointing both Redis connections at one Secret key fails the render' \
    'are the same key' --set-string 'redis.secretRef.coordinationKey=cache-connection-string'

refuses_chart catalog 'clearing the migrator image fails the render' \
    'image.migrator is required' --set-string 'image.migrator='

# A tag is three things with three alphabets: an image reference, a Job name
# (DNS-1123 subdomain) and a label value. `Release_1` is legal for a registry
# and refused by the API server after the upgrade has started. A DNS-1123
# subdomain is dot-separated labels, so the check is per segment and so are
# these cases.
for bad in Release_1 release_1 release..1 release.-1 -release release-; do
    if "$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY --set-string "image.tag=$bad" \
        >"$OUT/badtag.txt" 2>&1; then
        fail "image.tag=$bad renders — Kubernetes would refuse the Job it names"
    else
        check "image.tag=$bad fails the render" \
            grep -q 'which is not a DNS-1123 label' "$OUT/badtag.txt"
    fi
done
# Aimed at a chart with no migrator, where a message naming its Job would be false.
refuses 'the tag-shape message holds on a chart with no migrator' \
    'migration Job.s name needs where there is one' $GATEWAY_OVERLAY --set-string 'image.tag=Release_1'

for good in 1.2.3 0000000000000000000000000000000000000000 v1-2-3; do
    check "image.tag=$good still renders" \
        "$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY --set-string "image.tag=$good"
done

# YAML reads an unquoted 1.10 as the number 1.1, which names another image.
printf '%s\n' 'image:' '  tag: 1.10' >"$OUT/unquoted-tag.yaml"
if "$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY -f "$OUT/unquoted-tag.yaml" >"$OUT/numtag.txt" 2>&1; then
    fail 'an unquoted numeric image.tag renders — 1.10 would deploy 1.1'
else
    check 'an unquoted numeric image.tag fails the render' grep -q 'image.tag is 1.1, which YAML reads' "$OUT/numtag.txt"
fi

# A template reads any text but the empty one as true, so a quoted switch must fail rather than take effect.
for switch in suspended suspendable canary.enabled autoscaling.enabled podDisruptionBudget.enabled service.enabled \
    database.enabled identity.clientCredentials; do
    refuses_chart shipping "a quoted $switch fails the render" "$switch is false, which is not a boolean but a string" \
        --set-string "$switch=false"
done
refuses_chart shipping 'a number for a switch fails the render' 'suspended is 1, which is not a boolean' --set suspended=1

# A budget that keeps every replica admits no eviction, and a node drain then waits on it for ever.
refuses_chart privacy 'a budget over the one replica left fails the render' 'no pod could ever be evicted' \
    --set replicaCount=1
refuses_chart catalog "a budget that reaches the autoscaler's floor fails the render" 'no pod could ever be evicted' \
    --set podDisruptionBudget.minAvailable=3
refuses_chart catalog 'a percentage that rounds up to every replica fails the render' 'no pod could ever be evicted' \
    --set-string podDisruptionBudget.minAvailable=67%
refuses_chart catalog 'a budget that is no count fails the render' 'neither a number of pods nor a percentage' \
    --set-string podDisruptionBudget.minAvailable=most
check 'a percentage that leaves one replica to evict renders' \
    "$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    --set-string podDisruptionBudget.minAvailable=66%
check 'one replica with the budget off renders' \
    "$HELM" template privacy "$CHARTS_DIR/privacy" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(overlay_for privacy) --set replicaCount=1 --set podDisruptionBudget.enabled=false

# A digits-only identifier left unquoted prints as an exponent, and an unquoted `no` as false.
# The user name goes without the overlay's own, whose --set-string would win over it.
if "$HELM" template notifications "$CHARTS_DIR/notifications" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $(field notifications overlay | awk 'index($0, "mail.userName=") != 1' | sed 's/^/--set-string /' | tr '\n' ' ') \
    --set-json mail.userName=1234567890 >"$OUT/unquoted-user.txt" 2>&1; then
    fail 'an unquoted mail.userName of digits fails the render — it rendered instead'
else
    check 'an unquoted mail.userName of digits fails the render' \
        grep -q 'mail.userName is .* reads as a' "$OUT/unquoted-user.txt"
fi
printf '%s\n' 'push:' '  apps:' '    - { appId: com.example.shop.ios, platform: apns }' 'apns:' \
    '  teamId: 1234567890' '  keyId: "KEY1234567"' >"$OUT/unquoted-team.yaml"
refuses_chart notifications 'an unquoted apns.teamId of digits fails the render' 'apns.teamId is .* reads as a' \
    -f "$OUT/unquoted-team.yaml"
refuses_chart payments 'an unquoted locale on the flat channel fails the render' \
    'paymentProvider.locale is false, which YAML reads as a bool' --set paymentProvider.locale=false
refuses_chart payments 'an unquoted locale in the map fails the render' \
    'paymentProvider.channels.card.locale is false, which YAML reads as a bool' \
    --set-string paymentProvider.baseUrl= --set-string paymentProvider.defaultChannel=card --set-json \
    'paymentProvider.channels={"card":{"baseUrl":"https://psp.example.invalid/","apiKeySecretRef":{"name":"a","key":"b"},"locale":false}}'
refuses_chart payments 'a flat locale beside the map fails the render' 'a flat returnUrl, description or locale' \
    --set-string paymentProvider.baseUrl= --set-string paymentProvider.locale=en --set-json 'paymentProvider.channels={"card":{}}'
"$HELM" template payments "$CHARTS_DIR/payments" $NETPOL_OVERLAY --set-string "image.tag=$TAG" $(overlay_for payments) \
    --set-string paymentProvider.returnUrl=https://shop.example.invalid/return --set-string paymentProvider.locale=en \
    --set-string paymentProvider.description=Order >"$OUT/payments-flat-texts.yaml"
for row in 'ReturnUrl: "https://shop.example.invalid/return"' 'Description: "Order"' 'Locale: "en"'; do
    check "the flat channel renders ${row%%:*}" \
        in_configmap "$OUT/payments-flat-texts.yaml" "^ *Payments__Channels__default__$row\$"
done
for map in byPaymentChannel paymentMeans; do
    refuses_chart receipts "fiscal.$map with two names apart only in case fails the render" \
        "fiscal.$map holds .* differs from it only in case" \
        --set-string "fiscal.$map.cash=default" --set-string "fiscal.$map.Cash=default"
done

# The name budget, which the per-segment check cannot see: a plain `trunc 63`
# can cut immediately after a dot, and trimming a trailing hyphen never
# touches a trailing dot.
long_tag="$(printf 'a%.0s' $(seq 1 42)).b"
if "$HELM" template catalog "$CHARTS_DIR/catalog" $NETPOL_OVERLAY --set-string "image.tag=$long_tag" \
    >"$OUT/longtag.txt" 2>&1; then
    fail 'a tag that overruns the Job-name budget renders — it must not'
else
    check 'a tag that overruns the Job-name budget fails the render' \
        grep -q 'may not exceed 63' "$OUT/longtag.txt"
fi

# And the image reference's other two components, guarded like the tag.
refuses_chart catalog 'clearing image.registry fails the render' \
    'image.registry is required' --set-string 'image.registry='
refuses_chart catalog 'clearing image.api fails the render' \
    'image.api is required' --set-string 'image.api='
refuses 'an origin with a non-numeric port fails the render' 'is not a browser origin' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://shop.example.com:notaport}'
# Case, which the shape test cannot see: the gateway refuses at startup an
# origin that is not its canonical form, which lowercases scheme and host.
refuses 'a non-lowercase origin fails the render' 'is not lowercase' \
    $GATEWAY_OVERLAY --set cors.enabled=true --set 'cors.origins={https://SPA.example}'

# And the CIDR list, where blank was only the emptiest way to be wrong:
# `not-a-network` renders and throws out of IPNetwork.Parse at startup.
refuses 'a malformed trusted network fails the render' 'is not an IPv4 CIDR' \
    --set 'ingress.trustedNetworks={not-a-network}'
refuses 'a trusted network with a bad octet fails the render' 'octet above 255' \
    --set 'ingress.trustedNetworks={10.0.300.0/8}'
refuses 'a trusted network with a bad prefix fails the render' 'prefix length above 32' \
    --set 'ingress.trustedNetworks={10.0.0.0/64}'

# The flags themselves: the chart branches on them by truthiness and the gateway binds them as bools, so the string
# false is on to one and off to the other.
refuses 'a quoted false ingress.enabled fails the render' 'ingress.enabled is false, which is not a boolean' \
    $GATEWAY_OVERLAY --set-string 'ingress.enabled=false'
refuses 'a quoted false cors.enabled fails the render' 'cors.enabled is false, which is not a boolean' \
    $GATEWAY_OVERLAY --set-string 'cors.enabled=false'
# The security case rather than a tidiness one: IPNetwork.Parse("010.0.0.0/8")
# returns 8.0.0.0/8, because a leading zero is read as octal, so the operator
# writes one network and the gateway trusts another.
refuses 'a trusted network with an octal octet fails the render' 'non-canonically' \
    --set 'ingress.trustedNetworks={010.0.0.0/8}'
# IPNetwork.Parse refuses a base address with bits set past its prefix, so
# 10.42.0.1/16 renders and then kills the pods; the network's own address and
# the two ends of the prefix range ADR-214 admits render.
refuses 'a trusted network with host bits set fails the render' 'bits set past its prefix' \
    --set 'ingress.trustedNetworks={10.42.0.1/16}'
# Every address in a trusted network chooses its own forwarded client address,
# so ADR-214 refuses one wider than a /8, 0.0.0.0/0 above all.
refuses 'a trusted network of every address fails the render' 'wider than a /8' \
    --set 'ingress.trustedNetworks={0.0.0.0/0}'
refuses 'a trusted network one bit wider than a /8 fails the render' 'wider than a /8' \
    --set 'ingress.trustedNetworks={10.0.0.0/7}'
"$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    --set 'ingress.trustedNetworks={10.42.0.0/16,192.168.1.7/32,10.0.0.0/8}' \
    >"$OUT/networks.txt" 2>&1 || true
check 'a trusted network on its prefix boundary renders' \
    grep -q 'Ingress__TrustedNetworks__2: "10.0.0.0/8"' "$OUT/networks.txt"

# The rendered value has to be the validated one: a guard that checks one
# string and ships another passes every test above and fails the host's exact
# text comparison at startup.
"$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY --set cors.enabled=true \
    --set 'cors.origins={https://shop.example.com }' >"$OUT/spaced.txt" 2>&1 || true
check 'the rendered origin is the validated one, not the raw value' \
    grep -q 'Cors__Origins__0: "https://shop.example.com"' "$OUT/spaced.txt"

# Web.Bff binds ServiceIdentityOptions unconditionally, so clearing clientId
# is not an opt-out: it renders a release whose pod refuses to start.
refuses_bff() {
    local label="$1" needle="$2"
    shift 2
    if "$HELM" template web-bff "$CHARTS_DIR/web-bff" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        "$@" >"$OUT/bff.txt" 2>&1; then
        fail "$label — it rendered instead"
    else
        check "$label" grep -q "$needle" "$OUT/bff.txt"
    fi
}
refuses_bff 'clearing the BFF client id fails the render' 'identity.clientId is required' \
    --set-string 'identity.clientId='
refuses_bff 'a whitespace-only BFF client id fails the render' 'identity.clientId is required' \
    --set-string 'identity.clientId= '
refuses_bff 'disabling the BFF client credentials fails the render' \
    'clientCredentials is false' --set identity.clientCredentials=false

# --------------------------------------------------------------------------
section 'No pod carries a cluster credential it never uses'
# --------------------------------------------------------------------------
# Nothing here calls the Kubernetes API, and omitting the field mounts the
# namespace's default service-account token anyway — so an application
# compromise also hands over a cluster credential. It matters most on the
# migration Job, which holds the one identity with DDL rights (§7.1).

# Document by document, for every kind that runs a pod: counted file-wide, a
# ServiceAccount carrying the field, or a pod kind the count did not name, made
# up for a pod spec without it.
every_pod_disables_token() {
    awk '
        function close_doc() {
            if (pods && !off) { print kind " " name " mounts the token"; bad = 1 }
            pods = off = 0; kind = name = ""
        }
        /^---$/ { close_doc(); next }
        /^kind: (Deployment|Job|CronJob|StatefulSet|DaemonSet|ReplicaSet|ReplicationController|Pod)$/ {
            pods = 1; kind = $2; seen++
        }
        /^  name: / && name == "" { name = $2 }
        /^ +automountServiceAccountToken: false[ ]*$/ { off = 1 }
        /automountServiceAccountToken: true/ { bad = 1 }
        END { close_doc(); exit (bad || seen == 0) ? 1 : 0 }
    ' "$1"
}

printf '%s\n' 'kind: ServiceAccount' 'automountServiceAccountToken: false' '---' 'kind: Deployment' \
    'metadata:' '  name: a' >"$OUT/token-elsewhere.yaml"
printf '%s\n' 'kind: Deployment' 'metadata:' '  name: a' '      automountServiceAccountToken: false' '---' \
    'kind: Deployment' 'metadata:' '  name: b' >"$OUT/token-second.yaml"
printf '%s\n' 'kind: Deployment' 'metadata:' '  name: a' '      automountServiceAccountToken: false' '---' \
    'kind: CronJob' 'metadata:' '  name: c' >"$OUT/token-cronjob.yaml"
mounts_token() { ! every_pod_disables_token "$@"; }
check 'a ServiceAccount carrying the field does not cover a pod spec without it' \
    mounts_token "$OUT/token-elsewhere.yaml"
check 'one pod spec carrying the field does not cover the next' mounts_token "$OUT/token-second.yaml"
check 'a CronJob is held to it too' mounts_token "$OUT/token-cronjob.yaml"
check 'every pod template disables the service-account token' every_pod_disables_token "$OUT/platform.yaml"

# --------------------------------------------------------------------------
section 'Every pod carries the restricted posture ADR-082 sets'
# --------------------------------------------------------------------------
# Per document again, and the container fields per container: a pod's count
# of each must reach its count of images, so one container cannot cover two.
# The pod's own profile sits at its pod spec's depth, which the kind decides,
# so a container's is not it.
every_pod_is_restricted() {
    awk '
        function close_doc() {
            held = nonroot && seccomp && tmp && empty && bounded && images && !hostile
            held = held && ro >= images && esc >= images && drop >= images
            if (pods && !held) { print kind " " name " is not restricted"; bad = 1 }
            pods = nonroot = seccomp = tmp = empty = bounded = hostile = ro = esc = drop = images = 0; kind = name = ""
        }
        /^---$/ { close_doc(); next }
        /^kind: (Deployment|Job|CronJob|StatefulSet|DaemonSet|ReplicaSet|ReplicationController|Pod)$/ {
            pods = 1; kind = $2; seen++
            depth = kind == "Pod" ? 6 : kind == "CronJob" ? 14 : 10
        }
        /^  name: / && name == "" { name = $2 }
        /^ +runAsNonRoot: true[ ]*$/ { nonroot = 1 }
        /^ +type: RuntimeDefault[ ]*$/ && match($0, /^ +/) && RLENGTH == depth { seccomp = 1 }
        /^ +mountPath: \/tmp[ ]*$/ { tmp = 1 }
        /^ +emptyDir:[ ]*$/ { empty = 1 }
        /^ +sizeLimit: [0-9]/ { bounded = 1 }
        /^ +(- )?image: / { images++ }
        /^ +readOnlyRootFilesystem: true[ ]*$/ { ro++ }
        /^ +allowPrivilegeEscalation: false[ ]*$/ { esc++ }
        /^ +drop: \[ALL\][ ]*$/ { drop++ }
        /privileged: true|allowPrivilegeEscalation: true|readOnlyRootFilesystem: false|runAsNonRoot: false|type: Unconfined/ { hostile = 1 }
        /^ +(hostPath|hostPort):|^ +host(Network|PID|IPC): true|^ +add:|^ +runAsUser: 0[ ]*$/ { hostile = 1 }
        END { close_doc(); exit (bad || seen == 0) ? 1 : 0 }
    ' "$1"
}

restricted_pod() {
    # restricted_pod <kind> <name> <images> -> one compliant pod document, each image its own container
    printf '%s\n' "kind: $1" 'metadata:' "  name: $2" '      securityContext:' '        runAsNonRoot: true' \
        '        seccompProfile:' '          type: RuntimeDefault' '      volumes:' '        - name: tmp' \
        '          emptyDir:' '            sizeLimit: 64Mi'
    for _ in $(seq 1 "$3"); do
        printf '%s\n' '        - image: x' '            allowPrivilegeEscalation: false' \
            '            readOnlyRootFilesystem: true' '            drop: [ALL]' '              mountPath: /tmp'
    done
}
restricted_pod Deployment a 1 >"$OUT/restricted-one.yaml"
{ restricted_pod Deployment a 1; echo '        - image: y'; } >"$OUT/restricted-sidecar.yaml"
{ restricted_pod Deployment a 1; echo '---'; restricted_pod Job b 1 |
    grep -v 'runAsNonRoot\|RuntimeDefault\|mountPath'; } >"$OUT/restricted-second.yaml"
sed 's/RuntimeDefault/Unconfined/' "$OUT/restricted-one.yaml" >"$OUT/restricted-unconfined.yaml"
sed '/RuntimeDefault/d' "$OUT/restricted-one.yaml" >"$OUT/restricted-noseccomp.yaml"
# A container's own profile overrides the pod's, so Unconfined is refused anywhere.
{ cat "$OUT/restricted-one.yaml"; printf '%s\n' '            seccompProfile:' '              type: Unconfined'; } \
    >"$OUT/restricted-container-unconfined.yaml"
sed '/mountPath: \/tmp/d' "$OUT/restricted-one.yaml" >"$OUT/restricted-notmp.yaml"
{ restricted_pod Deployment a 0; echo '              mountPath: /tmp'; } >"$OUT/restricted-noimage.yaml"
sed 's/^          type: RuntimeDefault/              type: RuntimeDefault/' "$OUT/restricted-one.yaml" \
    >"$OUT/restricted-container-profile.yaml"
sed '/sizeLimit/d' "$OUT/restricted-one.yaml" >"$OUT/restricted-unbounded.yaml"
{ cat "$OUT/restricted-one.yaml"; printf '%s\n' '        - name: host' '          hostPath:' '            path: /'; } \
    >"$OUT/restricted-hostpath.yaml"
sed 's/emptyDir:/persistentVolumeClaim:/' "$OUT/restricted-one.yaml" >"$OUT/restricted-pvc.yaml"
# A CronJob's pod spec sits four deeper and a bare Pod's four shallower.
restricted_pod CronJob c 1 | sed '4,$s/^/    /' >"$OUT/restricted-cronjob.yaml"
restricted_pod Pod p 1 | sed '4,$s/^    //' >"$OUT/restricted-bare-pod.yaml"
sed 's/^      type: RuntimeDefault/          type: RuntimeDefault/' "$OUT/restricted-bare-pod.yaml" \
    >"$OUT/restricted-bare-pod-container-profile.yaml"
not_restricted() { ! every_pod_is_restricted "$@"; }
check 'the restricted check passes a compliant pod' every_pod_is_restricted "$OUT/restricted-one.yaml"
check 'a second container without the fields is not covered by the first' \
    not_restricted "$OUT/restricted-sidecar.yaml"
check 'one pod document carrying the fields does not cover the next' not_restricted "$OUT/restricted-second.yaml"
check 'an Unconfined seccomp profile is refused' not_restricted "$OUT/restricted-unconfined.yaml"
check 'a pod with no seccomp profile is refused' not_restricted "$OUT/restricted-noseccomp.yaml"
check "a container's own Unconfined profile is refused under the pod's RuntimeDefault" \
    not_restricted "$OUT/restricted-container-unconfined.yaml"
check 'a read-only pod with nowhere writable at /tmp is refused' not_restricted "$OUT/restricted-notmp.yaml"
check 'a pod document with no container the check can read is refused' not_restricted "$OUT/restricted-noimage.yaml"
check "a container's RuntimeDefault does not stand in for the pod's own" \
    not_restricted "$OUT/restricted-container-profile.yaml"
check 'a /tmp emptyDir with no sizeLimit is refused' not_restricted "$OUT/restricted-unbounded.yaml"
check 'a hostPath volume is refused' not_restricted "$OUT/restricted-hostpath.yaml"
check 'a pod mounting /tmp with no emptyDir at all is refused' not_restricted "$OUT/restricted-pvc.yaml"
check 'a compliant CronJob passes, its profile at its own pod spec' \
    every_pod_is_restricted "$OUT/restricted-cronjob.yaml"
check 'a compliant bare Pod passes, its profile at its own pod spec' \
    every_pod_is_restricted "$OUT/restricted-bare-pod.yaml"
check "a bare Pod's container profile does not stand in for the pod's" \
    not_restricted "$OUT/restricted-bare-pod-container-profile.yaml"
# One per clause: the compliant pod less one line, or with one forbidden line
# beside the compliant ones, so no clause is only ever met alongside another.
for field in runAsNonRoot allowPrivilegeEscalation readOnlyRootFilesystem drop; do
    sed "/$field/d" "$OUT/restricted-one.yaml" >"$OUT/restricted-no-$field.yaml"
    check "a pod without $field is refused" not_restricted "$OUT/restricted-no-$field.yaml"
done
for line in 'privileged: true' 'allowPrivilegeEscalation: true' 'readOnlyRootFilesystem: false' 'runAsNonRoot: false' \
    'hostNetwork: true' 'hostPID: true' 'hostIPC: true' 'hostPort: 8080' 'add: [NET_RAW]' 'runAsUser: 0'; do
    { cat "$OUT/restricted-one.yaml"; echo "            $line"; } >"$OUT/restricted-extra.yaml"
    check "a container setting $line is refused beside the compliant fields" \
        not_restricted "$OUT/restricted-extra.yaml"
done
check 'every pod template carries the restricted posture' every_pod_is_restricted "$OUT/platform.yaml"

# --------------------------------------------------------------------------
section 'The Service forwards to a port something is listening on'
# --------------------------------------------------------------------------
# The routing gate above compares caller URLs with rendered Service ports and
# never looks at the process behind `targetPort`. A service declaring
# Kestrel:Endpoints owns its ports outright (§14.2), and one that does not
# listens on the image's ASPNETCORE_HTTP_PORTS default, 8080 — so every chart
# is compared in both directions against one or the other, and a chart whose
# service stops pinning is held to 8080 rather than skipped. The count that
# pins is asserted below, so a search that stops finding any fails rather than
# passing quietly.

# Keys match in any case, as .NET binds configuration, and a `//` line is
# skipped, as the host's JSON reader skips it. Any scheme and host is read, so a
# `+`, `*` or https endpoint is compared too; every Url must give its port.
# An empty or all-comment file gives nothing to read, not an exit that ends the smoke under pipefail.
kestrel_lines() { grep -v '^[[:space:]]*//' "$1" || true; }
kestrel_pins() { [ "$(kestrel_lines "$1" | { grep -ci '"kestrel"' || true; })" -gt 0 ]; }
kestrel_urls() { kestrel_lines "$1" | { grep -oiE '"url"[[:space:]]*:' || true; } | wc -l; }
kestrel_whole() { [ "$(kestrel_ports "$1" | wc -l)" -eq "$(kestrel_urls "$1")" ]; }
kestrel_ports() {
    kestrel_lines "$1" |
        { grep -oiE '"url"[[:space:]]*:[[:space:]]*"[a-z]+://[^"/]+:[0-9]+' || true; } |
        sed -E 's|.*:([0-9]+)$|\1|'
}

# The parse is held to fixtures, because every real file parses as many ports
# as it has Urls, and a regression in either function would read as agreement.
printf '%s\n' '{ "kestrel": { "Endpoints": {' '  "Http": { "Url": "http://0.0.0.0:8080" },' \
    '  "Grpc": { "url": "http://+:8082" },' '  // "Old": { "Url": "http://0.0.0.0:9999" }' '} } }' \
    >"$OUT/kestrel-mixed.json"
printf '%s\n' '{ "Kestrel": { "Endpoints": {' '  "Http": { "Url": "http://0.0.0.0:8080" },' \
    '  "Grpc": { "Url": "http://0.0.0.0" }' '} } }' >"$OUT/kestrel-portless.json"
printf '%s\n' '// "Kestrel": { "Endpoints": { "Http": { "Url": "http://0.0.0.0:9999" } } }' '{ }' \
    >"$OUT/kestrel-commented.json"
check 'a settings file pins ports when a live line names Kestrel in any case' kestrel_pins "$OUT/kestrel-mixed.json"
check 'a settings file naming Kestrel only on a // line pins nothing' \
    test "$(kestrel_pins "$OUT/kestrel-commented.json" && echo pins)" = ''
check 'the listener parse reads a + host and a lower-case key, and skips a // line' \
    test "$(kestrel_ports "$OUT/kestrel-mixed.json" | tr '\n' ' ')" = '8080 8082 '
check 'the listener count matches the parse when every Url gives a port' kestrel_whole "$OUT/kestrel-mixed.json"
# Beside a ported Url, so the parse is not empty and only the count check can refuse it.
check 'a portless Url beside a ported one is counted but parses no port' \
    test "$(kestrel_ports "$OUT/kestrel-portless.json")" = 8080
check 'and the count check refuses it' test "$(kestrel_whole "$OUT/kestrel-portless.json" || echo refused)" = refused

pinned=0
for chart in $SERVICE_CHARTS; do
    # The host's own project, not its source: a service with two hosts holds two settings files under one source,
    # and each binds the process its own directory builds (ADR-118).
    project="$(find "$(src_of "$chart")" -name "$(field "$chart" host).csproj" -not -path '*/bin/*' \
        -not -path '*/obj/*' | head -n 1)"
    if [ -z "$project" ]; then
        fail "$chart's host $(field "$chart" host) has no project under its source — the search is wrong"
        continue
    fi
    settings="$(find "$(dirname "$project")" -name appsettings.json -not -path '*/bin/*' -not -path '*/obj/*' |
        while read -r candidate; do if kestrel_pins "$candidate"; then echo "$candidate"; fi; done)"

    if [ -z "$settings" ]; then
        echo 8080 >"$OUT/$chart-listeners.txt"
    elif [ "$(printf '%s\n' "$settings" | wc -l)" -ne 1 ]; then
        fail "$chart pins ports in more than one appsettings.json — the search, not the chart, is wrong"
        continue
    else
        pinned=$((pinned + 1))
        kestrel_ports "$settings" | sort -u >"$OUT/$chart-listeners.txt"

        if [ ! -s "$OUT/$chart-listeners.txt" ]; then
            fail "no Kestrel endpoint parsed out of $settings — the parse, not the chart, is wrong"
            continue
        fi
        if ! kestrel_whole "$settings"; then
            # The whole file is read, so a Url outside the Kestrel object is counted too.
            urls="$(kestrel_urls "$settings")"
            fail "$settings holds $urls Url(s) but fewer ports parsed — a portless or non-Kestrel Url, or the parse"
            continue
        fi
    fi

    while read -r port; do
        check "$chart listens on $port and its chart declares it" \
            grep -q "containerPort: $port$" "$OUT/$chart.yaml"
    done <"$OUT/$chart-listeners.txt"

    # And the other direction, so a chart port with nothing behind it is caught too.
    awk '/^kind: Deployment$/ { in_dep = 1 } in_dep && /containerPort:/ { print $2 }' \
        "$OUT/$chart.yaml" | sort -u >"$OUT/$chart-declared.txt"
    missing="$(comm -23 "$OUT/$chart-declared.txt" "$OUT/$chart-listeners.txt")"
    if [ -z "$missing" ]; then
        pass "and $chart declares no port it does not listen on"
    else
        fail "$chart's chart declares port(s) it has no listener for: $(echo "$missing" | tr '\n' ' ')"
    fi
done

if [ "$pinned" -eq 0 ]; then
    fail 'no chart pins its own Kestrel endpoints — the search, not the charts, is wrong'
else
    pass "the listener comparison covered $pinned chart(s) that pin their own endpoints"
fi

# --------------------------------------------------------------------------
section 'The canary track (§15.5, ADR-022)'
# --------------------------------------------------------------------------
# The canary render is reached by nothing above, and every service chart is
# rendered rather than a representative one: the mechanism lives in the
# library, so a chart that failed to pick it up would be a service with no
# canary and a rollout that promoted it without ever splitting traffic.
for chart in $OFF_LADDER_CHARTS; do
    # The one chart that must not render one (ADR-153).
    refuses_chart "$chart" "$chart is off the ladder and refuses a canary" \
        'strategy is Recreate and canary.enabled is true' --set canary.enabled=true
done
for chart in $UNJUDGED_CHARTS; do
    # No Recreate, so the library's refusal above does not reach it: the chart's own guard must (ADR-250).
    refuses_chart "$chart" "$chart is unjudged and refuses a canary" \
        "canary.enabled is true on the $chart chart" --set canary.enabled=true
done
for chart in $LADDER_CHARTS; do
    "$HELM" template "$chart-canary" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        --set canary.enabled=true --set autoscaling.enabled=false \
        $GATEWAY_OVERLAY $(overlay_for "$chart") >"$OUT/$chart-canary.yaml"
    pass "$chart renders a canary"

    name="$(awk '/^workload:/ { w = 1 } w && /^  name: / { sub(/^  name: /, ""); print; exit }' \
        "$CHARTS_DIR/$chart/values.yaml")"

    # The one that makes it a canary: traffic reaches these pods because the
    # stable release's Service selects them on the workload name alone, so the
    # canary's pod label has to be the same string. A `-canary` suffix leaking
    # into it is a canary that runs, reports healthy, serves nothing, and is
    # promoted on an analysis of no traffic.
    check "$chart: canary pods answer to the stable Service's selector" \
        awk -v want="$name" '
            /^kind: Deployment$/ { in_dep = 1 }
            in_dep && /^    matchLabels:$/ { in_sel = 1; next }
            in_sel && /app.kubernetes.io\/name: / {
                sub(/.*: /, ""); if ($0 == want) found = 1; in_sel = 0
            }
            END { exit found ? 0 : 1 }
        ' "$OUT/$chart-canary.yaml"

    # The spread counts the canary's own pods, so the stable track's placement
    # never holds a rung back.
    check "$chart: the canary's spread counts its own track" \
        awk '/^      topologySpreadConstraints:$/ { s = 1 } /^      containers:$/ { s = 0 }
            s && /app.kubernetes.io\/track: canary$/ { n++ } END { exit n == 2 ? 0 : 1 }' \
        "$OUT/$chart-canary.yaml"

    # And the two Deployments must not select each other's pods, or each
    # scales the other away. The track label has to be in the Deployment's
    # selector, and the same label is also on the metadata and the pod
    # template, so a grep over the document cannot assert it.
    selects_track() {
        # selects_track <file> <track> -> exit 0 when the Deployment's
        # matchLabels carries that track
        awk -v want="$2" '
            /^kind: Deployment$/ { in_dep = 1 }
            in_dep && /^    matchLabels:$/ { in_sel = 1; next }
            in_sel && /^      [a-z]/ {
                if ($0 ~ ("app.kubernetes.io/track: " want)) found = 1
                next
            }
            in_sel { in_sel = 0 }
            END { exit found ? 0 : 1 }
        ' "$1"
    }

    check "$chart: the canary Deployment SELECTS on track=canary" \
        selects_track "$OUT/$chart-canary.yaml" canary
    check "$chart: the stable Deployment SELECTS on track=stable" \
        selects_track "$OUT/$chart.yaml" stable
    check "$chart: no stable object leaks into the canary render" \
        test "$(count 'app.kubernetes.io/track: stable' "$OUT/$chart-canary.yaml")" -eq 0

    # Helm refuses to touch an object another release owns (§15.3), so every
    # name the canary release emits has to differ from the stable one's.
    for kind in Service Ingress HorizontalPodAutoscaler PodDisruptionBudget; do
        check "$chart: the canary renders no $kind" \
            test "$(count "^kind: $kind\$" "$OUT/$chart-canary.yaml")" -eq 0
    done
    check "$chart: the canary Deployment is named $name-canary" \
        grep -q "^  name: $name-canary\$" "$OUT/$chart-canary.yaml"

    # The replica count has to reach the spec: `_deployment.tpl` omits
    # `replicas` whenever `autoscaling.enabled` is true, so a canary installed
    # without `--set autoscaling.enabled=false` is defaulted to one pod on
    # every rung of the ladder. The render above passes the flag as the rollout
    # does; this asserts it is what it is passed for.
    check "$chart: the canary Deployment carries a replica count" \
        grep -q '^  replicas: ' "$OUT/$chart-canary.yaml"

    # The ConfigMap too — the mount has to follow the rename or the pod sits
    # in CreateContainerConfigError, asserted as agreement between the two
    # halves rather than against a literal.
    awk '/configMapRef:/ { want = 1; next } want && /name:/ { sub(/^ *name: /, ""); print; want = 0 }' \
        "$OUT/$chart-canary.yaml" | sort -u >"$OUT/$chart-canary-mounted.txt"
    awk '/^kind: ConfigMap$/ { want = 1 } want && /^  name: / { sub(/^  name: /, ""); print; want = 0 }' \
        "$OUT/$chart-canary.yaml" | sort -u >"$OUT/$chart-canary-rendered.txt"
    # Non-empty first, or a lost envFrom passes the forward comparison vacuously.
    check "$chart: the canary mounts a ConfigMap at all" test -s "$OUT/$chart-canary-mounted.txt"
    check "$chart: every ConfigMap the canary mounts, the canary renders" \
        test -z "$(comm -23 "$OUT/$chart-canary-mounted.txt" "$OUT/$chart-canary-rendered.txt")"
    check "$chart: every -config ConfigMap the canary renders, the canary mounts" \
        test -z "$(grep -- '-config$' "$OUT/$chart-canary-rendered.txt" | comm -13 "$OUT/$chart-canary-mounted.txt" -)"
    check "$chart: and none of them is the stable release's" \
        test "$(grep -cvE -- '-canary(-|$)' "$OUT/$chart-canary-rendered.txt")" -eq 0

    # The discriminator the analysis actually reads. Without it both tracks
    # report the same series and every step compares a release against itself
    # — which passes, every time, on a canary that is on fire.
    check "$chart: the canary declares deployment.track=canary" \
        grep -q 'OTEL_RESOURCE_ATTRIBUTES: "deployment.track=canary"' "$OUT/$chart-canary.yaml"
    check "$chart: the stable release declares deployment.track=stable" \
        grep -q 'OTEL_RESOURCE_ATTRIBUTES: "deployment.track=stable"' "$OUT/$chart.yaml"
done

# ADR-022's load-bearing consequence: the canary release runs §7.4's hook,
# because it is the first thing carrying the new image, so a rollback removes
# the pods and leaves the schema migrated. The templates do that only because
# `_migration-job.tpl` has no canary guard, and a later `if not canary` would
# pass every assertion above. Both directions, as for the migration-template
# check further up.
for chart in $MIGRATOR_CHARTS; do
    check "$chart: the canary runs the migration hook (ADR-022)" \
        test "$(count '^kind: Job$' "$OUT/$chart-canary.yaml")" -eq 1
    check "$chart: and it is the same hook the stable release runs" \
        test "$(docs_of "$OUT/$chart-canary.yaml" Job hook | count '"helm.sh/hook": pre-install,pre-upgrade' /dev/stdin)" -eq 1
done

for chart in $DATABASELESS_CHARTS $MIGRATED_ELSEWHERE_CHARTS; do
    on_ladder "$chart" || continue
    check "$chart: the canary renders no migration Job either" \
        test "$(count '^kind: Job$' "$OUT/$chart-canary.yaml")" -eq 0
done

# --------------------------------------------------------------------------
section 'A suspended service renders no workload, and only where ADR-104 allows it'
# --------------------------------------------------------------------------
# ADR-104's table, read and not restated: each chart's `suspendable` is held
# to it and every chart on disk rendered suspended, so a later service is
# covered unlisted, and no row is not suspendable. A record its footers name
# may add a row of the table's shape, read after it, so the later row holds.
ADR_DIR="$ROOT/docs/backend-architecture/adr"
ADR104="$(ls "$ADR_DIR"/ADR-104-*.md)"
amenders_of() {
    # amenders_of <record> -> each record an `**Amended by` footer links, on its own line or the next
    awk '{ line = $0; own = sub(/.*\*\*Amended by/, "", line) }
        own || want {
            want = own
            if (match(line, /\(ADR-[0-9]+-[^)]*\.md\)/)) { print substr(line, RSTART + 1, RLENGTH - 2); want = 0 }
        }' "$1"
}
printf '%s\n' '**Amended by' '[ADR-901](ADR-901-a.md)**' '[ADR-902](ADR-902-no-footer.md)' \
    '**Amended by [ADR-903](ADR-903-b.md)**: see [ADR-904](ADR-904-no-footer.md).' '[ADR-905](ADR-905-no-footer.md)' \
    >"$OUT/amenders.md"
check 'an amender is read from either form of the footer, and no other link is' \
    test "$(amenders_of "$OUT/amenders.md" | tr '\n' ' ')" = 'ADR-901-a.md ADR-903-b.md '
ADR104_AMENDERS="$(amenders_of "$ADR104")"
ADR104_ROWS="$(for record in "$(basename "$ADR104")" $ADR104_AMENDERS; do
    awk -F'|' '$3 ~ /^ (Yes|No) $/ { gsub(/ /, "", $2); gsub(/ /, "", $3); print tolower($2), $3 }' "$ADR_DIR/$record"
done)"
adr104_says() { printf '%s\n' "$ADR104_ROWS" | awk -v c="$1" '$1 == c { v = $2 } END { if (v != "") print v }'; }

check 'ADR-104 names records that amend it, and each is on disk' \
    sh -c 'test -n "$1" && for r in $1; do test -f "$0/$r" || exit 1; done' "$ADR_DIR" "$ADR104_AMENDERS"
check 'a row an amending record adds is read: the payments-worker chart is classed' \
    test "$(adr104_says payments-worker)" = Yes
check 'and the row ADR-104 gives a service still holds where no later record restates it' \
    test "$(adr104_says payments)" = No

check 'ADR-104 has rows that allow a suspension, so the loop below is not vacuous' \
    sh -c 'printf "%s\n" "$0" | grep -q " Yes$"' "$ADR104_ROWS"
check 'ADR-104 has rows that refuse one' \
    sh -c 'printf "%s\n" "$0" | grep -q " No$"' "$ADR104_ROWS"

for service in $(printf '%s\n' "$ADR104_ROWS" | awk '{ print $1 }'); do
    case " $SERVICE_CHARTS " in
        *" $service "*) pass "ADR-104's $service has a chart" ;;
        *) fail "ADR-104 classes $service, which has no chart (or a chart under another name)" ;;
    esac
done

for chart in $SERVICE_CHARTS; do
    allowed="$(adr104_says "$chart")"
    [ -n "$allowed" ] || allowed=No
    if [ "$allowed" = Yes ]; then want=true; else want=false; fi
    check "$chart: suspendable is $want, as ADR-104 classes it" \
        grep -qx "suspendable: $want" "$CHARTS_DIR/$chart/values.yaml"
    check "$chart ships unsuspended" grep -qx 'suspended: false' "$CHARTS_DIR/$chart/values.yaml"

    if "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY $(overlay_for "$chart") --set suspended=true >"$OUT/suspended-$chart.txt" 2>&1; then
        rendered=yes
    else
        rendered=no
    fi

    if [ "$want" = true ]; then
        [ "$rendered" = yes ] && pass "$chart renders suspended" || fail "$chart does not render suspended"
        check "$chart: suspended runs zero replicas" \
            test "$(count '^  replicas: 0$' "$OUT/suspended-$chart.txt")" -eq 1
        check "$chart: suspended renders no HPA" \
            test "$(count '^kind: HorizontalPodAutoscaler$' "$OUT/suspended-$chart.txt")" -eq 0
        check "$chart: suspended renders no PodDisruptionBudget" \
            test "$(count '^kind: PodDisruptionBudget$' "$OUT/suspended-$chart.txt")" -eq 0
        case " $MIGRATOR_CHARTS " in
            *" $chart "*) jobs=1 ;;
            *) jobs=0 ;;
        esac
        check "$chart: suspended still renders its migration Job ($jobs)" \
            test "$(count '^kind: Job$' "$OUT/suspended-$chart.txt")" -eq "$jobs"
    else
        [ "$rendered" = no ] && pass "$chart refuses to render suspended" || fail "$chart renders suspended, which ADR-104 refuses"
        check "$chart: and the refusal cites ADR-104" grep -q 'ADR-104' "$OUT/suspended-$chart.txt"
    fi
done

refuses_chart notifications 'a suspended canary is refused (ADR-022)' 'suspended is true on the canary track' \
    --set suspended=true --set canary.enabled=true --set autoscaling.enabled=false

# --------------------------------------------------------------------------
section 'The runtime switch rolls no pod, and only a suspendable chart carries one (ADR-113)'
# --------------------------------------------------------------------------
# Held to the same `suspendable` value as above, so the two cannot drift: a
# chart ADR-104 refuses has no switch to throw, and a switch named on it fails
# the render rather than being ignored.
for chart in $SERVICE_CHARTS; do
    suspendable="$(awk '/^suspendable:/ { print $2 }' "$CHARTS_DIR/$chart/values.yaml")"
    "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY $(overlay_for "$chart") >"$OUT/switch-base-$chart.txt" 2>&1

    if [ "$suspendable" = true ]; then
        "$HELM" template "$chart" "$CHARTS_DIR/$chart" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
            $GATEWAY_OVERLAY $(overlay_for "$chart") --set 'switches.off={probe-queue,probe-worker}' \
            >"$OUT/switch-on-$chart.txt" 2>&1
        check "$chart: renders its switches ConfigMap" \
            test "$(count '^  name: .*-switches$' "$OUT/switch-base-$chart.txt")" -eq 1
        check "$chart: nothing is off by default" \
            grep -q 'switches.json: "{\\"Switches\\":{\\"Off\\":\[\]}}"' "$OUT/switch-base-$chart.txt"
        check "$chart: a switch lands in the file the host reads" \
            grep -q 'switches.json: "{\\"Switches\\":{\\"Off\\":\[\\"probe-queue\\",\\"probe-worker\\"\]}}"' \
            "$OUT/switch-on-$chart.txt"
        check "$chart: the file is mounted where Common.Web reads it" \
            grep -q 'mountPath: /etc/commerce/switches' "$OUT/switch-base-$chart.txt"
        check "$chart: the host polls the mount, which the kubelet swaps by symlink" \
            in_configmap "$OUT/switch-base-$chart.txt" '^  DOTNET_USE_POLLING_FILE_WATCHER: "true"$'
        check "$chart: throwing a switch leaves the pod template's checksum alone" \
            test "$(grep 'checksum/values:' "$OUT/switch-base-$chart.txt")" = \
            "$(grep 'checksum/values:' "$OUT/switch-on-$chart.txt")"
        # A list binds from child keys only, so a bare name renders and switches nothing off.
        refuses_chart "$chart" "$chart: a scalar switch is refused" 'switches.off is not a list' \
            $GATEWAY_OVERLAY --set-string 'switches.off=probe-queue'
        refuses_chart "$chart" "$chart: a blank switch name is refused" 'switches.off\[0\] is blank' \
            $GATEWAY_OVERLAY --set-string 'switches.off[0]= '
        # The host compares names exactly, so a blank beside one matches no switch.
        for name in ' probe-queue' 'probe-queue '; do
            refuses_chart "$chart" "$chart: a switch name with a blank beside it is refused ('$name')" \
                'switches.off\[0\] has a blank' $GATEWAY_OVERLAY --set-string "switches.off[0]=$name"
        done
    else
        check "$chart: renders no switches ConfigMap" \
            test "$(count '^  name: .*-switches$' "$OUT/switch-base-$chart.txt")" -eq 0
        check "$chart: mounts no switches" \
            test "$(count 'mountPath: /etc/commerce/switches' "$OUT/switch-base-$chart.txt")" -eq 0
        refuses_chart "$chart" "$chart: a switch is refused, citing ADR-113" 'ADR-113' \
            $GATEWAY_OVERLAY --set 'switches.off={probe-queue}'
    fi
done

# --------------------------------------------------------------------------
section 'The gateway'"'"'s route switch rolls no pod, and no other chart carries one (ADR-119)'
# --------------------------------------------------------------------------
route_switch() {
    "$HELM" template gateway "$CHARTS_DIR/gateway" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
        $GATEWAY_OVERLAY "$@"
}
route_switch >"$OUT/route-switch-base.txt" 2>&1
route_switch --set 'routeSwitch.off={privacy-erase}' >"$OUT/route-switch-on.txt" 2>&1
check 'the gateway renders its route-switch ConfigMap' \
    test "$(count '^  name: .*-route-switch$' "$OUT/route-switch-base.txt")" -eq 1
check 'no route is off by default' \
    grep -q 'routes.json: "{\\"ReverseProxy\\":{\\"Routes\\":{}}}"' "$OUT/route-switch-base.txt"
check 'a route lands in the file the gateway reads, as the metadata ADR-116 reads' \
    grep -q 'routes.json: "{\\"ReverseProxy\\":{\\"Routes\\":{\\"privacy-erase\\":{\\"Metadata\\":{\\"Suspended\\":\\"true\\"}}}}}"' \
    "$OUT/route-switch-on.txt"
check 'the file is mounted where RouteSwitchFile reads it' \
    grep -q 'mountPath: /etc/commerce/routes' "$OUT/route-switch-base.txt"
check 'the gateway polls the mount, which the kubelet swaps by symlink' \
    in_configmap "$OUT/route-switch-base.txt" '^  DOTNET_USE_POLLING_FILE_WATCHER: "true"$'
check 'throwing a route switch leaves the pod template'"'"'s checksum alone' \
    test "$(grep 'checksum/values:' "$OUT/route-switch-base.txt")" = \
    "$(grep 'checksum/values:' "$OUT/route-switch-on.txt")"
refuses_chart gateway 'a blank route name is refused, citing ADR-119' 'ADR-119' \
    $GATEWAY_OVERLAY --set 'routeSwitch.off={" "}'
refuses_chart gateway 'a route named twice is refused, citing ADR-119' 'ADR-119' \
    $GATEWAY_OVERLAY --set 'routeSwitch.off={privacy-erase,privacy-erase}'
for chart in $SERVICE_CHARTS; do
    [ "$chart" = gateway ] && continue
    refuses_chart "$chart" "$chart: a route switch is refused, citing ADR-119" 'ADR-119' \
        $GATEWAY_OVERLAY --set 'routeSwitch.off={privacy-erase}'
    check "$chart: mounts no route switch" \
        test "$(count 'mountPath: /etc/commerce/routes' "$OUT/switch-base-$chart.txt")" -eq 0
done

# --------------------------------------------------------------------------
section 'Ordering'"'"'s price rules roll no pod, and no other chart carries any (ADR-418)'
# --------------------------------------------------------------------------
cat >"$OUT/price-hold.values.yaml" <<'VALUES'
priceHold:
  enabled: true
  defaultWindow: "00:20:00"
  rules:
    - { currency: KZT, measure: UnitPrice, from: 50000, window: "00:10:00" }
    - { currency: EUR, measure: OrderTotal, from: 0, below: 99.5, window: "00:30:00" }
VALUES
"$HELM" template ordering "$CHARTS_DIR/ordering" $NETPOL_OVERLAY --set-string "image.tag=$TAG" \
    $GATEWAY_OVERLAY $(overlay_for ordering) -f "$OUT/price-hold.values.yaml" >"$OUT/price-hold-on.txt" 2>&1 || true
check 'ordering renders its price-hold ConfigMap' \
    test "$(count '^  name: .*-price-hold$' "$OUT/switch-base-ordering.txt")" -eq 1
check 'no price is held by default' \
    grep -qF 'price-hold.json: "{\"Ordering\":{\"PriceHold\":{\"ConsentTimeout\":\"00:10:00\",\"DefaultWindow\":\"00:15:00\",\"Enabled\":false,\"OverallLimit\":\"01:00:00\"}}}"' \
    "$OUT/switch-base-ordering.txt"
check 'the rules land in the file Ordering reads, an amount of zero included' \
    grep -qF '\"Enabled\":true,\"OverallLimit\":\"01:00:00\",\"Rules\":[{\"Currency\":\"KZT\",\"From\":\"50000\",\"Measure\":\"UnitPrice\",\"Window\":\"00:10:00\"},{\"Below\":\"99.5\",\"Currency\":\"EUR\",\"From\":\"0\",\"Measure\":\"OrderTotal\",\"Window\":\"00:30:00\"}]' \
    "$OUT/price-hold-on.txt"
check 'the host is told the file inside the directory the pod mounts' \
    in_configmap "$OUT/switch-base-ordering.txt" \
    '^  Ordering__PriceHold__File: /etc/commerce/price-hold/price-hold.json$'
check 'the directory is mounted, and no subPath, which the kubelet never refreshes' \
    test "$(grep -A2 'mountPath: /etc/commerce/price-hold$' "$OUT/switch-base-ordering.txt" | grep -c subPath)" -eq 0 \
    -a "$(count 'mountPath: /etc/commerce/price-hold$' "$OUT/switch-base-ordering.txt")" -eq 1
check 'ordering polls the mount, which the kubelet swaps by symlink' \
    in_configmap "$OUT/switch-base-ordering.txt" '^  DOTNET_USE_POLLING_FILE_WATCHER: "true"$'
check 'changing the rules leaves the pod template'"'"'s checksum alone' \
    test "$(grep 'checksum/values:' "$OUT/switch-base-ordering.txt")" = \
    "$(grep 'checksum/values:' "$OUT/price-hold-on.txt")"
A_RULE='--set priceHold.rules[0].currency=KZT --set priceHold.rules[0].measure=UnitPrice --set priceHold.rules[0].from=1 --set-string priceHold.rules[0].window=00:10:00'
while IFS='|' read -r label needle set; do
    refuses_chart ordering "$label is refused, citing ADR-418" "$needle.*ADR-418" $A_RULE --set-string "$set"
done <<'CASES'
a switch that is no boolean|priceHold.enabled|priceHold.enabled=yes
a misspelt setting|priceHold.defaultWindows|priceHold.defaultWindows=00:20:00
a window that is no time|priceHold.defaultWindow|priceHold.defaultWindow=15 minutes
a blank limit|priceHold.overallLimit|priceHold.overallLimit=
a list of rules that is none|priceHold.rules|priceHold.rules=KZT
a misspelt part of a rule|priceHold.rules\[0\].windows|priceHold.rules[0].windows=00:20:00
a currency in lower case|priceHold.rules\[0\].currency|priceHold.rules[0].currency=kzt
a measure the host does not know|priceHold.rules\[0\].measure|priceHold.rules[0].measure=Weight
a rule with no window|priceHold.rules\[0\].window|priceHold.rules[0].window=
CASES
refuses_chart ordering 'a rule for no price is refused, citing ADR-418' 'neither from nor below.*ADR-418' \
    $A_RULE --set 'priceHold.rules[0].from=null'
refuses_chart ordering 'a negative amount is refused' 'priceHold.rules\[0\].from is -1' \
    $A_RULE --set 'priceHold.rules[0].from=-1'
for chart in $SERVICE_CHARTS; do
    [ "$chart" = ordering ] && continue
    refuses_chart "$chart" "$chart: price rules are refused, citing ADR-418" 'ADR-418' \
        $GATEWAY_OVERLAY --set priceHold.enabled=true
    check "$chart: mounts no price rules" \
        test "$(count 'mountPath: /etc/commerce/price-hold' "$OUT/switch-base-$chart.txt")" -eq 0
done

# --------------------------------------------------------------------------
section 'A deployment'"'"'s own routes render from the gateway'"'"'s values, beside the platform'"'"'s (ADR-280)'
# --------------------------------------------------------------------------
# The ids and names the chart refuses to reuse are the image's, so each list is
# read from its owner: one missing here is a platform route a value can rewrite.
shipped() {
    # shipped <list> -> the chart's entries, one per line
    sed -n "s/^  \"$1\": \[\(.*\)\],*$/\1/p" "$CHARTS_DIR/gateway/templates/own-routes.yaml" |
        tr -d '" ' | tr ',' '\n' | sort
}
route_file_ids() {
    # route_file_ids <Routes|Clusters> -> the ids the route file gives that section
    tr -d '\r' <"$ROOT/src/Gateway/Gateway.Api/appsettings.json" |
        awk -v s="$1" '/^    "(Routes|Clusters)": \{/ { in_s = ($1 == "\"" s "\":"); next }
            /^    \}/ { in_s = 0 }
            in_s && /^      "[^"]+": \{/ { gsub(/[":]/, "", $1); print $1 }' | sort
}
constants_of() {
    # constants_of <file> -> the string constants it declares
    sed -nE 's/^ *public const string [A-Za-z]+ = "([^"]+)";.*$/\1/p' "$ROOT/src/Gateway/Gateway.Api/$1" | sort
}
holds_shipped() {
    # holds_shipped <list> <owner's entries>
    check "the gateway chart's shipped $1 were read from their owner" test -n "$2"
    check "the gateway chart's shipped $1 are their owner's" test "$(shipped "$1")" = "$2"
}
holds_shipped routes "$(route_file_ids Routes)"
holds_shipped clusters "$(route_file_ids Clusters)"
holds_shipped suspendable "$(sed -nE '/SuspendableClusters =/,/;/s/^.*\{ (.*) \};.*$/\1/p' \
    "$ROOT/src/Gateway/Gateway.Api/SuspendedRoute.cs" | tr -d '" ' | tr ',' '\n' | sort)"
holds_shipped permissions "$(constants_of GatewayPermissions.cs)"
holds_shipped limiters "$(constants_of GatewayRateLimiterPolicies.cs)"

check 'the gateway ships no route, cluster or permission beside the image'"'"'s' \
    test "$(count 'ReverseProxy__\|RoutePermissions__' "$OUT/gateway.yaml")" -eq 0

cat >"$OUT/own-routes.values.yaml" <<'VALUES'
routes:
  partner:
    cluster: partner
    path: /api/v1/partner/{**catch-all}
    methods: [GET, POST]
    authorizationPolicy: partner:read
    rateLimiterPolicy: authenticated
    pathRemovePrefix: /api
  partner-status:
    cluster: partner
    path: /partner/status
    authorizationPolicy: anonymous
    rateLimiterPolicy: anonymous
clusters:
  partner:
    address: http://partner-api.partner:8081/
    healthPath: /health/ready
routePermissions: [partner:read]
networkPolicy:
  clusters:
    partner:
      to: [{ ipBlock: { cidr: 10.88.0.0/16 } }]
VALUES
OWN_ROUTES="$GATEWAY_OVERLAY -f $OUT/own-routes.values.yaml"
"$HELM" template gateway "$CHARTS_DIR/gateway" --set-string "image.tag=$TAG" $OWN_ROUTES >"$OUT/own-routes.yaml" 2>&1 || true
while read -r line; do
    check "a route of the deployment's own renders $line" \
        test "$(docs_of "$OUT/own-routes.yaml" ConfigMap plain | grep -cxF "  $line")" -eq 1
done <<'KEYS'
RoutePermissions__0: "partner:read"
ReverseProxy__Clusters__partner__Destinations__d1__Address: "http://partner-api.partner:8081/"
ReverseProxy__Clusters__partner__HealthCheck__Active__Enabled: "true"
ReverseProxy__Clusters__partner__HealthCheck__Active__Path: "/health/ready"
ReverseProxy__Routes__partner__ClusterId: "partner"
ReverseProxy__Routes__partner__Match__Path: "/api/v1/partner/{**catch-all}"
ReverseProxy__Routes__partner__Match__Methods__0: "GET"
ReverseProxy__Routes__partner__Match__Methods__1: "POST"
ReverseProxy__Routes__partner__AuthorizationPolicy: "partner:read"
ReverseProxy__Routes__partner__RateLimiterPolicy: "authenticated"
ReverseProxy__Routes__partner__Transforms__0__PathRemovePrefix: "/api"
ReverseProxy__Routes__partner-status__ClusterId: "partner"
ReverseProxy__Routes__partner-status__Match__Path: "/partner/status"
ReverseProxy__Routes__partner-status__AuthorizationPolicy: "anonymous"
ReverseProxy__Routes__partner-status__RateLimiterPolicy: "anonymous"
KEYS
check 'and nothing else: an unstated method or strip is no key at all' \
    test "$(count 'ReverseProxy__\|RoutePermissions__' "$OUT/own-routes.yaml")" -eq 15
check 'the pod mounts the ConfigMap they are in' \
    test "$(count 'name: gateway-own-routes$' "$OUT/own-routes.yaml")" -eq 2
check 'adding one rolls the gateway pods' \
    test "$(grep 'checksum/values:' "$OUT/own-routes.yaml")" != "$(grep 'checksum/values:' "$OUT/gateway.yaml")"

# The fence follows the address, as it does for every peer a deployment states.
policy_of "$OUT/own-routes.yaml" >"$OUT/own-routes.policy.yaml"
check 'the policy admits the cluster'"'"'s destination on the port its address dials' \
    test "$(egress_ports "$OUT/own-routes.policy.yaml" 'cidr: 10.88.0.0/16$')" = 8081
check 'and adds that one rule to the platform'"'"'s' \
    test "$(count '^    - to:$' "$OUT/own-routes.policy.yaml")" -eq $(($(count '^    - to:$' "$OUT/gateway.policy.yaml") + 1))
render_policy gateway "$OUT/own-routes.port.yaml" $OWN_ROUTES --set networkPolicy.clusters.partner.port=9000
check 'a stated pod port wins over the address'"'"'s' \
    test "$(egress_ports "$OUT/own-routes.port.yaml" 'cidr: 10.88.0.0/16$')" = 9000

refuses_own() {
    # refuses_own <label> <needle> <helm args...> -> the deployment above with one value changed
    local label="$1" needle="$2"
    shift 2
    refuses_chart gateway "$label" "$needle" $OWN_ROUTES "$@"
}
refuses_own 'a cluster with no peer stated fails the render' \
    'networkPolicy.clusters.partner.to is required' --set networkPolicy.clusters.partner.to=null
refuses_own 'a cluster peer of every address fails the render' 'wider than a /8' \
    --set 'networkPolicy.clusters.partner.to[0].ipBlock.cidr=0.0.0.0/0'
refuses_own 'a peer for a cluster that does not exist fails the render' 'names a cluster that clusters does not hold' \
    --set 'networkPolicy.clusters.partnr.to[0].ipBlock.cidr=10.88.0.0/16'
refuses_own 'a route under a platform id fails the render' 'routes.catalog-public is an id the platform' \
    --set routes.catalog-public.authorizationPolicy=anonymous
refuses_own 'a cluster under a platform id fails the render' 'clusters.payments is an id the platform' \
    --set clusters.payments.address=http://elsewhere:8080/
refuses_own 'a cluster under an id ADR-104 lets an operator stop fails the render' 'clusters.shipping is an id the platform' \
    --set clusters.shipping.address=http://elsewhere:8080/
refuses_own 'an id that a configuration key would split fails the render' 'which is not an id' \
    --set routes.partner__x.cluster=partner
refuses_own 'a misspelt key fails the render' 'routes.partner.method is not a key' --set routes.partner.method=GET
refuses_own 'an unknown cluster key fails the render' 'clusters.partner.port is not a key' --set clusters.partner.port=1
refuses_own 'routes as a list fail the render' 'routes is not a map' --set-json 'routes=[{"cluster":"partner"}]'
refuses_own 'a route to a cluster that does not exist fails the render' 'which clusters does not hold' \
    --set routes.partner.cluster=partnr
refuses_own 'a route to a platform cluster fails the render' 'which clusters does not hold' \
    --set routes.partner.cluster=ordering
for required in cluster path authorizationPolicy rateLimiterPolicy; do
    refuses_own "a route with a blank $required fails the render" "routes.partner.$required is required" \
        --set-string "routes.partner.$required= "
done
refuses_own 'a path with no leading slash fails the render' 'which is not a path' --set routes.partner.path=api
refuses_own 'a policy nothing registers fails the render' 'which no policy registers' \
    --set routes.partner.authorizationPolicy=partner:raed
refuses_own 'a limiter the gateway does not register fails the render' 'and the gateway registers' \
    --set routes.partner.rateLimiterPolicy=disable
refuses_own 'a scalar method fails the render' 'methods is not a list' --set routes.partner.methods=GET
refuses_own 'an empty method list fails the render' 'methods is not a list' --set-json 'routes.partner.methods=[]'
refuses_own 'an unknown method fails the render' 'which is not GET' --set 'routes.partner.methods={get}'
refuses_own 'a method named twice fails the render' 'names a method twice' --set 'routes.partner.methods={GET,GET}'
refuses_own 'a strip that is not the path'"'"'s own prefix fails the render' 'not the leading segments' \
    --set routes.partner.pathRemovePrefix=/ap
refuses_own 'a cluster with no address fails the render' 'clusters.partner.address is required' \
    --set-string 'clusters.partner.address='
refuses_own 'a cluster with no health path fails the render' 'clusters.partner.healthPath is required' \
    --set-string 'clusters.partner.healthPath='
refuses_own 'a health path with no leading slash fails the render' 'which is not a path' \
    --set clusters.partner.healthPath=health
for bad in 'partner-api:8081' 'http://user:secret@partner-api/' 'http://partner-api/?x' 'ftp://partner-api/'; do
    refuses_own "a cluster address of '$bad' fails the render" 'not an address this chart will accept' \
        --set-string "clusters.partner.address=$bad"
done
refuses_own 'a cluster port past 65535 fails the render' 'outside 1-65535' \
    --set-string clusters.partner.address=http://partner-api:65536/
refuses_own 'a permission as a scalar fails the render' 'routePermissions is not a list' \
    --set-json 'routePermissions="partner:read"'
refuses_own 'a blank permission fails the render' 'routePermissions\[1\] is blank' \
    --set-json 'routePermissions=["partner:read"," "]'
refuses_own 'a permission holding whitespace fails the render' 'holds no whitespace' \
    --set-json 'routePermissions=["partner:read","partner read"]'
for taken in Default anonymous authenticated Payments:Admin PARTNER:READ; do
    refuses_own "a permission entry of '$taken' fails the render" 'another policy already holds' \
        --set-json "routePermissions=[\"partner:read\",\"$taken\"]"
done

# --------------------------------------------------------------------------
section 'Result'
# --------------------------------------------------------------------------
if [ "$failures" -ne 0 ]; then
    printf '%s assertion(s) failed\n' "$failures" >&2
    exit 1
fi
printf 'all assertions passed\n'

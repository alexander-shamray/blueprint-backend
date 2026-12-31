# Removed with: Privacy
# shellcheck shell=bash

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
refuses_foreign web-bff 'the holder set is refused on a chart that is not Privacy'     'privacy.enabled is true on the web-bff chart'     --set privacy.enabled=true --set 'privacy.responders={ordering}'     --set-string privacy.completionSlo=30.00:00:00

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

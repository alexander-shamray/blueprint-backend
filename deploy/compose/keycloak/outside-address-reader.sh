#!/bin/bash
# Creates the realm client of one service outside the platform that reads delivery addresses (ADR-343): the grant
# and the cap §11.5 gives shipping-worker, under a name of its own. Run it where kcadm.sh is logged in as an
# administrator. It prints the secret Keycloak made and nothing else, and refuses a name the realm already has.
set -euo pipefail
kcadm=/opt/keycloak/bin/kcadm.sh
role=orders:delivery-address

# One value of one answer, without the carriage return kcadm ends a line with.
value() { "$kcadm" get "$@" -r "$realm" --format csv --noquotes | tr -d '\r'; }

# A function, since the script is read from stdin and has to be read whole before kcadm shares that stdin.
main() {
    name=${1:-}
    realm=${2:-commerce}
    if ! [[ $name =~ ^[a-z][a-z0-9-]*$ ]]; then
        echo "outside-address-reader: give the client a name of lower-case letters, digits and hyphens" >&2
        exit 2
    fi

    api=$(value clients -q clientId=commerce-api --fields id)
    role_id=$(value "clients/$api/roles/$role" --fields id)

    client=$("$kcadm" create clients -r "$realm" -i -s "clientId=$name" -s enabled=true \
        -s protocol=openid-connect -s publicClient=false -s serviceAccountsEnabled=true \
        -s standardFlowEnabled=false -s implicitFlowEnabled=false -s directAccessGrantsEnabled=false \
        -s fullScopeAllowed=false -s 'defaultClientScopes=["basic","commerce-api"]' \
        -s 'optionalClientScopes=[]' | tr -d '\r')
    # Half a client is a refused read with no reason, and its name would refuse the next run.
    trap '"$kcadm" delete "clients/$client" -r "$realm"' ERR

    "$kcadm" create "clients/$client/scope-mappings/clients/$api" -r "$realm" \
        -b "[{\"id\":\"$role_id\",\"name\":\"$role\"}]"
    account=$(value "clients/$client/service-account-user" --fields id)
    "$kcadm" add-roles -r "$realm" --uid "$account" --cclientid commerce-api --rolename "$role"

    # Assigned, since a failure inside value() itself leaves without this function's trap.
    secret=$(value "clients/$client/client-secret" --fields value)
    echo "$secret"
}

main "$@"

#!/bin/bash
# docker-compose.short-access-token.yml's entrypoint (§14.1): Keycloak as infrastructure.yml starts it, plus one
# client-level access.token.lifespan on web-app, set through the admin API once the import has landed. The realm file
# is left as it stands, so RealmImportTests still reads §11.3's lifetime there. The marker is what the override's
# healthcheck reads, so `up --wait` never returns while web-app still issues full-length tokens.
set -u
kcadm=/opt/keycloak/bin/kcadm.sh
config=/tmp/kcadm.config
marker=/tmp/web-app-access-token-set
rm -f "$marker"

(
    # The import runs during startup, so a login can succeed before the realm is there: ask until web-app is found.
    attempts=90
    id=""
    until [ -n "$id" ]; do
        attempts=$((attempts - 1))
        if [ "$attempts" -le 0 ]; then
            echo "short-access-token: web-app never appeared in the commerce realm" >&2
            exit 1
        fi
        sleep 2
        "$kcadm" config credentials --config "$config" --server http://localhost:8080 --realm master \
            --user "$KC_BOOTSTRAP_ADMIN_USERNAME" --password "$KC_BOOTSTRAP_ADMIN_PASSWORD" >/dev/null 2>&1 || continue
        id=$("$kcadm" get clients --config "$config" -r commerce -q clientId=web-app --fields id \
            --format csv --noquotes 2>/dev/null | tr -d '\r')
    done

    "$kcadm" update "clients/$id" --config "$config" -r commerce \
        -s "attributes.\"access.token.lifespan\"=$WEB_APP_ACCESS_TOKEN_LIFESPAN" &&
        touch "$marker" &&
        echo "short-access-token: web-app's access tokens now live $WEB_APP_ACCESS_TOKEN_LIFESPAN seconds"
) &

exec /opt/keycloak/bin/kc.sh "$@"

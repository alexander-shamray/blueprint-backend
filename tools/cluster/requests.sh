# Asks payments-api for its channels about five times a second, one connection each so that every pod of either track
# is reached, and prints `ok` or what went wrong. Read by the shell of the broker's image (traffic.py).
n=0
while :; do
  # Well inside the realm's token lifetime.
  if [ $((n % 300)) -eq 0 ]; then
    answer=$(wget -q -O - -T 30 \
      --post-data 'grant_type=password&client_id=web-app&username=demo&password=demo' \
      https://keycloak.stores:8443/realms/commerce/protocol/openid-connect/token 2>&1) || {
      echo "no token: $answer"
      sleep 1
      continue
    }
    token=$(printf %s "$answer" | sed 's/.*"access_token":"\([^"]*\)".*/\1/')
  fi
  n=$((n + 1))
  if error=$(wget -q -O /dev/null -T 10 --header "Authorization: Bearer $token" \
    http://payments-api:8080/v1/payments/channels 2>&1); then
    echo ok
  else
    echo "$(date -u +%T) $error"
  fi
  sleep 0.2
done

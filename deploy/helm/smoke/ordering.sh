# Removed with: Ordering
# shellcheck shell=bash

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
refuses_foreign web-bff 'a tax table is refused on a chart that is not Ordering' \
    'jurisdiction.tax is set on the web-bff chart' $TAXED --set jurisdiction.enabled=true \
    --set jurisdiction.tax.rates.standard=0.2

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
refuses_foreign web-bff 'a delivery charge is refused on a chart that is not Ordering' \
    'pricing is set on the web-bff chart' --set $EUR.amount=5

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
refuses_foreign web-bff 'a pricing service is refused on a chart that is not Ordering' \
    'pricing is set on the web-bff chart' $SERVICE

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

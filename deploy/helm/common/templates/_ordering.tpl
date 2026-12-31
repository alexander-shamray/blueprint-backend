{{- /* Removed with: Ordering */}}

{{- /* An amount of money as text, since `--set` and YAML may each hand one over as a string or a number: below the
ceiling and no finer than the scale of the host's money columns (§7.2). Arguments: the value and its values path. */}}
{{- define "commerce.amount" -}}
{{- $text := index . 0 | toString -}}
{{- if not (regexMatch "^[0-9]{1,15}(\\.[0-9]{1,4})?$" $text) -}}
{{- fail (printf "%s is %s, which is not an amount this chart will accept: zero or more, with at most four decimal places. Quote one YAML would print with an exponent (ADR-345)." (index . 1) $text) -}}
{{- end -}}
{{- $text -}}
{{- end -}}

{{- define "commerce.ordering.config" -}}
{{- if (.Values.jurisdiction).enabled }}
{{- $tax := .Values.jurisdiction.tax | default dict }}
{{- $rates := $tax.rates | default dict }}
{{- if or $rates $tax.defaultCategory }}
{{- /* ADR-337's table, the one member a deployment may leave unstated: no rate
and no default render no key, and no line bears tax. `--set` and YAML may each hand
over a rate as a string or a number, so the text is what is checked. */}}
{{- if ne .Chart.Name "ordering" }}
{{- fail (printf "jurisdiction.tax is set on the %s chart, and only ordering taxes a line (ADR-337): it would be a table nothing reads." .Chart.Name) }}
{{- end }}
{{- if not (kindIs "map" $rates) }}
{{- fail "jurisdiction.tax.rates is not a map of tax category to rate, as in {standard: 0.2} (ADR-337)." }}
{{- end }}
{{- if not (or (kindIs "bool" $tax.pricesIncludeTax) (has $tax.pricesIncludeTax (list "true" "false"))) }}
{{- fail (printf "jurisdiction.tax.pricesIncludeTax is %v, which is not a boolean. It decides whether tax is inside a price or on top of it, so a deployment that states a rate states this too (ADR-337)." $tax.pricesIncludeTax) }}
{{- end }}
{{- $standard := include "commerce.require" (list $tax.defaultCategory "jurisdiction.tax.defaultCategory is required once jurisdiction.tax.rates names a category: a product that names none, or one the table lacks, is taxed at it, and the host refuses a table without one at start (ADR-337).") }}
{{- if not (hasKey $rates $standard) }}
{{- fail (printf "jurisdiction.tax.defaultCategory is %q, which jurisdiction.tax.rates gives no rate; the host refuses that at start (ADR-337)." $standard) }}
{{- end }}
Ordering__Jurisdiction__Tax__PricesIncludeTax: {{ $tax.pricesIncludeTax | toString | quote }}
Ordering__Jurisdiction__Tax__DefaultCategory: {{ $standard | quote }}
{{- range $category, $rate := $rates }}
{{- if not (regexMatch "^[a-z0-9-]{1,50}$" $category) }}
{{- fail (printf "jurisdiction.tax.rates names %q, which is not a tax category the host will accept: one to fifty lower-case letters, digits and hyphens (ADR-337)." $category) }}
{{- end }}
{{- $text := $rate | toString }}
{{- if not (regexMatch "^(0(\\.[0-9]{1,6})?|1(\\.0{1,6})?)$" $text) }}
{{- fail (printf "jurisdiction.tax.rates.%s is %v, which is not a rate this chart will accept: from 0 to 1 with at most six decimal places, so twenty per cent is 0.2. Quote a rate YAML would print with an exponent (ADR-337)." $category $rate) }}
{{- end }}
Ordering__Jurisdiction__Tax__Rates__{{ $category }}: {{ $text | quote }}
{{- end }}
{{- end }}
{{- end }}
{{- if .Values.priceHold }}
{{- /* Where the chart that renders ADR-418's file mounts it. */}}
Ordering__PriceHold__File: /etc/commerce/price-hold/price-hold.json
{{- end }}
{{- if .Values.pricing }}
{{- /* ADR-345's charges beside the goods: nothing stated renders no key, and an order costs its goods. What the
host refuses at start is refused here, but for an amount of up to four decimal places that is finer than its
currency's minor unit, whose one table is the host's (ADR-067). */}}
{{- $delivery := .Values.pricing.delivery | default dict }}
{{- $charges := $delivery.charges | default dict }}
{{- $rated := ((.Values.jurisdiction).tax).rates | default dict }}
{{- if not (kindIs "map" $charges) }}
{{- fail "pricing.delivery.charges is not a map of currency to charge, as in {EUR: {amount: 4.90}} (ADR-345)." }}
{{- end }}
{{- range $currency, $charge := $charges }}
{{- $path := printf "pricing.delivery.charges.%s" $currency }}
{{- if not (regexMatch "^[A-Z]{3}$" $currency) }}
{{- fail (printf "pricing.delivery.charges names %q, which is not a currency: three upper-case letters, or the host finds the charge for no order (ADR-345)." $currency) }}
{{- end }}
{{- if not (kindIs "map" $charge) }}
{{- fail (printf "%s is not a map of amount and waivedAbove, as in {amount: 4.90, waivedAbove: 50} (ADR-345)." $path) }}
{{- end }}
{{- if kindIs "invalid" $charge.amount }}
{{- fail (printf "%s.amount is required: a currency delivered to for nothing is stated at 0 (ADR-345)." $path) }}
{{- end }}
Ordering__Pricing__Delivery__Charges__{{ $currency }}__Amount: {{ include "commerce.amount" (list $charge.amount (printf "%s.amount" $path)) | quote }}
{{- if not (kindIs "invalid" $charge.waivedAbove) }}
Ordering__Pricing__Delivery__Charges__{{ $currency }}__WaivedAbove: {{ include "commerce.amount" (list $charge.waivedAbove (printf "%s.waivedAbove" $path)) | quote }}
{{- end }}
{{- end }}
{{- with $delivery.taxCategory }}
{{- if not (hasKey $rated (toString .)) }}
{{- fail (printf "pricing.delivery.taxCategory is %q, which jurisdiction.tax.rates gives no rate; the host refuses that at start (ADR-345)." (toString .)) }}
{{- end }}
Ordering__Pricing__Delivery__TaxCategory: {{ . | quote }}
{{- end }}
{{- with .Values.pricing.tipTaxCategory }}
{{- if not (hasKey $rated (toString .)) }}
{{- fail (printf "pricing.tipTaxCategory is %q, which jurisdiction.tax.rates gives no rate; the host refuses that at start (ADR-345)." (toString .)) }}
{{- end }}
Ordering__Pricing__TipTaxCategory: {{ . | quote }}
{{- end }}
{{- /* ADR-347's pricing service, over HTTPS unconditionally, as `commerce.requireUrl` argues; its key is
commerce.env's. Empty is the built-in rule above, whose settings the host refuses beside it. */}}
{{- if (.Values.pricing.service).baseUrl }}
{{- if or $charges $delivery.taxCategory }}
{{- fail "pricing.service.baseUrl names a pricing service beside pricing.delivery, which is the built-in rule's: the service answers with its own charges, and the host refuses to start with both (ADR-347)." }}
{{- end }}
Ordering__Pricing__Mode: "External"
Ordering__Pricing__BaseUrl: {{ include "commerce.requireUrl" (list .Values.pricing.service.baseUrl "pricing.service.baseUrl names the service every order's content and the key are sent to.") | quote }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.ordering.refusals" -}}
{{- if and .Values.pricing (ne .Chart.Name "ordering") }}
{{- fail (printf "pricing is set on the %s chart, and only ordering prices what stands beside an order's goods (ADR-345): it would be a charge nothing reads." .Chart.Name) }}
{{- end }}
{{- if and .Values.priceHold (ne .Chart.Name "ordering") }}
{{- fail (printf "priceHold is set on the %s chart, and only the ordering chart renders the ConfigMap it mounts: the pod would wait for it forever (ADR-418)." .Chart.Name) }}
{{- end }}
{{- end -}}

{{- /* ADR-337's table is no window, so the shared half of `jurisdiction` leaves it to this part's config. */}}
{{- define "commerce.ordering.jurisdictionTables" -}}
tax
{{- end -}}

{{- /* ADR-418's price rules, which the host reads again while it runs. */}}
{{- define "commerce.ordering.reloaded" -}}
priceHold
{{- end -}}

{{- define "commerce.ordering.volumes" -}}
{{- if .Values.priceHold }}
- name: price-hold
  configMap:
    name: {{ include "commerce.instanceName" . }}-price-hold
{{- end }}
{{- end -}}

{{- /* A directory, not a subPath, as every file the host reads again (ADR-113). */}}
{{- define "commerce.ordering.volumeMounts" -}}
{{- if .Values.priceHold }}
- name: price-hold
  mountPath: /etc/commerce/price-hold
  readOnly: true
{{- end }}
{{- end -}}

{{- define "commerce.ordering.env" -}}
{{- if ((.Values.pricing).service).baseUrl }}
- name: Ordering__Pricing__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.pricing.service.apiKeySecretRef).name "pricing.service.apiKeySecretRef.name is required while pricing.service.baseUrl names a service. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.pricing.service.apiKeySecretRef).key "pricing.service.apiKeySecretRef.key is required while pricing.service.baseUrl names a service.") | quote }}
{{- end }}
{{- end -}}

{{- define "commerce.ordering.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if ((.Values.pricing).service).baseUrl }}
{{ include "commerce.networkPolicyEgress" (list ($np.pricing).to "pricing.to" "pricing.service.baseUrl names the pricing service this host calls (ADR-348)." (($np.pricing).port | default (include "commerce.urlPort" .Values.pricing.service.baseUrl))) }}
{{- end }}
{{- end -}}

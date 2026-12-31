{{- /* Removed with: Receipts */}}

{{- /* ADR-363's fiscal channels but the default, validated and returned as JSON by name. The names are held to
what ADR-251 holds a payment channel's to, for its reasons. Called only when `fiscal.enabled`. */}}
{{- define "commerce.fiscalChannels" -}}
{{- $channels := dict -}}
{{- $seen := dict "default" true -}}
{{- range $name, $c := (.Values.fiscal.channels | default dict) }}
{{- if hasKey $seen (lower $name) }}
{{- fail (printf "fiscal.channels holds %q, which is `default`, the channel fiscal.baseUrl addresses, or differs from another name only in case. Configuration keys are case-insensitive, so the host would read one channel (ADR-363)." $name) }}
{{- end }}
{{- $_ := set $seen (lower $name) true }}
{{- if or (not (regexMatch "^[A-Za-z0-9_-]{1,64}$" $name)) (contains "__" $name) (hasPrefix "_" $name) (hasSuffix "_" $name) }}
{{- fail (printf "fiscal.channels holds the name %q, which the host or its configuration keys would refuse: ASCII letters, digits, '-' and '_', at most 64 characters, with no '__' and no '_' at either end (ADR-363)." $name) }}
{{- end }}
{{- $at := printf "fiscal.channels.%s" $name }}
{{- $key := $c.apiKeySecretRef | default dict }}
{{- $_ := set $channels $name (dict "baseUrl" (include "commerce.requireUrl" (list $c.baseUrl (printf "%s.baseUrl is required: AddFiscalChannel reads it eagerly and throws naming the key, so the host does not start (§15.4)." $at))) "apiKeyName" (include "commerce.require" (list $key.name (printf "%s.apiKeySecretRef.name is required. The key is a reference, never a value (§15.3)." $at))) "apiKeyKey" (include "commerce.require" (list $key.key (printf "%s.apiKeySecretRef.key is required." $at)))) }}
{{- end }}
{{- $channels | toJson -}}
{{- end -}}

{{- define "commerce.receipts.config" -}}
{{- if (.Values.fiscal).enabled }}
{{- /* ADR-357's fiscal channel, over HTTPS, which `commerce.requireUrl` argues, and the seller every receipt names. The two texts must
be strings: a tax id written unquoted is a number to YAML, which drops a leading zero or prints an exponent, and
the host would put that on every receipt. */}}
{{- $fiscal := .Values.fiscal }}
Fiscal__BaseUrl: {{ include "commerce.requireUrl" (list $fiscal.baseUrl "fiscal.baseUrl is required when fiscal.enabled: AddFiscalChannel reads it eagerly and throws naming the key, so the host does not start (§15.4).") | quote }}
{{- range $member, $key := dict "sellerName" "Fiscal__SellerName" "sellerTaxId" "Fiscal__SellerTaxId" }}
{{- $stated := get $fiscal $member }}
{{- if not (or (kindIs "string" $stated) (kindIs "invalid" $stated)) }}
{{- fail (printf "fiscal.%s is not a string: quote it, or YAML reads its digits as a number and the receipts carry another text (ADR-357)." $member) }}
{{- end }}
{{ $key }}: {{ include "commerce.require" (list $stated (printf "fiscal.%s is required when fiscal.enabled: every receipt names the seller, and FiscalOptions refuses to boot without it (ADR-357)." $member)) | quote }}
{{- end }}
{{- if $fiscal.giveUpAge }}
Fiscal__GiveUpAge: {{ include "commerce.timeSpan" (list $fiscal.giveUpAge "fiscal.giveUpAge" "fiscal.giveUpAge is blank." "FiscalOptions binds it at start (ADR-357).") | quote }}
{{- end }}
{{- $fiscalChannels := include "commerce.fiscalChannels" . | fromJson }}
{{- range $name, $c := $fiscalChannels }}
Fiscal__Channels__{{ $name }}__BaseUrl: {{ $c.baseUrl | quote }}
{{- end }}
{{- range $map, $key := dict "byPaymentChannel" "Fiscal__ByPaymentChannel" "paymentMeans" "Fiscal__PaymentMeans" }}
{{- $seen := dict }}
{{- range $name, $value := (get $fiscal $map | default dict) }}
{{- if hasKey $seen (lower $name) }}
{{- fail (printf "fiscal.%s holds %q and a name that differs from it only in case. Configuration keys are case-insensitive, so the host would read one of the two (ADR-363)." $map $name) }}
{{- end }}
{{- $_ := set $seen (lower $name) true }}
{{- if or (not (regexMatch "^[A-Za-z0-9_-]{1,64}$" $name)) (contains "__" $name) (hasPrefix "_" $name) (hasSuffix "_" $name) }}
{{- fail (printf "fiscal.%s holds %q, which no payment channel this chart renders is called (ADR-251)." $map $name) }}
{{- end }}
{{- if and (eq $map "byPaymentChannel") (ne (toString $value) "default") (not (hasKey $fiscalChannels (toString $value))) }}
{{- fail (printf "fiscal.byPaymentChannel.%s names %q, which fiscal.channels does not hold. The host refuses to start unless it names a configured channel or `default` (ADR-363)." $name (toString $value)) }}
{{- end }}
{{- if and (eq $map "paymentMeans") (not (regexMatch "^[a-z0-9-]{1,50}$" (toString $value))) }}
{{- fail (printf "fiscal.paymentMeans.%s is %q, which is not a code of lower-case letters, digits and hyphens; the host refuses to start on it (ADR-363)." $name (toString $value)) }}
{{- end }}
{{ $key }}__{{ $name }}: {{ toString $value | quote }}
{{- end }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.receipts.refusals" -}}
{{- if and (or (.Values.fiscal).apiKeySecretRef (.Values.fiscal).baseUrl (.Values.fiscal).sellerName (.Values.fiscal).sellerTaxId (.Values.fiscal).giveUpAge (.Values.fiscal).channels (.Values.fiscal).byPaymentChannel (.Values.fiscal).paymentMeans) (not (.Values.fiscal).enabled) }}
{{- fail "fiscal.enabled is false but a fiscal setting is set. Receipts reads its four required keys at start (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (.Values.fiscal).enabled (ne .Chart.Name "receipts") }}
{{- fail (printf "fiscal.enabled is true on the %s chart, and only receipts asks a fiscal channel (ADR-357). This would mount the channel's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- end -}}

{{- define "commerce.receipts.env" -}}
{{- if (.Values.fiscal).enabled }}
- name: Fiscal__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.fiscal.apiKeySecretRef).name "fiscal.apiKeySecretRef.name is required when fiscal.enabled. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.fiscal.apiKeySecretRef).key "fiscal.apiKeySecretRef.key is required when fiscal.enabled.") | quote }}
{{- range $name, $c := (include "commerce.fiscalChannels" . | fromJson) }}
- name: Fiscal__Channels__{{ $name }}__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ $c.apiKeyName | quote }}
      key: {{ $c.apiKeyKey | quote }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.receipts.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if (.Values.fiscal).enabled }}
{{- /* One rule per distinct port, since each channel has an address of its own. */}}
{{- $fiscalPorts := dict (include "commerce.urlPort" .Values.fiscal.baseUrl) true }}
{{- range $c := (include "commerce.fiscalChannels" . | fromJson) }}
{{- $_ := set $fiscalPorts (include "commerce.urlPort" $c.baseUrl) true }}
{{- end }}
{{- range $port := (($np.fiscal).port | default (keys $fiscalPorts | sortAlpha | join ",") | toString | splitList ",") }}
{{ include "commerce.networkPolicyEgress" (list ($np.fiscal).to "fiscal.to" "fiscal.enabled says this host asks a fiscal channel (ADR-357)." $port) }}
{{- end }}
{{- end }}
{{- end -}}

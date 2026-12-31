{{- /* Removed with: Payments */}}

{{- /* §3.2's payment channels, read once, validated and returned as JSON:
`default` is the channel a new intent takes and `channels` maps each name to its
settings. The map, the flat keys that render `default` beside it, and the
narrowing of a name past the host's are ADR-251's, and the kind with no
address or key ADR-271's. Called only when `paymentProvider.enabled`. */}}
{{- define "commerce.paymentChannels" -}}
{{- $pp := .Values.paymentProvider -}}
{{- $channels := dict -}}
{{- $default := "" -}}
{{- if $pp.channels }}
{{- if or $pp.baseUrl $pp.notificationSecretRef $pp.notificationSecretPreviousRef $pp.returnUrl $pp.description $pp.locale }}
{{- fail "paymentProvider.channels is stated beside paymentProvider.baseUrl, a flat notification secret reference, or a flat returnUrl, description or locale. The flat keys render the one channel `default` and the map renders every channel, so a chart given both would have to guess; state the channels in the map alone (§3.2)." }}
{{- end }}
{{- $seen := dict }}
{{- range $name, $c := $pp.channels }}
{{- if hasKey $seen (lower $name) }}
{{- fail (printf "paymentProvider.channels holds %q and a name that differs from it only in case. Configuration keys are case-insensitive, so the host would read one channel with whichever value comes last, and one provider's key could go to the other's address (ADR-251)." $name) }}
{{- end }}
{{- $_ := set $seen (lower $name) true }}
{{- if or (not (regexMatch "^[A-Za-z0-9_-]{1,64}$" $name)) (contains "__" $name) (hasPrefix "_" $name) (hasSuffix "_" $name) }}
{{- fail (printf "paymentProvider.channels holds the name %q, which the host or its configuration keys would refuse: ASCII letters, digits, '-' and '_', at most 64 characters, with no '__' and no '_' at either end. The first three are AddPaymentChannels' rule and ProviderLimits.MaxChannelNameLength's 64; the rest is this chart's own (ADR-251)." $name) }}
{{- end }}
{{- $at := printf "paymentProvider.channels.%s" $name }}
{{- $key := $c.apiKeySecretRef | default dict }}
{{- $entry := dict }}
{{- $texts := include "commerce.channelTexts" (list $c $at) | fromJson }}
{{- if $c.kind }}
{{- if ne (toString $c.kind) "on-delivery" }}
{{- fail (printf "%s.kind is not \"on-delivery\", the one kind a channel states: the host refuses to start on any other, and a channel with a provider states none (ADR-271)." $at) }}
{{- end }}
{{- range $stated := list "baseUrl" "apiKeySecretRef" "returnUrl" "description" "locale" }}
{{- if index $c $stated }}
{{- fail (printf "%s.%s is stated, and a channel whose kind is on-delivery has no provider: the host refuses to start with it (ADR-271)." $at $stated) }}
{{- end }}
{{- end }}
{{- if not $c.notificationSecretRef }}
{{- fail (printf "%s.notificationSecretRef is required: a channel whose kind is on-delivery learns what was collected from its signed reports alone, and the host refuses to start without the secret (ADR-271)." $at) }}
{{- end }}
{{- $_ := set $entry "kind" "on-delivery" }}
{{- else }}
{{- $entry = dict "baseUrl" (include "commerce.requireUrl" (list $c.baseUrl (printf "%s.baseUrl is required: AddPaymentChannels reads it eagerly and throws naming the key, so the host does not start (§15.4)." $at))) "apiKeyName" (include "commerce.require" (list $key.name (printf "%s.apiKeySecretRef.name is required. The key is a reference, never a value (§15.3)." $at))) "apiKeyKey" (include "commerce.require" (list $key.key (printf "%s.apiKeySecretRef.key is required." $at))) }}
{{- $entry = merge $entry $texts }}
{{- end }}
{{- range $ref := list "notificationSecretRef" "notificationSecretPreviousRef" }}
{{- with (index $c $ref) }}
{{- $_ := set $entry $ref (dict "name" (include "commerce.require" (list .name (printf "%s.%s.name is required when the reference is stated. The secret is a reference, never a value (§15.3)." $at $ref))) "key" (include "commerce.require" (list .key (printf "%s.%s.key is required when the reference is stated." $at $ref)))) }}
{{- end }}
{{- end }}
{{- if not (kindIs "invalid" $c.offered) }}
{{- if not (or (kindIs "bool" $c.offered) (has $c.offered (list "true" "false"))) }}
{{- fail (printf "%s.offered is %v, which is not a boolean: this chart accepts true or false only (ADR-435)." $at $c.offered) }}
{{- end }}
{{- $_ := set $entry "offered" (toString $c.offered) }}
{{- end }}
{{- $_ := set $channels $name $entry }}
{{- end }}
{{- $default = include "commerce.require" (list $pp.defaultChannel "paymentProvider.defaultChannel is required beside paymentProvider.channels: the host refuses to start unless it names one of them (ADR-234).") }}
{{- if not (hasKey $channels $default) }}
{{- fail (printf "paymentProvider.defaultChannel names %q, which paymentProvider.channels does not hold. The host refuses to start unless it names a configured channel (ADR-234)." $default) }}
{{- end }}
{{- if eq (toString (index $channels $default).offered) "false" }}
{{- fail (printf "paymentProvider.channels.%s.offered is false, and paymentProvider.defaultChannel names that channel. An order that names no channel is paid through the default, so the host refuses to start: name another default first (ADR-435)." $default) }}
{{- end }}
{{- else }}
{{- if $pp.defaultChannel }}
{{- fail "paymentProvider.defaultChannel is stated with no paymentProvider.channels. The flat keys render the one channel `default`, which is then the default; state the map to choose another (ADR-234)." }}
{{- end }}
{{- $default = "default" }}
{{- $key := $pp.apiKeySecretRef | default dict }}
{{- $entry := dict "baseUrl" (include "commerce.requireUrl" (list $pp.baseUrl "paymentProvider.baseUrl is required when paymentProvider.enabled: AddPaymentChannels reads it eagerly and throws naming the key, so the host does not start (§15.4).")) "apiKeyName" (include "commerce.require" (list $key.name "paymentProvider.apiKeySecretRef.name is required when paymentProvider.enabled. The key is a reference, never a value (§15.3).")) "apiKeyKey" (include "commerce.require" (list $key.key "paymentProvider.apiKeySecretRef.key is required when paymentProvider.enabled.")) }}
{{- range $ref := list "notificationSecretRef" "notificationSecretPreviousRef" }}
{{- with (index $pp $ref) }}
{{- $_ := set $entry $ref (dict "name" (include "commerce.require" (list .name (printf "paymentProvider.%s.name is required when the reference is stated. The secret is a reference, never a value (§15.3)." $ref))) "key" (include "commerce.require" (list .key (printf "paymentProvider.%s.key is required when the reference is stated." $ref)))) }}
{{- end }}
{{- end }}
{{- $entry = merge $entry (include "commerce.channelTexts" (list $pp "paymentProvider") | fromJson) }}
{{- $_ := set $channels "default" $entry }}
{{- end }}
{{- dict "default" $default "channels" $channels | toJson -}}
{{- end -}}

{{- /* A payment channel's three optional texts, trimmed and returned as JSON. A stated one must be a string: YAML reads
an unquoted `locale: no` as false, which a test for a value would drop unsaid. Arguments: the map holding them and
its values path. */}}
{{- define "commerce.channelTexts" -}}
{{- $from := index . 0 -}}
{{- $at := index . 1 -}}
{{- $texts := dict -}}
{{- range $opt := list "returnUrl" "description" "locale" }}
{{- $value := get $from $opt }}
{{- if and (hasKey $from $opt) (not (kindIs "invalid" $value)) }}
{{- include "commerce.requireString" (list $value (printf "%s.%s" $at $opt)) }}
{{- with (trim $value) }}{{- $_ := set $texts $opt . }}{{- end }}
{{- end }}
{{- end }}
{{- $texts | toJson -}}
{{- end -}}

{{- define "commerce.payments.config" -}}
{{- if (.Values.paymentProvider).enabled }}
{{- /* §3.2's payment provider's address: Config, since an address is not a
credential, and refused at render because the host refuses it at start.
`(.Values.paymentProvider)` reads a missing map as empty on the charts with
no such block, where the dotted form fails the render. */}}
{{- $pc := include "commerce.paymentChannels" . | fromJson }}
Payments__DefaultChannel: {{ $pc.default | quote }}
{{- range $name, $c := $pc.channels }}
{{- if $c.kind }}
Payments__Channels__{{ $name }}__Kind: {{ $c.kind | quote }}
{{- else }}
Payments__Channels__{{ $name }}__BaseUrl: {{ $c.baseUrl | quote }}
{{- end }}
{{- with $c.offered }}
Payments__Channels__{{ $name }}__Offered: {{ . | quote }}
{{- end }}
{{- if $c.returnUrl }}
Payments__Channels__{{ $name }}__ReturnUrl: {{ $c.returnUrl | quote }}
{{- end }}
{{- if $c.description }}
Payments__Channels__{{ $name }}__Description: {{ $c.description | quote }}
{{- end }}
{{- if $c.locale }}
Payments__Channels__{{ $name }}__Locale: {{ $c.locale | quote }}
{{- end }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.payments.refusals" -}}
{{- if and (or (.Values.paymentProvider).apiKeySecretRef (.Values.paymentProvider).baseUrl (.Values.paymentProvider).notificationSecretRef (.Values.paymentProvider).notificationSecretPreviousRef (.Values.paymentProvider).channels (.Values.paymentProvider).defaultChannel) (not (.Values.paymentProvider).enabled) }}
{{- fail "paymentProvider.enabled is false but a paymentProvider setting is set. AddPaymentChannels reads both provider keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- /* Two charts: the worker asks the provider what it has not reported (ADR-252). */}}
{{- if and (.Values.paymentProvider).enabled (not (has .Chart.Name (list "payments" "payments-worker"))) }}
{{- fail (printf "paymentProvider.enabled is true on the %s chart, and only payments' two hosts register a provider (§3.2). This would mount the provider's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- end -}}

{{- define "commerce.payments.env" -}}
{{- if (.Values.paymentProvider).enabled }}
{{- /* ADR-241's notification secrets are optional, unlike the key: a channel that
sends no notification states none, and the host then refuses every delivery.
The previous one is stated only while a rotation is under way. ADR-271's
kind is the other way about: a notification secret, and no key. */}}
{{- $pc := include "commerce.paymentChannels" . | fromJson }}
{{- range $name, $c := $pc.channels }}
{{- if not $c.kind }}
- name: Payments__Channels__{{ $name }}__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ $c.apiKeyName | quote }}
      key: {{ $c.apiKeyKey | quote }}
{{- end }}
{{- with $c.notificationSecretRef }}
- name: Payments__Channels__{{ $name }}__NotificationSecret
  valueFrom:
    secretKeyRef:
      name: {{ .name | quote }}
      key: {{ .key | quote }}
{{- end }}
{{- with $c.notificationSecretPreviousRef }}
- name: Payments__Channels__{{ $name }}__NotificationSecretPrevious
  valueFrom:
    secretKeyRef:
      name: {{ .name | quote }}
      key: {{ .key | quote }}
{{- end }}
{{- end }}
{{- end }}
{{- end -}}

{{- define "commerce.payments.egress" -}}
{{- $np := .Values.networkPolicy | default dict -}}
{{- if (.Values.paymentProvider).enabled }}
{{- /* One rule per distinct port the channels dial, unless a port is stated: a
stated one wins, as for every other peer. A channel collected on delivery
dials nobody, so a host with no other has no rule here (ADR-271). */}}
{{- $ports := dict }}
{{- range $c := (include "commerce.paymentChannels" . | fromJson).channels }}
{{- if $c.baseUrl }}{{- $_ := set $ports (include "commerce.urlPort" $c.baseUrl) true }}{{- end }}
{{- end }}
{{- if $ports }}
{{- range $port := (($np.paymentProvider).port | default (keys $ports | sortAlpha | join ",") | toString | splitList ",") }}
{{ include "commerce.networkPolicyEgress" (list ($np.paymentProvider).to "paymentProvider.to" "paymentProvider.enabled says this host calls the provider (§3.2)." $port) }}
{{- end }}
{{- end }}
{{- end }}
{{- end -}}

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

{{/* `required` fails on nil and the empty string but passes `" "`, which
`AddJwtAuthentication` treats as missing, so this trims first and a blank
value counts as missing. `toString` comes before `trim` because `trim`
errors on a non-string, and `tag: 1.2` is a YAML float. */}}
{{- define "commerce.require" -}}
{{- $value := index . 0 -}}
{{- $message := index . 1 -}}
{{- required $message ($value | default "" | toString | trim) -}}
{{- end -}}

{{- /* Refuses a value YAML read as something other than text, which prints as another text than the one written: `1.10`
is 1.1, a long run of digits an exponent, `no` false. Renders nothing; an unstated value is `required`'s to refuse.
Arguments: the value and its values path. */}}
{{- define "commerce.requireString" -}}
{{- $value := index . 0 -}}
{{- if not (or (kindIs "string" $value) (kindIs "invalid" $value)) -}}
{{- fail (printf "%s is %v, which YAML reads as a %s and not as text: quote it, or pass it with --set-string (§15.3)." (index . 1) $value (kindOf $value)) -}}
{{- end -}}
{{- end -}}

{{- /* Every switch the templates test must be a boolean: a quoted "false" is a string, which a template reads as true,
so `suspended: "false"` would stop the service. Called by `commerce.suspended`, which every chart's Deployment asks. */}}
{{- define "commerce.requireSwitches" -}}
{{- $switches := dict "suspended" .Values.suspended "suspendable" .Values.suspendable "identity.clientCredentials" (.Values.identity).clientCredentials -}}
{{- range $block, $value := .Values -}}
{{- if and (kindIs "map" $value) (hasKey $value "enabled") -}}
{{- $_ := set $switches (printf "%s.enabled" $block) $value.enabled -}}
{{- end -}}
{{- end -}}
{{- range $path, $value := $switches -}}
{{- if not (or (kindIs "bool" $value) (kindIs "invalid" $value)) -}}
{{- fail (printf "%s is %v, which is not a boolean but a %s. A template reads any text but the empty one as true, \"false\" included: state it unquoted, or pass it with --set (§15.3)." $path $value (kindOf $value)) -}}
{{- end -}}
{{- end -}}
{{- end -}}

{{/* Non-blank is not an address either: each caller is a base address its host
parses before it will start, refusing far more than the empty string, so
this checks the shape. HTTPS unconditionally, where the hosts require it
only outside Development: a chart sets no environment, so Production runs. */}}
{{- define "commerce.requireUrl" -}}
{{- $value := index . 0 -}}
{{- $message := index . 1 -}}
{{- $url := include "commerce.require" (list $value $message) -}}
{{- /* One regex rather than a parse, because Helm has no URL type: HTTPS, a host of
letters, digits, dots, hyphens and underscores, an optional numeric port and
an optional path, which leaves out user information, a query, a fragment, a
wildcard and an IPv6 literal. Not a copy of the hosts' rule, which is built on
`Uri.TryCreate`: an empty label, for one, renders and is refused at startup. */}}
{{- if not (regexMatch "^https://[\\p{L}\\p{N}\\p{M}._-]+(:[0-9]+)?(/[^?#]*)?$" $url) }}
{{- fail (printf "%s The value is not an HTTPS address this chart will accept: a host of letters, digits, dots, hyphens and underscores, optionally a numeric port, and optionally a path. A query, a fragment, a wildcard and a non-numeric port are refused here rather than at startup, and user information and an IPv6 literal are refused outright (§15.4)." $message) }}
{{- end }}
{{- /* The port's range, which the digits above do not bound: `Uri.TryCreate`
refuses `:65536` at startup, and nothing listens on `:0`. Unlike
`edge-config.yaml` there is no canonical-spelling check: a base address is
parsed rather than compared as text, so the host accepts `:08443`. */}}
{{- $port := regexFind ":[0-9]+$" (regexFind "^https://[^/]+" $url) }}
{{- if $port }}
{{- $n := atoi (trimPrefix ":" $port) }}
{{- if or (lt $n 1) (gt $n 65535) }}
{{- fail (printf "%s Its port is outside 1-65535 (§15.4)." $message) }}
{{- end }}
{{- end }}
{{- $url -}}
{{- end -}}

{{- /* A peer's address inside the cluster, called with its value, its name and what an absent one means.
`requireUrl` must not see it: TLS ends at the Ingress (§10.1), so a service is dialled over cleartext, as
`PricingHop.cs` dials Catalog's, and the hosts' guards accept either scheme. The shape and the port range are
`requireUrl`'s, with the scheme widened. */}}
{{- define "commerce.requirePeerUrl" -}}
{{- $url := include "commerce.require" (list (index . 0) (index . 2)) -}}
{{- if not (regexMatch "^https?://[\\p{L}\\p{N}\\p{M}._-]+(:[0-9]+)?(/[^?#]*)?$" $url) }}
{{- fail (printf "%s is not an address this chart will accept: http or https, a host of letters, digits, dots, hyphens and underscores, optionally a numeric port, and optionally a path. User information, a query, a fragment and a wildcard are refused here rather than at startup (§15.4)." (index . 1)) }}
{{- end }}
{{- $port := regexFind ":[0-9]+$" (regexFind "^https?://[^/]+" $url) }}
{{- if $port }}
{{- $n := atoi (trimPrefix ":" $port) }}
{{- if or (lt $n 1) (gt $n 65535) }}
{{- fail (printf "%s's port is outside 1-65535 (§15.4)." (index . 1)) }}
{{- end }}
{{- end }}
{{- $url -}}
{{- end -}}

{{- /* Whether this release presents a grant of its own (ADR-052). Exchange's host does only where its deployment names
an ERP (ADR-368), so without one its pod mounts no client secret. */}}
{{- define "commerce.presentsGrant" -}}
{{- if and .Values.identity.clientCredentials (or (ne .Chart.Name "exchange") (.Values.erp).baseUrl) }}true{{ end -}}
{{- end -}}

{{- /* The workload name, which every object's name is built from and which is not
derived from the release: where a peer dials a workload, through the
gateway's route file (§10.2), the BFF's pricing hop or Shipping's address
read (ADR-052), it dials this name as a literal, so a release-derived one
would leave an umbrella install dialling a name nothing answers to. */}}
{{- define "commerce.name" -}}
{{- include "commerce.require" (list .Values.workload.name "workload.name is required: every object this chart renders is named from it, the Service included where there is one, and a peer that dials this workload dials it as a literal (§10.2, §9.7).") -}}
{{- end -}}

{{- /* The image tag, required rather than defaulted: values.yaml leaves it empty
on purpose, so a deploy that cannot name its image fails rather than rolls
one nobody chose (§15.3). */}}
{{- define "commerce.tag" -}}
{{- include "commerce.requireString" (list .Values.image.tag "image.tag") -}}
{{- $tag := include "commerce.require" (list .Values.image.tag "image.tag is required and values.yaml leaves it empty on purpose: a deploy that cannot name its image must fail rather than roll something nobody chose (§15.3). CI supplies it; a config-only deploy resolves the running tag first (§15.1).") -}}
{{- /* Where there is a migrator the tag also names its Job, so each dot-separated
segment must be a DNS-1123 label, and every chart holds the same shape. It
is validated rather than sanitised, so the `app.kubernetes.io/version`
label names the image that runs. */}}
{{- range $segment := splitList "." $tag }}
{{- if not (regexMatch "^[a-z0-9]([a-z0-9-]*[a-z0-9])?$" $segment) }}
{{- fail (printf "image.tag %q has the segment %q, which is not a DNS-1123 label. Every chart holds the tag to the shape the migration Job's name needs where there is one (§7.4), so each dot-separated segment must be lowercase alphanumerics and dashes, starting and ending alphanumeric — which every commit SHA and ordinary semver already is." $tag $segment) }}
{{- end }}
{{- end }}
{{- /* And the length: `app.kubernetes.io/version` carries the tag on every chart,
and a label value may not exceed 63 characters. */}}
{{- if gt (len $tag) 63 }}
{{- fail (printf "image.tag is %d characters. It becomes app.kubernetes.io/version, and a label value may not exceed 63." (len $tag)) }}
{{- end }}
{{- $tag -}}
{{- end -}}

{{- /* `@<digest>` when one is given, so the node pulls those bytes whatever the tag
names later; nothing when not, until a rollout can resolve one (ADR-081). */}}
{{- define "commerce.digest" -}}
{{- $digest := index . 0 | default "" | toString -}}
{{- if $digest }}
{{- if not (regexMatch "^sha256:[a-f0-9]{64}$" $digest) }}
{{- fail (printf "%s is %q, which is not a sha256 digest: it is sha256: and 64 lowercase hex characters, as a registry reports it (ADR-081)." (index . 1) $digest) }}
{{- end }}
{{- printf "@%s" $digest -}}
{{- end }}
{{- end -}}

{{- /* The selector carries the workload name and nothing release-derived: the
PodDisruptionBudget the stable release owns, and its Service where there is
one, select with it, and the canary is a second release whose pods they must
match (ADR-022). */}}
{{- define "commerce.selectorLabels" -}}
app.kubernetes.io/name: {{ include "commerce.name" . }}
app.kubernetes.io/part-of: commerce
{{- end -}}

{{- /* §15.5's canary is a second release of this chart, with `canary.enabled`, its
own replicas and its own tag. Where there is a Service both tracks answer to
it, so connections split by pod count, which `deploy/canary/canary.py` plans.
A rollback removes the canary's pods and, where there is a migrator, leaves
the schema its hook applied, which §15.5's backward-compatibility rule covers. */}}
{{- define "commerce.track" -}}
{{- if .Values.canary.enabled }}canary{{ else }}stable{{ end -}}
{{- end -}}

{{- /* ADR-104's switch: a chart whose `suspendable` is true may render
`suspended: true`, which stops the workload and leaves the migration Job. Every
other chart refuses it, and so does one with no `suspendable` at all, so a chart
added later is not suspendable until its owner says it is. smoke.sh holds each
chart's value to the ADR's table. */}}
{{- define "commerce.suspended" -}}
{{- include "commerce.requireSwitches" . -}}
{{- if .Values.suspended -}}
{{- if not .Values.suspendable }}
{{- fail (printf "suspended is true on the %s chart, which ADR-104 does not class as suspendable: stopping it cancels orders or ends checkout, and the ADR names what each service costs while off." .Chart.Name) }}
{{- end }}
{{- if .Values.canary.enabled }}
{{- fail "suspended is true on the canary track. A canary judges a release by the traffic it receives, and a suspended release has none (ADR-022); suspend the stable release." }}
{{- end }}
true
{{- end -}}
{{- end -}}

{{- /* The name of what this release owns. Helm refuses to touch another release's
objects; `commerce.name` stays the workload name, and the two differ only on a canary. */}}
{{- define "commerce.instanceName" -}}
{{- if .Values.canary.enabled -}}
{{ include "commerce.name" . }}-canary
{{- else -}}
{{ include "commerce.name" . }}
{{- end -}}
{{- end -}}

{{- /* The Deployment's strategy: Kubernetes' RollingUpdate unless a chart states Recreate, which stops the old
pod before the new one starts and so keeps a single in-memory replica single through a rollout (ADR-153). More
than one replica, an autoscaler, a canary or a disruption budget beside it is an outage on every rollout or a
contradiction, so each is refused. */}}
{{- define "commerce.strategy" -}}
{{- $strategy := .Values.strategy | default "" | toString -}}
{{- if and $strategy (ne $strategy "Recreate") }}
{{- fail (printf "strategy is %q, and a chart states Recreate or nothing: unset is Kubernetes' RollingUpdate, which every chart but web-bff-assistant runs (ADR-153)." $strategy) }}
{{- end }}
{{- if $strategy }}
{{- if ne (int .Values.replicaCount) 1 }}
{{- fail (printf "strategy is Recreate and replicaCount is %v. Recreate stops every pod before starting the next, which is one replica's way to roll and an outage for more; the release it exists for holds conversations in one replica's memory (ADR-153)." .Values.replicaCount) }}
{{- end }}
{{- if .Values.autoscaling.enabled }}
{{- fail "strategy is Recreate and autoscaling.enabled is true: an autoscaler would run a second replica, which a Recreate release exists not to (ADR-153)." }}
{{- end }}
{{- if .Values.canary.enabled }}
{{- fail "strategy is Recreate and canary.enabled is true: the canary is a second Deployment, which runs a second pod beside the one Recreate keeps single (ADR-153)." }}
{{- end }}
{{- if .Values.podDisruptionBudget.enabled }}
{{- fail "strategy is Recreate and podDisruptionBudget.enabled is true: a budget over one replica either blocks every node drain or admits the eviction it names, and the release it exists for accepts the eviction (ADR-153)." }}
{{- end }}
{{- $strategy -}}
{{- end }}
{{- end -}}

{{- /* A Deployment's selector: the shared one plus the track, so neither track's
Deployment adopts the other's pods, while a Service, where there is one,
selects without the track and sends traffic to both. It is immutable, so
changing it means recreating the Deployment. */}}
{{- define "commerce.deploymentSelectorLabels" -}}
{{ include "commerce.selectorLabels" . }}
app.kubernetes.io/track: {{ include "commerce.track" . }}
{{- end -}}

{{/* The migration Job's pod labels, which must not match the shared selector:
`commerce.labels` would count the migrator in the PodDisruptionBudget and,
where there is a Service, make it an endpoint of the service it migrates.
The Job object keeps the ordinary labels, since endpoints come from pods. */}}
{{- define "commerce.migrationPodLabels" -}}
app.kubernetes.io/name: {{ include "commerce.name" . }}-migrate
app.kubernetes.io/part-of: commerce
app.kubernetes.io/component: migrator
app.kubernetes.io/instance: {{ .Release.Name }}
app.kubernetes.io/version: {{ include "commerce.tag" . | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | quote }}
{{- end -}}

{{- /* The full label set for object metadata. Free to carry release-scoped and
version-scoped labels, because unlike the selector above nothing here is
immutable. */}}
{{- define "commerce.labels" -}}
{{ include "commerce.selectorLabels" . }}
app.kubernetes.io/instance: {{ .Release.Name }}
{{- /* Not truncated: `commerce.tag` refuses a tag over 63 characters, because a
cut would name a tag no registry has. */}}
app.kubernetes.io/version: {{ include "commerce.tag" . | quote }}
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ printf "%s-%s" .Chart.Name .Chart.Version | quote }}
{{- end -}}

{{- /* The service.name a release reports: its telemetryName, else its host's own, which the chart states as
observability.serviceName because the host takes it from ApplicationName and the chart cannot (§13.2). The pod's
annotation states it for the deployed collector, which overwrites what a sender reports with it (ADR-224), and
canary.py check holds both values to the descriptor. */}}
{{- define "commerce.reportedServiceName" -}}
{{- $host := include "commerce.require" (list (.Values.observability).serviceName "observability.serviceName is required: it is the host's own service.name, which the pod's annotation states for the deployed collector to overwrite a reported one with (ADR-224).") }}
{{- /* telemetryName's shape is held where commerce.config renders it. */}}
{{- if not (regexMatch "^[A-Za-z][A-Za-z0-9]*(\\.[A-Za-z][A-Za-z0-9]*)*$" $host) }}
{{- fail (printf "observability.serviceName is %q, which is not a service name this chart will accept: dot-separated words of letters and digits, as in Catalog.Api (ADR-224)." $host) }}
{{- end }}
{{- (.Values.observability).telemetryName | default $host -}}
{{- end -}}

{{- /* The non-secret half of §15.4's inventory, mounted with `envFrom`: a value
that contains a credential is a Secret, so this half is the Config rows. */}}
{{- define "commerce.config" -}}
{{- /* §15.5's canary needs the tracks distinguishable in telemetry. The SDK's own
OTEL_RESOURCE_ATTRIBUTES adds the attribute without Common.Web knowing the
word; `service.version` cannot, since every build reports 1.0.0. Two values,
so one extra series per track. */}}
OTEL_RESOURCE_ATTRIBUTES: {{ printf "deployment.track=%s" (include "commerce.track" .) | quote }}
Identity__Authority: {{ include "commerce.requireUrl" (list .Values.identity.authority "identity.authority is required for every host, the gateway included (§15.4) — AddJwtAuthentication reads it eagerly and throws naming the key, so an unset value is a pod that never starts.") | quote }}
{{- /* Not requireUrl, which is HTTPS only: the collector is in-cluster and plain HTTP by default. The scheme is
required, because the SDK reads the value as a URI and a bare host:port has the host as its scheme, and
commerce.urlPort cannot find its port. */}}
{{- $otlp := include "commerce.require" (list .Values.observability.otlpEndpoint "observability.otlpEndpoint is required: UseOtlpExporter reads the OpenTelemetry standard variable, and left unset it exports to localhost:4317, where nothing listens in a pod (§15.4).") }}
{{- if not (regexMatch "^https?://[\\p{L}\\p{N}\\p{M}._-]+(:[0-9]+)?(/[^?#]*)?$" $otlp) }}
{{- fail (printf "observability.otlpEndpoint is %q, which is not an http or https address this chart will accept, as in http://otel-collector.observability:4317. Without its scheme the exporter reads the host as one and exports nothing, and the NetworkPolicy opens port 80 for it (§15.4)." $otlp) }}
{{- end }}
{{- /* The port's range, which the digits above do not bound: the policy would carry it and the cluster refuse
it on apply. */}}
{{- $otlpPort := regexFind ":[0-9]+$" (regexFind "^https?://[^/]+" $otlp) }}
{{- if and $otlpPort (or (lt (atoi (trimPrefix ":" $otlpPort)) 1) (gt (atoi (trimPrefix ":" $otlpPort)) 65535)) }}
{{- fail (printf "observability.otlpEndpoint is %q, whose port is outside 1-65535 (§15.4)." $otlp) }}
{{- end }}
OTEL_EXPORTER_OTLP_ENDPOINT: {{ $otlp | quote }}
{{- /* A host released under a chart of its own reports a name of its own, which the canary's baseline selects by (ADR-153);
the descriptor's telemetryName is the other half, and canary.py check holds the two equal. */}}
{{- with (.Values.observability).telemetryName }}
{{- if not (regexMatch "^[A-Za-z][A-Za-z0-9]*(\\.[A-Za-z][A-Za-z0-9]*)*$" (toString .)) }}
{{- fail (printf "observability.telemetryName is %q, which is not a service name this chart will accept: dot-separated words of letters and digits, as in Web.Bff.Assistant (ADR-153)." (toString .)) }}
{{- end }}
OTEL_SERVICE_NAME: {{ . | quote }}
{{- end }}
{{- if (.Values.assistant).enabled }}
{{- /* ADR-153's model provider: which one, and its address, which the SDK reads as ANTHROPIC_BASE_URL, are
Config; the key is commerce.env's. HTTPS unconditionally, as `commerce.requireUrl` argues. */}}
{{- $provider := include "commerce.require" (list .Values.assistant.provider "assistant.provider is required when assistant.enabled: it is the provider the release runs, and the host reads an unset one as off (ADR-151).") }}
{{- if ne $provider "anthropic" }}
{{- fail (printf "assistant.provider is %q, and this chart accepts anthropic alone: off is the main web-bff release, which carries no assistant block (ADR-153)." $provider) }}
{{- end }}
Assistant__Provider: {{ $provider | quote }}
{{- /* The release that carries the provider is the one ADR-153 routes the assistant's paths alone, so the host
serves those and registers no bus and no store, whose credentials its pod then never mounts (ADR-223). */}}
Assistant__Only: "true"
ANTHROPIC_BASE_URL: {{ include "commerce.requireUrl" (list .Values.assistant.baseUrl "assistant.baseUrl is required when assistant.enabled: it is the provider's address, which the network policy opens and the SDK dials (ADR-153).") | quote }}
{{- end }}
{{- if include "commerce.presentsGrant" . }}
{{- /* Two of the three client-credential keys are Config; the secret is a Secret
(§15.4). The hosts that call out under a grant of their own (ADR-052) bind
ServiceIdentityOptions with ValidateOnStart, so a missing key refuses to
boot. The switch is an explicit boolean, so each value under it is required. */}}
Identity__Client__ClientId: {{ include "commerce.require" (list .Values.identity.clientId "identity.clientId is required when identity.clientCredentials: the hosts that declare it bind ServiceIdentityOptions unconditionally and ValidateOnStart refuses to boot without it (§15.4).") | quote }}
Identity__Client__Scope: {{ include "commerce.require" (list .Values.identity.scope "identity.scope is required when identity.clientCredentials: it is the scope the host's token is requested under (§11.5, ADR-052), and ServiceIdentityOptions marks it [Required].") | quote }}
{{- end }}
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
{{- if (.Values.carrier).enabled }}
{{- /* §3.2's carrier, on the provider's terms above; HTTPS unconditionally, which
`commerce.requireUrl` argues. */}}
Carrier__BaseUrl: {{ include "commerce.requireUrl" (list .Values.carrier.baseUrl "carrier.baseUrl is required when carrier.enabled: Shipping's carrier registration reads it eagerly and throws naming the key, so the host does not start (§15.4).") | quote }}
{{- end }}
{{- if (.Values.fiscal).enabled }}
{{- /* ADR-357's fiscal channel, on the carrier's terms above, and the seller every receipt names. The two texts must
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
{{- if (.Values.erp).baseUrl }}
{{- /* ADR-368's exchange. Naming the connector is what switches it on, and the host then requires the seller, the key
and both owners. HTTPS to the connector unconditionally, as `commerce.requireUrl` argues. */}}
{{- $erp := .Values.erp }}
{{- $seller := include "commerce.require" (list $erp.seller "erp.seller is required while erp.baseUrl names an ERP: every imported product is some seller's (ADR-362).") }}
{{- if or (not (regexMatch "^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$" $seller)) (regexMatch "^[0-]+$" $seller) }}
{{- fail (printf "erp.seller is %q, which is not a seller's id: a GUID, and not the empty one. The host refuses to start on it (ADR-368)." $seller) }}
{{- end }}
Exchange__Mode: "Http"
Exchange__BaseUrl: {{ include "commerce.requireUrl" (list $erp.baseUrl "erp.baseUrl names the connector the key and every packed sale are sent to.") | quote }}
Exchange__Seller: {{ $seller | quote }}
Exchange__Catalog__BaseUrl: {{ include "commerce.requirePeerUrl" (list $erp.catalogBaseUrl "erp.catalogBaseUrl" "erp.catalogBaseUrl is required while erp.baseUrl names an ERP: Catalog takes its products and prices (ADR-368).") | quote }}
Exchange__Inventory__BaseUrl: {{ include "commerce.requirePeerUrl" (list $erp.inventoryBaseUrl "erp.inventoryBaseUrl" "erp.inventoryBaseUrl is required while erp.baseUrl names an ERP: Inventory takes its figures (ADR-368).") | quote }}
{{- end }}
{{- if (.Values.addressSource).enabled }}
{{- /* ADR-052's address read, of a peer in the cluster. */}}
AddressSource__BaseUrl: {{ include "commerce.requirePeerUrl" (list .Values.addressSource.baseUrl "addressSource.baseUrl" "addressSource.baseUrl is required when addressSource.enabled: the worker resolves the address owner eagerly (ADR-052) and does not start without it (§15.4).") | quote }}
{{- end }}
{{- if (.Values.jurisdiction).enabled }}
{{- /* ADR-053 rule 1's kinds, none defaulted: a language set, the zone dates are
rendered in, ADR-120's required pairs, and every other member a statutory
window, beside ADR-337's tax table, which may be left unstated. Which members a host binds is its chart's to say, in
capabilities.yaml, since a member removed outright renders nothing here. */}}
{{- $jurisdiction := .Values.jurisdiction }}
{{- if hasKey $jurisdiction "languages" }}
{{- $languages := $jurisdiction.languages | default list }}
{{- if not (kindIs "slice" $languages) }}
{{- fail "jurisdiction.languages is not a list. ADR-053's language set renders one indexed key per language, as §15.4 spells a list." }}
{{- end }}
{{- if not $languages }}
{{- fail "jurisdiction.languages must hold at least one language: ADR-053 makes the set a value the deployment is given, and the host refuses an empty one at start." }}
{{- end }}
{{- range $i, $language := $languages }}
{{- $tag := include "commerce.require" (list $language (printf "jurisdiction.languages[%d] is blank: each entry is a language the deployment sends in (ADR-053)." $i)) }}
{{- if not (regexMatch "^[a-z]{2,3}(-[A-Za-z0-9]{1,8})*$" $tag) }}
{{- fail (printf "jurisdiction.languages[%d] is %q, which is not a language tag this chart will accept, as in en or kk. Whether the deployment ships it is the host's to refuse at start (ADR-053)." $i $tag) }}
{{- end }}
Jurisdiction__Languages__{{ $i }}: {{ $tag | quote }}
{{- end }}
{{- end }}
{{- if hasKey $jurisdiction "timeZone" }}
{{- $zone := include "commerce.require" (list $jurisdiction.timeZone "jurisdiction.timeZone is required when jurisdiction.enabled: ADR-053 makes the zone dates are rendered in a value the deployment is given.") }}
{{- if not (regexMatch "^[A-Za-z][A-Za-z0-9_+-]*(/[A-Za-z0-9_+-]+)*$" $zone) }}
{{- fail (printf "jurisdiction.timeZone is %q, which is not an IANA zone id this chart will accept, as in Europe/London. Whether the image knows the zone is the host's to refuse at start (ADR-053)." $zone) }}
{{- end }}
Jurisdiction__TimeZone: {{ $zone | quote }}
{{- end }}
{{- if hasKey $jurisdiction "required" }}
{{- /* ADR-120's duties, which an empty list states as none: configuration binds no
key for an empty list, so null is what this chart refuses as unstated. */}}
{{- if kindIs "invalid" $jurisdiction.required }}
{{- fail "jurisdiction.required is unstated. ADR-120 makes the topic/channel pairs a jurisdiction obliges the service to send a value the deployment is given, as in [order-placed/email]; state [] for one that requires none." }}
{{- end }}
{{- if not (kindIs "slice" $jurisdiction.required) }}
{{- fail "jurisdiction.required is not a list. ADR-120's pairs render one indexed key each, as §15.4 spells a list." }}
{{- end }}
{{- range $i, $pair := $jurisdiction.required }}
{{- $named := include "commerce.require" (list $pair (printf "jurisdiction.required[%d] is blank: each entry is a topic/channel pair (ADR-120)." $i)) }}
{{- if not (regexMatch "^[a-z][a-z0-9-]*/[a-z]+$" $named) }}
{{- fail (printf "jurisdiction.required[%d] is %q, which is not a topic/channel pair this chart will accept, as in order-placed/email. Whether the service knows the pair is the host's to refuse at start (ADR-120)." $i $named) }}
{{- end }}
Jurisdiction__Required__{{ $i }}: {{ $named | quote }}
{{- end }}
{{- end }}
{{- $tax := $jurisdiction.tax | default dict }}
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
{{- range $key, $window := omit $jurisdiction "enabled" "languages" "timeZone" "required" "tax" }}
{{- $value := include "commerce.timeSpan" (list $window (printf "jurisdiction.%s" $key) (printf "jurisdiction.%s is required when jurisdiction.enabled: ADR-053 makes every window a value the deployment is given, and the host's jurisdiction options refuse to boot without it." $key) "The host's jurisdiction options bind it at start (ADR-053).") }}
Jurisdiction__{{ upper (substr 0 1 $key) }}{{ substr 1 (len $key) $key }}: {{ $value | quote }}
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
{{- if (.Values.fulfilment).enabled }}
{{- /* ADR-052's give-up age for a pending shipment; FulfilmentOptions owns its range. */}}
Fulfilment__GiveUpAge: {{ include "commerce.timeSpan" (list .Values.fulfilment.giveUpAge "fulfilment.giveUpAge" "fulfilment.giveUpAge is required when fulfilment.enabled: ADR-052 makes the give-up age a value the deployment is given, and FulfilmentOptions refuses to boot without it." "FulfilmentOptions binds it at start (ADR-052).") | quote }}
{{- end }}
{{- if (.Values.privacy).enabled }}
{{- /* ADR-092's holders and ADR-287's for a worker, one indexed key each as §15.4
spells a list, and the service level. The customer's set is not defaulted: it
decides when a request closes. The name rule is the host's
(ErasureRequest.IsResponderName), checked here so a mistake fails the render. */}}
{{- $responders := (.Values.privacy).responders | default list }}
{{- $workers := (.Values.privacy).workerResponders | default list }}
{{- if and (kindIs "slice" $responders) (not $responders) }}
{{- fail "privacy.responders must name at least one holder: a request closes when every holder in the set has answered (ADR-092), and the host refuses an empty set at start." }}
{{- end }}
{{- range $set := list (list "privacy.responders" "Privacy__Responders" $responders "ADR-092") (list "privacy.workerResponders" "Privacy__WorkerResponders" $workers "ADR-287") }}
{{- $path := index $set 0 }}
{{- $names := index $set 2 }}
{{- $adr := index $set 3 }}
{{- if not (kindIs "slice" $names) }}
{{- fail (printf "%s is not a list. %s's holders render one indexed key per name, as §15.4 spells a list." $path $adr) }}
{{- end }}
{{- $seen := dict }}
{{- range $i, $responder := $names }}
{{- $name := include "commerce.require" (list $responder (printf "%s[%d] is blank: each entry is a holder whose answer a request waits for (%s)." $path $i $adr)) }}
{{- if not (regexMatch "^[a-z0-9][a-z0-9-]{0,31}$" $name) }}
{{- fail (printf "%s[%d] is %q, which is not a holder name the host will accept: lower-case letters, digits and hyphens, at most 32, not starting with a hyphen (%s)." $path $i $name $adr) }}
{{- end }}
{{- if hasKey $seen $name }}
{{- fail (printf "%s names %q twice (%s)." $path $name $adr) }}
{{- end }}
{{- $_ := set $seen $name true }}
{{ index $set 1 }}__{{ $i }}: {{ $name | quote }}
{{- end }}
{{- if gt (len (join "," $names)) 400 }}
{{- fail (printf "%s together are over 400 characters, the width a request stores the set in (%s)." $path $adr) }}
{{- end }}
{{- end }}
Privacy__CompletionSlo: {{ include "commerce.timeSpan" (list .Values.privacy.completionSlo "privacy.completionSlo" "privacy.completionSlo is required when privacy.enabled: it is the adopter's reading of the law (ADR-053), and the host refuses to boot without it." "PrivacyOptions binds it at start (ADR-092).") | quote }}
{{- if $workers }}
Privacy__WorkerRetentionLimit: {{ include "commerce.timeSpan" (list .Values.privacy.workerRetentionLimit "privacy.workerRetentionLimit" "privacy.workerRetentionLimit is required when privacy.workerResponders names a holder: it is the adopter's reading of the law (ADR-053), and 00:00:00 is none (ADR-287)." "PrivacyOptions binds it at start (ADR-276).") | quote }}
{{- else if (.Values.privacy).workerRetentionLimit }}
{{- fail "privacy.workerRetentionLimit is set and privacy.workerResponders names nobody it is for; the host refuses one over zero at start (ADR-287)." }}
{{- end }}
{{- end }}
{{- if (.Values.mail).enabled }}
{{- /* The relay's five Config keys (§15.4); its password is commerce.env's. A chart
sets no environment, so Production is what runs, where the host refuses plain
or anonymous submission: StartTls and a user name are therefore required. */}}
{{- $mail := .Values.mail }}
{{- $host := include "commerce.require" (list $mail.host "mail.host is required when mail.enabled: the relay is a value the deployment is given (ADR-053), and MailOptions refuses to boot without it (§15.4).") }}
{{- if not (regexMatch "^[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]*[A-Za-z0-9])?)*$" $host) }}
{{- fail (printf "mail.host is %q, which is not a host name this chart will accept: letters, digits, hyphens and dots, with no scheme, port or path — the port is mail.port (§15.4)." $host) }}
{{- end }}
{{- $port := include "commerce.require" (list $mail.port "mail.port is required when mail.enabled: MailOptions marks it [Required] (§15.4).") }}
{{- if or (not (regexMatch "^[0-9]+$" $port)) (lt (atoi $port) 1) (gt (atoi $port) 65535) }}
{{- fail (printf "mail.port is %q, which is not a port: a whole number in 1-65535 (§15.4)." $port) }}
{{- end }}
{{- $from := include "commerce.require" (list $mail.from "mail.from is required when mail.enabled: it is the one sender every message carries and the domain each Message-ID is minted under (§15.4).") }}
{{- /* A quoted string may hold a comma, an @ or an escaped quote, so each is set aside first; a quote left over is unbalanced. */}}
{{- if not (regexMatch "^[^,;\\r\\n@\"]*@[^,;\\r\\n@\"]+$" (regexReplaceAll "\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"" $from "")) }}
{{- fail (printf "mail.from is %q, which is not one mailbox this chart will accept: one address with one @, optionally behind a display name, and no second address. MailOptions parses it at start (§15.4)." $from) }}
{{- end }}
{{- $security := include "commerce.require" (list $mail.security "mail.security is required when mail.enabled: MailOptions marks it [Required] (§15.4).") }}
{{- if ne $security "StartTls" }}
{{- fail (printf "mail.security is %q, and this chart accepts StartTls alone: the host refuses None outside Development, and a chart sets no environment, so Production is what runs (§15.4)." $security) }}
{{- end }}
{{- include "commerce.requireString" (list $mail.userName "mail.userName") }}
{{- $userName := include "commerce.require" (list $mail.userName "mail.userName is required when mail.enabled: the host refuses anonymous submission outside Development, and the password beside it is mail.passwordSecretRef (§15.4).") }}
Mail__Host: {{ $host | quote }}
Mail__Port: {{ $port | quote }}
Mail__From: {{ $from | quote }}
Mail__Security: {{ $security | quote }}
Mail__UserName: {{ $userName | quote }}
{{- end }}
{{- if (.Values.objectStore).enabled }}
{{- /* ADR-106's store, whose address, bucket and region are Config and whose credential
pair is commerce.env's (§15.4). HTTPS unconditionally, as `commerce.requireUrl` argues. The
BFF's endpoint is the one a client reaches, since it signs the URL the client PUTs to, and
Catalog's is the one that service reaches; only Catalog stores the public base a stored URL
is built from (§10.8), and the host refuses a base that is not https, loopback excepted, when it starts. */}}
{{- $store := .Values.objectStore }}
ProductImages__Store__Endpoint: {{ include "commerce.requireUrl" (list $store.endpoint "objectStore.endpoint is required when objectStore.enabled: the host binds ProductImages:Store and ValidateOnStart refuses to boot without it (§15.4).") | quote }}
ProductImages__Store__Bucket: {{ include "commerce.require" (list $store.bucket "objectStore.bucket is required when objectStore.enabled (§15.4).") | quote }}
ProductImages__Store__Region: {{ include "commerce.require" (list $store.region "objectStore.region is required when objectStore.enabled: a signature is scoped to it (§15.4).") | quote }}
{{- /* A bool option the host binds and validates on start. The chart is stricter than the binder, which also
reads other spellings of true and false: a value such as 1, yes or on renders and crashes the pod, so only the two
are let by. */}}
{{- if not (or (kindIs "bool" $store.pathStyle) (kindIs "invalid" $store.pathStyle) (has $store.pathStyle (list "true" "false"))) }}
{{- fail (printf "objectStore.pathStyle is %v, which is not a boolean. The host binds it to a bool, so a value such as 1, yes or on renders cleanly and the pod never starts; this chart accepts true or false only (§15.4)." $store.pathStyle) }}
{{- end }}
ProductImages__Store__PathStyle: {{ $store.pathStyle | default false | toString | quote }}
{{- if eq .Chart.Name "catalog" }}
ProductImages__Store__PublicBaseUrl: {{ include "commerce.requireUrl" (list $store.publicBaseUrl "objectStore.publicBaseUrl is required on the catalog chart when objectStore.enabled: it is where products/ is served from, and the stored image URL is built from it (§10.8).") | quote }}
{{- end }}
{{- end }}
{{- if (.Values.contactSource).enabled }}
{{- /* ADR-052's contact read. Keycloak can serve its admin API on a hostname of its
own, so the base is not derived from the authority; HTTPS unconditionally, as
`commerce.requireUrl` argues. The realm is the authority's, because the realm
whose users are read is the one that issues this host's token. */}}
ContactSource__BaseUrl: {{ include "commerce.requireUrl" (list .Values.contactSource.baseUrl "contactSource.baseUrl is required when contactSource.enabled: the worker reads it eagerly (ADR-052) and does not start without it (§15.4).") | quote }}
{{- $realm := include "commerce.require" (list .Values.contactSource.realm "contactSource.realm is required when contactSource.enabled: the worker builds its admin path from it at start (§15.4).") }}
{{- if or (not (regexMatch "^[A-Za-z0-9._-]+$" $realm)) (eq $realm ".") (eq $realm "..") }}
{{- fail (printf "contactSource.realm is %q, which is not a realm name this chart will accept: one path segment of letters, digits, dots, hyphens and underscores (§15.4)." $realm) }}
{{- end }}
{{- $issuer := base (trimSuffix "/" (toString .Values.identity.authority)) }}
{{- if ne $realm $issuer }}
{{- fail (printf "contactSource.realm is %q and identity.authority names the realm %q: the realm whose users this host reads is the one that issues its token (ADR-052), so the two must agree." $realm $issuer) }}
{{- end }}
ContactSource__Realm: {{ $realm | quote }}
{{- end }}
{{- if (.Values.delivery).enabled }}
{{- /* ADR-052's give-up age for a waiting notification; DeliveryOptions owns its range. */}}
Delivery__GiveUpAge: {{ include "commerce.timeSpan" (list .Values.delivery.giveUpAge "delivery.giveUpAge" "delivery.giveUpAge is required when delivery.enabled: ADR-052's give-up age is a value the deployment is given, and DeliveryOptions refuses to boot without it." "DeliveryOptions binds it at start (ADR-052).") | quote }}
{{- end }}
{{- /* ADR-117's app list (§10.10), which a registration's app id and platform
must match. The host refuses an app id named twice at start; empty is a
deployment that sends no push, and the BFF then refuses every registration. */}}
{{- range $i, $app := (.Values.push).apps }}
{{- if not (has (toString $app.platform) (list "fcm" "apns")) }}
{{- fail (printf "push.apps[%d].platform is %q, and a token belongs to fcm or apns (ADR-117)." $i (toString $app.platform)) }}
{{- end }}
Push__Apps__{{ $i }}__AppId: {{ include "commerce.require" (list $app.appId (printf "push.apps[%d].appId is required: it is the bundle id or package name a registration names (ADR-117)." $i)) | quote }}
Push__Apps__{{ $i }}__Platform: {{ $app.platform | quote }}
{{- end }}
{{- /* The providers the worker registers for the platforms its apps name, each
over HTTPS unconditionally, as `commerce.requireUrl` argues; its signing key is
commerce.env's. A chart with no provider block, the BFF's, renders none. */}}
{{- $providers := splitList "," (include "commerce.pushProviders" .) }}
{{- if has "fcm" $providers }}
Fcm__BaseUrl: {{ include "commerce.requireUrl" (list .Values.fcm.baseUrl "fcm.baseUrl is required while push.apps names an fcm app: the worker registers FCM's provider and validates FcmOptions at start (§15.4).") | quote }}
Fcm__TokenUri: {{ include "commerce.requireUrl" (list .Values.fcm.tokenUri "fcm.tokenUri is required while push.apps names an fcm app: the signed assertion is exchanged there (§15.4).") | quote }}
Fcm__ProjectId: {{ include "commerce.pushWord" (list .Values.fcm.projectId "fcm.projectId") | quote }}
Fcm__ClientEmail: {{ include "commerce.pushWord" (list .Values.fcm.clientEmail "fcm.clientEmail") | quote }}
{{- end }}
{{- if has "apns" $providers }}
Apns__BaseUrl: {{ include "commerce.requireUrl" (list .Values.apns.baseUrl "apns.baseUrl is required while push.apps names an apns app: the worker registers APNs' provider and validates ApnsOptions at start (§15.4).") | quote }}
Apns__TeamId: {{ include "commerce.pushWord" (list .Values.apns.teamId "apns.teamId") | quote }}
Apns__KeyId: {{ include "commerce.pushWord" (list .Values.apns.keyId "apns.keyId") | quote }}
{{- end }}
{{- /* ADR-270's provider, over HTTPS unconditionally, as `commerce.requireUrl` argues; its key is
commerce.env's. Empty is a deployment that writes no SMS notice (ADR-285). */}}
{{- if (.Values.sms).baseUrl }}
Sms__BaseUrl: {{ include "commerce.requireUrl" (list .Values.sms.baseUrl "sms.baseUrl names the provider every number and the key are sent to.") | quote }}
{{- end }}
{{- /* ADR-296's second provider, on the first's terms and only beside it, which the host refuses to start without. */}}
{{- if ((.Values.sms).fallback).baseUrl }}
{{- if not .Values.sms.baseUrl }}
{{- fail "sms.fallback.baseUrl names a second SMS provider while sms.baseUrl names none, and the worker refuses to start with a second and no first (ADR-296)." }}
{{- end }}
Sms__Fallback__BaseUrl: {{ include "commerce.requireUrl" (list .Values.sms.fallback.baseUrl "sms.fallback.baseUrl names the second provider every number handed on and its key are sent to.") | quote }}
{{- end }}
{{- /* ADR-079's opt-out, by connection name: each one listed is a hop the
deployer accepts in plaintext. Empty or absent, as each chart ships it, the
host refuses each one that is not encrypted and verified. */}}
{{- range $i, $name := (.Values.transport).plaintext }}
{{- if not (regexMatch "^[A-Za-z][A-Za-z0-9]*$" (toString $name)) }}
{{- fail (printf "transport.plaintext[%d] is %q, which names no connection string: a key such as RabbitMq or RedisCache (ADR-079)." $i (toString $name)) }}
{{- end }}
Transport__Plaintext__{{ $i }}: {{ $name | quote }}
{{- end }}
{{- end -}}

{{- /* A .NET TimeSpan as this chart accepts one, `[d.]hh:mm[:ss[.fffffff]]` with hours
under 24 and minutes and seconds under 60, held once for every setting that
binds one. Hours under 24 because the binder reads `72:00:00` as seventy-two
days, silently. */}}
{{- define "commerce.timeSpanPattern" -}}
^([0-9]+\.)?([01]?[0-9]|2[0-3]):[0-5][0-9](:[0-5][0-9](\.[0-9]{1,7})?)?$
{{- end -}}

{{- /* An amount of money as text, since `--set` and YAML may each hand one over as a string or a number: below the
ceiling and no finer than the scale of the host's money columns (§7.2). Arguments: the value and its values path. */}}
{{- define "commerce.amount" -}}
{{- $text := index . 0 | toString -}}
{{- if not (regexMatch "^[0-9]{1,15}(\\.[0-9]{1,4})?$" $text) -}}
{{- fail (printf "%s is %s, which is not an amount this chart will accept: zero or more, with at most four decimal places. Quote one YAML would print with an exponent (ADR-345)." (index . 1) $text) -}}
{{- end -}}
{{- $text -}}
{{- end -}}

{{- /* A TimeSpan setting, required and shaped, because `3 days` renders and fails
binding in the new pod. The range is the host's, whose options type owns its
bounds. Arguments: the value, its values path, the message for a blank one,
and the sentence naming what binds it. */}}
{{- define "commerce.timeSpan" -}}
{{- $value := include "commerce.require" (list (index . 0) (index . 2)) -}}
{{- if not (regexMatch (include "commerce.timeSpanPattern" .) $value) -}}
{{- fail (printf "%s is %q, which is not a TimeSpan this chart will accept: [d.]hh:mm[:ss], as in 3.00:00:00 for three days. %s" (index . 1) $value (index . 3)) -}}
{{- end -}}
{{- $value -}}
{{- end -}}

{{- /* The secret half of the same table. A variable joins when a host's code reads
it, and a secret is referenced, never rendered: External Secrets Operator
owns the Secret objects (§15.4), and a rendered one would put a password
into `helm get values`. */}}
{{- define "commerce.env" -}}
{{- /* A capability is a fact about the code, not an environment setting: Catalog
always resolves its database and the BFF always binds ServiceIdentityOptions,
so disabling either renders and the pod does not start. Helm has no
immutable value, so a chart carrying a capability's settings may not disable
it. */}}
{{- if and .Values.database.connectionName (not .Values.database.enabled) }}
{{- fail "database.enabled is false but database.connectionName is set. A service that carries a connection name reads one at startup (§7.1) — disabling it renders cleanly and produces a pod that cannot resolve its own database. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and .Values.broker.secretRef (not .Values.broker.enabled) }}
{{- fail "broker.enabled is false but broker.secretRef is set. AddMassTransitMessaging throws without ConnectionStrings:RabbitMq (§9.3), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and .Values.redis.secretRef (not .Values.redis.enabled) }}
{{- fail "redis.enabled is false but redis.secretRef is set. AddRedisConnections reads BOTH connection strings eagerly and throws naming the missing one (§8.1), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and .Values.identity.clientId (not .Values.identity.clientCredentials) }}
{{- fail "identity.clientCredentials is false but identity.clientId is set. The hosts that declare it bind ServiceIdentityOptions unconditionally and ValidateOnStart refuses to boot without all three values (§15.4) — so this is a render that succeeds and a pod that never starts." }}
{{- end }}
{{- if and (or (.Values.paymentProvider).apiKeySecretRef (.Values.paymentProvider).baseUrl (.Values.paymentProvider).notificationSecretRef (.Values.paymentProvider).notificationSecretPreviousRef (.Values.paymentProvider).channels (.Values.paymentProvider).defaultChannel) (not (.Values.paymentProvider).enabled) }}
{{- fail "paymentProvider.enabled is false but a paymentProvider setting is set. AddPaymentChannels reads both provider keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (or (.Values.carrier).apiKeySecretRef (.Values.carrier).baseUrl) (not (.Values.carrier).enabled) }}
{{- fail "carrier.enabled is false but a carrier setting is set. Shipping reads both carrier keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (or (.Values.fiscal).apiKeySecretRef (.Values.fiscal).baseUrl (.Values.fiscal).sellerName (.Values.fiscal).sellerTaxId (.Values.fiscal).giveUpAge (.Values.fiscal).channels (.Values.fiscal).byPaymentChannel (.Values.fiscal).paymentMeans) (not (.Values.fiscal).enabled) }}
{{- fail "fiscal.enabled is false but a fiscal setting is set. Receipts reads its four required keys at start (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (.Values.addressSource).baseUrl (not (.Values.addressSource).enabled) }}
{{- fail "addressSource.enabled is false but addressSource.baseUrl is set. The worker resolves ADR-052's address owner at startup, so this renders cleanly and the host does not start." }}
{{- end }}
{{- $jurisdictionSet := false }}
{{- range $key, $value := omit (.Values.jurisdiction | default dict) "enabled" }}
{{- if $value }}
{{- $jurisdictionSet = true }}
{{- end }}
{{- end }}
{{- if and $jurisdictionSet (not (.Values.jurisdiction).enabled) }}
{{- fail "jurisdiction.enabled is false but a jurisdiction setting is set. The host's jurisdiction options are validated at start (ADR-053), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (or (.Values.privacy).responders (.Values.privacy).completionSlo (.Values.privacy).workerResponders (.Values.privacy).workerRetentionLimit) (not (.Values.privacy).enabled) }}
{{- fail "privacy.enabled is false but a privacy setting is set. PrivacyOptions is validated at start (ADR-092), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.fulfilment).giveUpAge (not (.Values.fulfilment).enabled) }}
{{- fail "fulfilment.enabled is false but fulfilment.giveUpAge is set. FulfilmentOptions is validated at start (ADR-052), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (or (.Values.mail).host (.Values.mail).port (.Values.mail).from (.Values.mail).security (.Values.mail).userName (.Values.mail).passwordSecretRef) (not (.Values.mail).enabled) }}
{{- fail "mail.enabled is false but a mail setting is set. The worker reads the relay's keys eagerly (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- if and (or (.Values.objectStore).endpoint (.Values.objectStore).bucket (.Values.objectStore).region (.Values.objectStore).publicBaseUrl (.Values.objectStore).secretRef) (not (.Values.objectStore).enabled) }}
{{- fail "objectStore.enabled is false but an objectStore setting is set. The host validates ProductImages:Store when it starts (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- /* Not web-bff-assistant: under Assistant:Only its host registers no upload signer (ADR-223). */}}
{{- if and (.Values.objectStore).enabled (not (has .Chart.Name (list "web-bff" "catalog"))) }}
{{- fail (printf "objectStore.enabled is true on the %s chart, and only web-bff (which signs an upload) and catalog (which attaches it) touch the store (ADR-106, ADR-223). This would mount a credential pair into a pod that never reads it." .Chart.Name) }}
{{- end }}
{{- if and (.Values.objectStore).publicBaseUrl (ne .Chart.Name "catalog") }}
{{- fail "objectStore.publicBaseUrl is set on a chart that is not catalog. Only the service that stores a published image's URL builds it from a base (§10.8); on the BFF it would be a value nothing reads." }}
{{- end }}
{{- if and (or (.Values.contactSource).baseUrl (.Values.contactSource).realm) (not (.Values.contactSource).enabled) }}
{{- fail "contactSource.enabled is false but a contactSource setting is set. The worker reads ADR-052's contact source at startup, so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (.Values.delivery).giveUpAge (not (.Values.delivery).enabled) }}
{{- fail "delivery.enabled is false but delivery.giveUpAge is set. DeliveryOptions is validated at start (ADR-052), so this renders cleanly and the host does not start." }}
{{- end }}
{{- /* The other direction moves a credential: Helm accepts values a chart never
declares, so `paymentProvider.enabled` on another chart would mount Payments'
provider Secret into a pod that never reads it. These name the owning
charts, so a further chart growing one is a design change made here. Payments
has two: its worker asks the provider what it has not reported (ADR-252). */}}
{{- if and (.Values.paymentProvider).enabled (not (has .Chart.Name (list "payments" "payments-worker"))) }}
{{- fail (printf "paymentProvider.enabled is true on the %s chart, and only payments' two hosts register a provider (§3.2). This would mount the provider's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.carrier).enabled (ne .Chart.Name "shipping") }}
{{- fail (printf "carrier.enabled is true on the %s chart, and only shipping books with a carrier (§3.2). This would mount the carrier's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.fiscal).enabled (ne .Chart.Name "receipts") }}
{{- fail (printf "fiscal.enabled is true on the %s chart, and only receipts asks a fiscal channel (ADR-357). This would mount the channel's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.privacy).enabled (ne .Chart.Name "privacy") }}
{{- fail (printf "privacy.enabled is true on the %s chart, and only privacy tracks an erasure request (ADR-092). This would hand a service the holder set that decides when a person's data counts as gone." .Chart.Name) }}
{{- end }}
{{- if and (or .Values.fcm .Values.apns) (ne .Chart.Name "notifications") }}
{{- fail (printf "fcm or apns is set on the %s chart, and only notifications sends a push (ADR-118). This would mount a provider's signing key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and .Values.sms (ne .Chart.Name "notifications") }}
{{- fail (printf "sms is set on the %s chart, and only notifications sends an SMS (ADR-270). This would mount the provider's key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and .Values.pricing (ne .Chart.Name "ordering") }}
{{- fail (printf "pricing is set on the %s chart, and only ordering prices what stands beside an order's goods (ADR-345): it would be a charge nothing reads." .Chart.Name) }}
{{- end }}
{{- if and .Values.erp (ne .Chart.Name "exchange") }}
{{- fail (printf "erp is set on the %s chart, and only exchange calls an ERP (ADR-368). This would mount the connector's key into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (.Values.erp).seller (not (.Values.erp).baseUrl) }}
{{- fail "erp.seller is set and erp.baseUrl is empty. With no address the exchange is off, and a host that is off discards every sale packed meanwhile (ADR-370). Clear both where the deployment has no ERP." }}
{{- end }}
{{- if and (.Values.mail).enabled (ne .Chart.Name "notifications") }}
{{- fail (printf "mail.enabled is true on the %s chart, and only notifications submits to a relay (§3.2). This would mount the relay's Secret into a pod that never reads it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and .Values.identity.clientCredentials (not (has .Chart.Name (list "web-bff" "web-bff-assistant" "shipping" "notifications" "exchange"))) }}
{{- fail (printf "identity.clientCredentials is true on the %s chart, and the hosts that call out under a grant of their own are the BFF's two releases (§9.7, ADR-017, ADR-153), the workers ADR-052 gives a read and the exchange with an ERP (ADR-368). This would mount one of their client secrets into a pod that never presents it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name) }}
{{- end }}
{{- if and (or (.Values.assistant).provider (.Values.assistant).baseUrl (.Values.assistant).apiKeySecretRef) (not (.Values.assistant).enabled) }}
{{- fail "assistant.enabled is false but an assistant setting is set. A capability is a fact about the release, not an environment setting: the provider's key would be mounted into a pod that never reads it, or its address opened for one that never dials it (ADR-153)." }}
{{- end }}
{{- /* The main web-bff release keeps the provider off: it runs three or more replicas, and a conversation lives
in the memory of the one replica that opened it (ADR-151, ADR-153). */}}
{{- if and (.Values.assistant).enabled (ne .Chart.Name "web-bff-assistant") }}
{{- fail (printf "assistant.enabled is true on the %s chart, and only web-bff-assistant runs the model provider: its single replica is what holds a conversation, and the provider's key crossing to any other pod is a credential with no reader (ADR-153)." .Chart.Name) }}
{{- end }}
{{- if .Values.database.enabled }}
{{- /* The runtime connection string (DML only) — §7.1's split identity. The migrator
key is the other half, mounted into the migration Job and nowhere else. */}}
- name: ConnectionStrings__{{ include "commerce.require" (list .Values.database.connectionName "database.connectionName is required when database.enabled: it is the .NET configuration key this service's Infrastructure passes to GetConnectionString (§7.1), and it differs per service.") }}
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.database.runtimeSecretRef.name "database.runtimeSecretRef.name is required when database.enabled.") | quote }}
      key: {{ include "commerce.require" (list .Values.database.runtimeSecretRef.key "database.runtimeSecretRef.key is required when database.enabled.") | quote }}
{{- end }}
{{- if .Values.broker.enabled }}
- name: ConnectionStrings__RabbitMq
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.broker.secretRef.name "broker.secretRef.name is required when broker.enabled: AddMassTransitMessaging throws without the connection string, so the host does not start (§9.3).") | quote }}
      key: {{ include "commerce.require" (list .Values.broker.secretRef.key "broker.secretRef.key is required when broker.enabled.") | quote }}
{{- end }}
{{- if .Values.redis.enabled }}
{{- if eq (.Values.redis.secretRef.cacheKey | toString) (.Values.redis.secretRef.coordinationKey | toString) }}
{{- fail "redis.secretRef.cacheKey and redis.secretRef.coordinationKey are the same key. The two instances have different eviction policies (§8.1) — one key points both connections at the same server, and if that is the allkeys-lru instance then §8.5's idempotency claims are evicted under exactly the memory pressure that makes a duplicate write hardest to reproduce. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- /* §8.1's two connections, both required because AddRedisConnections reads both
eagerly. Secrets, since each string carries a credential (§8.1), and two
references because the instances differ in eviction policy, which is why
the guard above refuses one key for both. */}}
- name: ConnectionStrings__RedisCache
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.redis.secretRef.name "redis.secretRef.name is required when redis.enabled: AddRedisConnections throws without both connection strings, so the host does not start (§8.1).") | quote }}
      key: {{ include "commerce.require" (list .Values.redis.secretRef.cacheKey "redis.secretRef.cacheKey is required when redis.enabled.") | quote }}
- name: ConnectionStrings__RedisCoordination
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.redis.secretRef.name "redis.secretRef.name is required when redis.enabled.") | quote }}
      key: {{ include "commerce.require" (list .Values.redis.secretRef.coordinationKey "redis.secretRef.coordinationKey is required when redis.enabled: it is the noeviction instance §8.5's idempotency claims are written to, and pointing it at the cache one is a duplicate write nobody can reproduce (§8.1).") | quote }}
{{- end }}
{{- if include "commerce.presentsGrant" . }}
- name: Identity__Client__ClientSecret
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.identity.clientSecretRef.name "identity.clientSecretRef.name is required when identity.clientCredentials. The secret is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list .Values.identity.clientSecretRef.key "identity.clientSecretRef.key is required when identity.clientCredentials.") | quote }}
{{- end }}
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
{{- if (.Values.carrier).enabled }}
- name: Carrier__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list .Values.carrier.apiKeySecretRef.name "carrier.apiKeySecretRef.name is required when carrier.enabled. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list .Values.carrier.apiKeySecretRef.key "carrier.apiKeySecretRef.key is required when carrier.enabled.") | quote }}
{{- end }}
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
{{- if (.Values.objectStore).enabled }}
{{- /* The pair is a Secret, one per host and never shared: the BFF's writes uploads/ and the
product service's reads it and writes products/, and neither lists or deletes (§10.8). */}}
- name: ProductImages__Store__AccessKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.objectStore.secretRef).name "objectStore.secretRef.name is required when objectStore.enabled. The pair is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.objectStore.secretRef).accessKeyKey "objectStore.secretRef.accessKeyKey is required when objectStore.enabled.") | quote }}
- name: ProductImages__Store__SecretKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.objectStore.secretRef).name "objectStore.secretRef.name is required when objectStore.enabled.") | quote }}
      key: {{ include "commerce.require" (list (.Values.objectStore.secretRef).secretKeyKey "objectStore.secretRef.secretKeyKey is required when objectStore.enabled.") | quote }}
{{- end }}
{{- if (.Values.assistant).enabled }}
{{- /* The SDK's own variable (ADR-151): the host's Assistant section refuses a key named like a secret. */}}
- name: ANTHROPIC_API_KEY
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.assistant.apiKeySecretRef).name "assistant.apiKeySecretRef.name is required when assistant.enabled. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.assistant.apiKeySecretRef).key "assistant.apiKeySecretRef.key is required when assistant.enabled.") | quote }}
{{- end }}
{{- if (.Values.mail).enabled }}
- name: Mail__Password
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.mail.passwordSecretRef).name "mail.passwordSecretRef.name is required when mail.enabled. The password is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.mail.passwordSecretRef).key "mail.passwordSecretRef.key is required when mail.enabled.") | quote }}
{{- end }}
{{- $providers := splitList "," (include "commerce.pushProviders" .) }}
{{- if has "fcm" $providers }}
- name: Fcm__PrivateKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.fcm.privateKeySecretRef).name "fcm.privateKeySecretRef.name is required while push.apps names an fcm app. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.fcm.privateKeySecretRef).key "fcm.privateKeySecretRef.key is required while push.apps names an fcm app.") | quote }}
{{- end }}
{{- if has "apns" $providers }}
- name: Apns__PrivateKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.apns.privateKeySecretRef).name "apns.privateKeySecretRef.name is required while push.apps names an apns app. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.apns.privateKeySecretRef).key "apns.privateKeySecretRef.key is required while push.apps names an apns app.") | quote }}
{{- end }}
{{- if ((.Values.pricing).service).baseUrl }}
- name: Ordering__Pricing__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.pricing.service.apiKeySecretRef).name "pricing.service.apiKeySecretRef.name is required while pricing.service.baseUrl names a service. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.pricing.service.apiKeySecretRef).key "pricing.service.apiKeySecretRef.key is required while pricing.service.baseUrl names a service.") | quote }}
{{- end }}
{{- if (.Values.erp).baseUrl }}
- name: Exchange__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.erp.apiKeySecretRef).name "erp.apiKeySecretRef.name is required while erp.baseUrl names an ERP. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.erp.apiKeySecretRef).key "erp.apiKeySecretRef.key is required while erp.baseUrl names an ERP.") | quote }}
{{- end }}
{{- if (.Values.sms).baseUrl }}
- name: Sms__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.sms.apiKeySecretRef).name "sms.apiKeySecretRef.name is required while sms.baseUrl names a provider. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.sms.apiKeySecretRef).key "sms.apiKeySecretRef.key is required while sms.baseUrl names a provider.") | quote }}
{{- end }}
{{- if ((.Values.sms).fallback).baseUrl }}
- name: Sms__Fallback__ApiKey
  valueFrom:
    secretKeyRef:
      name: {{ include "commerce.require" (list (.Values.sms.fallback.apiKeySecretRef).name "sms.fallback.apiKeySecretRef.name is required while sms.fallback.baseUrl names a second provider. The key is a reference, never a value (§15.3).") | quote }}
      key: {{ include "commerce.require" (list (.Values.sms.fallback.apiKeySecretRef).key "sms.fallback.apiKeySecretRef.key is required while sms.fallback.baseUrl names a second provider.") | quote }}
{{- end }}
{{- end -}}

{{- /* The push providers this chart calls: each platform its apps name for which
it carries a provider block, comma-joined, empty on a chart with none (ADR-118). */}}
{{- define "commerce.pushProviders" -}}
{{- $platforms := list -}}
{{- range (.Values.push).apps }}{{- $platforms = append $platforms (toString .platform) -}}{{- end -}}
{{- $out := list -}}
{{- if and .Values.fcm (has "fcm" $platforms) }}{{- $out = append $out "fcm" -}}{{- end -}}
{{- if and .Values.apns (has "apns" $platforms) }}{{- $out = append $out "apns" -}}{{- end -}}
{{- join "," $out -}}
{{- end -}}

{{- /* A provider value that lands in a URL, a claim or a header, so one printable
word: list (value, key). */}}
{{- define "commerce.pushWord" -}}
{{- include "commerce.requireString" . -}}
{{- $value := include "commerce.require" (list (index . 0) (printf "%s is required while push.apps names its platform: the worker validates it at start (§15.4)." (index . 1))) -}}
{{- if not (regexMatch "^[!-~]+$" $value) }}
{{- fail (printf "%s is %q, which is not one printable ASCII word: it lands in a URL, a claim or a header (§15.4)." (index . 1) $value) }}
{{- end -}}
{{- $value -}}
{{- end -}}

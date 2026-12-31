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
`requireUrl` must not see it: TLS ends at the Ingress (§10.1), so a service is dialled over cleartext, and
the hosts' guards accept either scheme. The shape and the port range are `requireUrl`'s, with the scheme widened. */}}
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

{{- /* Whether this release presents a grant of its own (ADR-052). One whose host needs it only under a setting withholds
it until then, so its pod mounts no client secret. */}}
{{- define "commerce.presentsGrant" -}}
{{- if and .Values.identity.clientCredentials (not (include "commerce.fromParts" (list "grantWithheld" .))) }}true{{ end -}}
{{- end -}}

{{- /* The workload name, which every object's name is built from and which is not
derived from the release: where a peer dials a workload, through the
gateway's route file (§10.2), the BFF's hop or a worker's read of a
peer (ADR-052), it dials this name as a literal, so a release-derived one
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
{{- fail (printf "observability.serviceName is %q, which is not a service name this chart will accept: dot-separated words of letters and digits, as in Gateway.Api (ADR-224)." $host) }}
{{- end }}
{{- (.Values.observability).telemetryName | default $host -}}
{{- end -}}

{{- /* The non-secret half of §15.4's table, mounted with `envFrom`: a value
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
{{- if (.Values.jurisdiction).enabled }}
{{- /* ADR-053 rule 1's kinds, none defaulted: a language set, the zone dates are
rendered in, ADR-120's required pairs, and every other member a statutory
window, but for a table a part renders itself. Which members a host binds is its chart's to say, in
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
{{- $windows := omit $jurisdiction "enabled" "languages" "timeZone" "required" }}
{{- range $table := splitList "\n" (include "commerce.fromParts" (list "jurisdictionTables" .)) | compact }}
{{- $windows = omit $windows $table }}
{{- end }}
{{- range $key, $window := $windows }}
{{- $value := include "commerce.timeSpan" (list $window (printf "jurisdiction.%s" $key) (printf "jurisdiction.%s is required when jurisdiction.enabled: ADR-053 makes every window a value the deployment is given, and the host's jurisdiction options refuse to boot without it." $key) "The host's jurisdiction options bind it at start (ADR-053).") }}
Jurisdiction__{{ upper (substr 0 1 $key) }}{{ substr 1 (len $key) $key }}: {{ $value | quote }}
{{- end }}
{{- end }}
{{- if (.Values.objectStore).enabled }}
{{- /* ADR-106's store, whose address, bucket and region are Config and whose credential
pair is commerce.env's (§15.4). HTTPS unconditionally, as `commerce.requireUrl` argues. The
BFF's endpoint is the one a client reaches, since it signs the URL the client PUTs to, and
another host's is the one that host reaches (§10.8). */}}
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
{{- /* ADR-079's opt-out, by connection name: each one listed is a hop the
deployer accepts in plaintext. Empty or absent, as each chart ships it, the
host refuses each one that is not encrypted and verified. */}}
{{- range $i, $name := (.Values.transport).plaintext }}
{{- if not (regexMatch "^[A-Za-z][A-Za-z0-9]*$" (toString $name)) }}
{{- fail (printf "transport.plaintext[%d] is %q, which names no connection string: a key such as RabbitMq or RedisCache (ADR-079)." $i (toString $name)) }}
{{- end }}
Transport__Plaintext__{{ $i }}: {{ $name | quote }}
{{- end }}
{{- include "commerce.fromParts" (list "config" .) }}
{{- end -}}

{{- /* A .NET TimeSpan as this chart accepts one, `[d.]hh:mm[:ss[.fffffff]]` with hours
under 24 and minutes and seconds under 60, held once for every setting that
binds one. Hours under 24 because the binder reads `72:00:00` as seventy-two
days, silently. */}}
{{- define "commerce.timeSpanPattern" -}}
^([0-9]+\.)?([01]?[0-9]|2[0-3]):[0-5][0-9](:[0-5][0-9](\.[0-9]{1,7})?)?$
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
{{- /* A capability is a fact about the code, not an environment setting: a
service always resolves its database and the BFF always binds ServiceIdentityOptions,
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
{{- $jurisdictionSet := false }}
{{- range $key, $value := omit (.Values.jurisdiction | default dict) "enabled" }}
{{- if $value }}
{{- $jurisdictionSet = true }}
{{- end }}
{{- end }}
{{- if and $jurisdictionSet (not (.Values.jurisdiction).enabled) }}
{{- fail "jurisdiction.enabled is false but a jurisdiction setting is set. The host's jurisdiction options are validated at start (ADR-053), so this renders cleanly and the host does not start." }}
{{- end }}
{{- if and (or (.Values.objectStore).endpoint (.Values.objectStore).bucket (.Values.objectStore).region (.Values.objectStore).publicBaseUrl (.Values.objectStore).secretRef) (not (.Values.objectStore).enabled) }}
{{- fail "objectStore.enabled is false but an objectStore setting is set. The host validates ProductImages:Store when it starts (§15.4), so this renders cleanly and the host does not start. A capability is a fact about the code, not an environment setting." }}
{{- end }}
{{- $stores := splitList "\n" (include "commerce.storeCharts" .) }}
{{- if and (.Values.objectStore).enabled (not (has .Chart.Name $stores)) }}
{{- fail (printf "objectStore.enabled is true on the %s chart, and only %s touch the store (ADR-106, ADR-223). This would mount a credential pair into a pod that never reads it." .Chart.Name (join ", " $stores)) }}
{{- end }}
{{- /* The other direction moves a credential: Helm accepts values a chart never
declares, so a capability switched on in another chart would mount its Secret into
a pod that never reads it. These, and each part's own, name the owning charts, so a
further chart growing one is a design change made here. */}}
{{- include "commerce.fromParts" (list "refusals" .) }}
{{- $holders := splitList "\n" (include "commerce.grantHolders" .) }}
{{- if and .Values.identity.clientCredentials (not (has .Chart.Name $holders)) }}
{{- fail (printf "identity.clientCredentials is true on the %s chart, and the charts whose hosts call out under a grant of their own are %s (§9.7, ADR-052). This would mount one of their client secrets into a pod that never presents it — a credential crossing a service boundary, which no value in an environment file may do." .Chart.Name (join ", " $holders)) }}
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
{{- include "commerce.fromParts" (list "env" .) }}
{{- end -}}

{{- /* The values blocks a pod mounts as a file its host reads again while it runs, comma-joined: the gateway's route
switch (ADR-119) and a part's own. A change to one rolls no pod, so the checksum leaves it out. */}}
{{- define "commerce.reloaded" -}}
{{- prepend (splitList "\n" (include "commerce.fromParts" (list "reloaded" .))) "routeSwitch" | compact | join "," -}}
{{- end -}}

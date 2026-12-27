{{- /* A list of NetworkPolicy peers the deployment states, required: a rule with no
peer admits every address on its port, the opposite of a fence. Every address
has more spellings than 0.0.0.0/0, so ADR-080 refuses a peer wider than a /8,
or selectors naming nothing, rather than a list of spellings. */}}
{{- define "commerce.networkPolicyPeers" -}}
{{- $peers := index . 0 -}}
{{- $key := index . 1 -}}
{{- $why := index . 2 -}}
{{- if not $peers }}
{{- fail (printf "networkPolicy.%s is required: %s A rule with no peer admits every address on its port, so the chart refuses to render one (ADR-065)." $key $why) }}
{{- end }}
{{- range $peers }}
{{- $cidr := (.ipBlock).cidr | default "" | toString }}
{{- if and $cidr (not (regexMatch "/[0-9]{1,3}$" $cidr)) }}
{{- fail (printf "networkPolicy.%s names %s, which is not a CIDR: an ipBlock is an address and its prefix length (ADR-080)." $key $cidr) }}
{{- end }}
{{- if and $cidr (lt (atoi (last (splitList "/" $cidr))) 8) }}
{{- fail (printf "networkPolicy.%s names %s, which is wider than a /8, the widest peer ADR-080 keeps: state the peer's own range." $key $cidr) }}
{{- end }}
{{- $podsNamed := or (.podSelector).matchLabels (.podSelector).matchExpressions }}
{{- if and (hasKey . "namespaceSelector") (not (or (.namespaceSelector).matchLabels (.namespaceSelector).matchExpressions)) (not $podsNamed) }}
{{- fail (printf "networkPolicy.%s has an empty namespaceSelector and no podSelector naming pods, which selects every pod in every namespace: name the namespace or the pods (ADR-080)." $key) }}
{{- end }}
{{- if and (hasKey . "podSelector") (not (hasKey . "namespaceSelector")) (not $podsNamed) }}
{{- fail (printf "networkPolicy.%s has an empty podSelector and no namespaceSelector, which selects every pod in this namespace: name the pods (ADR-080)." $key) }}
{{- end }}
{{- end }}
{{- toYaml $peers }}
{{- end -}}

{{- /* The one egress rule every pod carries, the migrator's included. */}}
{{- define "commerce.networkPolicyDns" -}}
- to:
    {{- include "commerce.networkPolicyPeers" (list (.dns).to "dns.to" "every pod resolves its peers' names.") | nindent 4 }}
  ports:
    - port: 53
      protocol: UDP
    - port: 53
      protocol: TCP
{{- end -}}

{{- /* One egress rule: the peers, and one TCP port. */}}
{{- define "commerce.networkPolicyEgress" -}}
{{- $peers := index . 0 -}}
{{- $key := index . 1 -}}
{{- $why := index . 2 -}}
{{- $port := index . 3 -}}
- to:
    {{- include "commerce.networkPolicyPeers" (list $peers $key $why) | nindent 4 }}
  ports:
    - port: {{ include "commerce.require" (list $port (printf "networkPolicy's port for %s is required (ADR-065)." $key)) }}
      protocol: TCP
{{- end -}}

{{- /* The port an address dials, read from the address its host is given rather
than stated twice: its own port, or its scheme's. A policy matches the pod's
port after a Service translates it, so a peer's stated port wins (ADR-065). */}}
{{- define "commerce.urlPort" -}}
{{- /* Trimmed, as commerce.require trims the same address into the ConfigMap, so the policy opens the port the
pod dials. Its leading zeros go too: the port is printed unquoted, and YAML reads 0443 as octal. */}}
{{- $url := . | default "" | toString | trim -}}
{{- $port := regexFind ":[0-9]+$" (regexFind "^[a-z]+://[^/]+" $url) -}}
{{- if $port }}{{ regexReplaceAll "^:0*([0-9])" $port "${1}" }}{{ else if hasPrefix "https://" $url }}443{{ else }}80{{ end -}}
{{- end -}}

{{- /* ADR-065's fence, on both tracks: each release selects its own track's pods
and carries the same rules, so the canary is judged inside the fence the stable
track runs in (ADR-022). Ingress and egress are denied but for the edges below;
the kubelet's probes come from the node, which a policy never blocks. */}}
{{- define "commerce.networkPolicy" -}}
{{- $np := .Values.networkPolicy | default dict -}}
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: {{ include "commerce.instanceName" . }}
  labels:
    {{- include "commerce.labels" . | nindent 4 }}
    app.kubernetes.io/track: {{ include "commerce.track" . }}
spec:
  podSelector:
    matchLabels:
      {{- include "commerce.deploymentSelectorLabels" . | nindent 6 }}
  policyTypes: [Ingress, Egress]
  {{- if or .Values.ingress.enabled $np.ingressFrom }}
  ingress:
    {{- if .Values.ingress.enabled }}
    {{- /* The edge's one route in, from wherever the cluster runs its controller. */}}
    - from:
        {{- include "commerce.networkPolicyPeers" (list ($np.ingressController).from "ingressController.from" "the gateway's Ingress is served by a controller this policy must admit.") | nindent 8 }}
      ports:
        - port: http
          protocol: TCP
    {{- end }}
    {{- range $np.ingressFrom }}
    - from:
        - podSelector:
            matchLabels:
              app.kubernetes.io/name: {{ include "commerce.require" (list .workload "networkPolicy.ingressFrom[].workload is required (ADR-065).") }}
              app.kubernetes.io/part-of: commerce
      ports:
        - port: {{ include "commerce.require" (list .port "networkPolicy.ingressFrom[].port is required (ADR-065).") }}
          protocol: TCP
    {{- end }}
  {{- else }}
  ingress: []
  {{- end }}
  egress:
    {{- include "commerce.networkPolicyDns" $np | nindent 4 }}
    {{- /* Every host exports its telemetry (§13.2) and validates tokens against the
    identity provider (§11.2), whether or not it holds a grant of its own. */}}
    {{- include "commerce.networkPolicyEgress" (list ($np.telemetry).to "telemetry.to" "every host exports to the OTLP endpoint (§13.2)." (($np.telemetry).port | default (include "commerce.urlPort" .Values.observability.otlpEndpoint))) | nindent 4 }}
    {{- include "commerce.networkPolicyEgress" (list ($np.identity).to "identity.to" "every host validates tokens against the identity provider (§11.2)." (($np.identity).port | default (include "commerce.urlPort" .Values.identity.authority))) | nindent 4 }}
    {{- if and (.Values.contactSource).enabled (not ($np.identity).port) (ne (include "commerce.urlPort" .Values.contactSource.baseUrl) (include "commerce.urlPort" .Values.identity.authority)) }}
    {{- include "commerce.networkPolicyEgress" (list ($np.identity).to "identity.to" "contactSource reads Keycloak's admin API (ADR-052)." (include "commerce.urlPort" .Values.contactSource.baseUrl)) | nindent 4 }}
    {{- end }}
    {{- if .Values.database.enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.database).to "database.to" "database.enabled says this host and its migrator reach a database." ($np.database).port) | nindent 4 }}
    {{- end }}
    {{- if .Values.redis.enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.redis).to "redis.to" "redis.enabled says this host reaches both Redis instances (§8.1)." ($np.redis).port) | nindent 4 }}
    {{- end }}
    {{- if .Values.broker.enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.broker).to "broker.to" "broker.enabled says this host reaches the broker (§9)." ($np.broker).port) | nindent 4 }}
    {{- end }}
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
    {{- include "commerce.networkPolicyEgress" (list ($np.paymentProvider).to "paymentProvider.to" "paymentProvider.enabled says this host calls the provider (§3.2)." $port) | nindent 4 }}
    {{- end }}
    {{- end }}
    {{- end }}
    {{- if (.Values.assistant).enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.assistant).to "assistant.to" "assistant.enabled says this host calls the model provider (ADR-153)." (($np.assistant).port | default (include "commerce.urlPort" .Values.assistant.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- if (.Values.carrier).enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.carrier).to "carrier.to" "carrier.enabled says this host calls the carrier (§3.2)." (($np.carrier).port | default (include "commerce.urlPort" .Values.carrier.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- if (.Values.fiscal).enabled }}
    {{- /* One rule per distinct port, as for the payment channels above. */}}
    {{- $fiscalPorts := dict (include "commerce.urlPort" .Values.fiscal.baseUrl) true }}
    {{- range $c := (include "commerce.fiscalChannels" . | fromJson) }}
    {{- $_ := set $fiscalPorts (include "commerce.urlPort" $c.baseUrl) true }}
    {{- end }}
    {{- range $port := (($np.fiscal).port | default (keys $fiscalPorts | sortAlpha | join ",") | toString | splitList ",") }}
    {{- include "commerce.networkPolicyEgress" (list ($np.fiscal).to "fiscal.to" "fiscal.enabled says this host asks a fiscal channel (ADR-357)." $port) | nindent 4 }}
    {{- end }}
    {{- end }}
    {{- /* Only the service that reads the store dials it: the BFF signs a URL locally and the client
    does the PUT, so an egress rule on its pods would be an opening nothing uses (ADR-106). */}}
    {{- if and (.Values.objectStore).enabled (eq .Chart.Name "catalog") }}
    {{- include "commerce.networkPolicyEgress" (list ($np.objectStore).to "objectStore.to" "objectStore.enabled says this host reaches the object store (ADR-106)." (($np.objectStore).port | default (include "commerce.urlPort" .Values.objectStore.endpoint))) | nindent 4 }}
    {{- end }}
    {{- if (.Values.mail).enabled }}
    {{- include "commerce.networkPolicyEgress" (list ($np.mail).to "mail.to" "mail.enabled says this host submits to the relay." (($np.mail).port | default .Values.mail.port | toString)) | nindent 4 }}
    {{- end }}
    {{- /* Each port read from the provider addresses the worker is given, as ADR-065 reads every third
    party's (ADR-124), so an address on another port moves its rule; one stated wins, and duplicates are one rule. */}}
    {{- $providers := splitList "," (include "commerce.pushProviders" .) }}
    {{- $pushPorts := list }}
    {{- if has "fcm" $providers }}
    {{- $pushPorts = append (append $pushPorts (include "commerce.urlPort" .Values.fcm.baseUrl)) (include "commerce.urlPort" .Values.fcm.tokenUri) }}
    {{- end }}
    {{- if has "apns" $providers }}
    {{- $pushPorts = append $pushPorts (include "commerce.urlPort" .Values.apns.baseUrl) }}
    {{- end }}
    {{- if and ($np.push).port $pushPorts }}
    {{- $pushPorts = list (($np.push).port | toString) }}
    {{- end }}
    {{- range $port := uniq $pushPorts }}
    {{- include "commerce.networkPolicyEgress" (list ($np.push).to "push.to" "push.apps names a platform whose provider this host calls (ADR-124)." $port) | nindent 4 }}
    {{- end }}
    {{- if ((.Values.pricing).service).baseUrl }}
    {{- include "commerce.networkPolicyEgress" (list ($np.pricing).to "pricing.to" "pricing.service.baseUrl names the pricing service this host calls (ADR-348)." (($np.pricing).port | default (include "commerce.urlPort" .Values.pricing.service.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- if (.Values.erp).baseUrl }}
    {{- include "commerce.networkPolicyEgress" (list ($np.erp).to "erp.to" "erp.baseUrl names the ERP's connector this host calls (ADR-368)." (($np.erp).port | default (include "commerce.urlPort" .Values.erp.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- if (.Values.sms).baseUrl }}
    {{- include "commerce.networkPolicyEgress" (list ($np.sms).to "sms.to" "sms.baseUrl names the SMS provider this host calls (ADR-285)." (($np.sms).port | default (include "commerce.urlPort" .Values.sms.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- if ((.Values.sms).fallback).baseUrl }}
    {{- include "commerce.networkPolicyEgress" (list ($np.smsFallback).to "smsFallback.to" "sms.fallback.baseUrl names the second SMS provider this host calls (ADR-297)." (($np.smsFallback).port | default (include "commerce.urlPort" .Values.sms.fallback.baseUrl))) | nindent 4 }}
    {{- end }}
    {{- range $np.egressTo }}
    - to:
        - podSelector:
            matchLabels:
              app.kubernetes.io/name: {{ include "commerce.require" (list .workload "networkPolicy.egressTo[].workload is required (ADR-065).") }}
              app.kubernetes.io/part-of: commerce
      ports:
        - port: {{ include "commerce.require" (list .port "networkPolicy.egressTo[].port is required (ADR-065).") }}
          protocol: TCP
    {{- end }}
{{- end -}}

{{- /* The migration Job's fence, DNS and its database out and nothing in
(ADR-069): a hook weighted ahead of the Job, because Helm applies every
pre-install hook before any other object, the workload's policy included. */}}
{{- define "commerce.migrationNetworkPolicy" -}}
{{- $np := .Values.networkPolicy | default dict -}}
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: {{ include "commerce.instanceName" . }}-migrate
  labels:
    {{- include "commerce.labels" . | nindent 4 }}
  annotations:
    "helm.sh/hook": pre-install,pre-upgrade
    "helm.sh/hook-weight": "-6"
    {{- /* Not `hook-succeeded`, which Helm may act on while the Job it fences
    still has a pod running, as a Job past Helm's timeout does. */}}
    "helm.sh/hook-delete-policy": before-hook-creation
spec:
  podSelector:
    matchLabels:
      app.kubernetes.io/name: {{ include "commerce.name" . }}-migrate
      app.kubernetes.io/instance: {{ .Release.Name }}
  policyTypes: [Ingress, Egress]
  ingress: []
  egress:
    {{- include "commerce.networkPolicyDns" $np | nindent 4 }}
    {{- include "commerce.networkPolicyEgress" (list ($np.database).to "database.to" "database.enabled says this host and its migrator reach a database." ($np.database).port) | nindent 4 }}
{{- end -}}
